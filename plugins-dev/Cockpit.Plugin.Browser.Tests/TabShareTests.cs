extern alias browserBackend;
extern alias browserUi;

using System.Text.Json;
using Cockpit.Plugins.Abstractions.Consent;
using Cockpit.Plugin.Browser.Host;
using Cockpit.Plugin.Browser.UI.Share;
using BrowserDiagnosticRedaction = browserUi::Cockpit.Plugin.Browser.Host.BrowserDiagnosticRedaction;
using BrowserEvaluateDomains = browserBackend::Cockpit.Plugin.Browser.Contracts.BrowserEvaluateDomains;
using BrowserEvaluatePolicy = browserBackend::Cockpit.Plugin.Browser.Contracts.BrowserEvaluatePolicy;

namespace Cockpit.Plugin.Browser.Tests;

// AC-1714: what an agent may read of Raymond's profile. The tools themselves need CEF and a session; these hold the
// two decisions they go through, the grant check and what a read keeps.
public class TabShareTests
{
    // L2b (authorisation), criteria 1 and 2: a grant is exactly one session on one tab, a move to another site pauses
    // it, and Stop sharing, closing the tab and the session ending each refuse the very next read.
    [Fact]
    public async Task SharedTab_GrantReadBoundaryAndLookAlongConsent()
    {
        var grants = new TabGrantRegistry();
        Assert.Null(grants.Authorize("pane-a", "tab-1"));

        grants.Share("pane-a", "A", "tab-1", "https://github.com", TabShareService.Watch);
        Assert.NotNull(grants.Authorize("pane-a", "tab-1"));
        Assert.Null(grants.Authorize("pane-b", "tab-1"));
        Assert.Null(grants.Authorize("pane-a", "tab-2"));

        grants.Navigated("tab-1", "https://accounts.google.com");
        Assert.Null(grants.Authorize("pane-a", "tab-1"));
        grants.KeepSharing("tab-1");
        Assert.NotNull(grants.Authorize("pane-a", "tab-1"));

        grants.Stop("tab-1");
        Assert.Null(grants.Authorize("pane-a", "tab-1"));
        grants.Share("pane-a", "A", "tab-1", "https://github.com", TabShareService.Watch);
        grants.TabClosed("tab-1");
        Assert.Null(grants.Authorize("pane-a", "tab-1"));
        grants.Share("pane-a", "A", "tab-1", "https://github.com", TabShareService.Watch);
        grants.SessionEnded("pane-a");
        Assert.Null(grants.Authorize("pane-a", "tab-1"));
        TheReadScript_TouchesNoCookieOrStorage_AndAReadKeepsOnlyThePageText();
        Diagnostics_HideCredentialsAndKeepTheEndpoint();
        Evaluation_DomainRulesAndSecretValues();
        await ALookAlongRequest_ReadsNothingBeforeTheClick_AndReturnsTheImageAfterShare();
    }

    private static void Evaluation_DomainRulesAndSecretValues()
    {
        var domains = new BrowserEvaluateDomains(["private.example.test"], ["example.test"], ["tools.example.test", "private.example.test"]);
        Assert.False(BrowserEvaluatePolicy.IsAllowed("https://prod.example.test", domains));
        Assert.False(BrowserEvaluatePolicy.IsAllowed("https://private.example.test", domains));
        Assert.True(BrowserEvaluatePolicy.IsAllowed("https://tools.example.test", domains));
        Assert.True(BrowserEvaluatePolicy.IsAllowed("https://notexample.test", domains));

        using var output = JsonDocument.Parse("""{"message":"result: opaque-fixture","cookie":"cookie-fixture","count":42}""");
        var safe = BrowserDiagnosticRedaction.Json(output.RootElement, new HashSet<string> { "opaque-fixture" });
        Assert.DoesNotContain("fixture", safe.GetRawText());
        Assert.Equal(42, safe.GetProperty("count").GetInt32());
    }

    private static void Diagnostics_HideCredentialsAndKeepTheEndpoint()
    {
        var log = new BrowserDiagnosticLog();
        using var request = JsonDocument.Parse("""
            {"requestId":"req","loaderId":"main","request":{"method":"GET",
            "url":"https://example.test/notes?signature=query-fixture","headers":{"Authorization":"header-fixture"}},
            "initiator":{"type":"script","url":"https://example.test/app.js?x=initiator-fixture"}}
            """);
        log.Network("Network.requestWillBeSent", request.RootElement);
        log.Console("warning", "Cookie: cookie-fixture", "https://example.test/app.js?x=source-fixture", 5);

        var network = log.ReadNetwork("main", "/notes").GetRawText();
        var console = log.ReadConsole(0).GetRawText();
        Assert.Contains("https://example.test/notes", network);
        Assert.DoesNotContain("fixture", network + console);
        Assert.Empty(log.ReadNetwork("other", "").GetProperty("requests").EnumerateArray());
    }

    // L2b (boundary), criterion 3: the read script asks the page for its visible text and nothing else, and a result
    // carrying anything besides that text gives the agent the text alone.
    private static void TheReadScript_TouchesNoCookieOrStorage_AndAReadKeepsOnlyThePageText()
    {
        Assert.All(new[] { "cookie", "Storage", "indexedDB", "caches", "credentials", "password" },
            forbidden => Assert.DoesNotContain(forbidden, TabReader.TextScript, StringComparison.OrdinalIgnoreCase));

        var text = TabReader.Text("""{"result":{"type":"string","value":"Checks: build failing"},"cookie":"session=known-test-cookie"}""");

        Assert.Equal("Checks: build failing", text);
    }

    // L2b (authorisation), AC-1715 criteria 1 and 2: asking to look along reads nothing until the click, a No reads
    // nothing at all, and a Share returns the picture in the same call.
    private static async Task ALookAlongRequest_ReadsNothingBeforeTheClick_AndReturnsTheImageAfterShare()
    {
        var reads = new List<string>();
        var tabs = new[] { new LookAlongTab("t1", "PR 1416", "https://github.com/x/pull/1416"), new LookAlongTab("t2", "Lofi", "https://youtube.com") };
        Task<string> Ask(Func<ConsentRequest, Task<ConsentDecision>> consent) =>
            TabLookAlong.AskAsync("assistant", "Why does the build fail?", tabs, "t1", consent, tabId =>
            {
                reads.Add(tabId);
                return Task.FromResult("image:" + tabId);
            }, error => "refused");

        var click = new TaskCompletionSource<ConsentDecision>();
        ConsentRequest? card = null;
        var waiting = Ask(shown =>
        {
            card = shown;
            return click.Task;
        });
        Assert.False(waiting.IsCompleted);
        Assert.Empty(reads);
        Assert.NotNull(card);
        var shown = card;
        Assert.Equal("assistant", shown.Source.PaneId);
        var choices = shown.Choices;
        Assert.NotNull(choices);
        Assert.Equal(["t1"], choices[0].Options.Where(option => option.Selected).Select(option => option.Value));

        var declined = await Ask(_ => Task.FromResult(ConsentDecision.Denied));
        Assert.Equal("refused", declined);
        Assert.Empty(reads);

        click.SetResult(new ConsentDecision(ConsentOutcome.Approved) { Chosen = new Dictionary<string, IReadOnlyList<string>> { ["tab"] = ["t1"] } });
        var shared = await waiting;
        Assert.Equal("image:t1", shared);
        Assert.Equal(["t1"], reads);
    }
}
