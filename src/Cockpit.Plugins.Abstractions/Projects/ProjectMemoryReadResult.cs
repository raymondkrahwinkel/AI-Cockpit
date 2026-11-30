namespace Cockpit.Plugins.Abstractions.Projects;

/// <summary>The complete text and checksum are available together only on a successful read.</summary>
public sealed record ProjectMemoryReadResult(ProjectMemoryReadOutcome Outcome, string? Content = null, string? Checksum = null);

public enum ProjectMemoryReadOutcome
{
    Unavailable,
    Success,
    NotFound,
    Forbidden,
    AuthorizationRequired,
}
