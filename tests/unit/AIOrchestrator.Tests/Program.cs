// Tests of Continue Loop (WorkflowExecutor + ExecutionRecorder) with FAKE agents: no Codex, no AI request, no network, no history files.
// Run: dotnet run --project AIOrchestrator.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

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
sealed class Fake(string name, Func<string> respond, bool reuse, bool writesMemory = false)
    : Agent(name, "fake instructions", null, readsMemory: false, writesMemory: writesMemory, reuseSession: reuse)
{
    public static readonly List<(string Agent, string Prompt, string? Resume)> Calls = [];

    public override Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                          CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null, CancellationToken ct = default)
    {
        Calls.Add((Name, prompt, resume?.Id));
        onUsage?.Invoke(new TokenUsage(10, 0, 5));
        onSession?.Invoke("11111111-2222-3333-4444-555555555555");
        return Task.FromResult(respond());
    }
}
