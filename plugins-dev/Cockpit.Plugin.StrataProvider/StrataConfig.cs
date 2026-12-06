using System.Globalization;
using System.Text.Json;

namespace Cockpit.Plugin.StrataProvider;

internal sealed record StrataConfig
{
    internal const string ProviderId = "strata-provider.strata";
    internal const int DefaultPort = 8080;
    internal const string DefaultDirectory = @"D:\AI\Strata";

    public string Directory { get; init; } = DefaultDirectory;
    public string Model { get; init; } = "qwen36";
    public int Port { get; init; } = DefaultPort;
    public bool Managed { get; init; }
    public string? Variant { get; init; }
    public int Context { get; init; } = 65536;
    public string? KvCache { get; init; }
    public int? Batch { get; init; }
    public string? Offload { get; init; }
    public int? Threads { get; init; }

    internal string BaseUrl => $"http://127.0.0.1:{Port}";
    internal Uri Endpoint => new(BaseUrl + "/v1");
    internal string ExpectedModel => Model switch
    {
        "qwen36" => "qwen3.6-35b-a3b-ud-q4_k_xl",
        "flash" => "qwen3.8-flash-next-q2_0",
        _ => Model,
    };

    // The catalog id of this profile's model; older profiles stored a short key instead of the id.
    internal string ProfileTag => Model switch
    {
        "qwen36" when Variant is null => "qwen36-ud-q4_k_xl",
        "flash" when Variant is null => "q2_0",
        _ => Model,
    };

    internal static StrataConfig Read(string? json) =>
        string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<StrataConfig>(json) ?? new();

    internal bool IsValid() =>
        Port is >= 1 and <= 65535 && Context > 0 && Batch is null or > 0 && Threads is null or > 0 &&
        !string.IsNullOrWhiteSpace(Directory) && IsCatalogKey(Model) &&
        (Variant is null || IsCatalogKey(Variant)) &&
        (KvCache is null || IsCatalogKey(KvCache)) &&
        (Offload is null || (decimal.TryParse(Offload, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var offload) && offload >= 0));

    internal static bool IsCatalogKey(string? value) =>
        !string.IsNullOrEmpty(value) && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
