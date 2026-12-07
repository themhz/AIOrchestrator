// Tests of Continue Loop (WorkflowExecutor + ExecutionRecorder) with FAKE agents: no Codex, no AI request, no network, no history files.
// Run: dotnet run --project AIOrchestrator.Tests
using Microsoft.Extensions.Configuration;

Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(Path.GetTempPath(), "aio-aiorchestrator-" + Guid.NewGuid().ToString("N")[..8], "tasks"));   // the app's data (the contracts' schema files) goes to a temp folder: a test never touches the real one
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

const string Uuid = "11111111-2222-3333-4444-555555555555";
var approveAtReview = int.MaxValue;      // the Reviewer approves at this review number (1-based)
var failDeveloperAt = -1;                // the Developer fails once at this call number
int reviews = 0, developers = 0;

// Architect -> Loop -> Developer (reuses its session, writes shared memory) -> Reviewer -> IF approved (False -> back to the Loop)
IReadOnlyDictionary<string, Agent> agents = new Dictionary<string, Agent>
{
    ["agent-1"] = new Fake("Architect", () => "plan", reuse: false),
    ["agent-2"] = new Fake("Developer", () =>
    {
        developers++;
        if (developers == failDeveloperAt) { failDeveloperAt = -1; throw new InvalidOperationException("boom"); }
        return $"{{\"memory\": {{\"note\": \"dev{developers}\"}}, \"code\": \"v{developers}\"}}";
    }, reuse: true, writesMemory: true),
    ["agent-3"] = new Fake("Reviewer", () =>
    {
        reviews++;
        return $"{{\"approved\": {(reviews >= approveAtReview ? "true" : "false")}, \"feedback\": \"fix #{reviews}\"}}";
    }, reuse: false),
};
Connection[] connections =
[
    new("requirements", "agent-1"), new("agent-1", "loop"), new("loop", "agent-2"), new("agent-2", "agent-3"), new("agent-3", "if-1"),
    new("if-1", "loop", "false"),
];
WorkflowExecutor Executor(int max) => new(agents, connections, max, new Dictionary<string, Condition> { ["if-1"] = new("approved", "equals", "true") });

void Reset(int approveAt) { Fake.Calls.Clear(); (approveAtReview, failDeveloperAt, reviews, developers) = (approveAt, -1, 0, 0); }
int Count(string agent) => Fake.Calls.Count(c => c.Agent == agent);
RunCtx NewCtx() => new() { Recorder = new ExecutionRecorder("wf", "build it"), Memory = new SharedMemory(), Sessions = new AgentSessions() };

async Task<RetryState?> Go(WorkflowExecutor ex, RunCtx c, RetryState? retry = null, int extra = 0) =>
    await ex.RunAsync("build it", (id, status, text) => { if (id == "loop") c.Loop = $"{status}|{text}"; return Task.CompletedTask; },
        recorder: c.Recorder, memory: c.Memory, sessions: c.Sessions, retry: retry, continueIterations: extra);

async Task<bool> Refused(Func<Task> action) { try { await action(); return false; } catch (InvalidOperationException) { return true; } }

// ---------------------------------------------------------------------------------------------------------------------------------
Console.WriteLine("1. The loop runs out of iterations without approval: the state is kept, the record is Failed");
Reset(approveAt: 99);
var c1 = NewCtx();
var s1 = await Go(Executor(2), c1);
Check(s1 is { LoopExhausted: true }, "RunAsync returns a state with LoopExhausted");
Check(s1!.LoopIteration == 2, "iteration counter = 2");
Check(s1.FailedAgents.Count == 0, "no failed agent (Retry is not offered)");
Check(Count("Architect") == 1 && Count("Developer") == 2 && Count("Reviewer") == 2, "Architect 1x, Developer 2x, Reviewer 2x");
var rec1 = c1.Recorder.Finish();
Check(rec1.Status == "Failed" && rec1.Error!.Contains("Maximum iterations"), "history record is Failed: maximum iterations reached");
Check(c1.Loop.StartsWith("Failed"), "the Loop node shows Failed");

Console.WriteLine("2. Continue Loop: more iterations from the last Reviewer feedback; nothing before the Loop repeats");
var before = Fake.Calls.Count;
c1.Recorder.BeginContinue();
approveAtReview = 4;                  // approved at the 4th review = the 2nd review after continuing
var s2 = await Go(Executor(2), c1, s1, extra: 3);
Check(s2 is null, "the execution completes (approved)");
Check(Count("Architect") == 1, "the Architect did NOT run again");
Check(Count("Developer") == 4 && Count("Reviewer") == 4, "Developer 4x and Reviewer 4x in total");
var after = Fake.Calls.Skip(before).ToList();
Check(after.First().Agent == "Developer" && after.First().Prompt.Contains("fix #2") && after.First().Prompt.Contains("Output of the previous agent (Reviewer)"),
      "the first run after continuing is the Developer, with the last Reviewer feedback");
Check(after.All(c => c.Agent != "Architect"), "no Architect run after continuing");
Check(Fake.Calls.Where(c => c.Agent == "Developer").Skip(1).All(c => c.Resume == Uuid), "the Developer resumed its own session in every later run (session preserved)");
Check(c1.Sessions.Get("agent-2")?.Id == Uuid, "the session is still known");
Check(c1.Memory.Snapshot().Any(e => e.Key == "note" && e.Value == "dev4"), "shared memory preserved and updated (note = dev4)");
var rec2 = c1.Recorder.Finish();
Check(rec2.Status == "Completed" && rec2.Error is null, "the SAME execution record is now Completed (failure settled)");
Check(rec2.Id == rec1.Id, "the same history id");
Check(rec2.ContinueCount == 1 && rec2.RetryCount == 0, "ContinueCount = 1, RetryCount = 0");
var iterations = rec2.Steps.Where(s => s.Type == "loop" && s.Status == "Completed" && s.Output?.StartsWith("Iteration") == true).Select(s => s.Iteration).ToList();
Check(iterations.SequenceEqual([1, 2, 3, 4]), "iteration counter continues: 1, 2, 3, 4 (not reset)");
Check(rec2.Steps.Count(s => s.Type == "agent" && s.NodeId == "agent-1") == 1, "history: one Architect step");
Check(rec2.Steps.Count(s => s.Type == "agent") == 1 + 4 + 4, "history: all agent steps kept (1 + 4 + 4)");
Check(rec2.Usage is { InputTokens: 90, OutputTokens: 45 }, "usage accumulated over the whole execution (9 runs x 10/5 tokens)");
Check(rec2.Steps.Any(s => s.Type == "loop" && s.Output?.StartsWith("Continued by the user") == true), "the continuation is recorded as a loop step");
var round = ExecutionRecord.Parse(rec2.ToJson());
Check(round.ContinueCount == 1 && round.Status == "Completed", "history JSON round-trip keeps ContinueCount");

Console.WriteLine("3. Exhausted again after continuing: continue again");
Reset(approveAt: 99);
var c3 = NewCtx();
var s3 = await Go(Executor(2), c3);
c3.Recorder.BeginContinue();
var s3b = await Go(Executor(2), c3, s3, extra: 1);
Check(s3b is { LoopExhausted: true, LoopIteration: 3 }, "exhausted again at iteration 3 (maximum 3)");
Check(c3.Recorder.Finish().Status == "Failed", "record is Failed again (the new failure is open)");
c3.Recorder.BeginContinue();
approveAtReview = 4;
var s3c = await Go(Executor(2), c3, s3b, extra: 2);
Check(s3c is null && c3.Recorder.Finish() is { Status: "Completed", ContinueCount: 2 }, "second continue: approved, Completed, ContinueCount = 2");
Check(Count("Architect") == 1, "the Architect ran once in the whole execution");

Console.WriteLine("4. A failed agent after continuing is retried with the CONTINUED maximum (not the design's)");
Reset(approveAt: 99);
var c4 = NewCtx();
var s4 = await Go(Executor(2), c4);
c4.Recorder.BeginContinue();
failDeveloperAt = developers + 1;                    // the Developer fails once in the first continued iteration
var s4b = await Go(Executor(2), c4, s4, extra: 2);
Check(s4b is { LoopExhausted: false } && s4b.FailedAgents.SequenceEqual(["agent-2"]), "the failed Developer is offered for Retry");
c4.Recorder.BeginRetry();
approveAtReview = reviews + 2;
var s4c = await Go(Executor(2), c4, s4b);            // Retry: the design's maximum is 2, this execution's is 4
Check(s4c is null, "the retry went on past the design's maximum and the execution completed");
Check(c4.Recorder.Finish() is { Status: "Completed", ContinueCount: 1, RetryCount: 1 }, "record Completed after continue + retry");

Console.WriteLine("5. Limits and misuse are refused (nothing runs)");
Reset(approveAt: 99);
var c5 = NewCtx();
var s5 = await Go(Executor(2), c5);
var n5 = Fake.Calls.Count;
Check(await Refused(() => Go(Executor(2), c5, s5, extra: 0)), "an exhausted loop without Continue Loop is refused");
Check(await Refused(() => Go(Executor(2), c5, s5, extra: -1)), "a negative number of iterations is refused");
Check(await Refused(() => Go(Executor(2), c5, s5, extra: WorkflowExecutor.IterationLimit + 1)), "more than 10 extra iterations are refused");
Check(await Refused(() => Go(Executor(2), c5, null, extra: 1)), "Continue Loop without a kept state is refused");
Check(Fake.Calls.Count == n5, "refused calls started no agent");
Reset(approveAt: 1);
Check(await Go(Executor(2), NewCtx()) is null, "an approved run keeps no state (nothing to continue)");

Reset(approveAt: 99);
var cT = NewCtx();
var sT = await Go(Executor(10), cT);                 // 10 iterations done
for (var i = 0; i < 3; i++)                          // +10 three times = 40 iterations
{
    cT.Recorder.BeginContinue();
    sT = await Go(Executor(10), cT, sT, extra: 10);
}
Check(sT is { LoopExhausted: true, LoopIteration: 40 }, "continued up to 40 iterations");
var nT = Fake.Calls.Count;
Check(await Refused(() => Go(Executor(10), cT, sT, extra: 11)), "more than the total limit is refused (40 + 11 > 50)");
cT.Recorder.BeginContinue();
sT = await Go(Executor(10), cT, sT, extra: 10);
Check(sT is { LoopExhausted: true, LoopIteration: 50 }, "exactly the total limit (50) is reached");
nT = Fake.Calls.Count;
Check(await Refused(() => Go(Executor(10), cT, sT, extra: 1)) && Fake.Calls.Count == nT, "nothing beyond the total limit of 50");
Check(Count("Architect") == 1, "the Architect ran once in the whole 50-iteration execution");

Console.WriteLine("6. Live Agent Activity: events reach the display per agent and are kept per run in the history");
{
    static ActivityEvent Ev(string id, string text, ActivityStatus status = ActivityStatus.Completed, ActivityKind kind = ActivityKind.Message) =>
        new(id, kind, text, status, DateTime.UtcNow, status is ActivityStatus.Running or ActivityStatus.Info ? null : DateTime.UtcNow);
    var seen = new List<(string Agent, ActivityEvent Event)>();
    Task Listener(string agent, ActivityEvent e) { lock (seen) seen.Add((agent, e)); return Task.CompletedTask; }
    async Task<RetryState?> Run(WorkflowExecutor ex, ExecutionRecorder rec, CancellationToken ct = default, Func<string, ActivityEvent, Task>? listener = null) =>
        await ex.RunAsync("build it", (id, st, text) => Task.CompletedTask, recorder: rec, memory: new SharedMemory(), sessions: new AgentSessions(), ct: ct, agentActivity: listener ?? Listener);
    var condition = new Dictionary<string, Condition> { ["if-1"] = new("approved", "equals", "true") };

    // a loop: every iteration of the Developer has its own events
    developers = 0; reviews = 0; approveAtReview = int.MaxValue; seen.Clear();
    var dev = new Fake("Developer", () => $"{{\"code\": {developers}}}", false, activity: (emit, _) =>
    {
        developers++;
        emit(Ev("c", "dotnet build", ActivityStatus.Running, ActivityKind.Command));
        emit(Ev("c", "dotnet build", ActivityStatus.Completed, ActivityKind.Command));
        emit(Ev("m", $"developer run {developers}"));
        return Task.CompletedTask;
    });
    var rev = new Fake("Reviewer", () => "{\"approved\": false}", false);
    var arch = new Fake("Architect", () => "plan", false);
    IReadOnlyDictionary<string, Agent> loopAgents = new Dictionary<string, Agent> { ["agent-1"] = arch, ["agent-2"] = dev, ["agent-3"] = rev };
    var loopWf = new WorkflowExecutor(loopAgents, connections, 2, condition);
    var rLoop = new ExecutionRecorder("wf", "req");
    await Run(loopWf, rLoop);
    var devSteps = rLoop.Finish().Steps.Where(x => x.Type == "agent" && x.Name == "Developer").ToList();
    Check(devSteps.Count == 2 && devSteps.All(x => x.Activity is { Count: 2 }), "a loop: each iteration's step has its own activity (2 events each)");
    Check(devSteps[0].Activity![1].Text == "developer run 1" && devSteps[1].Activity![1].Text == "developer run 2", "... the events of iteration 1 and of iteration 2 are not mixed");
    Check(devSteps[0].Activity![0] is { Kind: "Command", Status: "Completed", Text: "dotnet build" } && devSteps.All(x => x.Activity!.Count(a => a.Text == "dotnet build") == 1), "... a command that started and finished is ONE event, completed (not two)");
    Check(rLoop.Finish().Steps.Where(x => x.Name is "Architect" or "Reviewer").All(x => x.Activity is null), "an agent that reported nothing has no activity recorded (nothing is made up)");
    Check(seen.Count == 6 && seen.All(x => x.Agent == "agent-2"), "the display callback received every update (3 per run), tagged with the agent that produced it");

    // parallel branches: two agents report at the same time; nothing is mixed up
    seen.Clear();
    Fake Parallel(string n) => new(n, () => n + " done", false, activity: async (emit, _) =>
    {
        for (var i = 1; i <= 20; i++) { emit(Ev($"{n}-{i}", $"{n} message {i}")); await Task.Yield(); }
    });
    IReadOnlyDictionary<string, Agent> graphAgents = new Dictionary<string, Agent> { ["agent-1"] = Parallel("A"), ["agent-2"] = Parallel("B"), ["agent-3"] = Parallel("C"), ["agent-4"] = Parallel("D") };
    Connection[] diamond = [new("requirements", "agent-1"), new("agent-1", "agent-2"), new("agent-1", "agent-3"), new("agent-2", "agent-4"), new("agent-3", "agent-4")];
    var rPar = new ExecutionRecorder("wf", "req");
    await Run(new WorkflowExecutor(graphAgents, diamond), rPar);
    var parSteps = rPar.Finish().Steps.Where(x => x.Type == "agent").ToList();
    Check(parSteps.Count == 4 && parSteps.All(x => x.Activity is { Count: 20 } a && a.All(e => e.Text.StartsWith(x.Name + " message"))), "parallel branches: every step has exactly its own 20 events");
    Check(new[] { "agent-1", "agent-2", "agent-3", "agent-4" }.All(id => seen.Count(x => x.Agent == id) == 20) && seen.All(x => x.Event.Text.StartsWith(new[] { "A", "B", "C", "D" }[int.Parse(x.Agent[^1..]) - 1] + " ")), "... and the display callback got each agent's events under its own id");

    // Stop: what was running is recorded as Cancelled, and what was observed before is kept
    seen.Clear();
    using var cts = new CancellationTokenSource();
    var stopper = new Fake("Stopper", () => "never", false, activity: async (emit, ct) =>
    {
        emit(Ev("m1", "starting"));
        emit(Ev("c1", "npm test", ActivityStatus.Running, ActivityKind.Command));
        await Task.Delay(Timeout.Infinite, ct); // a long command: only Stop ends it
    });
    var rStop = new ExecutionRecorder("wf", "req");
    var stopWf = new WorkflowExecutor(new Dictionary<string, Agent> { ["agent-1"] = stopper }, [new("requirements", "agent-1")]);
    await Run(stopWf, rStop, cts.Token, (agent, e) => { Listener(agent, e); if (e.Id == "c1") cts.Cancel(); return Task.CompletedTask; });
    var stopStep = rStop.Finish(cancelled: true).Steps.Single(x => x.Type == "agent");
    Check(stopStep.Status == "Cancelled" && stopStep.Activity is { Count: 2 } && stopStep.Activity[0].Status == "Completed" && stopStep.Activity[1] is { Text: "npm test", Status: "Cancelled" }, "Stop: the command that was running is Cancelled, the message that was observed before is kept");
    Check(stopStep.Activity![1].DurationMs is not null, "... with the time it ran before it was stopped");

    // a failure: what was running is Interrupted (it did not finish); a retry is a new step with its own events
    seen.Clear();
    var flaky = 0;
    var failing = new Fake("Flaky", () => "ok", false, activity: (emit, _) =>
    {
        flaky++;
        emit(Ev("c1", "make", ActivityStatus.Running, ActivityKind.Command));
        if (flaky == 1) throw new InvalidOperationException("boom");
        emit(Ev("c1", "make", ActivityStatus.Completed, ActivityKind.Command));
        return Task.CompletedTask;
    });
    var rFail = new ExecutionRecorder("wf", "req");
    var failWf = new WorkflowExecutor(new Dictionary<string, Agent> { ["agent-1"] = failing }, [new("requirements", "agent-1")]);
    var failState = await Run(failWf, rFail);
    rFail.BeginRetry();
    await failWf.RunAsync("build it", (id, st, text) => Task.CompletedTask, recorder: rFail, memory: new SharedMemory(), sessions: new AgentSessions(), retry: failState, agentActivity: Listener);
    var failSteps = rFail.Finish().Steps.Where(x => x.Type == "agent").ToList();
    Check(failSteps.Count == 2 && failSteps[0] is { Status: "Failed" } && failSteps[0].Activity![0].Status == "Interrupted", "a failed run: the command that was running is Interrupted (not shown as still running)");
    Check(failSteps[1] is { Status: "Completed", Attempt: 2 } && failSteps[1].Activity![0].Status == "Completed", "the retry is a new step (attempt 2) with its own, completed events");

    // the limit: only the newest events are kept, and the number of dropped ones is recorded
    seen.Clear();
    var chatty = new Fake("Chatty", () => "done", false, activity: (emit, _) =>
    {
        for (var i = 1; i <= ActivityLog.MaxEvents + 100; i++) emit(Ev("e" + i, "message " + i));
        return Task.CompletedTask;
    });
    var rMany = new ExecutionRecorder("wf", "req");
    await Run(new WorkflowExecutor(new Dictionary<string, Agent> { ["agent-1"] = chatty }, [new("requirements", "agent-1")]), rMany);
    var manyStep = rMany.Finish().Steps.Single(x => x.Type == "agent");
    Check(manyStep.Activity is { Count: ActivityLog.MaxEvents } list && list[0].Text == "message 101" && list[^1].Text == "message 300" && manyStep.ActivityDropped == 100, "the history keeps at most 200 events per run (the newest) and records that 100 earlier ones were dropped");
    Check(ExecutionRecord.Parse(rMany.Finish().ToJson()).Steps.Single(x => x.Type == "agent") is { ActivityDropped: 100, Activity.Count: ActivityLog.MaxEvents }, "... and that survives saving and loading");
}

Console.WriteLine("7. Local access (H2): loopback addresses only, and the access token never reaches what the app starts");
{
    foreach (var url in new[] { "http://localhost:5199", "http://127.0.0.1:5199/", "http://[::1]:5199", "http://LOCALHOST:80", "https://localhost:5001" })
        Check(LocalAccess.IsLoopbackUrl(url), $"loopback: {url}");
    foreach (var url in new[] { "http://0.0.0.0:5199", "http://[::]:5199", "http://*:5199", "http://+:5199", "http://192.168.1.10:5199", "http://example.com:5199", "http://localhost.example.com:5199", "http://unix:/tmp/x.sock", "http://127.0.0.2:5199", "ftp://localhost:21" })
        Check(!LocalAccess.IsLoopbackUrl(url), $"not loopback: {url}");
    IConfiguration Config(params (string Key, string Value)[] values) => new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
    Check(LocalAccess.CheckConfiguredUrls(Config()) is null && LocalAccess.CheckConfiguredUrls(Config(("urls", "http://localhost:5199;http://127.0.0.1:5200"))) is null, "no address (the default, localhost) or only loopback addresses: accepted");
    Check(LocalAccess.CheckConfiguredUrls(Config(("urls", "http://localhost:5199;http://0.0.0.0:5200"))) is { } e1 && e1.Contains("0.0.0.0"), "one address that is not loopback stops the app");
    Check(LocalAccess.CheckConfiguredUrls(Config(("Kestrel:Endpoints:Web:Url", "http://*:80"))) is not null, "a Kestrel endpoint in the configuration is checked too");
    Check(LocalAccess.CheckConfiguredUrls(Config(("http_ports", "8080"))) is not null && LocalAccess.CheckConfiguredUrls(Config(("urls", "http://localhost:1"), ("http_ports", "8080"))) is null, "HTTP_PORTS (every interface) is refused unless --urls replaces it");
    Check(LocalAccess.CheckBoundAddresses(["http://127.0.0.1:5199", "http://[::1]:5199"]) is null && LocalAccess.CheckBoundAddresses(["http://[::]:5199"]) is not null && LocalAccess.CheckBoundAddresses([]) is not null, "what was really bound is checked again");

    var token = new string('k', 40);
    Environment.SetEnvironmentVariable(LocalAccess.TokenVariable, token);
    var access = LocalAccess.Create();
    Check(access.FromLauncher && Environment.GetEnvironmentVariable(LocalAccess.TokenVariable) is null, "a launcher's token is taken and removed from the app's environment at once (agents, Git and MCP servers never inherit it)");
    Check(new System.Diagnostics.ProcessStartInfo("cmd.exe").Environment.ContainsKey(LocalAccess.TokenVariable) == false, "a process the app starts does not get it");
    Environment.SetEnvironmentVariable(LocalAccess.TokenVariable, "too-short");
    Check(Throws(() => LocalAccess.Create()) is InvalidOperationException ex && !ex.Message.Contains("too-short") && Environment.GetEnvironmentVariable(LocalAccess.TokenVariable) is null, "a weak launcher token stops the app, without repeating it (and is removed as well)");
    Check(!LocalAccess.Create().FromLauncher, "without a launcher the token is random and kept in memory only");
}

Console.WriteLine("8. M1 / M2 / L1 / L2: a sign-in link that works once, the Job Object, one redaction everywhere, protected folders");
{
    // M1: the random sign-in token works ONCE (the link is worthless afterwards wherever it was seen); a launcher's token more than once
    async Task<int> SignIn(LocalAccess access, string token)
    {
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        (ctx.Connection.RemoteIpAddress, ctx.Connection.LocalPort) = (System.Net.IPAddress.Loopback, 5199);
        (ctx.Request.Method, ctx.Request.Path, ctx.Request.Scheme, ctx.Request.Host) = ("POST", "/auth", "http", new Microsoft.AspNetCore.Http.HostString("localhost", 5199));
        var body = System.Text.Encoding.UTF8.GetBytes("token=" + Uri.EscapeDataString(token));
        (ctx.Request.ContentType, ctx.Request.Body, ctx.Request.ContentLength) = ("application/x-www-form-urlencoded", new MemoryStream(body), body.Length);
        ctx.Response.Body = new MemoryStream();
        await access.HandleAsync(ctx, _ => Task.CompletedTask);
        return ctx.Response.StatusCode;
    }
    var token = new string('r', 43);
    var once = LocalAccess.ForTests(token, fromLauncher: false);
    Check(await SignIn(once, "x" + token) == 401 && await SignIn(once, token) == 204, "a wrong guess does not use the token up; the right one signs in");
    Check(await SignIn(once, token) == 401, "the same random token a second time: refused (it works once)");
    var launcher = LocalAccess.ForTests(token, fromLauncher: true);
    Check(await SignIn(launcher, token) == 204 && await SignIn(launcher, token) == 204, "a launcher's token (the test runners) can be used again");
    var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator");
    Check(!Directory.Exists(appData) || !Directory.EnumerateFiles(appData, "*.url", SearchOption.AllDirectories).Any(), "no shortcut holding a sign-in link is written (agents can read files on this computer)");

    // M2: the Job Object
    Check(ProcessJob.Enter() is null && ProcessJob.Active && ProcessJob.Enter() is null, "the process puts itself into a kill-on-close Job Object (once)");
    using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 5 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
    {
        Check(ProcessJob.Contains(child), "a process it starts belongs to the job from its first instruction (it ends with the app, also on a crash)");
        child.Kill(entireProcessTree: true);
    }

    // L1: one set of rules for the history, the activity, memory and the Task Board
    var jwt = "eyJhbGciOiJIUzI1NiJ9" + ".eyJzdWIiOiIxMjM0NTY3ODkwIn0" + ".abcDEF_ghijk";
    var gh = "gh" + "p_" + new string('a', 36);
    var key = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n-----END OPENSSH PRIVATE KEY-----";
    var text = $"jwt {jwt} gh {gh} aws AKIA{new string('B', 16)} url https://me:p4ssw0rd@example.com key {key} password: swordfish99 bearer Bearer {new string('c', 30)}";
    var cleaned = ExecutionStore.Clean(text)!;
    Check(new[] { jwt, gh, "AKIA" + new string('B', 16), "p4ssw0rd", "OPENSSH PRIVATE KEY", "swordfish99", new string('c', 30) }.All(s => !cleaned.Contains(s)), "the history redacts JWTs, GitHub / AWS tokens, URL passwords, private keys, password assignments and bearer tokens: " + cleaned);
    Check(ActivityText.Clean(text) is var shown && !shown.Contains(jwt) && !shown.Contains(gh) && !shown.Contains("swordfish99"), "the live activity uses the very same rules");
    Check(ExecutionStore.Clean("max_tokens: 100, token_count = 3, see README.md") == "max_tokens: 100, token_count = 3, see README.md", "ordinary text that only mentions tokens is left alone");
    // the same rules in linear time: long unbroken text (a pasted blob, a minified file) is redacted quickly, and the results are unchanged
    foreach (var (shape, blob) in new[] { ("x", new string('x', 200_000)), ("a-", string.Concat(Enumerable.Repeat("a-", 100_000))), ("a.", string.Concat(Enumerable.Repeat("a.", 100_000))),
                                          ("a=", string.Concat(Enumerable.Repeat("a=", 100_000))), ("https://a…", "https://" + new string('a', 200_000)), ("token=a…", string.Concat(Enumerable.Repeat("token=\"a", 20_000))) })
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Redaction.Redact(blob);
        Check(watch.ElapsedMilliseconds < 1000, $"redacting {blob.Length:N0} characters of '{shape}' takes {watch.ElapsedMilliseconds} ms (< 1,000)");
    }
    Check(Redaction.Redact("see https://user:pw@host/x") == "see https://[redacted]@host/x", "URL credentials: " + Redaction.Redact("see https://user:pw@host/x"));
    Check(Redaction.Redact("git+ssh://u:p@h/r") == "git+ssh://[redacted]@h/r" && Redaction.Redact("x_https://u:p@h") == "x_https://[redacted]@h", "the scheme is kept, whatever it is");
    Check(Redaction.Redact("password_token=abcd1234 MY_API_KEY=topsecret \"password\": \"hunter22\"") == "password_token=[redacted] MY_API_KEY=[redacted] \"password\": [redacted]",
          "assignments keep their whole name: " + Redaction.Redact("password_token=abcd1234 MY_API_KEY=topsecret \"password\": \"hunter22\""));
    Check(Redaction.Redact("tokenizer: abcd, tokens: 5000, my.secret-key: s3cr3tvalue") == "tokenizer: abcd, tokens: 5000, my.secret-key: [redacted]", "only a name that ENDS in a secret word: " + Redaction.Redact("tokenizer: abcd, tokens: 5000, my.secret-key: s3cr3tvalue"));
    var board = new TaskBoard("wf", null);
    board.Add(new TaskInput("Deploy", $"use {gh} and {jwt}", TaskPriority.Low, [$"login with password: swordfish99"], [], "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out _);
    var stored = board.ToJson();
    Check(!stored.Contains(gh) && !stored.Contains(jwt) && !stored.Contains("swordfish99") && stored.Contains("Deploy"), "the Task Board stores tasks with the same redaction");

    // L2: folders an agent must never be able to write to
    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    foreach (var (what, folder) in new[] { ("SSH keys", Path.Combine(profile, ".ssh")), ("inside .ssh", Path.Combine(profile, ".ssh", "keys")), ("AWS", Path.Combine(profile, ".aws")), ("Azure", Path.Combine(profile, ".azure")),
                                            ("Kubernetes", Path.Combine(profile, ".kube")), ("GnuPG", Path.Combine(profile, ".gnupg")), ("Docker", Path.Combine(profile, ".docker")), ("Codex", Path.Combine(profile, ".codex")),
                                            ("the Startup folder", Environment.GetFolderPath(Environment.SpecialFolder.Startup)), ("roaming app data", roaming), ("a program's roaming data", Path.Combine(roaming, "GitHub CLI")),
                                            ("local app data", local), ("a browser profile", Path.Combine(local, "Google", "Chrome", "User Data")), ("AppData", Path.Combine(profile, "AppData")),
                                            ("the PowerShell profile", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell")) })
        Check(ProjectWorkspace.Check(folder) is not null, $"refused as a workspace: {what}");
    var temp = Path.Combine(Path.GetTempPath().TrimEnd('\\'), "aio-ws-check");
    Check(ProjectWorkspace.Check(temp) is null && ProjectWorkspace.Check(Path.Combine(profile, "source", "repos", "MyApp")) is null && ProjectWorkspace.Check(@"C:\Projects\MyApp") is null,
          "ordinary project folders (and the temp folder) are still accepted");
}

Console.WriteLine("9. Agent contracts: the schema reaches codex exec and exec resume (--output-schema), from a file written once");
{
    var session = new CodexSession("11111111-2222-3333-4444-555555555555", SandboxMode.ReadOnly, null);
    const string mcp = "-c mcp_servers.a.enabled=false", security = "-c sandbox_mode=read-only";
    Check(Agent.Command(mcp, security, "read-only", " --cd \"C:\\W\"", null, null) == "exec -c mcp_servers.a.enabled=false -c sandbox_mode=read-only --json --sandbox read-only --cd \"C:\\W\" --skip-git-repo-check --color never -",
          "without a schema, exec is exactly as before: " + Agent.Command(mcp, security, "read-only", " --cd \"C:\\W\"", null, null));
    Check(Agent.Command(mcp, security, "read-only", "", session, null) == "exec resume -c mcp_servers.a.enabled=false -c sandbox_mode=read-only --json --skip-git-repo-check 11111111-2222-3333-4444-555555555555 -",
          "without a schema, exec resume is exactly as before");
    var newRun = Agent.Command(mcp, security, "read-only", " --cd \"C:\\W\"", null, "C:\\A B\\s.json");
    var resumed = Agent.Command(mcp, security, "read-only", "", session, "C:\\A B\\s.json");
    Check(newRun == "exec -c mcp_servers.a.enabled=false -c sandbox_mode=read-only --json --sandbox read-only --cd \"C:\\W\" --output-schema \"C:\\A B\\s.json\" --skip-git-repo-check --color never -", "exec carries --output-schema, quoted: " + newRun);
    Check(resumed == "exec resume -c mcp_servers.a.enabled=false -c sandbox_mode=read-only --json --output-schema \"C:\\A B\\s.json\" --skip-git-repo-check 11111111-2222-3333-4444-555555555555 -", "exec resume carries it too: " + resumed);

    var root = Path.Combine(Path.GetTempPath(), "aio-schemas-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var file = SchemaFiles.PathOf(ContractKind.Developer, root);
        Check(file is not null && File.ReadAllText(file) == Contracts.Schema(ContractKind.Developer) && file.EndsWith(Path.Combine("schemas", "developer-v1.json")), "the schema file holds the built-in schema: " + file);
        var written = File.GetLastWriteTimeUtc(file!);
        Thread.Sleep(50);
        Check(SchemaFiles.PathOf(ContractKind.Developer, root) == file && File.GetLastWriteTimeUtc(file!) == written, "it is written once (a second call does not rewrite it)");
        File.WriteAllText(file!, "{}");
        Check(SchemaFiles.PathOf(ContractKind.Developer, root) == file && File.ReadAllText(file!) == Contracts.Schema(ContractKind.Developer), "a changed file is written again");
        Check(SchemaFiles.PathOf(ContractKind.FinalReview, root)!.EndsWith("finalreview-v1.json"), "one file per contract");
        var r1 = SchemaFiles.PathOfReview(["AC1", "AC2"], ["T1"], root); var r2 = SchemaFiles.PathOfReview(["AC1"], [], root);
        Check(r1 is not null && Path.GetFileName(r1).StartsWith("review-") && Path.GetFileName(r1).EndsWith("-v1.json") && File.ReadAllText(r1) == Contracts.ReviewSchema(["AC1", "AC2"], ["T1"]), "a task's Reviewer schema is its own file (review-<ids>-v1.json) with its ids");
        Check(r1 != r2 && SchemaFiles.PathOfReview(["AC1", "AC2"], ["T1"], root) == r1 && SchemaFiles.PathOfReview(["AC1"], [], Path.Combine(root, "a&b")) is null, "one file per set of ids, the same set the same file, an unsafe folder no schema");
        Check(SchemaFiles.PathOf(ContractKind.Review, Path.Combine(root, "a&b")) is null && SchemaFiles.PathOf(ContractKind.Review, Path.Combine(root, "q\"x")) is null,
              "a folder whose path could not be passed safely to cmd.exe gives no schema (the flag is left out)");
        Check(SchemaFiles.DefaultRoot == Path.GetDirectoryName(TaskStore.Directory), "by default next to the app's tasks folder (not written here: a test never touches the real app data)");
    }
    finally { try { Directory.Delete(root, true); } catch (IOException) { } }

    var fake = new Fake("Dev", () => "x", false);
    var withSchema = fake.WithOutputSchema("C:\\s.json");
    Check(withSchema is Fake && withSchema.OutputSchema == "C:\\s.json" && fake.OutputSchema is null && withSchema.Name == "Dev", "WithOutputSchema keeps the agent (and a test's fake) and changes only the copy");
    Check(withSchema.WithOutputSchema(null).OutputSchema is null, "and can take it away");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

// ---- helpers ----------------------------------------------------------------------------------------------------------------------
sealed class RunCtx
{
    public required ExecutionRecorder Recorder;
    public required SharedMemory Memory;
    public required AgentSessions Sessions;
    public string Loop = "";
}

// An agent that never starts Codex: it records its calls (name, prompt, resumed session) and answers with the given function.
sealed class Fake(string name, Func<string> respond, bool reuse, bool writesMemory = false, Func<Action<ActivityEvent>, CancellationToken, Task>? activity = null)
    : Agent(name, "fake instructions", null, readsMemory: false, writesMemory: writesMemory, reuseSession: reuse)
{
    public static readonly List<(string Agent, string Prompt, string? Resume)> Calls = [];

    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        Calls.Add((Name, prompt, resume?.Id));
        onUsage?.Invoke(new TokenUsage(10, 0, 5));
        onSession?.Invoke("11111111-2222-3333-4444-555555555555");
        if (activity is not null && onActivity is not null) await activity(onActivity, ct); // may report events, wait for a Stop or fail
        return respond();
    }
}
