using System.Text.Json;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugin.ClaudeProvider.Tests;

// `ClaudeTranscriptReader` (#39, weg A): locates the session's live JSONL transcript as the
// new `configDir/projects/*/*.jsonl` file that appears after launch (not matched by a forced session id —
// undocumented for interactive sessions), waiting for it if the launch has not written it yet, tails it from
// its current end so history is never replayed, and buffers a partial line across polls so a write caught
// mid-line never surfaces as a corrupt/truncated read. Ported from the host's former in-tree reader test; the
// only difference is the reader is keyed by the plugin's own config JSON rather than a host-supplied path.
public class ClaudeTranscriptReaderTests : IDisposable
{
    private async Task _AssertTtyChildrenUseOwnedMetadataAsync()
    {
        string cwd = Path.Combine(_configDir, "work");
        string project = System.Text.RegularExpressions.Regex.Replace(Path.GetFullPath(cwd), "[^a-zA-Z0-9]", "-");
        string folder = Directory.CreateDirectory(Path.Combine(_configDir, "projects", project)).FullName;
        string parent = Path.Combine(folder, "owner.jsonl");
        File.WriteAllText(parent, "{}\n");
        string children = Directory.CreateDirectory(Path.Combine(folder, "owner", "subagents")).FullName;
        string child = Path.Combine(children, "agent-child.jsonl");
        File.WriteAllText(child, """{"uuid":"one","agentId":"child","sessionId":"owner","isSidechain":true,"type":"assistant","message":{"content":[{"type":"text","text":"owned"}]}}""" + "\n");
        File.WriteAllText(Path.Combine(children, "agent-child.meta.json"), """{"agentType":"Explore","toolUseId":"tool-1","finished":true}""");
        string status = Path.Combine(_configDir, "status.json");
        File.WriteAllText(status, JsonSerializer.Serialize(new { session_id = "owner", transcript_path = parent, cwd }));
        File.WriteAllText(status + ".children.json", JsonSerializer.Serialize(new { session_id = "owner", entries = new[] { new { agent_id = "child", revision = "r1", started_at_ms = 1000, stopped_at_ms = 3000 } } }));
        IPluginTranscriptReader reader = new ClaudeTranscriptReader();
        PluginBackgroundTask entry = Assert.Single(await reader.ReadChildrenAsync(ConfigJson, status));
        Assert.Equal("Explore", entry.AgentType);
        Assert.Equal("completed", entry.State);
        Assert.Equal(2000, entry.DurationMilliseconds);
        PluginChildTranscriptPage page = await reader.ReadChildTranscriptAsync(ConfigJson, status, "child", entry.SourceRevision, null);
        Assert.Equal("owned", Assert.Single(page.Entries).Text);
        Assert.StartsWith("Not available", (await reader.ReadChildTranscriptAsync(ConfigJson, status, "child", "stale", null)).Status);
        File.Delete(status + ".children.json");
        PluginBackgroundTask recovered = Assert.Single(await new ClaudeTranscriptReader().ReadChildrenAsync(ConfigJson, status));
        Assert.Equal("completed", recovered.State);
        Assert.Null(recovered.DurationMilliseconds);
        Assert.NotEqual(entry.SourceRevision, recovered.SourceRevision);
        Assert.Equal("owned", Assert.Single((await reader.ReadChildTranscriptAsync(ConfigJson, status, "child", recovered.SourceRevision, null)).Entries).Text);
        File.WriteAllText(child, File.ReadAllText(child).Replace("\"sessionId\":\"owner\"", "\"sessionId\":\"foreign\""));
        Assert.Empty(await reader.ReadChildrenAsync(ConfigJson, status));
    }

    [Fact]
    public async Task ChildHistory_PagesCompleteRecords_ResetsTruncation_AndRejectsForeignSources()
    {
        string cwd = Path.Combine(_configDir, "work");
        string project = System.Text.RegularExpressions.Regex.Replace(Path.GetFullPath(cwd), "[^a-zA-Z0-9]", "-");
        string directory = Directory.CreateDirectory(Path.Combine(_configDir, "projects", project, "owner", "subagents")).FullName;
        string path = Path.Combine(directory, "agent-child.jsonl");
        const string line = """{"uuid":"one","agentId":"child","type":"assistant","message":{"content":[{"type":"text","text":"child answer"}]}}""";
        File.WriteAllText(path, line[..40]);
        PluginChildTranscriptPage partial = ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", null, default);
        Assert.Empty(partial.Entries);
        File.AppendAllText(path, line[40..] + "\n");
        PluginChildTranscriptPage complete = ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", partial.Cursor, default);
        Assert.Equal("child answer", Assert.Single(complete.Entries).Text);
        PluginChildTranscriptPage replay = ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", partial.Cursor, default);
        Assert.Equal(complete.Entries[0].Id, replay.Entries[0].Id);
        Assert.Empty(ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", complete.Cursor, default).Entries);
        File.WriteAllText(path, line.Replace("child answer", "new") + "\n");
        PluginChildTranscriptPage rotated = ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", complete.Cursor, default);
        Assert.True(rotated.Reset);
        Assert.Equal("new", Assert.Single(rotated.Entries).Text);
        Assert.StartsWith("Not available", ClaudeChildTranscript.Read(_configDir, cwd, "other-owner", "child", null, default).Status);
        File.WriteAllText(path, line.Replace("\"agentId\":\"child\"", "\"agentId\":\"foreign\"") + "\n");
        Assert.Empty(ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", null, default).Entries);
        File.WriteAllText(path, string.Concat(Enumerable.Repeat(line.Replace("child answer", new string('x', 10000)) + "\n", 600)));
        PluginChildTranscriptPage bounded = ClaudeChildTranscript.Read(_configDir, cwd, "owner", "child", null, default);
        Assert.Equal(64, bounded.Entries.Count);
        Assert.NotNull(bounded.Cursor);
        await _AssertTtyChildrenUseOwnedMetadataAsync();
    }

    private readonly string _configDir = Directory.CreateTempSubdirectory("cockpit-transcript-reader-tests-").FullName;

    // The reader resolves its state directory from the plugin's opaque config JSON, so pin the temp dir there.
    private string ConfigJson => JsonSerializer.Serialize(new ClaudeProviderConfig(ConfigDir: _configDir), ClaudeProviderConfig.JsonOptions);

    // No transcript from a prior session exists, so the one the test writes is always the "new" one.
    private static readonly IReadOnlySet<string> NoBaseline = new HashSet<string>();

    // AC-276 replaced the sub-agent mtime window with the count the CLI states on each turn_duration line. The two
    // tests these replace drove <id>/subagents/agent-*.jsonl file timestamps; that directory is no longer read.
    private const string EndTurnLine = """{"type":"assistant","message":{"role":"assistant","stop_reason":"end_turn"}}""";

    private static string TurnDurationLine(int? pendingSubAgents) => pendingSubAgents is { } count
        ? $$"""{"type":"system","subtype":"turn_duration","durationMs":1200,"pendingBackgroundAgentCount":{{count}}}"""
        : """{"type":"system","subtype":"turn_duration","durationMs":1200}""";

    [Fact]
    public async Task ReadActivityAsync_KeepsTheReportedCount_ForLaterTurnsInTheSameRun()
    {
        // Caught by mutation testing: asserting only on the turn_duration line itself passes even when the count is
        // never stored, because that line sets the activity directly. What actually has to hold is that the count
        // *persists* — the CLI states it once per turn, and every later turn ending has to keep reading as
        // background work until a turn_duration says otherwise. This drives a second end_turn with no turn_duration
        // of its own, so only the remembered count can produce the right answer.
        var transcriptPath = _CreateEmptyTranscriptFile();
        var reader = new ClaudeTranscriptReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var readings = new List<PluginSessionActivity>();
        var consumeTask = Task.Run(async () =>
        {
            await foreach (var reading in reader.ReadActivityAsync(ConfigJson, NoBaseline, cts.Token))
            {
                if (reading.RawLine is null || reading.Activity == PluginSessionActivity.None)
                {
                    continue;
                }

                readings.Add(reading.Activity);
                if (readings.Count == 3)
                {
                    break;
                }
            }
        });

        await Task.Delay(500);
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");          // 1: TurnComplete
        await File.AppendAllTextAsync(transcriptPath, TurnDurationLine(2) + "\n");  // 2: corrected to background
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");          // 3: still background

        await consumeTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(
            [PluginSessionActivity.TurnComplete, PluginSessionActivity.BackgroundBusy, PluginSessionActivity.BackgroundBusy],
            readings);
    }

    [Fact]
    public async Task ReadActivityAsync_WhenTheNextTurnReportsNoPendingSubAgents_LeavesBackgroundBusy()
    {
        // The other half: the count is restated every turn, so a session that was background work returns to its
        // own state once the CLI stops reporting pending agents. The field is absent (not zero) when none are
        // pending — measured across 232 transcripts, no turn_duration line ever carries the value 0 — so an absent
        // field has to read as "none left", not as "no information".
        var transcriptPath = _CreateEmptyTranscriptFile();
        var reader = new ClaudeTranscriptReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sawBackground = false;
        PluginSessionActivity? afterAgentsFinished = null;
        var consumeTask = Task.Run(async () =>
        {
            await foreach (var reading in reader.ReadActivityAsync(ConfigJson, NoBaseline, cts.Token))
            {
                if (reading.Activity == PluginSessionActivity.BackgroundBusy)
                {
                    sawBackground = true;
                }
                else if (sawBackground && reading.Activity != PluginSessionActivity.None)
                {
                    afterAgentsFinished = reading.Activity;
                    break;
                }
            }
        });

        await Task.Delay(500);
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");
        await File.AppendAllTextAsync(transcriptPath, TurnDurationLine(1) + "\n");
        await _WaitUntilAsync(() => sawBackground);

        // A later turn ends with nothing pending — the field is simply absent.
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");
        await File.AppendAllTextAsync(transcriptPath, TurnDurationLine(null) + "\n");

        await consumeTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PluginSessionActivity.TurnComplete, afterAgentsFinished);
    }

    [Fact]
    public async Task ReadActivityAsync_CountsABackgroundShell_WithoutHoldingTheStatus()
    {
        // The regression this guards is the fix's own worst failure mode: a backgrounded shell can be a dev server
        // or a tail -f that never ends. It must be *counted* (so the host can withhold the "session finished"
        // notification) while the status still reaches TurnComplete — anything else pins such a session on
        // "working" for as long as the server runs, which is worse than the premature Done this ticket is about.
        var transcriptPath = _CreateEmptyTranscriptFile();
        var reader = new ClaudeTranscriptReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        PluginTranscriptActivity? atTurnEnd = null;
        var consumeTask = Task.Run(async () =>
        {
            await foreach (var reading in reader.ReadActivityAsync(ConfigJson, NoBaseline, cts.Token))
            {
                if (reading.Activity == PluginSessionActivity.TurnComplete)
                {
                    atTurnEnd = reading;
                    break;
                }
            }
        });

        await Task.Delay(500);
        await File.AppendAllTextAsync(
            transcriptPath,
            """{"type":"assistant","message":{"role":"assistant","stop_reason":"tool_use","content":[{"type":"tool_use","id":"toolu_shell1","name":"Bash","input":{"command":"npm run dev","run_in_background":true}}]}}"""
                + "\n");
        // The turn ends with no sub-agents pending — a never-ending shell must not stand in the way of that.
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");

        await consumeTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(atTurnEnd);
        Assert.Equal(PluginSessionActivity.TurnComplete, atTurnEnd!.Activity);
        Assert.Equal(1, atTurnEnd.OutstandingShells);
    }

    [Fact]
    public async Task ReadActivityAsync_WhenAShellsNotificationArrives_StopsCountingIt()
    {
        // The shell ledger's end signal: the CLI queues a <task-notification> block naming the same tool_use id
        // that started it. Without this the count would only ever grow, and a session that had run one background
        // command would never be announced as finished again.
        var transcriptPath = _CreateEmptyTranscriptFile();
        var reader = new ClaudeTranscriptReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sawShell = false;
        int? afterNotification = null;
        var consumeTask = Task.Run(async () =>
        {
            await foreach (var reading in reader.ReadActivityAsync(ConfigJson, NoBaseline, cts.Token))
            {
                if (reading.OutstandingShells > 0)
                {
                    sawShell = true;
                }
                else if (sawShell)
                {
                    afterNotification = reading.OutstandingShells;
                    break;
                }
            }
        });

        await Task.Delay(500);
        await File.AppendAllTextAsync(
            transcriptPath,
            """{"type":"assistant","message":{"role":"assistant","stop_reason":"tool_use","content":[{"type":"tool_use","id":"toolu_shell1","name":"Bash","input":{"command":"sleep 90","run_in_background":true}}]}}"""
                + "\n");
        await _WaitUntilAsync(() => sawShell);

        await File.AppendAllTextAsync(
            transcriptPath,
            """{"type":"queue-operation","operation":"enqueue","content":"<task-notification>\n<task-id>b5ddh99hr</task-id>\n<tool-use-id>toolu_shell1</tool-use-id>\n<status>completed</status>\n</task-notification>"}"""
                + "\n");
        await File.AppendAllTextAsync(transcriptPath, EndTurnLine + "\n");

        await consumeTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, afterNotification);
    }

    [Fact]
    public async Task ReadActivityAsync_RepeatedLineForTheSameApiResponse_CountsUsageAndTurnOnlyOnce()
    {
        // The bug this guards: the CLI can write more than one transcript line for the same assistant API
        // response (progressive content-block saves) — each repeat carries the identical message.id, stop_reason
        // and usage as the first. Summing every line rather than every distinct response inflated real transcripts
        // 2-2.8x (an AC-481-shaped bug: a figure that is really "per API response" treated as "per line").
        var transcriptPath = _CreateEmptyTranscriptFile();
        var reader = new ClaudeTranscriptReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var usageReadings = new List<PluginTokenUsage>();
        var turnCompletions = 0;
        var linesSeen = 0;
        var consumeTask = Task.Run(async () =>
        {
            await foreach (var reading in reader.ReadActivityAsync(ConfigJson, NoBaseline, cts.Token))
            {
                if (reading.Usage is { } seen)
                {
                    usageReadings.Add(seen);
                }

                if (reading.Activity == PluginSessionActivity.TurnComplete)
                {
                    turnCompletions++;
                }

                if (reading.RawLine is not null && ++linesSeen == 3)
                {
                    break;
                }
            }
        });

        await Task.Delay(500);
        // Same message.id, same usage, same stop_reason — a thinking block then a text block of the one response.
        const string repeatedLine =
            """{"type":"assistant","message":{"id":"msg_01","role":"assistant","stop_reason":"end_turn","usage":{"input_tokens":10,"output_tokens":20,"cache_read_input_tokens":0,"cache_creation_input_tokens":17761,"cache_creation":{"ephemeral_1h_input_tokens":17761,"ephemeral_5m_input_tokens":0}}}}""";
        const string legacyLine =
            """{"type":"assistant","message":{"id":"msg_02","role":"assistant","stop_reason":"tool_use","usage":{"input_tokens":5,"output_tokens":2,"cache_creation_input_tokens":8}}}""";
        await File.AppendAllTextAsync(transcriptPath, repeatedLine + "\n" + repeatedLine + "\n" + legacyLine + "\n");

        await consumeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Collection(usageReadings,
            reading => Assert.Equal(new PluginTokenUsage(10, 20, 0, 17761)
            {
                CacheCreation5mInputTokens = 0,
                CacheCreation1hInputTokens = 17761,
            }, reading),
            reading => Assert.Equal(new PluginTokenUsage(5, 2, 0, 8), reading));
        Assert.Equal(1, turnCompletions);
    }

    private static async Task _WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }

    private string _CreateEmptyTranscriptFile()
    {
        var projectDir = Path.Combine(_configDir, "projects", "some-cwd-hash");
        Directory.CreateDirectory(projectDir);
        var transcriptPath = Path.Combine(projectDir, $"{Guid.NewGuid()}.jsonl");
        File.WriteAllText(transcriptPath, string.Empty);
        return transcriptPath;
    }

    public void Dispose() => Directory.Delete(_configDir, recursive: true);
}
