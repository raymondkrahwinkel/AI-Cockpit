using System.Text.Json;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.TestSupport;
using Microsoft.Extensions.Logging;

namespace Cockpit.Plugin.CliAgentProvider.Tests;

// Proves the app-server lifecycle without a live Codex: the initialize/thread/start handshake
// surfaces a `PluginSessionInitialized` with the thread id, the cwd rides thread/start (D5),
// agent-message deltas stream, an approval request is surfaced and answered, resume reuses the thread id.
public class CodexAppServerSessionDriverTests
{
    private static CliAgentConfig _DefaultConfig() => new(WorkingDirectory: Path.GetTempPath());

    [Fact]
    public async Task SubAgents_Captured166Shapes_RouteChildTextAndRecoverWithoutChangingParent()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        var start = driver.StartAsync(null, "/work", null, null, null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        await _RespondAsync(fake, "thread/start", """{"threadId":"parent"}""");
        await start;
        await _NextEventAsync(driver);
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"parent","turn":{"id":"parent-run"}}}""");
        await fake.PushStdoutAsync("""{"method":"item/started","params":{"threadId":"parent","turnId":"parent-run","startedAtMs":1793391947675,"item":{"type":"subAgentActivity","id":"spawn","kind":"started","agentThreadId":"child","agentPath":"/root/tiny"}}}""");
        var initial = await _NextEventOfTypeAsync<PluginBackgroundTasksChanged>(driver);
        Assert.Equal("/root/tiny", Assert.Single(initial.Tasks).Description);
        Assert.Equal("child", initial.Tasks[0].AgentId);
        Assert.Equal("parent", initial.Tasks[0].ParentTaskId);
        Assert.Null(initial.Tasks[0].RunId);
        Assert.Equal(1793391947675, initial.Children[0].StartedAtUnixMilliseconds);
        Assert.Null(initial.Children[0].AgentType);
        await fake.PushStdoutAsync("""{"method":"item/agentMessage/delta","params":{"threadId":"parent","delta":"PARENT"}}""");
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"child","turn":{"id":"child-run"}}}""");
        await fake.PushStdoutAsync("""{"method":"item/agentMessage/delta","params":{"threadId":"child","delta":"CHILD_OK"}}""");
        await fake.PushStdoutAsync("""{"method":"item/started","params":{"threadId":"child","item":{"type":"commandExecution","id":"echo","command":"echo CHILD_OK"}}}""");
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"threadId":"child","tokenUsage":{"total":{"totalTokens":12}}}}""");
        await fake.PushStdoutAsync("""{"method":"item/started","params":{"threadId":"parent","item":{"type":"collabAgentToolCall","id":"wait","tool":"wait","receiverThreadIds":["child"],"agentsStates":{},"status":"inProgress"}}}""");
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"child","turn":{"status":"completed"}}}""");
        await fake.PushStdoutAsync("""{"method":"item/started","params":{"threadId":"parent","completedAtMs":1793392019675,"item":{"type":"subAgentActivity","id":"finished","kind":"completed","agentThreadId":"child"}}}""");
        await fake.PushStdoutAsync("""{"method":"item/agentMessage/delta","params":{"threadId":"parent","delta":"_OK"}}""");
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"parent","turn":{"status":"completed"}}}""");
        var events = await _CollectUntilTurnCompletedAsync(driver);
        Assert.Contains(events.OfType<PluginBackgroundTasksChanged>(), e => e.Tasks.Any(t => t.RunId == "child-run"));
        var childText = Assert.Single(events.OfType<PluginAssistantTextDelta>(), e => e.SessionId == "child");
        Assert.Equal("CHILD_OK", childText.Text);
        Assert.Equal("child", childText.ParentToolUseId);
        Assert.Equal("PARENT_OK", Assert.Single(events.OfType<PluginTurnCompleted>()).Result);
        Assert.Contains(events.OfType<PluginToolUseRequested>(), e => e.SessionId == "child" && e.ToolUseId == "wait");
        Assert.Contains(events.OfType<PluginBackgroundTasksChanged>(), e => e.Tasks.Any(t => t.LastTool == "shell" && t.Tokens == 12));
        Assert.Empty(events.OfType<PluginBackgroundTasksChanged>().Last().Tasks);
        Assert.Equal("completed", Assert.Single(events.OfType<PluginBackgroundTasksChanged>().Last().Children).State);
        Assert.Equal(72000, Assert.Single(events.OfType<PluginBackgroundTasksChanged>().Last().Children).DurationMilliseconds);
        await fake.PushStdoutAsync("""{"method":"item/started","params":{"threadId":"parent","turnId":"resume","item":{"type":"subAgentActivity","id":"resume","kind":"started","agentThreadId":"child","agentPath":"/root/tiny"}}}""");
        var resumed = await _NextEventOfTypeAsync<PluginBackgroundTasksChanged>(driver);
        Assert.Equal(initial.Tasks[0].TaskId, Assert.Single(resumed.Tasks).TaskId);
        Assert.Single(resumed.Children);
        Assert.Null(resumed.Children[0].RunId);
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"child","turn":{"id":"child-resumed-run"}}}""");
        PluginBackgroundTasksChanged resumedTurn = await _NextEventOfTypeAsync<PluginBackgroundTasksChanged>(driver);
        Assert.Equal("child-resumed-run", Assert.Single(resumedTurn.Tasks).RunId);
        Assert.StartsWith("Not available", (await driver.ReadChildTranscriptAsync("foreign", "r", null)).Status);
        Task<PluginChildTranscriptPage> history = driver.ReadChildTranscriptAsync("child", resumedTurn.Children[0].RunId, null);
        JsonElement read = await _RespondAsync(fake, "thread/read", """{"thread":{"id":"child"}}""");
        Assert.Equal("child", read.GetProperty("params").GetProperty("threadId").GetString());
        await _RespondAsync(fake, "thread/items/list", """{"data":[{"turnId":"child-run","item":{"type":"agentMessage","id":"msg","text":"CHILD_HISTORY"}}],"nextCursor":"next"}""");
        PluginChildTranscriptPage page = await history;
        Assert.Equal("CHILD_HISTORY", Assert.Single(page.Entries).Text);
        Assert.Equal("next", page.Cursor);
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"parent","turn":{"status":"interrupted"}}}""");
        Assert.Empty((await _NextEventOfTypeAsync<PluginBackgroundTasksChanged>(driver)).Tasks);
        var headless = CodexJsonlEventMapper.ParseLine("""{"type":"item.started","item":{"id":"item_1","type":"collab_tool_call","tool":"wait","receiver_thread_ids":[],"agents_states":{},"status":"in_progress"}}""", "parent");
        Assert.Equal("wait", Assert.IsType<PluginToolUseRequested>(Assert.Single(headless.Events)).ToolName);
        var completed = CodexJsonlEventMapper.ParseLine("""{"type":"item.completed","item":{"id":"item_1","type":"collab_tool_call","tool":"wait","agents_states":{},"status":"completed"}}""", "parent");
        Assert.IsType<PluginToolResult>(Assert.Single(completed.Events));
    }

    private static async Task _AssertPerSessionSandboxAndModelOptionsAsync()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");

        // _DefaultConfig has sandbox "read-only"; the dialog's per-session choice must win.
        var options = new Dictionary<string, string> { ["sandbox"] = "workspace-write", ["model"] = "o3" };
        var startTask = driver.StartAsync(null, "/work", resumeSessionId: null, options, mcpServers: null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        var threadStart = await _RespondAsync(fake, "thread/start", """{"threadId":"thread-1"}""");
        await startTask;

        Assert.Equal("workspace-write", threadStart.GetProperty("params").GetProperty("sandbox").GetString());
        Assert.Equal("o3", threadStart.GetProperty("params").GetProperty("model").GetString());
    }

    // AC-1101: a spawned session's very first turn must already carry the profile's effort/approval choice — there
    // is no live-panel switch before it, so unlike sandbox/model (which ride thread/start), these have to be picked
    // up from the start options and re-asserted on the first turn/start.
    [Fact]
    public async Task Start_UsesThePerSessionEffortAndApprovalOptions_OnTheFirstTurn()
    {
        await _AssertPerSessionSandboxAndModelOptionsAsync();
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");

        var options = new Dictionary<string, string> { ["effort"] = "high", ["approvalPolicy"] = "never", ["sandbox"] = "workspace-write" };
        var startTask = driver.StartAsync(null, "/work", resumeSessionId: null, options, mcpServers: null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        await _RespondAsync(fake, "thread/start", """{"threadId":"thread-1"}""");
        await startTask;

        await driver.SendUserMessageAsync("go", [new PluginImageAttachment("image/png", "aGk=")], CancellationToken.None);

        var turn = await _WaitForRequestAsync(fake, "turn/start");
        var image = turn.GetProperty("params").GetProperty("input")[1];
        Assert.Equal("image", image.GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64,aGk=", image.GetProperty("url").GetString());
        Assert.Equal("high", turn.GetProperty("params").GetProperty("effort").GetString());
        Assert.Equal("never", turn.GetProperty("params").GetProperty("approvalPolicy").GetString());
        // The launch sandbox is re-asserted on every turn as its policy object (like the model), so a turn the
        // operator never touched still runs under the sandbox the session launched with.
        Assert.Equal("workspaceWrite", turn.GetProperty("params").GetProperty("sandboxPolicy").GetProperty("type").GetString());
    }

    // AC-1102: an absent `sandbox` is what reaches `CodexSandbox.ForCeiling` and lets a delegated task write
    // (AC-100/AC-112) — unreachable while the profile editor wrote "read-only" over it, so this is the guard that
    // catches that mapping falling silent again. An explicitly stored choice still wins over the ceiling.
    [Theory]
    [InlineData("default", "read-only")]
    [InlineData("plan", "read-only")]
    [InlineData("acceptEdits", "workspace-write")]
    [InlineData("bypassPermissions", "workspace-write")]
    public async Task Start_DerivesTheSandboxFromThePermissionCeiling_OnlyWhenTheProfileStoredNone(string permissionMode, string expectedWhenAbsent)
    {
        var absent = await _SandboxOnThreadStartAsync(new Dictionary<string, string>
        {
            [WellKnownPluginSessionOptions.PermissionMode] = permissionMode,
        });
        var stored = await _SandboxOnThreadStartAsync(new Dictionary<string, string>
        {
            ["sandbox"] = "read-only",
            [WellKnownPluginSessionOptions.PermissionMode] = permissionMode,
        });

        Assert.Equal(expectedWhenAbsent, absent);
        Assert.Equal("read-only", stored);
    }

    private static async Task<string?> _SandboxOnThreadStartAsync(IReadOnlyDictionary<string, string> options)
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");

        var startTask = driver.StartAsync(null, "/work", resumeSessionId: null, options, mcpServers: null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        var threadStart = await _RespondAsync(fake, "thread/start", """{"threadId":"thread-1"}""");
        await startTask;

        return threadStart.GetProperty("params").GetProperty("sandbox").GetString();
    }

    [Fact]
    public async Task Start_PassesTheSessionsMcpServers_AsConfigArgs_WithTheTokenInTheEnvironmentNotTheCommandLine()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");

        const string token = "yt-pat-value";
        PluginMcpServer[] mcpServers =
        [
            new() { Name = "cockpit-orchestrator", Url = "http://127.0.0.1:8765/mcp" },
            new() { Name = "youtrack", Url = "http://127.0.0.1:9000/mcp", BearerToken = token },
        ];

        var startTask = driver.StartAsync(null, "/work", resumeSessionId: null, options: null, mcpServers, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        await _RespondAsync(fake, "thread/start", """{"threadId":"thread-1"}""");
        await startTask;

        // The MCP servers ride -c overrides placed before the subcommand, which stays last.
        Assert.True(SequenceAssert.ContainsInOrder(fake.Arguments ?? [], "-c", """mcp_servers.cockpit-orchestrator={ url = "http://127.0.0.1:8765/mcp", startup_timeout_sec = 60 }"""));
        Assert.Equal("app-server", fake.Arguments!.Last());

        // The bearer token is never on the command line (that would leak it in /proc/<pid>/cmdline) — only its
        // env-var name is, and the token itself reaches the child through the process environment.
        Assert.DoesNotContain(fake.Arguments!, argument => argument.Contains(token));
        Assert.Contains(new KeyValuePair<string, string?>("COCKPIT_MCP_TOKEN_1", token), fake.EnvironmentVariables!);
    }

    [Fact]
    public async Task Start_WithResume_SendsThreadResume_ForThatThreadId()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");

        var startTask = driver.StartAsync(null, "/work", resumeSessionId: "thread-99", options: null, mcpServers: null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        var resume = await _RespondAsync(fake, "thread/resume", """{"threadId":"thread-99"}""");
        await startTask;

        Assert.Equal("thread-99", resume.GetProperty("params").GetProperty("threadId").GetString());
        Assert.Equal("thread-99", driver.SessionId);
    }

    // AC-126: a turn that never streamed a message (pure tool-use, or a failed turn before any text) must report
    // Result:null rather than an empty string — an empty StringBuilder is not an answer to fold in as one.

    // AC-126: the accumulator is per-turn, not per-session — a second turn's Result must be only its own text, not
    // the first turn's answer prepended to it (which turn/started's reset guards against).

    [Fact]
    public async Task Approval_IsSurfaced_AndAnsweredWithTheDecision()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake);

        await driver.SendUserMessageAsync("run ls");
        await _WaitForRequestIdAsync(fake, "turn/start");
        await fake.PushStdoutAsync("""{"id":55,"method":"item/commandExecution/requestApproval","params":{"itemId":"cmd-1","command":"ls -la","threadId":"thread-1","turnId":"turn-1"}}""");

        var permission = await _NextEventOfTypeAsync<PluginPermissionRequested>(driver);
        Assert.Equal("cmd-1", permission.ToolUseId);
        Assert.Equal("shell", permission.ToolName);

        await driver.RespondToPermissionAsync("cmd-1", allow: true);

        var answer = await _WaitForWrittenLineAsync(fake, "\"id\":55");
        using var document = JsonDocument.Parse(answer);
        Assert.Equal("accept", document.RootElement.GetProperty("result").GetProperty("decision").GetString());

        // Deny is answered with decline.
        await fake.PushStdoutAsync("""{"id":57,"method":"item/commandExecution/requestApproval","params":{"itemId":"cmd-2","command":"rm -rf /","threadId":"thread-1","turnId":"turn-1"}}""");
        await _NextEventOfTypeAsync<PluginPermissionRequested>(driver);
        await driver.RespondToPermissionAsync("cmd-2", allow: false);
        using var declined = JsonDocument.Parse(await _WaitForWrittenLineAsync(fake, "\"id\":57"));
        Assert.Equal("decline", declined.RootElement.GetProperty("result").GetProperty("decision").GetString());

        // D4: "allow always" is acceptForSession, so the agent stops asking for the like of it this thread.
        await fake.PushStdoutAsync("""{"id":56,"method":"item/fileChange/requestApproval","params":{"itemId":"edit-1","threadId":"thread-1","turnId":"turn-1"}}""");
        await _NextEventOfTypeAsync<PluginPermissionRequested>(driver);
        await driver.AllowPermissionAlwaysAsync("edit-1");
        using var always = JsonDocument.Parse(await _WaitForWrittenLineAsync(fake, "\"id\":56"));
        Assert.Equal("acceptForSession", always.RootElement.GetProperty("result").GetProperty("decision").GetString());
    }

    // AC-943: the app-server blocks on its own `item/*/requestApproval` request, so an interrupt must decline
    // whatever is still open or the server stays parked past the turn the operator just stopped.
    [Fact]
    public async Task InterruptAsync_WithAPendingApproval_SendsTurnInterrupt_ThenDeclinesIt()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake);

        await driver.SendUserMessageAsync("run ls");
        await _WaitForRequestIdAsync(fake, "turn/start");
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"thread-1","turn":{"id":"turn-1"}}}""");
        // AC-1282: notifications and server requests drain on two independent pumps, so waiting for the approval
        // event alone does not prove turn/started already ran; force it through the notification pump first.
        await fake.PushStdoutAsync("""{"method":"item/agentMessage/delta","params":{"delta":".","itemId":"i1","threadId":"thread-1","turnId":"turn-1"}}""");
        await _NextEventOfTypeAsync<PluginAssistantTextDelta>(driver);
        await fake.PushStdoutAsync("""{"id":55,"method":"item/commandExecution/requestApproval","params":{"itemId":"cmd-1","command":"ls -la","threadId":"thread-1","turnId":"turn-1"}}""");
        await _NextEventOfTypeAsync<PluginPermissionRequested>(driver);

        var interruptTask = driver.InterruptAsync();
        await _RespondAsync(fake, "turn/interrupt", "{}");
        await interruptTask;

        var answer = await _WaitForWrittenLineAsync(fake, "\"id\":55");
        using var document = JsonDocument.Parse(answer);
        Assert.Equal("decline", document.RootElement.GetProperty("result").GetProperty("decision").GetString());

        // Already declined on the wire — a later click must write nothing more.
        var writtenAfterInterrupt = fake.WrittenLines.Count;
        await driver.RespondToPermissionAsync("cmd-1", allow: true);
        Assert.Equal(writtenAfterInterrupt, fake.WrittenLines.Count);
    }

    // AC-126: the operator stopping a turn mid-answer must not throw away the partial answer already streamed —
    // it is what the caller has to show for the interruption, the same as an interrupted OpenAiCompat turn.

    // AC-126: the reasoning trace is a separate wire notification from the visible answer (item/reasoning/*) and
    // must never fold into Result — a caller polling get_task_result would otherwise see Codex's internal
    // deliberation mixed into (or standing in for) its actual answer.

    [Fact]
    public async Task UnmodeledServerRequest_IsAnsweredWithAJsonRpcError_NotAMalformedDecision()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake);

        // item/permissions/requestApproval expects { permissions }, not { decision } — answering with a decision
        // would be a malformed response. The driver must reply with a JSON-RPC error instead (increment 1).
        await fake.PushStdoutAsync("""{"id":88,"method":"item/permissions/requestApproval","params":{"itemId":"p-1","threadId":"thread-1","turnId":"turn-1"}}""");

        var answer = await _WaitForWrittenLineAsync(fake, "\"id\":88");
        using var document = JsonDocument.Parse(answer);
        Assert.True(document.RootElement.TryGetProperty("error", out _));
        Assert.False(document.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task TokenUsageNotification_FillsTheContextPercent_FromTheLastTurnOverTheModelWindow()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake);

        // D7: how full the context window is = the last turn's footprint over the model's window (50k / 200k = 25%).
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"threadId":"thread-1","turnId":"turn-1","tokenUsage":{"last":{"inputTokens":40000,"outputTokens":10000,"cachedInputTokens":0,"reasoningOutputTokens":0,"totalTokens":50000},"total":{"inputTokens":100000,"outputTokens":20000,"cachedInputTokens":0,"reasoningOutputTokens":0,"totalTokens":120000},"modelContextWindow":200000}}}""");

        var status = await _WaitForStatusAsync(driver, current => current.ContextUsedPercent is not null);
        Assert.Equal(25, status.ContextUsedPercent);
    }

    // #1105 C: the driver asks for the account snapshot itself right after the handshake instead of waiting
    // for a turn. Fire-and-forget: _StartAsync below never answers this request, yet the session still starts.

    // A codex build too old to know "account/rateLimits/read" answers with a JSON-RPC error rather than a
    // result; today's behaviour (empty until the first turn) must survive that, not tear the session down.

    [Fact]
    public async Task TurnWithoutItsOwnUsage_DoesNotInheritThePreviousTurnsUsage()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake, resumeSessionId: "thread-1");

        // AC-2429: on resume Codex replays the earlier turn's last request, which this session must not count again.
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"threadId":"thread-1","turnId":"turn-0","tokenUsage":{"last":{"inputTokens":369000,"cachedInputTokens":368000,"cacheWriteInputTokens":0,"outputTokens":500,"reasoningOutputTokens":100,"totalTokens":369500},"total":{"totalTokens":32627740},"modelContextWindow":950000}}}""");

        // A real Codex turn (AC-2405): three requests added up, the third reported twice, cached input counted inside input.
        await driver.SendUserMessageAsync("one");
        await _WaitForRequestIdAsync(fake, "turn/start");
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"thread-1","turn":{"id":"turn-1"}}}""");
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"tokenUsage":{"last":{"inputTokens":371052,"cachedInputTokens":370816,"cacheWriteInputTokens":0,"outputTokens":629,"reasoningOutputTokens":333,"totalTokens":371681},"total":{"totalTokens":32999421},"modelContextWindow":950000}}}""");
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"tokenUsage":{"last":{"inputTokens":372713,"cachedInputTokens":371584,"cacheWriteInputTokens":0,"outputTokens":1947,"reasoningOutputTokens":1737,"totalTokens":374660},"total":{"totalTokens":33374081},"modelContextWindow":950000}}}""");
        const string third = """{"method":"thread/tokenUsage/updated","params":{"tokenUsage":{"last":{"inputTokens":375191,"cachedInputTokens":374528,"cacheWriteInputTokens":0,"outputTokens":250,"reasoningOutputTokens":48,"totalTokens":375441},"total":{"totalTokens":33749522},"modelContextWindow":950000}}}""";
        await fake.PushStdoutAsync(third);
        await fake.PushStdoutAsync(third);
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"thread-1","turn":{"id":"turn-1","status":"completed"}}}""");
        var first = await _CollectUntilTurnCompletedAsync(driver);
        Assert.Equal(new PluginTokenUsage(2028, 2826, 1116928, 0) { CacheReported = true }, Assert.Single(first.OfType<PluginTurnCompleted>()).Usage);

        // Turn 2 reports NO tokenUsage (e.g. an interrupted turn). Its usage must be null — not turn 1's total
        // leaking in, which the accumulating token meter would then double-count.
        await driver.SendUserMessageAsync("two");
        await _WaitForRequestIdAsync(fake, "turn/start");
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"thread-1","turn":{"id":"turn-2"}}}""");
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"thread-1","turn":{"id":"turn-2","status":"completed"}}}""");

        var events = await _CollectUntilTurnCompletedAsync(driver);
        Assert.Null(Assert.Single(events.OfType<PluginTurnCompleted>()).Usage);

        // The app-server dies mid-turn: the usage it already reported still reaches the host, as a failed turn.
        await driver.SendUserMessageAsync("three");
        await _WaitForRequestIdAsync(fake, "turn/start");
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"thread-1","turn":{"id":"turn-3"}}}""");
        await fake.PushStdoutAsync("""{"method":"thread/tokenUsage/updated","params":{"tokenUsage":{"last":{"inputTokens":1000,"cachedInputTokens":800,"cacheWriteInputTokens":0,"outputTokens":50,"totalTokens":1050},"total":{"totalTokens":33750572},"modelContextWindow":950000}}}""");
        fake.CompleteStdout(exitCode: 1);

        var died = Assert.Single((await _CollectUntilTurnCompletedAsync(driver)).OfType<PluginTurnCompleted>());
        Assert.True(died.IsError);
        Assert.Equal(new PluginTokenUsage(200, 50, 800, 0) { CacheReported = true }, died.Usage);
    }

    // AC-1101: a Codex build too old to report `supportedReasoningEfforts`, or a listing the driver could not read
    // at all, must not fall back to a guessed set — better no effort control than one offering values this model
    // might silently ignore.

    [Fact]
    public async Task TurnStart_CarriesTheSandboxPolicyObject_WithItsCamelCaseType_AfterASwitch()
    {
        var fake = new FakeCliSubprocess();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex");
        await _StartAsync(driver, fake, """{"threadId":"thread-1","approvalPolicy":"never","sandbox":{"type":"dangerFullAccess"}}""",
            new Dictionary<string, string> { [CodexAppServerSessionDriver.ApprovalOptionKey] = "never" });
        // AC-2433: the gateway's call_tool follows what Codex reports in force, here a thread that never prompts.
        Assert.True(driver.MayCallWithoutPrompt("mcp__company__company_hello", "{}"));

        // D4 inc2b: the sandbox override rides turn/start as the tagged-union SandboxPolicy object, keyed by its
        // camelCase type — the kebab choice "danger-full-access" becomes { "type": "dangerFullAccess" }.
        // D4 inc2: a switched approval policy rides the same turn/start as a per-turn override, like model/effort.
        await driver.SetLiveOptionAsync("sandbox", "danger-full-access");
        await driver.SetLiveOptionAsync("approvalPolicy", "never");
        await driver.SendUserMessageAsync("go");

        var turn = await _WaitForRequestAsync(fake, "turn/start");
        Assert.Equal("dangerFullAccess", turn.GetProperty("params").GetProperty("sandboxPolicy").GetProperty("type").GetString());
        Assert.Equal("never", turn.GetProperty("params").GetProperty("approvalPolicy").GetString());

        // Codex keeps a turn's override for later turns, so a narrower one closes the fallback again: a launch with
        // `never` is no proof, because a per-tool approval_mode in the Codex config still prompts outside full access.
        await driver.SetLiveOptionAsync("sandbox", "read-only");
        await driver.SendUserMessageAsync("narrower");
        Assert.False(driver.MayCallWithoutPrompt("mcp__company__company_hello", "{}"));
    }

    // AC-1852: Codex drops an MCP server that fails to start and says nothing in the thread; the app-server reports it
    // as a startup status. A passed server that failed is named (by its display name) once in the log and in the session;
    // a server that came up, or one Codex has from its own config.toml, is not.
    [Fact]
    public async Task McpServerThatFailsToStart_IsReportedByItsOwnName_InTheSessionAndTheLog()
    {
        var fake = new FakeCliSubprocess();
        var logger = new CapturingLogger();
        await using var driver = new CodexAppServerSessionDriver(() => fake, _DefaultConfig(), "codex", logger: logger);

        PluginMcpServer[] mcpServers =
        [
            new() { Name = "YouTrack: Personal", Url = "http://127.0.0.1:9000/mcp" },
            new() { Name = "depot", Url = "http://127.0.0.1:9001/mcp" },
        ];
        var startTask = driver.StartAsync(null, "/work", resumeSessionId: null, options: null, mcpServers, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        await _RespondAsync(fake, "thread/start", """{"threadId":"thread-1"}""");
        await startTask;

        await fake.PushStdoutAsync("""{"method":"mcpServer/startupStatus/updated","params":{"name":"depot","status":"ready","error":null}}""");
        await fake.PushStdoutAsync("""{"method":"mcpServer/startupStatus/updated","params":{"name":"from_config_toml","status":"failed","error":"not ours"}}""");
        await fake.PushStdoutAsync("""{"method":"mcpServer/startupStatus/updated","params":{"name":"YouTrack__Personal","status":"failed","error":"timed out after 60 seconds"}}""");

        var error = await _NextEventOfTypeAsync<PluginSessionError>(driver);
        Assert.Contains("'YouTrack: Personal'", error.Message);
        Assert.Contains("timed out after 60 seconds", error.Message);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("YouTrack: Personal", warning);
        Assert.Contains("thread-1", warning);

        // Category D: the app-server contract marks reconnect notices with willRetry, not with message text.
        await fake.PushStdoutAsync("""{"method":"turn/started","params":{"threadId":"thread-1","turn":{"id":"turn-1"}}}""");
        await fake.PushStdoutAsync("""{"method":"error","params":{"error":{"message":"Reconnecting... 2/5"},"willRetry":true,"threadId":"thread-1","turnId":"turn-1"}}""");
        await fake.PushStdoutAsync("""{"method":"item/agentMessage/delta","params":{"threadId":"thread-1","delta":"recovered"}}""");
        await fake.PushStdoutAsync("""{"method":"turn/completed","params":{"threadId":"thread-1","turn":{"status":"completed"}}}""");

        var events = await _CollectUntilTurnCompletedAsync(driver);
        Assert.DoesNotContain(events, evt => evt is PluginSessionError);
        Assert.False(Assert.Single(events.OfType<PluginTurnCompleted>()).IsError);

        await fake.PushStdoutAsync("""{"method":"error","params":{"error":{"message":"authentication failed"},"willRetry":false,"threadId":"thread-1","turnId":"turn-2"}}""");
        var terminal = await _NextEventOfTypeAsync<PluginSessionError>(driver);
        Assert.Equal("authentication failed", terminal.Message);
    }

    // --- helpers -----------------------------------------------------------------------------------------

    private static async Task<PluginSessionStatus> _WaitForStatusAsync(CodexAppServerSessionDriver driver, Func<PluginSessionStatus, bool> predicate)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (driver.Status is { } status && predicate(status))
            {
                return status;
            }

            await Task.Delay(10);
        }

        throw new InvalidOperationException("The driver did not reach the expected status.");
    }

    private static async Task _StartAsync(CodexAppServerSessionDriver driver, FakeCliSubprocess fake, string threadReply = """{"threadId":"thread-1"}""", IReadOnlyDictionary<string, string>? options = null, string? resumeSessionId = null)
    {
        var startTask = driver.StartAsync(null, Path.GetTempPath(), resumeSessionId, options, mcpServers: null, CancellationToken.None);
        await _RespondAsync(fake, "initialize", "{}");
        // The driver lists the live-control models on the same connection right after the handshake (#45 D4); an
        // empty listing keeps the start moving without asserting on the models here.
        await _RespondAsync(fake, "model/list", """{"data":[]}""");
        await _RespondAsync(fake, resumeSessionId is null ? "thread/start" : "thread/resume", threadReply);
        await startTask;
    }

    private static async Task<JsonElement> _RespondAsync(FakeCliSubprocess fake, string method, string resultJson)
    {
        var request = await _WaitForRequestAsync(fake, method);
        var id = request.GetProperty("id").GetInt64();
        await fake.PushStdoutAsync($$$"""{"id":{{{id}}},"result":{{{resultJson}}}}""");
        return request;
    }

    private static async Task<JsonElement> _WaitForRequestAsync(FakeCliSubprocess fake, string method)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var line = fake.WrittenLines.LastOrDefault(written => written.Contains($"\"method\":\"{method}\""));
            if (line is not null)
            {
                return JsonDocument.Parse(line).RootElement;
            }

            await Task.Delay(10);
        }

        throw new InvalidOperationException($"No request for method '{method}' was written.");
    }

    private static Task _WaitForRequestIdAsync(FakeCliSubprocess fake, string method) => _WaitForRequestAsync(fake, method);

    private static async Task<string> _WaitForWrittenLineAsync(FakeCliSubprocess fake, string contains)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var line = fake.WrittenLines.LastOrDefault(written => written.Contains(contains));
            if (line is not null)
            {
                return line;
            }

            await Task.Delay(10);
        }

        throw new InvalidOperationException($"No written line containing '{contains}'.");
    }

    private static async Task<PluginSessionEvent> _NextEventAsync(CodexAppServerSessionDriver driver)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var evt in driver.Events.WithCancellation(timeout.Token))
        {
            return evt;
        }

        throw new InvalidOperationException("No event was produced.");
    }

    private static async Task<T> _NextEventOfTypeAsync<T>(CodexAppServerSessionDriver driver) where T : PluginSessionEvent
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var evt in driver.Events.WithCancellation(timeout.Token))
        {
            if (evt is T typed)
            {
                return typed;
            }
        }

        throw new InvalidOperationException($"No {typeof(T).Name} event was produced.");
    }

    private static async Task<List<PluginSessionEvent>> _CollectUntilTurnCompletedAsync(CodexAppServerSessionDriver driver)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = new List<PluginSessionEvent>();
        await foreach (var evt in driver.Events.WithCancellation(timeout.Token))
        {
            events.Add(evt);
            if (evt is PluginTurnCompleted)
            {
                break;
            }
        }

        return events;
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
