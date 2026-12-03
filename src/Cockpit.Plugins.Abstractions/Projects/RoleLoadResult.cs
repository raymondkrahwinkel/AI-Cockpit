namespace Cockpit.Plugins.Abstractions.Projects;

// AC-2176: Path is an init property, so the original two-argument constructor and deconstructor stay binary compatible.
public sealed record RoleLoadResult(RoleSourceOutcome Outcome, string? Instructions = null)
{
    public string? Path { get; init; }
}
