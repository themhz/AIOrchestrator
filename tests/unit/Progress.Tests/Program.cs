// What the Orchestrator shows of its own work (LiveOperations.cs): stages, commands, bounded and redacted output, and that verification and the browser
// checks report to it while they run. Fakes only (plus a small local web server for the browser check): no agent, no AI call.
// Run: dotnet run --project tests/unit/Progress.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-progress-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(temp, "tasks"));
string Fresh() { var d = Path.Combine(temp, "ws" + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(d); return d; }
(string, string)[] two = [("a", "First"), ("b", "Second")];
StageRow Stage(string ws, string id) => LiveOperations.Latest(ws)!.Stages.Single(s => s.Id == id);

try
{
    Console.WriteLine("1. an operation: its stages, one at a time per folder");
    {
        var ws = Fresh();
        Check(LiveOperations.Latest(ws) is null && LiveOperations.Latest(null) is null, "nothing is shown before anything ran");
        var op = LiveOperations.TryBegin(ws, OperationKind.Recovery, "Project recovery", two)!;
        var view = LiveOperations.Latest(ws)!;
        Check(view is { Running: true, Finished: 0 } && view.Stages.Count == 2 && view.Stages.All(s => s.Status == StepStatus.Pending), "it starts with every stage Pending, 0 of 2 finished");
        Check(LiveOperations.TryBegin(ws, OperationKind.Recovery, "again", two) is null && LiveOperations.TryBegin(ws.ToUpperInvariant() + "\\", OperationKind.Verification, "again", two) is null,
            "while it runs nothing else starts for that folder (however the path is written)");
        Check(LiveOperations.IsRecovering(ws) && !LiveOperations.IsRecovering(Fresh()) && !LiveOperations.IsRecovering(null), "the folder is known to be recovering");
        op.Stage("a", StepStatus.Running, "working");
        Check(Stage(ws, "a") is { Status: StepStatus.Running, StartedAt: not null, EndedAt: null, Detail: "working" } && LiveOperations.Latest(ws)!.Finished == 0, "a running stage has a start time and no end");
        op.Stage("a", StepStatus.Passed);
        Check(Stage(ws, "a") is { Status: StepStatus.Passed, EndedAt: not null, Detail: "working" } && LiveOperations.Latest(ws)!.Finished == 1, "passed: it ended, 1 of 2 finished");
        op.Stage("nothing", StepStatus.Failed);
        op.Finish(OperationOutcome.Failed, "token=abcdef123456 broke");
        var done = LiveOperations.Latest(ws)!;
        Check(done is { Running: false, Outcome: OperationOutcome.Failed, EndedAt: not null } && done.Stages[1].Status == StepStatus.Skipped, "at the end a stage that never ran is Skipped, never Passed");
        Check(done.Message!.Contains("[redacted]") && !done.Message.Contains("abcdef123456"), "the message is redacted");
        op.Finish(OperationOutcome.Done, "later");
        Check(LiveOperations.Latest(ws)!.Outcome == OperationOutcome.Failed, "an ended operation does not change");
        Check(!LiveOperations.IsRecovering(ws) && LiveOperations.TryBegin(ws, OperationKind.Verification, "next", two) is not null, "and the next one can start");
        var broken = LiveOperations.TryBegin(Fresh(), OperationKind.Verification, "x", two)!;
        broken.Stage("a", StepStatus.Running);
        broken.Command("a", "npm test", TimeSpan.FromSeconds(5));
        broken.Finish(OperationOutcome.Failed, "died");
        Check(broken.View().Stages[0].Status == StepStatus.Failed && broken.View().Commands[0] is { Running: false, Error: not null }, "a stage and a command still running when it fails are Failed, not left running");
    }

    Console.WriteLine("2. commands and their output");
    {
        var ws = Fresh();
        var op = LiveOperations.TryBegin(ws, OperationKind.Verification, "v", two)!;
        var command = op.Command("a", "php artisan test --password hunter2hunter2", TimeSpan.FromSeconds(600));
        var row = LiveOperations.Latest(ws)!.Current!;
        Check(row is { Running: true, Exit: null, LastOutputAt: null } && row.Limit == TimeSpan.FromSeconds(600) && !row.Command.Contains("hunter2") && !command.HasOutput, "the current command, its time limit, no output yet, redacted");
        Check(!row.Quiet(row.StartedAt.AddSeconds(30)) && row.Quiet(row.StartedAt.AddSeconds(61)), "no output for over a minute is reported as quiet");
        command.Output("\u001b[32mPASS\u001b[0m  Tests\\CartTest\u0007", false);
        command.Output("APP_KEY=base64:abcdefghijklmnopqrstuvwxyz0123456789ABCD=", true);
        command.Output("-----BEGIN RSA PRIVATE KEY-----", false);
        command.Output("MIIEowIBAAKCAQEAsecretkeymaterial", false);
        command.Output("-----END RSA PRIVATE KEY-----", false);
        command.Output("after", false);
        var log = LiveOperations.Latest(ws)!.Log.Where(l => l.Source != "app").ToList();
        var text = string.Join("\n", log.Select(l => l.Text));
        Check(log[0] is { Source: "out", Text: "PASS  Tests\\CartTest" } && log[1].Source == "err", "stdout and stderr are told apart; colour codes and control characters are removed");
        Check(!text.Contains("abcdefghijklmnopqrstuvwxyz") && !text.Contains("secretkeymaterial") && log[^1].Text == "after", "keys are redacted, also a private key printed over several lines: " + text);
        Check(command.HasOutput && LiveOperations.Latest(ws)!.Current!.LastOutputAt is not null, "the last output received is timed");
        command.Output(new string('x', 5000), false);
        Check(LiveOperations.Latest(ws)!.Log[^1].Text.Length <= LiveOperation.MaxLine + 1, "a very long line is cut");
        for (var i = 0; i < LiveOperation.MaxLines + 50; i++) command.Output("line " + i, false);
        var kept = LiveOperations.Latest(ws)!;
        Check(kept.Log.Count == LiveOperation.MaxLines && kept.Dropped > 50 && kept.Log[^1].Text == $"line {LiveOperation.MaxLines + 49}", "only the end is kept, and how much was dropped is said");
        command.Done(1);
        command.Output("too late", false);
        var ended = LiveOperations.Latest(ws)!;
        Check(ended.Current is null && ended.Commands[0] is { Exit: 1, EndedAt: not null, Failed: true } && ended.Log[^1].Text != "too late", "the exit code is kept; nothing is added after the end");
        op.Stage("a", StepStatus.Failed, "the tests failed");
        var report = LiveOperations.Latest(ws)!.Report();
        Check(report.Contains("Second") && report.Contains("[Failed] First") && report.Contains("exit 1") && report.Contains("time limit 600 s") && report.Contains("line 5") && report.Contains("earlier lines"),
            "the copied report has the stages, the commands and the output: " + report[..Math.Min(600, report.Length)]);
    }

    Console.WriteLine("3. verification reports what it does while it does it");
    {
        var ws = Fresh();
        File.WriteAllText(Path.Combine(ws, "a.php"), "v1");
        var store = new VerificationStore(Path.Combine(temp, "records-" + Guid.NewGuid().ToString("N")[..6] + ".json"));
        var commands = VerifyCommands.Parse("build: npm run build\ntest: php artisan test").Commands;
        var sandbox = new Streaming();
        var op = LiveOperations.TryBegin(ws, OperationKind.Verification, "v", ("sandbox", "Checking sandbox restrictions"), ("build", "Running build commands"), ("test", "Running automated tests"))!;
        var service = new VerificationService(sandbox, store, ws, []) { Live = op };
        var release = new TaskCompletionSource();
        sandbox.Answer = async (command, output) =>
        {
            output("started " + command, false);
            if (command.Contains("artisan")) await release.Task;
            output("finished " + command, command.Contains("artisan"));
            return new SandboxRun(0, "started\nfinished", null, 5);
        };
        var running = service.RunAsync(commands, CancellationToken.None);
        var mid = LiveOperations.Latest(ws)!;
        Check(mid.Current is { Command: "php artisan test", Stage: "test" } && mid.Log.Any(l => l.Text == "started php artisan test") && !mid.Log.Any(l => l.Text == "finished php artisan test"),
            "while the test runs its output so far is visible: " + string.Join(" / ", mid.Log.Select(l => l.Text)));
        Check(Stage(ws, "sandbox").Status == StepStatus.Passed && Stage(ws, "build").Status == StepStatus.Passed && Stage(ws, "test").Status == StepStatus.Running, "sandbox and build Passed, the tests Running");
        Check(mid.Current!.Limit == TimeSpan.FromSeconds(VerifyCommands.DefaultTimeout), "with the configured time limit");
        release.SetResult();
        Check((await running).Passed && Stage(ws, "test").Status == StepStatus.Passed && LiveOperations.Latest(ws)!.Commands.All(c => c is { Exit: 0, Failed: false }), "then Passed with exit 0");

        sandbox.Ran.Clear();
        await service.RunAsync(commands, CancellationToken.None);
        Check(sandbox.Ran.Count == 0 && Stage(ws, "sandbox").Status == StepStatus.Skipped && Stage(ws, "build").Status == StepStatus.Passed && LiveOperations.Latest(ws)!.Log.Any(l => l.Text.Contains("not run again")),
            "a reused result says it was not run again, and the sandbox check is Skipped");

        File.WriteAllText(Path.Combine(ws, "a.php"), "v2");
        sandbox.Answer = (command, output) => Task.FromResult(command.Contains("artisan") ? new SandboxRun(1, "1 failed", null, 5) : new SandboxRun(0, "built", null, 5));
        await service.RunAsync(commands, CancellationToken.None);
        Check(Stage(ws, "test") is { Status: StepStatus.Failed } failedStage && failedStage.Detail!.Contains("exit 1") && Stage(ws, "build").Status == StepStatus.Passed, "a failing command fails its stage and says the exit code");
        Check(LiveOperations.Latest(ws)!.Log.Any(l => l.Text == "1 failed"), "output a sandbox gives only at the end is still shown");

        File.WriteAllText(Path.Combine(ws, "a.php"), "v3");
        sandbox.Answer = (_, _) => Task.FromResult(new SandboxRun(null, "waiting for input", "timed out after 600 s", 5) { TimedOut = true });
        var timed = await service.RunAsync(commands, CancellationToken.None);
        Check(timed.Infra!.Contains("time limit of 600 s") && timed.Infra.Contains("npm run build") && LiveOperations.Latest(ws)!.Commands[^1] is { Failed: true, Exit: null, Error: not null }, "a timeout names the command, the limit and what to do: " + timed.Infra);

        sandbox.Probe = "outgoing connections are not blocked";
        var refused = await service.RunAsync(commands, CancellationToken.None);
        Check(refused.Infra is not null && Stage(ws, "sandbox") is { Status: StepStatus.Failed } s && s.Detail!.Contains("not blocked") && Stage(ws, "build").Status == StepStatus.Skipped && Stage(ws, "test").Status == StepStatus.Skipped,
            "an unconfirmed sandbox fails its stage with the reason; build and tests are Skipped");

        sandbox.Probe = null;
        var testsOnly = VerifyCommands.Parse("test: php artisan test").Commands;
        sandbox.Answer = (_, _) => Task.FromResult(new SandboxRun(0, "ok", null, 5));
        await service.RunAsync(testsOnly, CancellationToken.None);
        Check(Stage(ws, "build") is { Status: StepStatus.Skipped } none && none.Detail!.Contains("no build command"), "no build command: the stage is Skipped and says why");
        op.Finish(OperationOutcome.Done, "ok");
    }

    Console.WriteLine("4. the browser checks report each check and step");
    {
        var ws = Fresh();
        var port = 24000 + Random.Shared.Next(900);
        var site = new System.Net.HttpListener(); site.Prefixes.Add($"http://127.0.0.1:{port}/"); site.Start();
        _ = Task.Run(async () => { while (site.IsListening) { try { var c = await site.GetContextAsync(); c.Response.StatusCode = 200; c.Response.Close(); } catch { break; } } });
        Directory.CreateDirectory(Path.Combine(ws, ".aio", "browser"));
        var board = new TaskBoard("wf", ws);
        foreach (var n in new[] { 1, 2 })
        {
            board.Add(new TaskInput("Page " + n, "d", TaskPriority.Medium, ["works"], [], null, TaskState.Pending), null, out var added);
            added!.State = TaskState.Completed;
            File.WriteAllText(Path.Combine(ws, ".aio", "browser", added.Id + ".json"), """{"version":1,"steps":[{"op":"goto","url":"/"}]}""");
        }
        var settings = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{port}" };
        var driver = new StepDriver(ws);
        BrowserGate Gate() => new(settings, ws, new BrowserEvidence(Path.Combine(temp, "b-" + Guid.NewGuid().ToString("N")[..6] + ".json"), Path.Combine(temp, "shots-" + Guid.NewGuid().ToString("N")[..6]), ws), driver);
        var op = LiveOperations.TryBegin(ws, OperationKind.Verification, "v", ("browser", "Running browser verification"))!;
        var sweep = await Gate().SweepAsync(board.Tasks.ToList(), "print", CancellationToken.None, op);
        Check(driver.Seen.Count == 2 && driver.Seen[0].Contains("check 1 of 2") && driver.Seen[1].Contains("check 2 of 2"), "while it runs the stage says which check of how many: " + string.Join(" | ", driver.Seen));
        var view = LiveOperations.Latest(ws)!;
        Check(view.Commands.Count == 2 && view.Commands[0].Command.Contains("task-1") && view.Commands[0] is { Failed: false } && view.Commands[1] is { Failed: true, Error: not null }, "each check is a command with its result");
        Check(view.Log.Any(l => l.Text.Contains("390 px: goto /")) && view.Commands[0].Limit == TimeSpan.FromSeconds(settings.TimeoutSeconds), "with every step the browser took and its time limit");
        Check(!sweep.Passed && view.Stages[0] is { Status: StepStatus.Failed }, "a failed check fails the stage");
        op.Finish(OperationOutcome.Done, "ok");

        var one = board.Tasks[0];
        driver.Seen.Clear();
        await Gate().CheckAsync(one, CancellationToken.None);
        var own = LiveOperations.Latest(ws)!;
        Check(own is { Kind: OperationKind.BrowserCheck, Running: false, Outcome: OperationOutcome.Done } && own.Title.Contains(one.Id) && own.Stages[0].Status == StepStatus.Passed, "a task's own browser check is an operation of its own");
        var enclosing = LiveOperations.TryBegin(ws, OperationKind.Repair, "Automatic repair, round 1", ("browser", "Running browser verification"))!;
        var gate = Gate(); gate.Enclosing = () => enclosing;
        await gate.CheckAsync(one, CancellationToken.None);
        Check(LiveOperations.Latest(ws) is { Kind: OperationKind.Repair, Running: true } within && within.Commands.Count == 1 && within.Stages[0].Status == StepStatus.Pending,
            "inside a repair round it is logged there, and the round's own verification stage stays Pending");
        enclosing.Finish(OperationOutcome.Done, "ok");
        site.Stop();
    }
}
finally { try { Directory.Delete(temp, true); } catch (Exception) { } }
Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
return failures == 0 ? 0 : 1;

sealed class Streaming : ICommandSandbox
{
    public List<string> Ran { get; } = [];
    public string? Probe { get; set; }
    public Func<string, Action<string, bool>, Task<SandboxRun>> Answer { get; set; } = (_, _) => Task.FromResult(new SandboxRun(0, "ok", null, 5));
    public Task<string?> ProbeAsync(string workspace, CancellationToken ct) => Task.FromResult(Probe);
    public Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct) => RunAsync(command, workspace, timeout, (_, _) => { }, ct);
    public Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, Action<string, bool> output, CancellationToken ct) { Ran.Add(command); return Answer(command, output); }
}

// passes the first check, fails the second, and notes what the stage said while each ran
sealed class StepDriver(string folder) : IBrowserDriver
{
    public List<string> Seen { get; } = [];
    public Task<BrowserRunResult> RunAsync(BrowserSpec spec, BrowserSettings settings, Action<BrowserProgress>? progress, CancellationToken ct)
    {
        progress?.Invoke(new BrowserProgress(390, "goto /"));
        Seen.Add(LiveOperations.Latest(folder)?.Stages[0].Detail ?? "");
        var ok = Seen.Count != 2;
        IReadOnlyList<BrowserFinding> findings = ok ? [] : [new BrowserFinding("step", "Step 1 did not hold")];
        return Task.FromResult(new BrowserRunResult(ok ? BrowserOutcome.Passed : BrowserOutcome.Failed, [new ViewportResult(390, findings, ok ? 1 : 0, 1)], [], null, null, 5));
    }
}
