// Tests of Live Agent Activity: the JSONL events -> ActivityEvent parser (ExecEvents), the redaction and the limits (ActivityText,
// ActivityLog) and the Execution History. No Codex, no network, no files. Run: dotnet run --project tests/unit/AgentActivity.Tests
using System.Text.Json;

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

// Feeds JSON lines to the real parser and returns what it reported (events keyed by id, in the order of first appearance)
(List<ActivityEvent> Events, ExecEvents Parser, List<ToolActivity> Tools, List<TokenUsage> Usage) Parse(params string[] lines)
{
    var log = new ActivityLog();
    var tools = new List<ToolActivity>();
    var usage = new List<TokenUsage>();
    var parser = new ExecEvents(tools.Add, usage.Add, log.Apply);
    foreach (var line in lines) parser.OnLine(line);
    return (log.Snapshot(), parser, tools, usage);
}
string J(object o) => JsonSerializer.Serialize(o);
string Item(string type, object item, string kind = "item.completed") =>
    J(new Dictionary<string, object> { ["type"] = kind, ["item"] = item });

var T = "11111111-2222-3333-4444-555555555555";

Console.WriteLine("1. every kind of event is reported as observed");
{
    var (events, parser, _, usage) = Parse(
        J(new { type = "thread.started", thread_id = T }),
        J(new { type = "turn.started" }),
        Item("reasoning", new { id = "r1", type = "reasoning", text = "SECRET-REASONING-000" }, "item.started"),
        Item("reasoning", new { id = "r1", type = "reasoning", text = "SECRET-REASONING-000" }),
        Item("command_execution", new { id = "c1", type = "command_execution", command = "dotnet test", status = "in_progress" }, "item.started"),
        Item("command_execution", new { id = "c1", type = "command_execution", command = "dotnet test", aggregated_output = "SECRET-CMDOUT-222", exit_code = 0, status = "completed" }),
        Item("file_change", new { id = "f1", type = "file_change", changes = new[] { new { path = "src/a.cs", kind = "update" }, new { path = "b.txt", kind = "add" } }, status = "completed" }),
        Item("agent_message", new { id = "m1", type = "agent_message", text = "I changed two files." }),
        Item("web_search", new { id = "w1", type = "web_search", query = "dotnet 10 release notes" }),
        Item("todo_list", new { id = "p1", type = "todo_list", items = new[] { new { text = "design", completed = true }, new { text = "build", completed = false } } }, "item.updated"),
        Item("mcp_tool_call", new { id = "t1", type = "mcp_tool_call", server = "files", tool = "read", arguments = new { token = "SECRET-ARG-123" }, status = "in_progress" }, "item.started"),
        Item("mcp_tool_call", new { id = "t1", type = "mcp_tool_call", server = "files", tool = "read", result = new { content = "SECRET-RESULT-456" }, status = "completed" }),
        J(new { type = "turn.completed", usage = new { input_tokens = 100, cached_input_tokens = 40, output_tokens = 7 } }));
    ActivityEvent? Get(string id) => events.FirstOrDefault(e => e.Id == id);
    Check(Get("session") is { Kind: ActivityKind.Session, Text: "Session 11111111" }, "session: the first 8 characters of the session id");
    Check(Get("turn-1") is { Kind: ActivityKind.Turn, Status: ActivityStatus.Completed, Detail: "input 100 · cached 40 · output 7" }, "turn: started, then completed with the reported tokens (one event, updated)");
    Check(Get("r1") is { Kind: ActivityKind.Reasoning, Text: "Reasoning", Status: ActivityStatus.Completed }, "reasoning: only the fact, with no text");
    Check(Get("c1") is { Kind: ActivityKind.Command, Text: "dotnet test", Status: ActivityStatus.Completed, Detail: null }, "command: the command line, completed in place (one event)");
    Check(Get("c1")!.Duration is not null, "... with its duration (started -> completed)");
    Check(Get("c1")!.ExitCode == 0, "... and its exit code (0)");
    Check(Parse(Item("command_execution", new { id = "c9", type = "command_execution", command = "npm test", status = "in_progress" }, "item.started")).Events[0].ExitCode is null, "a command still running has no exit code");
    Check(Get("f1") is { Kind: ActivityKind.FileChange, Text: "update src/a.cs · add b.txt" }, "file change: kind and path of every change");
    Check(Get("m1") is { Kind: ActivityKind.Message, Text: "I changed two files." }, "agent message: its text");
    Check(Get("w1") is { Kind: ActivityKind.Search, Text: "dotnet 10 release notes" }, "web search: the query");
    Check(Get("p1") is { Kind: ActivityKind.Plan, Text: "Plan: 1 of 2 steps done", Detail: "✓ design · build" }, "plan: how many steps are done, and the steps");
    Check(Get("t1") is { Kind: ActivityKind.Tool, Text: "files.read", Status: ActivityStatus.Completed }, "MCP tool: server.tool and status only");
    Check(events.Count == 9, "nothing else was made up: exactly these 9 events");
    var all = JsonSerializer.Serialize(events);
    Check(!all.Contains("SECRET"), "the reasoning text, the command OUTPUT and the tool arguments / results are never read");
    Check(parser.FinalMessage == "I changed two files." && parser.ThreadId == T && usage.Count == 1 && usage[0].InputTokens == 100, "the existing results are unchanged: final message, session id, usage");
}

Console.WriteLine("2. the existing MCP tool monitoring is unchanged");
{
    var (_, _, tools, _) = Parse(
        Item("mcp_tool_call", new { id = "t1", type = "mcp_tool_call", server = "files", tool = "read", status = "in_progress" }, "item.started"),
        Item("mcp_tool_call", new { id = "t1", type = "mcp_tool_call", server = "files", tool = "read", error = new { message = "boom" }, status = "failed" }));
    Check(tools.Count == 2 && tools[0].Status == ToolStatus.Running && tools[1].Status == ToolStatus.Failed && tools[1].Server == "files" && tools[1].Tool == "read" && tools[1].Duration is not null,
          "onTool still receives (id, server, tool, status, duration) for every update");
    var onlyTool = new ExecEvents(a => { }, null, null);   // without an activity listener nothing changes
    onlyTool.OnLine(Item("agent_message", new { id = "m", type = "agent_message", text = "done" }));
    Check(onlyTool.FinalMessage == "done", "without an activity listener the parser behaves as before");
}

Console.WriteLine("3. failures and edge cases");
{
    var (events, parser, _, _) = Parse(
        Item("command_execution", new { id = "c1", type = "command_execution", command = "make", status = "in_progress" }, "item.started"),
        Item("command_execution", new { id = "c1", type = "command_execution", command = "make", exit_code = 2, status = "completed" }),
        J(new { type = "error", message = "stream failed" }),
        J(new { type = "turn.failed", error = new { message = "stream failed" } }),
        "this line is not JSON and is ignored",
        Item("something_new", new { id = "x1", type = "something_new", payload = "SECRET-PAYLOAD" }),
        Item("file_change", new { id = "f2", type = "file_change", changes = new[] { new { path = "1", kind = "add" }, new { path = "2", kind = "add" }, new { path = "3", kind = "add" }, new { path = "4", kind = "add" }, new { path = "5", kind = "add" }, new { path = "6", kind = "add" } } }));
    Check(events.First(e => e.Id == "c1") is { Status: ActivityStatus.Failed, Detail: "exit code 2" }, "a command that exits with a non-zero code is Failed, with the code");
    Check(events.First(e => e.Id == "c1").ExitCode == 2, "the exit code itself is kept on the event (observed evidence for the agent contracts)");
    Check(events.Count(e => e.Kind == ActivityKind.Error) == 1 && parser.Errors.Count == 2, "the same error reported twice (error + turn.failed) is shown once (both are still recorded as errors)");
    Check(events.First(e => e.Id == "x1") is { Kind: ActivityKind.Other, Text: "something_new" } && !JsonSerializer.Serialize(events).Contains("SECRET"), "an unknown kind of item: only the fact that it happened, never its content");
    Check(events.First(e => e.Id == "f2").Text == "add 1 · add 2 · add 3 · add 4 (+2 more)", "many file changes: the first four and a count");
}

Console.WriteLine("4. redaction and limits of every text");
{
    var secretCommand = "curl -H 'Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123456789' --token=hunter2secret https://user:p4ssw0rd@example.com/x MY_API_KEY=topsecretvalue123 -u " + "gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789" + " password: swordfish"; // the token is assembled here so that the source holds no complete token-shaped string
    var cleaned = ActivityText.Clean(secretCommand);
    foreach (var secret in new[] { "abcdefghijklmnopqrstuvwxyz0123456789", "hunter2secret", "p4ssw0rd", "topsecretvalue123", "swordfish" })
        Check(!cleaned.Contains(secret), $"credential not shown: {secret}");
    Check(cleaned.Contains("curl") && cleaned.Contains("example.com") && cleaned.Contains("[redacted]"), "the rest of the command stays readable: " + cleaned);
    Check(ActivityText.Clean("-----BEGIN RSA PRIVATE KEY-----\nMIIEabc\n-----END RSA PRIVATE KEY----- after") == "[redacted] after", "a private key block");
    Check(ActivityText.Clean("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcDEF_ghi") == "[redacted]", "a JWT");
    Check(ActivityText.Clean("key sk-abcdefghijklmnopqrstuvwxyz012345 end") == "key [redacted] end", "an sk- key (the existing history redaction)");
    Check(ActivityText.Clean("line1\nline2\t\ttab\r\n\u0007bell") == "line1 line2 tab bell", "newlines, tabs and control characters become single spaces");
    var long1 = ActivityText.Clean(new string('x', 5000));
    Check(long1.Length == ActivityText.MaxText + 1 && long1.EndsWith('…'), "a long text is cut to " + ActivityText.MaxText + " characters with an ellipsis");
    Check(ActivityText.Clean(null) == "" && ActivityText.Clean("   ") == "", "nothing / blank");
    Check(ActivityText.Clean("héllo wörld ✓ 日本語") == "héllo wörld ✓ 日本語", "Unicode is kept");
    // the parser applies it to everything it reports
    var (events, _, _, _) = Parse(Item("command_execution", new { id = "c", type = "command_execution", command = secretCommand, status = "in_progress" }, "item.started"),
                                  Item("agent_message", new { id = "m", type = "agent_message", text = "my password=hunter2 is long" }));
    Check(!JsonSerializer.Serialize(events).Contains("hunter2") && !JsonSerializer.Serialize(events).Contains("p4ssw0rd"), "the parser redacts commands and messages before they leave it");
}

Console.WriteLine("5. the log: updates in place, a limit on what is kept, running events");
{
    var log = new ActivityLog();
    var t0 = DateTime.UtcNow;
    for (var i = 1; i <= ActivityLog.MaxEvents + 50; i++) log.Apply(new ActivityEvent("e" + i, ActivityKind.Message, "m" + i, ActivityStatus.Completed, t0));
    var snap = log.Snapshot();
    Check(snap.Count == ActivityLog.MaxEvents && log.Count == ActivityLog.MaxEvents && log.Dropped == 50, $"at most {ActivityLog.MaxEvents} events are kept; the oldest 50 were dropped and counted");
    Check(snap[0].Id == "e51" && snap[^1].Id == "e250", "the NEWEST events are the ones kept, in order");
    log.Apply(snap[^1] with { Text = "updated" });
    Check(log.Count == ActivityLog.MaxEvents && log.Snapshot()[^1].Text == "updated", "an event with a known id is updated in place");
    var before = log.Dropped;
    log.Apply(new ActivityEvent("e1", ActivityKind.Message, "late update of a dropped event", ActivityStatus.Completed, t0));
    Check(log.Count == ActivityLog.MaxEvents && log.Dropped == before && log.Snapshot().All(x => x.Text != "late update of a dropped event"), "the late update of an event that was already dropped is ignored (it does not reappear at the end)");
    log.Clear();
    Check(log.Count == 0 && log.Dropped == 0 && log.Current is null, "clear: a new run starts empty");
    log.Apply(new ActivityEvent("e1", ActivityKind.Message, "after clear", ActivityStatus.Completed, t0));
    Check(log.Count == 1, "... and after clear the old ids are forgotten");
    log.Clear();

    log.Apply(new ActivityEvent("a", ActivityKind.Command, "make", ActivityStatus.Running, t0));
    log.Apply(new ActivityEvent("b", ActivityKind.Message, "hello", ActivityStatus.Completed, t0, t0));
    Check(log.Current?.Id == "a", "'Now' is the running event, not merely the latest one");
    log.CloseRunning(ActivityStatus.Cancelled, t0.AddSeconds(2));
    Check(log.Snapshot()[0] is { Status: ActivityStatus.Cancelled } c && c.Duration == TimeSpan.FromSeconds(2) && log.Snapshot()[1].Status == ActivityStatus.Completed, "when the run is stopped, running events become Cancelled (completed ones are untouched)");
    Check(log.Current?.Id == "b", "nothing is running any more");
}

Console.WriteLine("5b. the last few events, for the small log on the node");
{
    var t0 = DateTime.UtcNow;
    var log = new ActivityLog();
    log.Apply(new ActivityEvent("a", ActivityKind.Message, "one", ActivityStatus.Info, t0));
    log.Apply(new ActivityEvent("b", ActivityKind.Command, "two", ActivityStatus.Running, t0));
    Check(log.Recent(5).Select(e => e.Id).SequenceEqual(["a", "b"]), "fewer events than asked: all of them, oldest first");
    for (var i = 3; i <= 8; i++) log.Apply(new ActivityEvent("e" + i, ActivityKind.Message, "m" + i, ActivityStatus.Completed, t0));
    Check(log.Recent(5).Select(e => e.Id).SequenceEqual(["e4", "e5", "e6", "e7", "e8"]), "the last 5 events, oldest first");
    log.Apply(new ActivityEvent("e7", ActivityKind.Message, "m7 updated", ActivityStatus.Failed, t0));
    Check(log.Recent(5)[3] is { Id: "e7", Text: "m7 updated", Status: ActivityStatus.Failed }, "an update of an event is shown in place");
    Check(log.Recent(0).Count == 0 && log.Recent(-1).Count == 0, "zero (or less) gives nothing");
}

Console.WriteLine("6. the Execution History keeps the activity (and redacts it again)");
{
    var rec = new ExecutionRecorder("wf", "req");
    var step = new StepRecord
    {
        Type = "agent", NodeId = "agent-1", Name = "Dev", StartedAt = DateTime.UtcNow,
        Activity = [ new ActivityRecord { Kind = "Command", Text = "echo sk-abcdefghijklmnopqrstuvwxyz012345", Status = "Completed", At = DateTime.UtcNow, DurationMs = 12 },
                     new ActivityRecord { Kind = "Message", Text = "done", Detail = "Bearer abcdefghijklmnopqrstuvwxyz0123456789", Status = "Completed", At = DateTime.UtcNow } ],
        ActivityDropped = 3,
    };
    rec.Add(step);
    var record = rec.Finish();
    var json = record.ToJson();
    Check(!json.Contains("sk-abcdefghijkl") && !json.Contains("abcdefghijklmnopqrstuvwxyz0123456789"), "a credential that slipped into an activity text is redacted when the step is recorded");
    var back = ExecutionRecord.Parse(json);
    Check(back.Steps[0].Activity is { Count: 2 } list && list[0].Kind == "Command" && list[0].DurationMs == 12 && back.Steps[0].ActivityDropped == 3, "the activity (and the number of dropped events) survives the JSON round trip");
    var old = ExecutionRecord.Parse(json.Replace("\"activity\"", "\"activityXX\""));
    Check(old.Steps[0].Activity is null, "a record without activity (older files) loads fine");
    var tampered = ExecutionRecord.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["version"] = 1, ["id"] = record.Id, ["workflow"] = "w", ["requirements"] = "r", ["status"] = "Completed",
        ["steps"] = new[] { new Dictionary<string, object?> { ["type"] = "agent", ["activity"] = Enumerable.Range(0, 1000).Select(i => (object?)(i % 2 == 0 ? new { kind = "Message", text = "m", status = "Completed" } : null)).ToArray() } },
    }));
    Check(tampered.Steps[0].Activity is { } t && t.Count == ActivityLog.MaxEvents && t.All(a => a is not null), "a damaged or oversized file is read safely: empty entries are dropped and the number of entries is limited");
    Check(ActivityRecord.From(new ActivityEvent("x", ActivityKind.Tool, "files.read", ActivityStatus.Failed, DateTime.UtcNow, DateTime.UtcNow.AddMilliseconds(250))) is { Kind: "Tool", Status: "Failed", DurationMs: >= 249 }, "an event becomes a history entry with kind, status and duration as text and numbers");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
