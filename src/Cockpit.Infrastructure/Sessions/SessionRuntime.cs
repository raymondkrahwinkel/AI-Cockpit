using System.Diagnostics;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Profiles;
using Cockpit.Core.Provisioning;
using Cockpit.Core.ModelIntelligence;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Sessions;
using Cockpit.Core.Sessions.Permissions;
using Cockpit.Plugins.Abstractions.Sessions;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Sessions;

// Owns one session's driver and pumps its events on a plain task — no Dispatcher, no ObservableCollection,
// nothing that assumes a UI is watching. The session panel subscribes to `EventAppended`; a delegated task
// (#67) polls `EventsSince` — one session implementation serving both watchers.
internal sealed class SessionRuntime : ISessionRuntime
{
    public Task<ChildTranscriptPage> ReadChildTranscriptAsync(string agentId, string? runId, string? cursor, CancellationToken cancellationToken = default) =>
        _driver?.ReadChildTranscriptAsync(agentId, runId, cursor, cancellationToken)
        ?? Task.FromResult(ChildTranscriptPage.Unavailable("owner has stopped"));

    // How many events the log keeps. A long-running session would otherwise grow without bound, since every
    // text delta is an event. Dropping the oldest costs a late consumer some early detail; status,
    // capabilities and `LastAssistantText` are folded as events arrive and stay correct.
    private const int MaxLoggedEvents = 5_000;

    // AC-1134: the interrupt is a courtesy — asking a running turn to stop cleanly — not the obligation. Tearing
    // down the process tree is the obligation, and a CLI that stopped answering its control protocol must not be
    // able to hold that up indefinitely.
    private static readonly TimeSpan InterruptGrace = TimeSpan.FromMilliseconds(250);

    private readonly ISessionDriverFactory _driverFactory;
    private readonly ISessionMemoryLimiter? _memoryLimiter;
    private readonly ISessionProcessAnchor? _processAnchorFactory;
    private readonly IOrgPolicy? _orgPolicy;
    private readonly List<SessionEvent> _events = [];
    private readonly List<string> _currentTurnText = [];
    private readonly Lock _eventsLock = new();

    private ISessionDriver? _driver;
    private SessionContextUsage _contextUsage;
    private readonly IModelImageInput? _imageInput;
    private readonly ISessionProfileStore? _profiles;
    private string? _model;
    public string? Model => _model;
    private int _visionRevision;
    private readonly Lock _visionLock = new();
    private ImageInputFact? _serviceVision;
    private ImageInputFact? _publicVision;
    private (bool SupportsVision, string? Model, string Source, string? FactSource)? _loggedVision;
    private string? _paneId;
    private readonly ILogger? _logger;
    private readonly TimeProvider _clock;
    private ITimer? _visionTimer;
    private Task _visionRead = Task.CompletedTask;
    private TimeSpan _visionRetryDelay = TimeSpan.FromSeconds(30);
    private volatile bool _readOnlyTurn;

    public bool SupportsReadOnlyTurns => _driver?.SupportsReadOnlyTurns == true;

    public async Task SetReadOnlyTurnAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (_driver is null)
        {
            if (enabled)
            {
                throw new NotSupportedException("A running provider is required for read-only turns.");
            }

            return;
        }

        if (enabled)
        {
            _readOnlyTurn = true;
        }

        await _driver.SetReadOnlyTurnAsync(enabled, cancellationToken);
        if (!enabled)
        {
            _readOnlyTurn = false;
        }
    }

    // AC-1593: the policy as read at the last start or switch; a change applies from the next one, not mid-session.
    private ProvisionPolicy? _policy;
    private CancellationTokenSource? _lifetime;
    private Task? _pump;
    private volatile bool _stopping;
    private volatile bool _providerStreamFailed;

    // The OS ceiling around this session's process tree, while it has one (AC-661).
    private IDisposable? _memoryCap;
    private IDisposable? _processAnchor;
    private readonly Lock _processSetupLock = new();
    private Task? _processSetup;

    // The conversation id the driver last reported, so an event Cockpit raises itself lands on the same
    // conversation as the driver's own (AC-1060).
    private string? _lastSessionId;

    // AC-1060: the cgroup this session runs in, taken while it is still alive. After an oomd kill there is no
    // process left to ask, and the journal names the group rather than the pid.
    private string? _cgroupName;

    // Events dropped off the front of the log, so a cursor handed out before a trim still maps to the right
    // place in the log rather than silently replaying events the consumer has already seen.
    private int _droppedEvents;

    public SessionRuntime(
        ISessionDriverFactory driverFactory,
        SessionProfile? profile,
        ISessionMemoryLimiter? memoryLimiter = null,
        ISessionProcessAnchor? processAnchor = null,
        IOrgPolicy? orgPolicy = null,
        IModelImageInput? imageInput = null,
        ISessionProfileStore? profiles = null,
        ILogger? logger = null,
        TimeProvider? timeProvider = null)
    {
        _driverFactory = driverFactory;
        Profile = profile;
        _memoryLimiter = memoryLimiter;
        _processAnchorFactory = processAnchor;
        _orgPolicy = orgPolicy;
        _imageInput = imageInput;
        _profiles = profiles;
        _logger = logger;
        _clock = timeProvider ?? TimeProvider.System;
        if (_profiles is not null)
        {
            _profiles.Saved += _ProfileSavedAsync;
        }
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");

    public SessionProfile? Profile { get; private set; }

    public SessionCapabilities? Capabilities
    {
        get
        {
            lock (_visionLock)
            {
                return _driver?.Capabilities is { } transport
                    ? transport with { SupportsVision = _VisionDecision(transport).SupportsVision } : null;
            }
        }
    }

    private Task _ProfileSavedAsync(IReadOnlyList<SessionProfile> profiles)
    {
        if (Profile is { } current && profiles.FirstOrDefault(value => value.Label == current.Label) is { } updated)
        {
            Profile = current with { ImageInputMode = updated.ImageInputMode };
            _RefreshVision(_model);
        }
        return Task.CompletedTask;
    }

    private ImageInputDecision _VisionDecision(SessionCapabilities transport)
    {
        if (transport.SupportsVision && Profile is { ImageInputMode: ImageInputMode.Auto, ProviderConfig: PluginProviderConfig } profile
            && _serviceVision?.SupportsImageInput is null && _publicVision?.SupportsImageInput is null && _imageInput?.HasTransport(profile) == true)
        {
            return new(true, "plugin SupportsVision");
        }
        return ImageInput.Resolve(Profile?.ImageInputMode ?? ImageInputMode.Auto, transport.SupportsVision,
            _serviceVision?.SupportsImageInput, _publicVision?.SupportsImageInput);
    }

    private void _RefreshVision(string? model, bool confirmed = false)
    {
        int revision;
        lock (_visionLock)
        {
            if (confirmed && model == _model)
            {
                return;
            }
            if (!confirmed && model != _model)
            {
                _serviceVision = null;
                _publicVision = null;
            }
            revision = ++_visionRevision;
            _model = model;
            _visionTimer?.Dispose();
            _visionTimer = null;
        }
        _PublishVision();
        if (_imageInput is not null && Profile is { ImageInputMode: ImageInputMode.Auto } profile
            && _lifetime is { IsCancellationRequested: false } lifetime)
        {
            var cancellationToken = lifetime.Token;
            _StartVisionRead(profile, model, revision, cancellationToken);
        }
    }

    private void _StartVisionRead(SessionProfile profile, string? model, int revision, CancellationToken cancellationToken)
    {
        lock (_visionLock)
        {
            if (revision == _visionRevision && !cancellationToken.IsCancellationRequested)
            {
                _visionRead = Task.Run(() => _ReadVisionAsync(profile, model, revision, cancellationToken));
            }
        }
    }

    private async Task _ReadVisionAsync(SessionProfile profile, string? model, int revision, CancellationToken cancellationToken)
    {
        var receivedFact = false;
        lock (_visionLock)
        {
            if (revision != _visionRevision || cancellationToken.IsCancellationRequested || Profile?.ImageInputMode != ImageInputMode.Auto)
            {
                return;
            }
        }
        try
        {
            if (_imageInput is null)
            {
                return;
            }
            var facts = await _imageInput.ReadAsync(profile, model, cancellationToken);
            lock (_visionLock)
            {
                if (revision != _visionRevision || cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                _serviceVision = facts.Service?.SupportsImageInput is not null ? facts.Service : _serviceVision;
                _publicVision = facts.OpenRouter?.SupportsImageInput is not null ? facts.OpenRouter : _publicVision;
                receivedFact = facts.Service?.At(_clock.GetUtcNow()) is not null || facts.OpenRouter?.At(_clock.GetUtcNow()) is not null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            // Keep the last known fact while a source is unavailable.
        }
        _PublishVision();
        lock (_visionLock)
        {
            if (revision != _visionRevision || cancellationToken.IsCancellationRequested || Profile?.ImageInputMode != ImageInputMode.Auto)
            {
                return;
            }
            if (receivedFact)
            {
                _visionRetryDelay = TimeSpan.FromSeconds(30);
            }
            var delay = new[] { _serviceVision, _publicVision }.OfType<ImageInputFact>()
                .Select(fact => fact.TimeToLive - (_clock.GetUtcNow() - fact.AsOf))
                .Select(remaining => remaining > TimeSpan.Zero ? remaining : _visionRetryDelay)
                .DefaultIfEmpty(_visionRetryDelay).Min();
            if (!receivedFact)
            {
                _visionRetryDelay = TimeSpan.FromSeconds(Math.Min(_visionRetryDelay.TotalSeconds * 2, TimeSpan.FromMinutes(15).TotalSeconds));
            }
            _visionTimer?.Dispose();
            _visionTimer = _clock.CreateTimer(state => _StartVisionRead(profile, model, revision, cancellationToken),
                null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void _PublishVision()
    {
        SessionCapabilities? capabilities;
        lock (_visionLock)
        {
            capabilities = Capabilities;
            if (_driver?.Capabilities is { } transport)
            {
                var decision = _VisionDecision(transport);
                string? factSource = decision.Source == "service API" ? _serviceVision?.Source
                    : decision.Source == "OpenRouter" ? _publicVision?.Source : null;
                var vision = (decision.SupportsVision, _model, decision.Source, factSource);
                if (_loggedVision != vision)
                {
                    string reason = _loggedVision is null ? "known" : "changed";
                    _loggedVision = vision;
                    _logger?.LogInformation("Session {SessionId} on pane {PaneId} image input {Reason} for model {Model}: SupportsVision={SupportsVision}; source {Source}; fact {FactSource}",
                        Id, _paneId, reason, _model, decision.SupportsVision, decision.Source, factSource);
                }
            }
        }
        if (capabilities is not null)
        {
            _Publish(new SessionCapabilitiesChanged { SessionId = _lastSessionId, Capabilities = capabilities });
        }
    }

    // The process this session runs in, once its driver started one (#78) — null for a provider that is an HTTP call rather than a process.
    public int? ProcessId => _driver?.ProcessId;

    public SessionStatusFeed? CurrentStatus
    {
        get
        {
            lock (_eventsLock)
            {
                var status = _driver?.CurrentStatus;
                if (status is { HasAny: true })
                {
                    // A provider can clear its token count after a compaction. A missing feed changes neither field.
                    _contextUsage = new SessionContextUsage(status.ContextUsedPercent ?? _contextUsage.UsedPercent, status.ContextTokens);
                }

                return status;
            }
        }
    }

    public SessionContextUsage ContextUsage
    {
        get
        {
            lock (_eventsLock)
            {
                _ = CurrentStatus;
                return _contextUsage;
            }
        }
    }

    public IReadOnlyList<SessionLiveOption> LiveOptions => _driver?.LiveOptions ?? [];

    // AC-693: the pump ends when the driver's stream does, so a death out of band shows here, not only at DisposeAsync.
    public bool IsRunning => !_stopping && !_providerStreamFailed && _pump is { IsCompleted: false };

    public ProvisionPolicy? Policy => _policy;

    public string? LastAssistantText { get; private set; }

    public event Action<SessionEvent>? EventAppended;

    public (IReadOnlyList<SessionEvent> Events, int NextCursor) EventsSince(int cursor)
    {
        lock (_eventsLock)
        {
            var skip = Math.Max(0, cursor - _droppedEvents);
            var events = skip >= _events.Count ? [] : _events.Skip(skip).ToArray();
            return (events, _droppedEvents + _events.Count);
        }
    }

    public async Task StartAsync(
        SessionProfile? profile,
        string? permissionMode = null,
        string? model = null,
        IReadOnlySet<string>? enabledMcpServerNames = null,
        string? workingDirectory = null,
        SessionResume? resume = null,
        IReadOnlyDictionary<string, string>? launchOptions = null,
        string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        Profile = profile;
        lock (_visionLock)
        {
            _paneId = launchOptions?.GetValueOrDefault(WellKnownPluginSessionOptions.PaneId);
            _loggedVision = null;
        }
        _lifetime = new CancellationTokenSource();

        // Worktree isolation is resolved by the cockpit before the session starts (AC-85), keyed on the pane the
        // session runs in, so the runtime just launches the driver in whatever working directory it is handed —
        // whether that is the folder as given or the isolated worktree the cockpit already created for it.

        // Picking the driver is deferred to here rather than to the constructor: it depends on the profile's
        // provider, and a profile pointing at a missing plugin provider throws — which the caller wants to see
        // as a failed start, not as a failed construction.
        _policy = await _ReadPolicyAsync(cancellationToken);
        (launchOptions, model) = LaunchPermissionClamp.PinModel(_policy, profile, launchOptions, model);
        launchOptions = LaunchPermissionClamp.WithNeverSend(_policy, launchOptions);
        _driver = _driverFactory.Create(profile);
        var clampedTo = _ClampStart(ref permissionMode, ref launchOptions);
        var lifetimeToken = _lifetime.Token;
        var driver = _driver;
        await driver.StartAsync(profile, permissionMode, model, enabledMcpServerNames, workingDirectory, resume, launchOptions, projectId, lifetimeToken);
        if (profile is not null) LocalModelImageFacts.Invalidate(profile);
        var optionModel = launchOptions?.GetValueOrDefault(WellKnownPluginSessionOptions.Model);
        _RefreshVision(!string.IsNullOrWhiteSpace(optionModel) ? optionModel
            : model ?? (profile is null ? null : ProfileModel.Of(profile) ?? profile.Defaults?.OptionDefaults?.GetValueOrDefault(WellKnownPluginSessionOptions.Model)));
        if (clampedTo is not null && _policy is not null)
        {
            _Publish(new SessionError { SessionId = _lastSessionId, Message = OrgPolicyCeilings.StartedClamped(_policy, permissionMode ?? clampedTo, clampedTo) });
        }

        // AC-661: cap the driver's own child (a spawned CLI) the moment it exists, before it has run a turn and
        // spawned anything itself. A provider that is an HTTP call has no process and nothing to cap.
        if (driver.ProcessId is not { } processId)
        {
            _pump = _PumpEventsAsync(startedWithProcess: false, lifetimeToken);
            return;
        }

        Task processSetup;
        lock (_processSetupLock)
        {
            if (_stopping)
            {
                return;
            }

            processSetup = _processSetup = Task.Run(() =>
            {
                var anchorPane = launchOptions?.GetValueOrDefault(WellKnownPluginSessionOptions.PaneId);
                _processAnchor = _processAnchorFactory?.Anchor(processId, anchorPane,
                    string.IsNullOrWhiteSpace(anchorPane) ? null : SessionScratch.JobNameOf(SessionScratch.PathFor(anchorPane)));
                if (_memoryLimiter is not null)
                {
                    _memoryCap = _memoryLimiter.Apply(processId, SessionMemoryCap.ResolveBytes(profile, launchOptions));
                    _cgroupName = LinuxSessionCgroup.NameFor(processId);
                }

                _pump = _PumpEventsAsync(startedWithProcess: true, lifetimeToken);
            });
        }

        await processSetup;
    }

    public Task SendUserMessageAsync(string text, IReadOnlyList<ImageAttachment>? images = null, CancellationToken cancellationToken = default)
    {
        if (images is { Count: > 0 } && Capabilities?.SupportsVision != true)
        {
            throw new InvalidOperationException("This model does not support image input.");
        }

        if (_stopping || _providerStreamFailed || _driver is not { } driver)
        {
            throw new InvalidOperationException("This session's provider is no longer running.");
        }

        return driver.SendUserMessageAsync(text, images, cancellationToken);
    }

    public Task InterruptAsync(CancellationToken cancellationToken = default) =>
        _driver?.InterruptAsync(cancellationToken) ?? Task.CompletedTask;

    public Task CompactContextAsync(string? focus = null, CancellationToken cancellationToken = default) =>
        _driver?.CompactContextAsync(focus, cancellationToken) ?? Task.CompletedTask;

    public async Task SetPermissionModeAsync(string mode, CancellationToken cancellationToken = default)
    {
        _EnsurePermissionsMutable();
        if (_driver is not null)
        {
            await _EnsureOptionAllowedAsync(WellKnownPluginSessionOptions.PermissionMode, mode, cancellationToken);
            await _driver.SetPermissionModeAsync(mode, cancellationToken);
        }
    }

    public async Task SetModelAsync(string? model, CancellationToken cancellationToken = default)
    {
        if (_driver is not null)
        {
            await _EnsureModelAllowedAsync(model, cancellationToken);
            await _driver.SetModelAsync(model, cancellationToken);
            _RefreshVision(model);
        }
    }

    public Task SetMaxThinkingTokensAsync(int maxThinkingTokens, CancellationToken cancellationToken = default) =>
        _driver?.SetMaxThinkingTokensAsync(maxThinkingTokens, cancellationToken) ?? Task.CompletedTask;

    // The permission mode also travels as a plain live option, so it meets the same ceiling here.
    public async Task SetLiveOptionAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (_driver is null)
        {
            return;
        }

        if (string.Equals(key, WellKnownPluginSessionOptions.PermissionMode, StringComparison.OrdinalIgnoreCase) || OrgPolicyCeilings.IsUnsupervisedKey(key))
        {
            _EnsurePermissionsMutable();
            await _EnsureOptionAllowedAsync(key, value, cancellationToken);
        }

        if (string.Equals(key, WellKnownPluginSessionOptions.Model, StringComparison.OrdinalIgnoreCase))
        {
            await _EnsureModelAllowedAsync(value, cancellationToken);
        }

        await _driver.SetLiveOptionAsync(key, value, cancellationToken);
        if (string.Equals(key, WellKnownPluginSessionOptions.Model, StringComparison.OrdinalIgnoreCase))
        {
            _RefreshVision(value);
        }
    }

    public async Task SetAutoApproveToolsAsync(bool autoApprove, CancellationToken cancellationToken = default)
    {
        if (_driver is null)
        {
            return;
        }

        if (autoApprove)
        {
            _EnsurePermissionsMutable();
            _policy = await _ReadPolicyAsync(cancellationToken);
            if (_policy is not null && OrgPolicyCeilings.AutoApproveForbidden(_policy))
            {
                _Publish(new SessionError { SessionId = _lastSessionId, Message = OrgPolicyCeilings.AutoApproveRefused(_policy) });
                autoApprove = false;
            }
        }

        await _driver.SetAutoApproveToolsAsync(autoApprove, cancellationToken);
    }

    public Task SetDelegatedToolGateAsync(string ceiling, IReadOnlyList<string> allowedTools, CancellationToken cancellationToken = default) =>
        _driver?.SetDelegatedToolGateAsync(ceiling, allowedTools, cancellationToken) ?? Task.CompletedTask;

    public Task RespondToPermissionAsync(string toolUseId, bool allow, CancellationToken cancellationToken = default) =>
        _driver?.RespondToPermissionAsync(toolUseId, allow && !_readOnlyTurn, cancellationToken) ?? Task.CompletedTask;

    public Task RespondToPermissionAsync(string toolUseId, bool allow, string? answersJson, CancellationToken cancellationToken) =>
        _driver?.RespondToPermissionAsync(toolUseId, allow && !_readOnlyTurn, answersJson, cancellationToken) ?? Task.CompletedTask;

    public Task AllowPermissionAlwaysAsync(string toolUseId, string toolName, string inputJson, PermissionRuleScope scope, CancellationToken cancellationToken = default)
    {
        _EnsurePermissionsMutable();
        return _driver?.AllowPermissionAlwaysAsync(toolUseId, toolName, inputJson, scope, cancellationToken) ?? Task.CompletedTask;
    }

    private void _EnsurePermissionsMutable()
    {
        if (_readOnlyTurn)
        {
            throw new InvalidOperationException("Permissions cannot be widened during a read-only turn.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? processSetup;
        lock (_processSetupLock)
        {
            _stopping = true;
            processSetup = _processSetup;
        }

        if (processSetup is not null)
        {
            await processSetup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        lock (_visionLock)
        {
            ++_visionRevision;
            _visionTimer?.Dispose();
            _visionTimer = null;
        }
        if (_profiles is not null)
        {
            _profiles.Saved -= _ProfileSavedAsync;
        }
        // Interrupt first so a running turn is told to stop rather than having its process pulled from under
        // it; then cancel the pump, then let the driver tear its process down. Bounded by InterruptGrace: a CLI
        // that stopped answering its control protocol must not hold up the process-tree teardown that follows.
        if (_driver is not null)
        {
            try
            {
                await _driver.InterruptAsync().WaitAsync(InterruptGrace);
            }
            catch (Exception exception)
            {
                _LogTeardownFailure("interrupt", exception);
            }
        }

        if (_lifetime is not null)
        {
            await _lifetime.CancelAsync();
        }

        if (_pump is not null || !_visionRead.IsCompletedSuccessfully)
        {
            try
            {
                await Task.WhenAll(_pump ?? Task.CompletedTask, _visionRead);
            }
            catch (Exception exception)
            {
                _LogTeardownFailure("event pump and vision", exception);
            }

            _pump = null;
        }

        if (_driver is not null)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                await _driver.DisposeAsync();
            }
            catch (Exception exception)
            {
                _LogTeardownFailure("provider dispose", exception);
            }
            finally
            {
                _driver = null;
                _logger?.LogInformation("Pane {PaneId} provider dispose finished after {ElapsedMs} ms.", _paneId, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        try
        {
            _processAnchor?.Dispose();
        }
        catch (Exception exception)
        {
            _LogTeardownFailure("process anchor dispose", exception);
        }
        finally
        {
            _processAnchor = null;
        }

        // After the driver, so the cgroup is empty by the time it is released.
        try
        {
            _memoryCap?.Dispose();
        }
        catch (Exception exception)
        {
            _LogTeardownFailure("memory cap dispose", exception);
        }
        finally
        {
            _memoryCap = null;
        }

        try
        {
            _lifetime?.Dispose();
        }
        catch (Exception exception)
        {
            _LogTeardownFailure("lifetime dispose", exception);
        }
        finally
        {
            _lifetime = null;
        }
    }

    private void _LogTeardownFailure(string step, Exception exception) =>
        _logger?.LogWarning("Pane {PaneId} {Step} failed ({ErrorType}).", _paneId, step, exception.GetType().Name);

    private async Task<ProvisionPolicy?> _ReadPolicyAsync(CancellationToken cancellationToken) =>
        _orgPolicy is null ? null : await _orgPolicy.ReadAsync(cancellationToken);

    // The mode the driver runs in is the launch option, else the typed mode, else the profile's own default
    // (PluginSessionDriverAdapter). The typed mode alone is not what runs when an option is there, so it is clamped quietly.
    private string? _ClampStart(ref string? permissionMode, ref IReadOnlyDictionary<string, string>? launchOptions)
    {
        var ceiling = OrgPolicyCeilings.MaxPermissionMode(_policy);
        var fallback = permissionMode ?? Profile?.Defaults?.OptionDefaults?.GetValueOrDefault(WellKnownPluginSessionOptions.PermissionMode);
        permissionMode = OrgPolicyCeilings.Clamp(ceiling, permissionMode) ?? permissionMode;
        var (clamped, lowered) = LaunchPermissionClamp.Clamp(ceiling, launchOptions, fallback);
        if (clamped is null)
        {
            return null;
        }

        launchOptions = clamped;
        permissionMode = clamped.GetValueOrDefault(WellKnownPluginSessionOptions.PermissionMode) ?? permissionMode;
        return lowered ? ceiling : null;
    }

    private async Task _EnsureModelAllowedAsync(string? model, CancellationToken cancellationToken)
    {
        _policy = await _ReadPolicyAsync(cancellationToken);
        if (OrgProviderPolicy.SwitchRefusal(_policy, Profile, model) is { } refusal)
        {
            throw new OrgPolicyRefusedException(refusal);
        }
    }

    // Refused rather than ignored, so no caller records a switch that never happened.
    private async Task _EnsureOptionAllowedAsync(string key, string value, CancellationToken cancellationToken)
    {
        _policy = await _ReadPolicyAsync(cancellationToken);
        var ceiling = OrgPolicyCeilings.MaxPermissionMode(_policy);
        var refused = string.Equals(key, WellKnownPluginSessionOptions.PermissionMode, StringComparison.OrdinalIgnoreCase)
            ? OrgPolicyCeilings.Clamp(ceiling, value) is not null
            : OrgPolicyCeilings.SafeOption(ceiling, key, value) is not null;
        if (_policy is not null && ceiling is not null && refused)
        {
            throw new OrgPolicyRefusedException(OrgPolicyCeilings.SwitchRefused(_policy, value, ceiling));
        }
    }

    private async Task _PumpEventsAsync(bool startedWithProcess, CancellationToken cancellationToken)
    {
        if (_driver is null)
        {
            return;
        }

        try
        {
            await foreach (var evt in _driver.Events.WithCancellation(cancellationToken))
            {
                if (evt is SessionInitialized { Model: { } confirmed } && evt.ParentToolUseId is null)
                {
                    _RefreshVision(confirmed, confirmed: true);
                }
                _Publish(evt);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stopping)
        {
            // Expected on shutdown.
            return;
        }
        catch (Exception exception)
        {
            _providerStreamFailed = true;
            if (!_stopping && !cancellationToken.IsCancellationRequested)
            {
                _Publish(new SessionError
                {
                    SessionId = _lastSessionId,
                    Message = $"This session's provider stream ended in an error: {exception.Message}",
                    IsTerminal = true,
                });
            }
            return;
        }

        // A clean event-stream end only signals a lost provider when a subprocess was observed at start.
        if (!startedWithProcess)
        {
            return;
        }

        _providerStreamFailed = true;
        if (!_stopping && !cancellationToken.IsCancellationRequested)
        {
            string? oomdMessage = await _OomdKillMessageAsync(cancellationToken);
            if (!_stopping && !cancellationToken.IsCancellationRequested)
            {
                _Publish(new SessionError
                {
                    SessionId = _lastSessionId,
                    Message = oomdMessage ?? "This session's provider stopped unexpectedly.",
                    IsTerminal = true,
                });
            }
        }
    }

    // AC-1060: the stream ended on its own. `systemd-oomd` kills the whole cgroup, so there is no exit code and
    // no last line to read — its journal naming this session's group is the only fact that says what happened.
    private async Task<string?> _OomdKillMessageAsync(CancellationToken cancellationToken)
    {
        // Silence unless there is evidence: a session the operator closed also ends here when its process goes
        // before the lifetime is cancelled, and a guessed cause is what criterion 2 exists to avoid.
        if (cancellationToken.IsCancellationRequested || _cgroupName is not { } group)
        {
            return null;
        }

        if (await LinuxOomdJournal.FindKillAsync(group) is not { } kill)
        {
            return null;
        }

        var because = kill.Pressure.Length > 0
            ? $" — memory pressure in the slice it sits in was {kill.Pressure}"
            : string.Empty;

        return "This session was killed by systemd-oomd, not by anything in the session or in Cockpit. "
            + $"Its whole cgroup ({kill.CgroupName}) went at once{because}.";
    }

    private void _Publish(SessionEvent evt)
    {
        _Append(evt);
        if (evt is TurnCompleted { ParentToolUseId: null })
        {
            _ = CurrentStatus;
        }

        EventAppended?.Invoke(evt);
    }

    // A turn can produce several assistant-text blocks, so the reply is folded as they complete and published
    // once the turn ends, giving "the result" as the whole answer rather than a fragment. TurnCompleted.Result
    // is preferred when the driver provides one, falling back to the collected prose.
    private void _Append(SessionEvent evt)
    {
        _lastSessionId = evt.SessionId ?? _lastSessionId;

        switch (evt)
        {
            case AssistantTextCompleted { Text.Length: > 0 } text:
                _currentTurnText.Add(text.Text);
                break;

            case TurnCompleted turn:
                var result = !string.IsNullOrWhiteSpace(turn.Result)
                    ? turn.Result
                    : _currentTurnText.Count > 0 ? string.Join("\n\n", _currentTurnText) : null;
                if (result is not null)
                {
                    LastAssistantText = result;
                }

                _currentTurnText.Clear();
                break;
        }

        lock (_eventsLock)
        {
            _events.Add(_Clamped(evt));
            if (_events.Count > MaxLoggedEvents)
            {
                _events.RemoveAt(0);
                _droppedEvents++;
            }
        }
    }

    // AC-1088: the log's own cap was on the number of events, which says nothing about their size — twenty 5 MB
    // results are five thousand events short of it and still cost a gigabyte. Clamped on the way into the log
    // only: the live subscriber on `EventAppended` still gets the event whole, and caps it where it keeps it.
    private static SessionEvent _Clamped(SessionEvent evt) => evt switch
    {
        ToolResult result when ToolOutputBudget.Exceeds(result.Content) =>
            result with { Content = ToolOutputBudget.Clamp(result.Content) },
        ToolUseRequested toolUse when ToolOutputBudget.Exceeds(toolUse.InputJson) =>
            toolUse with { InputJson = ToolOutputBudget.Clamp(toolUse.InputJson) },
        PermissionRequested permission when ToolOutputBudget.Exceeds(permission.InputJson) =>
            permission with { InputJson = ToolOutputBudget.Clamp(permission.InputJson) },
        UnknownEvent unknown when ToolOutputBudget.Exceeds(unknown.RawJson) =>
            unknown with { RawJson = ToolOutputBudget.Clamp(unknown.RawJson) },
        _ => evt,
    };
}
