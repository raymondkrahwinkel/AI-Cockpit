using System.Text.Json;

namespace Cockpit.Plugin.Browser;

internal sealed partial class AgentOwnedTabs
{
    public async Task<TabShareAnswer> DiagnosticsAsync(string caller, string tabId, string kind, long since, string? filter)
    {
        try
        {
            Entry entry = RequireEntry(caller, tabId);
            AgentBrowserHost.Session session = Check(caller, entry.Generation);
            RequireLiveEntry(entry);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Ended);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            AgentTabBoundary boundary = await BoundaryAsync(caller, session, timeout.Token).ConfigureAwait(false);
            JsonElement data = boundary.Observe(entry.Target).Read(kind, since, filter);
            Check(caller, entry.Generation);
            RequireLiveEntry(entry);
            return new("", true, Data: data);
        }
        catch (Exception exception) when (IsBrowserFailure(exception))
        {
            return new("", false, Error: Code(exception) + ": " + Message(exception));
        }
    }

    public async Task<TabShareAnswer> DialogAsync(string caller, string tabId, bool? accept, string? promptText)
    {
        try
        {
            if (promptText is not null && (accept != true || promptText.Length > 2000))
            {
                throw new OwnedTabException("invalid_argument", "Prompt text requires accept=true and is limited to 2000 characters.");
            }
            Entry entry = RequireEntry(caller, tabId);
            AgentBrowserHost.Session session = Check(caller, entry.Generation, mutate: accept is not null);
            RequireLiveEntry(entry);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Ended);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            AgentTabBoundary boundary = await BoundaryAsync(caller, session, timeout.Token).ConfigureAwait(false);
            AgentTabBoundary.PageObservations observation = boundary.Observe(entry.Target);
            Task<AgentTabBoundary.Dialog> opened = observation.DialogOpened;
            AgentTabBoundary.Dialog? dialog = opened.IsCompletedSuccessfully ? await opened.ConfigureAwait(false) : null;
            if (accept is { } shouldAccept)
            {
                if (dialog is null)
                {
                    throw new OwnedTabException("no_dialog", "There is no JavaScript dialog pending.");
                }
                if (promptText is not null && dialog.Type != "prompt")
                {
                    throw new OwnedTabException("invalid_argument", "Only a prompt accepts text.");
                }
                await boundary.HandleDialogAsync(dialog, shouldAccept, promptText, timeout.Token, () =>
                {
                    Check(caller, entry.Generation, mutate: true);
                    RequireLiveEntry(entry);
                    if (opened != observation.DialogOpened)
                    {
                        throw new OwnedTabException("no_dialog", "The JavaScript dialog has closed.");
                    }
                }).ConfigureAwait(false);
            }
            Check(caller, entry.Generation);
            RequireLiveEntry(entry);
            return new("", true, Action: accept is null ? null : "dialog", Data: JsonSerializer.SerializeToElement(
                dialog is null ? null : new { dialog.Type, dialog.Message, dialog.DefaultPrompt }, TabShareContract.Json));
        }
        catch (Exception exception) when (IsBrowserFailure(exception))
        {
            return new("", false, Error: Code(exception) + ": " + Message(exception));
        }
    }

    public async Task<TabShareAnswer> UploadAsync(string caller, string tabId, string selector, string? selectorType, string? name,
        Func<string, bool, Task<string[]>> chooseFiles)
    {
        try
        {
            if (!ValidSelector(selector, selectorType, name))
            {
                throw new OwnedTabException("invalid_argument", "Supply a CSS, role or text selector.");
            }
            Entry entry = RequireEntry(caller, tabId);
            AgentBrowserHost.Session session = Check(caller, entry.Generation, mutate: true);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Ended);
            timeout.CancelAfter(TimeSpan.FromMinutes(2.5));
            AgentTabBoundary boundary = await BoundaryAsync(caller, session, timeout.Token).ConfigureAwait(false);
            void CheckUpload()
            {
                Check(caller, entry.Generation, mutate: true);
                RequireLiveEntry(entry);
            }
            Task<JsonElement> Send(string method, object? parameters) =>
                boundary.CallAsync(entry.Target, method, parameters, timeout.Token, CheckUpload);
            var dom = new TabDom(Send);
            string element = await dom.RequireAsync(selector, selectorType, name).ConfigureAwait(false);
            try
            {
                const string DescribeInput = """
                    function() {
                        if (!this.isConnected || !this.matches('input[type=file]:not(:disabled)')) return null;
                        return {origin: window.location.origin, multiple: this.multiple};
                    }
                    """;
                JsonElement input = await dom.OnElementAsync(element, DescribeInput).ConfigureAwait(false);
                if (input.ValueKind == JsonValueKind.Null || !AgentTabBoundary.IsWeb(input.GetProperty("origin").GetString()))
                {
                    throw new OwnedTabException("invalid_argument", "Select an enabled file input on an HTTP(S) page.");
                }
                string origin = RequiredString(input, "origin");
                bool multiple = input.GetProperty("multiple").GetBoolean();
                string[] files = await chooseFiles(origin, multiple).WaitAsync(timeout.Token).ConfigureAwait(false);
                if (files.Length == 0 || files.Length > (multiple ? 1024 : 1) || files.Any(path => !Path.IsPathFullyQualified(path)))
                {
                    throw new OwnedTabException("confirmation_required", "The operator did not select files to upload.");
                }
                JsonElement current = await dom.OnElementAsync(element, DescribeInput).ConfigureAwait(false);
                if (!JsonElement.DeepEquals(input, current))
                {
                    throw new OwnedTabException("tab_changed", "The file input changed while waiting for the operator.");
                }
                await Send("DOM.setFileInputFiles", new { files, objectId = element }).ConfigureAwait(false);
                CheckUpload();
                return new("", true, Origin: origin, Action: "upload");
            }
            finally
            {
                try
                {
                    await dom.ReleaseAsync(element).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsBrowserFailure(exception))
                {
                    // Closing or navigating the renderer also releases its object handles.
                }
            }
        }
        catch (Exception exception) when (IsBrowserFailure(exception))
        {
            return new("", false, Error: Code(exception) + ": " + Message(exception));
        }
    }
}
