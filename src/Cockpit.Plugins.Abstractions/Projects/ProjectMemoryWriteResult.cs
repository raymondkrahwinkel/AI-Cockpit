namespace Cockpit.Plugins.Abstractions.Projects;

/// <summary>The checksum of the newly stored version is available only on a confirmed write.</summary>
public sealed record ProjectMemoryWriteResult(ProjectMemoryWriteOutcome Outcome, string? Checksum = null);

public enum ProjectMemoryWriteOutcome
{
    Unavailable,
    Written,
    Conflict,
    Forbidden,
    AuthorizationRequired,
}
