using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Cockpit.Plugin.Browser.Host;

namespace Cockpit.Plugin.Browser;

internal sealed partial class AgentTabBoundary
{
    private readonly ConcurrentDictionary<string, string> _pageSessions = new();
    private readonly ConcurrentDictionary<string, PageObservations> _observations = new();
    private readonly ConcurrentDictionary<string, string> _contextNames = new();
    private readonly SemaphoreSlim _contextGate = new(1, 1);

    internal sealed record Dialog(string Session, string Type, string Message, string DefaultPrompt);

    public async Task<string> CreateTargetAsync(string contextName, int proxyPort, CancellationToken token, Action check)
    {
        await _contextGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string? contextId = _contextNames.FirstOrDefault(pair => pair.Value == contextName).Key;
            if (contextId is null)
            {
                if (_contextNames.Count >= 16)
                {
                    throw new IOException("The session has reached its limit of browser contexts.");
                }
                JsonElement context = await Browser.CallAsync("Target.createBrowserContext", new
                {
                    disposeOnDetach = true,
                    proxyServer = $"socks5://127.0.0.1:{proxyPort}",
                    proxyBypassList = "<-loopback>",
                }, token, check).ConfigureAwait(false);
                contextId = RequiredString(context, "browserContextId");
                try
                {
                    await Browser.CallAsync("Browser.setDownloadBehavior", new
                    {
                        browserContextId = contextId, behavior = "deny", eventsEnabled = true,
                    }, token, check).ConfigureAwait(false);
                }
                catch
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        await Browser.CallAsync("Target.disposeBrowserContext", new { browserContextId = contextId }, cleanup.Token).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (AgentOwnedTabs.IsBrowserFailure(exception))
                    {
                        // The connection also owns the context and disposes it on detach.
                    }
                    throw;
                }
                _contextNames[contextId] = contextName;
            }
            JsonElement created = await Browser.CallAsync("Target.createTarget",
                new { url = "about:blank", browserContextId = contextId }, token, check).ConfigureAwait(false);
            return RequiredString(created, "targetId");
        }
        finally
        {
            _contextGate.Release();
        }
    }

    private string? ContextName(string? contextId) => contextId is null ? null : _contextNames.GetValueOrDefault(contextId);

    public Task CloseTargetAsync(string target, CancellationToken token) =>
        Browser.CallAsync("Target.closeTarget", new { targetId = target }, token);

    public PageObservations Observe(string target) => _observations.GetOrAdd(target, _ => new());

    public Task<JsonElement> HandleDialogAsync(Dialog dialog, bool accept, string? promptText, CancellationToken token, Action check) =>
        Browser.CallAsync("Page.handleJavaScriptDialog", promptText is null ? new { accept } : (object)new { accept, promptText },
            token, check, dialog.Session);

    private void RecordPageEvent(string target, string session, string name, JsonElement data)
    {
        if (name.StartsWith("Network.", StringComparison.Ordinal) || name is
            "Runtime.consoleAPICalled" or "Runtime.exceptionThrown" or "Log.entryAdded" or
            "Page.javascriptDialogOpening" or "Page.javascriptDialogClosed")
        {
            Observe(target).Record(session, name, data);
        }
    }

    internal sealed class PageObservations
    {
        private const int LogLimit = 200;
        private readonly object _gate = new();
        private readonly Queue<ConsoleEntry> _console = new();
        private readonly Queue<NetworkEntry> _network = new();
        private readonly Dictionary<(string Session, string Id), NetworkEntry> _inFlight = new();
        private long _sequence;
        private long _lastNetwork = Stopwatch.GetTimestamp();
        private TaskCompletionSource<Dialog> _dialog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SemaphoreSlim ActionGate { get; } = new(1, 1);

        private sealed record ConsoleEntry(long Cursor, string Level, DateTimeOffset Time, string Message, string Source, int Line);
        private sealed record NetworkEntry(DateTimeOffset Time, string Method, string Url, string Type,
            int? Status = null, double? Size = null, double? DurationMs = null, bool Failed = false);

        public bool IsNetworkIdle
        {
            get
            {
                lock (_gate)
                {
                    return _inFlight.Count == 0 && Stopwatch.GetElapsedTime(_lastNetwork).TotalMilliseconds >= 500;
                }
            }
        }

        public Task<Dialog> DialogOpened
        {
            get { lock (_gate) { return _dialog.Task; } }
        }

        public void Record(string session, string name, JsonElement data)
        {
            lock (_gate)
            {
                switch (name)
                {
                    case "Page.javascriptDialogOpening":
                        _dialog.TrySetResult(new(session, Value(data, "type"), BrowserDiagnosticRedaction.Text(Value(data, "message")),
                            BrowserDiagnosticRedaction.Text(Value(data, "defaultPrompt"))));
                        break;
                    case "Page.javascriptDialogClosed":
                        _dialog = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        break;
                    case "Runtime.consoleAPICalled":
                        string message = string.Join(" ", data.GetProperty("args").EnumerateArray().Take(16).Select(arg =>
                            arg.TryGetProperty("value", out var value) && value.ValueKind is
                                JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                                ? BrowserDiagnosticRedaction.Text(value.ToString()) : Value(arg, "type")));
                        JsonElement frame = data.TryGetProperty("stackTrace", out var stack) && stack.TryGetProperty("callFrames", out var frames)
                            && frames.GetArrayLength() > 0 ? frames[0] : default;
                        AddConsole(Value(data, "type"), message, frame);
                        break;
                    case "Runtime.exceptionThrown":
                        JsonElement exception = data.GetProperty("exceptionDetails");
                        AddConsole("error", Value(exception, "text"), exception);
                        break;
                    case "Log.entryAdded":
                        JsonElement entry = data.GetProperty("entry");
                        AddConsole(Value(entry, "level"), Value(entry, "text"), entry);
                        break;
                    case "Network.requestWillBeSent":
                    case "Network.responseReceived":
                    case "Network.loadingFinished":
                    case "Network.loadingFailed":
                        RecordNetwork(session, name, data);
                        break;
                }
            }
        }

        private void RecordNetwork(string session, string name, JsonElement data)
        {
            var key = (session, Value(data, "requestId"));
            if (name == "Network.requestWillBeSent")
            {
                _lastNetwork = Stopwatch.GetTimestamp();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (data.TryGetProperty("redirectResponse", out var redirect) && _inFlight.TryGetValue(key, out var previous))
                {
                    Append(_network, previous with { Status = Status(redirect), DurationMs = (now - previous.Time).TotalMilliseconds });
                }
                JsonElement request = data.GetProperty("request");
                _inFlight[key] = new(now, BrowserDiagnosticRedaction.Text(Value(request, "method")),
                    BrowserDiagnosticRedaction.Url(Value(request, "url")), Value(data, "type"));
            }
            else if (_inFlight.TryGetValue(key, out var request))
            {
                if (name == "Network.responseReceived")
                {
                    _inFlight[key] = request with { Status = Status(data.GetProperty("response")), Type = Value(data, "type") };
                }
                else
                {
                    _inFlight.Remove(key);
                    _lastNetwork = Stopwatch.GetTimestamp();
                    Append(_network, request with
                    {
                        Size = data.TryGetProperty("encodedDataLength", out var bytes) && bytes.TryGetDouble(out double size) ? size : null,
                        DurationMs = (DateTimeOffset.UtcNow - request.Time).TotalMilliseconds,
                        Failed = name == "Network.loadingFailed",
                    });
                }
            }
        }

        public void Detach(string session)
        {
            lock (_gate)
            {
                foreach (var key in _inFlight.Keys.Where(key => key.Session == session).ToArray())
                {
                    _inFlight.Remove(key);
                    _lastNetwork = Stopwatch.GetTimestamp();
                }
            }
        }

        public JsonElement Read(string kind, long since, string? filter)
        {
            lock (_gate)
            {
                return kind == "console"
                    ? JsonSerializer.SerializeToElement(new { cursor = _sequence, messages = _console.Where(entry => entry.Cursor > since).ToArray() }, TabShareContract.Json)
                    : JsonSerializer.SerializeToElement(new
                    {
                        requests = _network.Concat(_inFlight.Values)
                            .Where(entry => filter is null || entry.Url.Contains(filter, StringComparison.OrdinalIgnoreCase))
                            .TakeLast(LogLimit).ToArray(),
                    }, TabShareContract.Json);
            }
        }

        private void AddConsole(string severity, string message, JsonElement source) =>
            Append(_console, new ConsoleEntry(++_sequence, severity, DateTimeOffset.UtcNow, BrowserDiagnosticRedaction.Text(message),
                BrowserDiagnosticRedaction.Url(Value(source, "url")),
                source.ValueKind == JsonValueKind.Object && source.TryGetProperty("lineNumber", out var line) ? line.GetInt32() + 1 : 0));

        private static void Append<T>(Queue<T> entries, T entry)
        {
            if (entries.Count == LogLimit)
            {
                entries.Dequeue();
            }
            entries.Enqueue(entry);
        }

        private static string Value(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

        private static int? Status(JsonElement response) =>
            response.TryGetProperty("status", out var status) && status.TryGetInt32(out int code) ? code : null;
    }
}
