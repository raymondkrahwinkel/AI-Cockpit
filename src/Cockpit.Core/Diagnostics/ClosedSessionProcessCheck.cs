using Cockpit.Core.Abstractions.Sessions;

namespace Cockpit.Core.Diagnostics;

public sealed record ClosedSessionProcessCheck(string PaneId, string? WorkspaceId, string Title, SessionStatus Status,
    Func<IReadOnlyList<SessionProcessIdentity>> FindSurvivors);

public sealed record SessionProcessIdentity(int ProcessId, int ParentProcessId, DateTimeOffset StartedAt, string? ExecutablePath);
