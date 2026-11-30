namespace Cockpit.Plugins.Abstractions.Sessions;

/// <summary>The host's context-guard settings and measurements for one session.</summary>
/// <param name="ThresholdPercent">The resolved fill threshold, or null if the provider declares no fill signal.</param>
/// <param name="ThresholdTokens">The resolved token threshold, or null when it is off.</param>
/// <param name="UsedPercent">The last measured context fill percentage, or null while unknown.</param>
/// <param name="UsedTokens">The last measured context token count, or null while unknown.</param>
public sealed record PluginContextGuard(double? ThresholdPercent, long? ThresholdTokens, double? UsedPercent, long? UsedTokens);
