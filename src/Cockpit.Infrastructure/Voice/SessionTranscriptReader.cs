using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Profiles;
using Cockpit.Core.Sessions;
using Cockpit.Infrastructure.Sessions.Tty;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Infrastructure.Voice;

// Fase 4: Generic host-side transcript reader — dispatches by SessionProfile to whichever provider
// plugin registered TtyProviderRegistration.CreateTranscriptReader, so core carries no provider's
// transcript format. Profile-less sessions use the bundled default provider (mirrors TtySessionProviderResolver).
internal sealed class SessionTranscriptReader(
    IServiceProvider services,
    IPluginTtyProviderRegistry ttyProviderRegistry) : ISessionTranscriptReader, ISingletonService
{
    private readonly ConcurrentDictionary<string, IPluginTranscriptReader> _childReaders = new();

    public async Task<IReadOnlyList<BackgroundTask>> ReadChildrenAsync(SessionProfile? profile, string? statusFile, CancellationToken cancellationToken = default)
    {
        var (reader, config) = _ResolveReader(profile, statusFile);
        if (reader is null)
        {
            return [];
        }
        IReadOnlyList<PluginBackgroundTask> children = await reader.ReadChildrenAsync(config, statusFile, cancellationToken).ConfigureAwait(false);
        return [.. children.Select(child => new BackgroundTask(child.TaskId, BackgroundTaskKind.SubAgent, child.Description)
        {
            AgentId = child.AgentId, RunId = child.RunId, SourceRevision = child.SourceRevision,
            State = child.State, AgentType = child.AgentType, ParentTaskId = child.ParentTaskId,
            ParentToolUseId = child.ParentToolUseId, LastTool = child.LastTool, Tokens = child.Tokens,
            StartedAtUnixMilliseconds = child.StartedAtUnixMilliseconds, DurationMilliseconds = child.DurationMilliseconds,
        })];
    }

    public async Task<ChildTranscriptPage> ReadChildTranscriptAsync(SessionProfile? profile, string? statusFile, string agentId, string? revision, string? cursor, CancellationToken cancellationToken = default)
    {
        var (reader, config) = _ResolveReader(profile, statusFile);
        if (reader is null)
        {
            return ChildTranscriptPage.Unavailable("provider has no child reader");
        }
        PluginChildTranscriptPage page = await reader.ReadChildTranscriptAsync(config, statusFile, agentId, revision, cursor, cancellationToken).ConfigureAwait(false);
        return new([.. page.Entries.Select(entry => new ChildTranscriptEntry(entry.Id, entry.Kind, entry.Text))], page.Cursor, page.Status, page.Reset);
    }
    public IReadOnlySet<string> SnapshotTranscripts(SessionProfile? profile) =>
        _ResolveReader(profile) is var (reader, configJson) && reader is not null
            ? reader.SnapshotTranscripts(configJson)
            : new HashSet<string>();

    public IAsyncEnumerable<SessionTranscriptActivity> ReadActivityAsync(
        SessionProfile? profile, IReadOnlySet<string> knownTranscriptsAtLaunch, string? statusFile, CancellationToken cancellationToken) =>
        _ResolveReader(profile) is var (reader, configJson) && reader is not null
            ? _MapActivity(reader.ReadActivityAsync(configJson, knownTranscriptsAtLaunch, statusFile, cancellationToken))
            : _EmptyActivity();

    // The session's own already-written rows (AC-609), mapped onto the core's vocabulary. Keyed on the same
    // `statusFile` as the tail: a provider that cannot name this session's transcript reports nothing rather than
    // picking one, and the caller gets an empty slice instead of a stranger's conversation.
    public SessionTranscriptSlice ReadEntries(SessionProfile? profile, string? statusFile, int count)
    {
        var (reader, _) = _ResolveReader(profile);
        if (reader is null)
        {
            return SessionTranscriptSlice.Empty;
        }

        var slice = reader.ReadEntries(statusFile, count);
        return new SessionTranscriptSlice(
            [.. slice.Entries.Select(entry => new SessionTranscriptEntry(
                _MapEntryKind(entry.Kind), entry.Text, entry.ToolResult) { Timestamp = entry.Timestamp })],
            slice.TotalEntries);
    }

    // AC-1088: the full text of one clamped tool result, asked of whichever provider wrote the transcript. No
    // reader — a provider that records nothing — is the same answer as no transcript: null, and the caller says so.
    public string? ReadToolResult(SessionProfile? profile, string? sessionId, string toolUseId)
    {
        var (reader, configJson) = _ResolveReader(profile);
        return reader?.ReadToolResult(configJson, sessionId, toolUseId);
    }

    // The plugin's coarse row kind under the host's own transcript name, so a TTY row and an SDK row of the same
    // sort read identically to whoever is looking at them. Spelled out rather than `ToString()`-ed: the two
    // vocabularies agreeing today is a coincidence worth being able to break.
    private static string _MapEntryKind(PluginTranscriptEntryKind kind) => kind switch
    {
        PluginTranscriptEntryKind.UserText => "UserText",
        PluginTranscriptEntryKind.AssistantText => "AssistantText",
        PluginTranscriptEntryKind.ToolUse => "ToolUse",
        PluginTranscriptEntryKind.ToolResult => "ToolResult",
        PluginTranscriptEntryKind.Thinking => "Thinking",
        _ => "Error",
    };

    // Maps the provider plugin's own activity signal to the core mirror the host consumes.
    private static async IAsyncEnumerable<SessionTranscriptActivity> _MapActivity(IAsyncEnumerable<PluginTranscriptActivity> source)
    {
        await foreach (var reading in source.ConfigureAwait(false))
        {
            var activity = reading.Activity switch
            {
                PluginSessionActivity.Busy => SessionActivity.Busy,
                PluginSessionActivity.BackgroundBusy => SessionActivity.BackgroundBusy,
                PluginSessionActivity.TurnComplete => SessionActivity.TurnComplete,
                PluginSessionActivity.AwaitingOperator => SessionActivity.AwaitingOperator,
                _ => SessionActivity.None,
            };
            yield return new SessionTranscriptActivity(activity, reading.RawLine, _MapUsage(reading.Usage), reading.OutstandingShells) { Model = reading.Model };
        }
    }

    // The plugin-facing token usage (AC-398), mirrored onto the core type the same way the SDK path's own usage already is.
    private static TokenUsage? _MapUsage(PluginTokenUsage? usage) =>
        usage is null
            ? null
            : new TokenUsage(usage.InputTokens, usage.OutputTokens, usage.CacheReadInputTokens, usage.CacheCreationInputTokens)
            {
                CacheReported = usage.CacheReported,
                CacheCreation5mInputTokens = usage.CacheCreation5mInputTokens,
                CacheCreation1hInputTokens = usage.CacheCreation1hInputTokens,
            };

    // The provider plugin's reader for this profile plus its config JSON, or null when the provider
    // registered none (a TUI that records nothing, or a local model with no TUI). Mapping mirrors
    // TtySessionProviderResolver: profile-less → bundled default, plugin profile → its own provider.
    private (IPluginTranscriptReader? Reader, string ConfigJson) _ResolveReader(SessionProfile? profile, string? statusFile = null)
    {
        var (providerId, configJson) = profile?.ProviderConfig switch
        {
            null => (ClaudePluginProfile.ProviderId, "{}"),
            PluginProviderConfig plugin => (plugin.ProviderId, plugin.ConfigJson),
            _ => (null, "{}"),
        };

        if (providerId is null || ttyProviderRegistry.Resolve(providerId)?.CreateTranscriptReader is not { } create)
        {
            return (null, configJson);
        }

        if (statusFile is null)
        {
            return (create(services), configJson);
        }
        string key = providerId + ":" + statusFile;
        IPluginTranscriptReader reader = _childReaders.GetOrAdd(key, _ => create(services));
        while (_childReaders.Count > 128)
        {
            string? stale = _childReaders.Keys.FirstOrDefault(candidate => candidate != key);
            if (stale is null)
            {
                break;
            }
            _childReaders.TryRemove(stale, out _);
        }
        return (reader, configJson);
    }

#pragma warning disable CS1998 // async iterator with no awaits — an immediately-completing empty stream
    private static async IAsyncEnumerable<SessionTranscriptActivity> _EmptyActivity([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield break;
    }
#pragma warning restore CS1998
}
