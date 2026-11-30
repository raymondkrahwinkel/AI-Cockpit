namespace Cockpit.Plugin.ClaudeProvider;

internal static class ClaudePromptCacheLifetime
{
    public const string OptionKey = "prompt-cache-lifetime";
    public const string Label = "Prompt cache lifetime";
    public const string ProviderDefault = "default";
    private const string FiveMinutes = "5m";
    private const string OneHour = "1h";

    public static readonly IReadOnlyList<string> Choices = [ProviderDefault, FiveMinutes, OneHour];

    public static readonly IReadOnlyDictionary<string, string> ChoiceLabels = new Dictionary<string, string>
    {
        [ProviderDefault] = "Provider default",
        [FiveMinutes] = "5 minutes",
        [OneHour] = "1 hour",
    };

    public static void Apply(IReadOnlyDictionary<string, string>? options, Dictionary<string, string?> environment)
    {
        var lifetime = options?.GetValueOrDefault(OptionKey);
        if (lifetime is FiveMinutes or OneHour)
        {
            environment["CLAUDE_CODE_PROMPT_CACHE_TTL"] = lifetime;
        }
    }
}
