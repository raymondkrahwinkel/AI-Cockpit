namespace Cockpit.Core.Sessions;

// AC-233: the thresholds an operator has set for themselves, on top of what each provider declared. Three
// levels, narrowest wins — same precedence `SessionStartDefaults` uses. Absence means "follow the level
// above", never a zero, so an untouched field keeps following the provider even after it changes its mind.
public sealed class UsageThresholdSettings
{
    // AC-2408: the host's own signal, no provider declares it; unlike the others it warns below its threshold.
    public const string CacheSignalKey = "cache";
    public const double CacheDefaultThresholdPercent = 40;

    // AC-2414: the context guard's token limit, a count rather than a percentage; absent or 0 is off.
    public const string ContextTokensSignalKey = "context-tokens";

    public static SessionContextGuard ResolveContextGuard(
        UsageThresholdSettings? settings, string? providerId, string? profileLabel, bool isAssistant,
        (string Key, double DefaultThreshold)? fill, SessionContextUsage usage)
    {
        var provider = providerId ?? string.Empty;
        double? percent = fill is { } signal
            ? settings?.Resolve(provider, profileLabel, signal.Key, signal.DefaultThreshold, isAssistant) ?? signal.DefaultThreshold
            : null;
        var tokens = settings?.Resolve(provider, profileLabel, ContextTokensSignalKey, 0, isAssistant);
        return new SessionContextGuard(percent, tokens is > 0 and < (double)long.MaxValue ? (long)Math.Ceiling(tokens.Value) : null, usage);
    }

    // Per provider id, the signal keys that provider's sessions warn at differently from its own declaration.
    public Dictionary<string, Dictionary<string, double>> ByProvider { get; init; } = [];

    // Per profile label, the signal keys that profile's sessions warn at differently again — for a profile used differently from the rest.
    public Dictionary<string, Dictionary<string, double>> ByProfile { get; init; } = [];

    // Per provider id, the signal keys the Assistant warns at differently again (AC-805). Keyed by role rather
    // than by profile label: the Assistant can run on the same profile as an ordinary session, and a profile
    // override cannot tell the two apart without also changing the ordinary session's own warning.
    public Dictionary<string, Dictionary<string, double>> ByAssistant { get; init; } = [];

    // Where `signalKey` warns for a session under this provider and profile: the Assistant's own answer if this
    // session is the Assistant and it gave one, else the profile's, else the provider's, else `declared` — what
    // the provider itself said.
    public double Resolve(string providerId, string? profileLabel, string signalKey, double declared, bool isAssistant)
    {
        if (isAssistant
            && ByAssistant.TryGetValue(providerId, out var assistant)
            && assistant.TryGetValue(signalKey, out var fromAssistant))
        {
            return fromAssistant;
        }

        if (profileLabel is { Length: > 0 }
            && ByProfile.TryGetValue(profileLabel, out var profile)
            && profile.TryGetValue(signalKey, out var fromProfile))
        {
            return fromProfile;
        }

        return ByProvider.TryGetValue(providerId, out var provider) && provider.TryGetValue(signalKey, out var fromProvider)
            ? fromProvider
            : declared;
    }

    // Records an override, or clears it when `percent` is null so the setting falls back to the
    // level above rather than storing a copy of the current value.
    public void Set(Dictionary<string, Dictionary<string, double>> level, string owner, string signalKey, double? percent)
    {
        if (percent is not { } value)
        {
            if (level.TryGetValue(owner, out var existing))
            {
                existing.Remove(signalKey);
                if (existing.Count == 0)
                {
                    level.Remove(owner);
                }
            }

            return;
        }

        if (!level.TryGetValue(owner, out var signals))
        {
            signals = [];
            level[owner] = signals;
        }

        signals[signalKey] = Math.Clamp(value, 0, signalKey == ContextTokensSignalKey ? int.MaxValue : 100);
    }
}
