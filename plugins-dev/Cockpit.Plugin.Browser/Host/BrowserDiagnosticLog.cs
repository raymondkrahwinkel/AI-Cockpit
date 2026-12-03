using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cockpit.Plugin.Browser.Host;

// Called only on CEF's UI thread. Keep metadata for a bounded recent history.
internal sealed class BrowserDiagnosticLog
{
    private const int Capacity = 150;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<ConsoleEntry> _console = [];
    private readonly List<NetworkEntry> _network = [];
    private long _cursor;

    internal void StartDocument() => _console.Clear();

    internal void Console(string level, string message, string source, int line) =>
        _Add(_console, new ConsoleEntry(++_cursor, level, DateTimeOffset.UtcNow, BrowserDiagnosticRedaction.Text(message),
            BrowserDiagnosticRedaction.Url(source), line));

    internal JsonElement ReadConsole(long since) =>
        JsonSerializer.SerializeToElement(new { cursor = _cursor, messages = _console.Where(entry => entry.Cursor > since) }, Json);

    internal JsonElement ReadNetwork(string loader, string filter) =>
        JsonSerializer.SerializeToElement(new
        {
            requests = _network.Where(entry => entry.Loader == loader && entry.Url.Contains(filter, StringComparison.OrdinalIgnoreCase)),
        }, Json);

    internal void Network(string method, JsonElement data)
    {
        var id = _String(data, "requestId");
        var entry = _network.FindLast(item => item.Id == id);
        var time = _Number(data, "timestamp");
        switch (method)
        {
            case "Network.requestWillBeSent" when data.TryGetProperty("request", out var request):
                if (entry is not null && data.TryGetProperty("redirectResponse", out var redirect))
                {
                    entry.Status = _Number(redirect, "status");
                    entry.Size = _Number(redirect, "encodedDataLength");
                    _Finish(entry, time);
                }
                _Add(_network, new NetworkEntry(id, _String(data, "loaderId"),
                    BrowserDiagnosticRedaction.Text(_String(request, "method")),
                    BrowserDiagnosticRedaction.Url(_String(request, "url")),
                    _String(data, "type"), _Initiator(data), time));
                break;
            case "Network.responseReceived" when entry is not null && data.TryGetProperty("response", out var response):
                entry.Status = _Number(response, "status");
                entry.Type = _String(data, "type");
                break;
            case "Network.loadingFinished" when entry is not null:
                entry.Size = _Number(data, "encodedDataLength");
                _Finish(entry, time);
                break;
            case "Network.loadingFailed" when entry is not null:
                entry.Failed = true;
                _Finish(entry, time);
                break;
        }
    }

    private static object? _Initiator(JsonElement data)
    {
        if (data.TryGetProperty("initiator", out var initiator) == false)
        {
            return null;
        }

        var url = _String(initiator, "url");
        if (url.Length == 0 && initiator.TryGetProperty("stack", out var stack) &&
            stack.TryGetProperty("callFrames", out var frames) && frames.GetArrayLength() > 0)
        {
            url = _String(frames[0], "url");
        }
        return new { type = _String(initiator, "type"), url = url.Length == 0 ? null : BrowserDiagnosticRedaction.Url(url) };
    }

    private static void _Finish(NetworkEntry entry, double timestamp) =>
        entry.DurationMs = Math.Max(0, (timestamp - entry.Start) * 1000);

    private static void _Add<T>(List<T> entries, T entry)
    {
        if (entries.Count == Capacity)
        {
            entries.RemoveAt(0);
        }
        entries.Add(entry);
    }

    private static string _String(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static double _Number(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private sealed record ConsoleEntry(long Cursor, string Level, DateTimeOffset Time, string Message, string Source, int Line);

    private sealed class NetworkEntry(string id, string loader, string method, string url, string type, object? initiator, double start)
    {
        [JsonIgnore] public string Id { get; } = id;
        [JsonIgnore] public string Loader { get; } = loader;
        [JsonIgnore] public double Start { get; } = start;
        public string Method { get; } = method;
        public string Url { get; } = url;
        public string Type { get; set; } = type;
        public object? Initiator { get; } = initiator;
        public double? Status { get; set; }
        public double? Size { get; set; }
        public double? DurationMs { get; set; }
        public bool Failed { get; set; }
    }
}
