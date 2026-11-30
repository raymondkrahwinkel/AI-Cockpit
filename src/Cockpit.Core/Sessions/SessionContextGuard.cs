namespace Cockpit.Core.Sessions;

public readonly record struct SessionContextUsage(double? UsedPercent, long? UsedTokens);

public sealed record SessionContextGuard(double? ThresholdPercent, long? ThresholdTokens, SessionContextUsage Usage)
{
    public bool IsOverTokenThreshold => Usage.UsedTokens >= ThresholdTokens;
}
