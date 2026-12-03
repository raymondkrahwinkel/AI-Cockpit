using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Assistant;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Core.Sessions.Permissions;
using Cockpit.Infrastructure.HeavyRuns;
using System.Text.Json.Nodes;
using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Shared;

namespace Cockpit.Infrastructure.Sessions;

// AC-1378: one SDK session without a view model and the consumer its host asks for, doing `SessionViewModel.Apply`'s
// duties; one lock stands in for the UI thread so the fold, the turn gate and the reads never interleave.
// AC-1379: also the assistant's session without the app, as `AssistantSessionHost` drives it.
public sealed class SessionHostHandle : IHostedSession, IAssistantSession
{
    // `TranscriptEntryKind.UserText` and `.Divider` as the transcript store spells them, like `SessionTranscriptBuilder`'s kinds.
    private const string UserText = "UserText";
    private const string Divider = "Divider";

    private readonly Lock _gate = new();
    private readonly SessionHost _host;
    private readonly HeavyRunQueue? _heavyRuns;
    private bool _nameIsChosen;
    private readonly List<TranscriptSnapshotEntry> _rows = [];
    private readonly NestedTranscriptRows _nested = new();
    private string _title;
    private string _workspaceId;
    private string _statusline = string.Empty;
    private string? _worktreeBranch;
    private IReadOnlyList<ImageAttachment> _turnImages = [];
    private string _failureReason = "Not started.";
    private bool _wasWaitingOnOperator;
    private bool _stateChangePending;
    private bool _couldPasteImages;

    // AC-1437: the host's signals, held while the lock is and raised once it is let go, in the order they came.
    private readonly List<Action> _heldRaises = [];

    public ISessionControl Control => _host;
    public IReadOnlyList<string>? McpServersOverride { get; private set; }

    public async Task<bool> UseControlAsync(Func<ISessionControl, Task> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        Task operation;
        try
        {
            lock (_gate)
            {
                operation = use(_host);
            }
        }
        finally
        {
            _RaiseHeldSignals();
        }

        await operation.ConfigureAwait(false);
        return true;
    }

    public SessionHostHandle(
        string paneId,
        string title,
        bool nameIsChosen,
        string workspaceId,
        string? workingDirectory,
        string? profileLabel,
        SessionHost host,
        string? projectId = null,
        HeavyRunQueue? heavyRuns = null)
    {
        PaneId = paneId;
        _title = title;
        _nameIsChosen = nameIsChosen;
        _workspaceId = workspaceId;
        WorkingDirectory = workingDirectory;
        ActiveProfileLabel = profileLabel;
        ProjectId = projectId;
        _host = host;
        _couldPasteImages = CanPasteImages;
        _heavyRuns = heavyRuns;
        if (_heavyRuns is not null)
        {
            _heavyRuns.Changed += _OnHeavyRunsChanged;
        }
        host.RowUpserted += _OnRowUpserted;

        // AC-1438: the host folds its own events; this lock is the thread it folds them on.
        host.PumpOn(_FoldUnderTheLock);
        host.TurnStarting += _OnTurnStarting;
        host.TurnFailedToStart += _OnTurnFailedToStart;
        host.BusyChanged += _NoteStateChanged;
        host.LiveStateChanged += _ =>
        {
            _RaiseOutsideTheLock(() => LiveStateChanged?.Invoke(LiveState));
            bool canPasteImages = CanPasteImages;
            if (_couldPasteImages != canPasteImages)
            {
                _couldPasteImages = canPasteImages;
                _NoteStateChanged();
            }
        };
        host.OperatorActed += action => _RaiseOutsideTheLock(() => OperatorActed?.Invoke(action));
        host.TurnEnded += end =>
        {
            // A turn's images go before the next queued turn can start and take its own (AC-116).
            _turnImages = [];
            _RaiseOutsideTheLock(() => TurnEnded?.Invoke(end));
        };
        host.ToolProgressed += () => _RaiseOutsideTheLock(() => ToolProgressed?.Invoke());
        host.BackgroundTaskNotified += notice => _RaiseOutsideTheLock(() => BackgroundTaskNotified?.Invoke(notice));
        host.OutputTextProduced += text => _RaiseOutsideTheLock(() => OutputTextProduced?.Invoke(text));
        host.ToolActivityProduced += toolCall => _RaiseOutsideTheLock(() => ToolActivityProduced?.Invoke(toolCall));
    }

    public string PaneId { get; }

    public string Title
    {
        get
        {
            lock (_gate)
            {
                return _title;
            }
        }
    }

    public string WorkspaceId => Volatile.Read(ref _workspaceId);

    internal void MoveToWorkspace(string workspaceId) => Volatile.Write(ref _workspaceId, workspaceId);

    // Only ever started onto a Sessions desk it names, so the desk it counts as sitting on is its own.
    public string? PlacedWorkspaceId => WorkspaceId;

    public string? WorkingDirectory { get; }

    public string? WorktreeBranch
    {
        get
        {
            lock (_gate)
            {
                return _worktreeBranch;
            }
        }
    }

    public string? ActiveProfileLabel { get; }

    public Core.Profiles.SessionProfile? ActiveProfile => _host.Runtime?.Profile;

    public string? ProjectId { get; }

    public string? ProviderId { get; private set; }

    public bool IsTerminal => false;

    // AC-294: an SDK session's record is in memory and always there, the same as `SessionPanelHandle`'s.
    public bool HasReadableTranscript => true;

    public bool IsEmbedded => false;

    public bool StartedByTheAssistant { get; init; }

    // AC-1437: the same fold the desktop pane reads, so a headless session shows the status a desktop one would.
    public SessionStatus SessionStatus => LiveState.Status;

    public SessionLiveState LiveState
    {
        get
        {
            lock (_gate)
            {
                return SessionWorkStatus.Derive(_host.LiveState, _heavyRuns?.RunsForPane(PaneId) ?? []);
            }
        }
    }

    public string Statusline
    {
        get
        {
            lock (_gate)
            {
                return _statusline;
            }
        }
    }

    // `SessionViewModel.CanTakeAPrompt`'s rule: a running runtime, and no hold on new turns.
    public bool CanTakeAPrompt
    {
        get
        {
            lock (_gate)
            {
                return _host.Runtime is { IsRunning: true } && _host.TurnsHeldBecause is null
                    && _host.LiveState.Status != SessionStatus.NeedsAttention && !_rows.Exists(row => row.IsPendingPermission);
            }
        }
    }

    // The host is built without turn-start inbox delivery, and a prompt is never held: the handle exists once started.
    public bool DeliversInboxAtTurnStart => false;

    public bool HasPromptWaitingToBeDelivered => false;

    public Task<bool> HasOutstandingBackgroundShellsAsync() =>
        Task.FromResult(SessionWorkStatus.HasOutstandingWork(false, _heavyRuns?.RunsForPane(PaneId) ?? []));

    // A consent banner is a view's; the permission rows themselves are answered through the members below.
    public bool HasPendingConsent => false;

    // The process meter is the desktop's; nothing measures a headless session's tree yet.
    public int ProcessCount => 0;

    public double ProcessCpuPercent => 0;

    public long ProcessMemoryBytes => 0;

    public int AbandonedProcessCount => 0;

    public Task<SessionTranscriptSlice> ReadTranscriptAsync(int count)
    {
        lock (_gate)
        {
            var skip = Math.Max(0, _rows.Count - count);
            return Task.FromResult(new SessionTranscriptSlice(
                [.. _rows.Skip(skip).Select(row => new SessionTranscriptEntry(row.Kind, row.Text, row.ResultText) { Timestamp = row.Timestamp })],
                _rows.Count));
        }
    }

    public Task<SessionTranscriptSlice> ReadTranscriptBeforeAsync(int before, int count)
    {
        lock (_gate)
        {
            int end = Math.Clamp(before, 0, _rows.Count);
            int first = Math.Max(0, end - count);
            return Task.FromResult(new SessionTranscriptSlice(
                [.. _rows.Skip(first).Take(end - first).Select(row => new SessionTranscriptEntry(row.Kind, row.Text, row.ResultText) { Timestamp = row.Timestamp })], end));
        }
    }

    // True once the prompt went out or waits behind the turn in flight; false when it was refused or its send failed.
    public async Task<bool> SendPromptAsync(string prompt) =>
        await _SubmitPromptAsync(prompt).ConfigureAwait(false) != PromptSubmission.Failed;

    public Task<bool> InjectAndSubmitAsync(string text) => SendPromptAsync(text);

    public async Task<bool?> SubmitPromptWhenReadyAsync(string prompt) =>
        (await _SubmitPromptAsync(prompt).ConfigureAwait(false)) switch
        {
            PromptSubmission.Sent => true,
            PromptSubmission.Queued => false,
            _ => null,
        };

    private Task<PromptSubmission> _SubmitPromptAsync(string prompt)
    {
        Task<PromptSubmission> sending;
        lock (_gate)
        {
            if (_host.Runtime is not { IsRunning: true } || _host.TurnsHeldBecause is not null
                || _host.LiveState.Status == SessionStatus.NeedsAttention || _rows.Exists(row => row.IsPendingPermission))
            {
                return Task.FromResult(PromptSubmission.Failed);
            }

            sending = _host.SubmitForTheAgentAsync(new QueuedPrompt(prompt, []));
        }

        _RaiseHeldSignals();
        return sending;
    }

    public Task SetWorktreeBranchAsync(string? branch)
    {
        lock (_gate)
        {
            _worktreeBranch = branch;
        }

        return Task.CompletedTask;
    }

    // shortcut: top-level permission rows only; add parent-row updates when nested approvals are supported.
    public Task<bool> RespondToPermissionByIdAsync(string toolUseId, bool allow, bool forSession = false) =>
        _RespondToPermissionAsync(toolUseId, allow, forSession, null, OperatorDecisionOrigin.Desktop);

    public Task<bool> RespondToPermissionWithAnswersAsync(string toolUseId, bool allow, string answersJson) =>
        _RespondToPermissionAsync(toolUseId, allow, false, null, OperatorDecisionOrigin.Desktop, answersJson);

    public Task<bool> RespondToPermissionRevisionAsync(SessionPendingPermission expected, bool allow, OperatorDecisionOrigin origin = OperatorDecisionOrigin.Desktop) =>
        _RespondToPermissionAsync(expected.ToolUseId, allow, false, expected, origin);

    private async Task<bool> _RespondToPermissionAsync(string toolUseId, bool allow, bool forSession, SessionPendingPermission? expected, OperatorDecisionOrigin origin, string? answersJson = null)
    {
        List<Task> answering = [];
        lock (_gate)
        {
            if (_host.Runtime is not { } runtime
                || _rows.Find(row => row.IsPendingPermission && string.Equals(row.ToolUseId, toolUseId, StringComparison.Ordinal)) is not { } row)
            {
                return false;
            }

            if (expected is not null && ((row.ToolName ?? "") != expected.ToolName || (row.InputJson ?? "{}") != expected.InputJson || row.Timestamp != expected.SinceUtc))
            {
                return false;
            }

            _host.RecordRow(row with
            {
                IsPendingPermission = false,
                PermissionDecision = (answersJson is not null ? "Answered" : !allow ? "Denied" : forSession ? "Allowed for this session" : "Allowed")
                    + (origin == OperatorDecisionOrigin.PhoneOperator ? " (phone operator)" : ""),
            });
            answering.Add(allow && forSession
                ? runtime.AllowPermissionAlwaysAsync(toolUseId, row.ToolName ?? "", row.InputJson ?? "{}", PermissionRuleScope.Exact)
                : runtime.RespondToPermissionAsync(toolUseId, allow, answersJson, CancellationToken.None));

            // AC-1476: a call already waiting on the same rule is answered with it, or it would ask again once the session moves on.
            if (allow && forSession)
            {
                var rule = PermissionRule.ForExact(row.ToolName ?? "", row.InputJson ?? "{}");
                foreach (var other in _rows.Where(other => other.IsPendingPermission && other.ToolUseId is not null && other.ToolUseId != toolUseId
                    && rule.Matches(other.ToolName ?? "", other.InputJson ?? "{}")).ToList())
                {
                    _host.RecordRow(other with { IsPendingPermission = false, PermissionDecision = "Allowed for this session" });
                    answering.Add(runtime.RespondToPermissionAsync(other.ToolUseId ?? "", allow: true));
                }
            }

            // AC-1324: the last prompt answered, the session runs on and stops flagging itself.
            if (!_rows.Exists(pending => pending.IsPendingPermission))
            {
                _host.ClearNeedsAttention();
            }
        }

        _RaisePendingStateChange();
        await Task.WhenAll(answering).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> FeedVerifyResultAsync(string caption, byte[] screenshotPng)
    {
        Task sending;
        lock (_gate)
        {
            if (_host.Runtime is not { IsRunning: true, Capabilities.SupportsVision: true })
            {
                return false;
            }
            sending = _host.SubmitForTheAgentAsync(new QueuedPrompt(caption, [ImageAttachment.FromBytes(screenshotPng, "image/png")]));
        }
        _RaiseHeldSignals();
        await sending.ConfigureAwait(false);
        return true;
    }

    public Task<IReadOnlyList<SessionPendingPermission>> ReadPendingPermissionsAsync()
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<SessionPendingPermission>>(
            [
                .. _rows.Where(row => row.IsPendingPermission).Select(row =>
                    new SessionPendingPermission(row.ToolUseId ?? "", row.ToolName ?? "", row.InputJson ?? "{}", row.Timestamp)),
            ]);
        }
    }

    public Task<bool> SetStatuslineAsync(string statusline)
    {
        lock (_gate)
        {
            _statusline = statusline ?? string.Empty;
        }

        return Task.FromResult(true);
    }

    // AC-310: a name the operator chose stays standing.
    public Task<bool> SuggestNameAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult(false);
        }

        lock (_gate)
        {
            if (_nameIsChosen)
            {
                return Task.FromResult(false);
            }

            _title = name.Trim();
        }

        return Task.FromResult(true);
    }

    // AC-1392: a name somebody chose, which a later suggestion leaves standing.
    public Task<bool> SetNameAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult(false);
        }

        lock (_gate)
        {
            _title = name.Trim();
            _nameIsChosen = true;
        }

        return Task.FromResult(true);
    }

    public Task<SessionWakeState> ReadWakeStateAsync()
    {
        lock (_gate)
        {
            return Task.FromResult(new SessionWakeState(HasPendingConsent, _host.LiveState.Status, CanTakeAPrompt));
        }
    }

    // ── the assistant's session (AC-1379) ──

    public bool IsSessionReady
    {
        get
        {
            lock (_gate)
            {
                return _host.Runtime is { IsRunning: true };
            }
        }
    }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _host.IsBusy;
            }
        }
    }

    // A consent card is a view's, so only the permission rows can wait here.
    public bool IsWaitingOnOperator
    {
        get
        {
            lock (_gate)
            {
                return _rows.Exists(row => row.IsPendingPermission);
            }
        }
    }

    // ponytail: no usage feed reaches a headless session yet, so its fill is unknown and it never hands over for it.
    public double? ContextUsedPercent => null;

    public SessionContextUsage ContextUsage => _host.Runtime?.ContextUsage ?? default;

    public bool SupportsContextCompaction => _host.Runtime?.Capabilities is { SupportsContextCompaction: true };

    public SessionUsageTotals? UsageTotals => LiveState.Usage;

    public Task SubmitForTheAgentAsync(string text) => SendPromptAsync(text);

    // AC-1442: the process the backend's stop ends by its tree when the stop itself does not end in time.
    internal int? ProcessId => _host.Runtime?.ProcessId;

    public string? TurnsHeldBecause
    {
        get
        {
            lock (_gate)
            {
                return _host.TurnsHeldBecause;
            }
        }
        set
        {
            lock (_gate)
            {
                _host.TurnsHeldBecause = value;
            }

            _RaiseHeldSignals();
        }
    }

    // Kept for what a later reader of this session asks; a headless row has no presentation to switch.
    public ReadingLevel ReadingLevel { get; set; } = ReadingLevel.Developer;

    public string FailureReason
    {
        get
        {
            lock (_gate)
            {
                return _failureReason;
            }
        }
    }

    public bool CanPasteImages => _host.Runtime?.Capabilities is { SupportsVision: true };

    public event EventHandler<bool>? StateChanged;

    public event Action<TranscriptRowUpsert>? RowUpserted
    {
        add => _host.RowUpserted += value;
        remove => _host.RowUpserted -= value;
    }

    public event Action<string>? OutputTextProduced;

    public event Action<SessionToolCall>? ToolActivityProduced;

    public event Action<SessionLiveState>? LiveStateChanged;

    public event Action<SessionOperatorAction>? OperatorActed;

    public event Action<SessionTurnEnd>? TurnEnded;

    public event Action? ToolProgressed;

    public event Action<SessionBackgroundTaskNotice>? BackgroundTaskNotified;

    public IReadOnlyList<ImageAttachment> CurrentTurnImages
    {
        get
        {
            lock (_gate)
            {
                return _turnImages;
            }
        }
    }

    public IReadOnlyList<TranscriptSnapshotEntry> Rows
    {
        get
        {
            lock (_gate)
            {
                return _nested.Compose(_rows);
            }
        }
    }

    // AC-1388: under the lock the fold, its row upserts and the events bridge's append of them all run under.
    public Task<SessionRowSnapshot?> ReadRowsAtAsync(Func<long> lastSeq)
    {
        lock (_gate)
        {
            return Task.FromResult<SessionRowSnapshot?>(new SessionRowSnapshot(_nested.Compose(_rows), lastSeq()));
        }
    }

    // `SessionViewModel.PrepareRecordedTranscriptAsync`'s rule: a resumed conversation repaints its log, a new one rolls it.
    public void RestoreStandbyTranscript(IReadOnlyList<TranscriptSnapshotEntry> rows)
    {
        lock (_gate)
        {
            _rows.Clear();
            _rows.AddRange(rows.Select(row => row with { IsPendingPermission = false }));
            _host.SeedTranscript(_rows);
        }
    }

    public async Task PrepareRecordedTranscriptAsync(SessionResume resume, CancellationToken cancellationToken = default)
    {
        if (resume.Mode != SessionResumeMode.BySessionId)
        {
            await _host.ArchiveRecordedTranscriptAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // A permission prompt in the log was answered or abandoned by the run that wrote it; like the desktop's restore
        // (`TranscriptSnapshot.Restore`), it does not come back as one still waiting.
        if (await _host.LoadRecordedTranscriptAsync(cancellationToken).ConfigureAwait(false) is { } recorded)
        {
            IReadOnlyList<TranscriptSnapshotEntry> settled = [.. recorded.Select(row => row with { IsPendingPermission = false })];
            lock (_gate)
            {
                _host.SeedTranscript(settled);
                _rows.AddRange(settled);
            }
        }
    }

    // AC-1439: the launcher's start; a session that did not come up goes, with the reason, since no view shows it.
    public async Task StartAsync(SessionLaunchRequest request, string? workingDirectory)
    {
        McpServersOverride = request.McpServersOverride;
        ProviderId = (request.Profile.ProviderConfig as Core.Profiles.PluginProviderConfig)?.ProviderId;
        var runtime = await _host.StartAsync(new SessionStart(
            request.Profile, request.PermissionMode, request.Model,
            McpServerRegistryFilter.EffectiveSessionSelection(request.EnabledMcpServerNames, request.Profile.EnabledMcpServerNames),
            workingDirectory, request.Resume ?? SessionResume.New, request.LaunchOptions, request.ProjectId)).ConfigureAwait(false);
        if (runtime is not { IsRunning: true })
        {
            throw new InvalidOperationException("The provider returned without a running session.");
        }
        if (McpServersOverride is { } names)
        {
            _host.RecordRow(new TranscriptSnapshotEntry(Guid.NewGuid().ToString("n"), "Divider",
                $"MCP override: [{string.Join(", ", names)}] + always-mounted core",
                null, null, null, null, false, DateTimeOffset.Now));
        }
    }

    // Hosted and started in one launch; the backend brings nothing back to start later.
    public bool AwaitsStart => false;

    // The permission-mode floor the desktop's assistant starts on; the profile's own mode rides the launch options.
    public async Task StartAsync(AssistantLaunch launch)
    {
        try
        {
            ProviderId = (launch.Profile.ProviderConfig as Core.Profiles.PluginProviderConfig)?.ProviderId;
            var runtime = await _host.StartAsync(new SessionStart(
                launch.Profile, SessionPermissionModes.Default, Model: null, launch.EnabledMcpServerNames,
                launch.WorkingDirectory, launch.Resume, launch.LaunchOptions, ProjectId: null)).ConfigureAwait(false);
            if (runtime is not { IsRunning: true })
            {
                _SetFailure("The provider returned without a running session.");
            }
        }
        catch (Exception exception)
        {
            _SetFailure(exception.Message);
        }
    }

    public ReadOnlyTurnReceipt TryStartReadOnlyTurn(string text, CancellationToken cancellationToken = default)
    {
        ReadOnlyTurnReceipt receipt;
        lock (_gate)
        {
            receipt = _host.TryStartReadOnlyTurn(text, cancellationToken);
        }

        _RaisePendingStateChange();
        return receipt;
    }

    public async Task<PromptSubmission> SubmitAsync(Draft draft, bool ownsDraft, Action? returnQueuedDraft = null)
    {
        if (string.IsNullOrWhiteSpace(draft.Text) && draft.Images.Count == 0
            || draft.Images.Count > ImageInputLimits.MaxCount
            || draft.Images.Sum(image => (long)image.Length) > ImageInputLimits.MaxBytes)
        {
            return PromptSubmission.Failed;
        }

        QueuedPrompt prompt = draft.ToPrompt();
        prompt.ReturnDraft = ownsDraft ? returnQueuedDraft : null;
        Task<PromptSubmission> sending;
        lock (_gate)
        {
            if (_host.TurnsHeldBecause is not null)
            {
                _host.Queue.Add(prompt);
                sending = Task.FromResult(PromptSubmission.Queued);
            }
            else
            {
                sending = _host.SubmitTrackedAsync(prompt, _host.Runtime?.Capabilities is { SupportsMidTurnInput: true });
            }
        }

        _RaisePendingStateChange();
        return await sending.ConfigureAwait(false);
    }

    public Task<bool> AnswerQuestionAsync(string rowId, string? inputJson, IReadOnlyList<IReadOnlyList<string>> answers)
    {
        lock (_gate)
        {
            var row = _rows.FirstOrDefault(row => row.Id == rowId && row.Kind == "Question" && row.IsPendingBrokerAnswer);
            if (row is null || row.InputJson != inputJson || JsonNode.Parse(row.InputJson ?? "{}") is not JsonObject input)
            {
                return Task.FromResult(false);
            }
            var questions = StructuredQuestionJson.Parse(row.InputJson);
            if (!StructuredQuestionJson.TakesAnswers(questions, answers))
            {
                return Task.FromResult(false);
            }
            var saved = new JsonObject();
            for (var index = 0; index < questions.Count; index++)
            {
                saved[questions[index].Question] = new JsonObject
                {
                    ["options"] = new JsonArray([.. answers[index].Select(answer => (JsonNode)JsonValue.Create(answer))]),
                };
            }
            input["answers"] = saved;
            _host.RecordRow(row with { IsPendingBrokerAnswer = false, InputJson = input.ToJsonString() });
            _Submit(new QueuedPrompt(string.Join("\n", questions.Select((question, index) =>
                StructuredQuestionJson.AnswerText(question.Question, string.Join(", ", answers[index])))), []));
        }
        _RaisePendingStateChange();
        return Task.FromResult(true);
    }

    public bool AcceptsImages => CanPasteImages;

    // AC-2265: these images go with this message only; whatever was pasted stays pending for the next send.
    public Task<bool> SubmitWithImagesAsync(string text, IReadOnlyList<byte[]> pngImages)
    {
        if (!AcceptsImages)
        {
            return Task.FromResult(false);
        }

        lock (_gate)
        {
            if (_host.LiveState.Status == SessionStatus.NeedsAttention || _rows.Exists(row => row.IsPendingPermission))
            {
                return Task.FromResult(false);
            }
            _Submit(new QueuedPrompt(text, [.. pngImages.Select(png => ImageAttachment.FromBytes(png, "image/png"))]));
        }

        _RaisePendingStateChange();
        return Task.FromResult(true);
    }

    // Under _gate.
    private void _Submit(QueuedPrompt prompt)
    {
        if (_host.IsBusy || _host.TurnsHeldBecause is not null)
        {
            _host.Queue.Add(prompt);
        }
        else
        {
            _host.DispatchInBackground(prompt);
        }
    }

    public async Task<bool> CompactContextAsync(string? focus)
    {
        if (_host.Runtime is not { IsRunning: true } runtime || TurnsHeldBecause is not null || !SupportsContextCompaction)
        {
            return false;
        }

        try
        {
            await runtime.CompactContextAsync(focus).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void AddDivider(string text)
    {
        lock (_gate)
        {
            _host.RecordRow(new TranscriptSnapshotEntry(
                Guid.NewGuid().ToString("n"), Divider, text, ToolName: null, InputJson: null,
                ToolUseId: null, ResultText: null, IsResultError: false, DateTimeOffset.Now));
        }

        _RaisePendingStateChange();
    }

    // Never raised inside the lock: the assistant's host reacts by starting over, whose teardown waits on the very
    // thread still inside it. Noted there, raised once the outermost section has let go.
    private void _NoteStateChanged()
    {
        if (_gate.IsHeldByCurrentThread)
        {
            _stateChangePending = true;
            return;
        }

        StateChanged?.Invoke(this, false);
    }

    private void _RaisePendingStateChange()
    {
        _RaiseHeldSignals();
        if (_gate.IsHeldByCurrentThread || !_stateChangePending)
        {
            return;
        }

        _stateChangePending = false;
        StateChanged?.Invoke(this, false);
    }

    private void _RaiseHeldSignals()
    {
        if (_gate.IsHeldByCurrentThread)
        {
            return;
        }

        Action[] held;
        lock (_gate)
        {
            held = [.. _heldRaises];
            _heldRaises.Clear();
        }

        foreach (var raise in held)
        {
            raise();
        }
    }

    // AC-1437: the handle's own lock is never held while a listener runs, as with `StateChanged`.
    private void _RaiseOutsideTheLock(Action raise)
    {
        if (_gate.IsHeldByCurrentThread)
        {
            _heldRaises.Add(raise);
            return;
        }

        raise();
    }

    // A consent card is a view's; a headless session never has one open.
    public void DenyPendingConsent()
    {
    }

    // Speech is the desktop's: nothing plays a headless session's replies.
    public void ApplySpeech(AssistantSettings settings, Cockpit.Core.Profiles.SessionProfile? speechProfile = null)
    {
    }

    public void SpeakReplies(bool speak)
    {
    }

    private void _SetFailure(string reason)
    {
        lock (_gate)
        {
            _failureReason = reason;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_heavyRuns is not null)
        {
            _heavyRuns.Changed -= _OnHeavyRunsChanged;
        }

        _host.StopListening();
        await _host.StopAsync().ConfigureAwait(false);
        await _host.DisposeAsync().ConfigureAwait(false);
    }

    private void _OnHeavyRunsChanged() => _RaiseOutsideTheLock(() => LiveStateChanged?.Invoke(LiveState));

    // Stream order is the runtime's: the host folds each event on the runtime's thread, inside this lock.
    private void _FoldUnderTheLock(Action fold)
    {
        lock (_gate)
        {
            fold();
        }

        _RaisePendingStateChange();
    }

    // The operator's own row, which the desktop pane forms itself (`SessionViewModel._OnTurnStarting`). A turn starts
    // from a send or from the end of the previous turn, both under the lock.
    private void _OnTurnStarting(QueuedPrompt prompt)
    {
        lock (_gate)
        {
            _turnImages = prompt.Images;
        }

        _host.RecordRow(new TranscriptSnapshotEntry(
            Guid.NewGuid().ToString("n"), UserText, prompt.Text, ToolName: null, InputJson: null,
            ToolUseId: null, ResultText: null, IsResultError: false, DateTimeOffset.Now));
    }

    private void _OnTurnFailedToStart(QueuedPrompt prompt, Exception exception)
    {
        lock (_gate)
        {
            _turnImages = [];
        }
        prompt.ReturnDraft?.Invoke();
    }

    // Raised inside the fold or a recorded row, so under the same lock; a row keeps the place it first took.
    private void _OnRowUpserted(TranscriptRowUpsert upsert)
    {
        if (_nested.TryUpsert(upsert.Row, _rows))
        {
            return;
        }

        var index = _rows.FindIndex(row => string.Equals(row.Id, upsert.Row.Id, StringComparison.Ordinal));
        if (index < 0)
        {
            _rows.Add(upsert.Row);
        }
        else
        {
            _rows[index] = upsert.Row;
        }

        var waiting = _rows.Exists(row => row.IsPendingPermission);
        if (waiting != _wasWaitingOnOperator)
        {
            _wasWaitingOnOperator = waiting;
            _NoteStateChanged();
        }
    }
}
