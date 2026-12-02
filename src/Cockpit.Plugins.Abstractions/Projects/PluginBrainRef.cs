namespace Cockpit.Plugins.Abstractions.Projects;

/// <summary>
/// A brain as a plugin names it (AC-2442): the memory source that serves it and its id there. A reference only —
/// no secrets and no other assistant setting.
/// </summary>
/// <param name="Provider">The scheme of the memory source that serves the brain, for example <c>depot</c>.</param>
/// <param name="Id">The brain's id within that source.</param>
public sealed record PluginBrainRef(string Provider, string Id);
