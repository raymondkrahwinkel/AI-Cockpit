namespace Cockpit.Plugins.Abstractions.Projects;

/// <summary>A declared local repository path and its optional operator label.</summary>
public sealed record PluginProjectRepository(string Path, string? Label);
