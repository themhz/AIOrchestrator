// Verification the Orchestrator runs itself (Verification.cs, CodexSandbox.cs): the code fingerprint, the authorized commands, their records and reuse, and
// what is an application failure versus a test-environment failure. A fake sandbox, plus (when Codex is installed) the real command sandbox. No agents.
// Run: dotnet run --project tests/unit/Verification.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-verify-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(temp, "tasks"));
string Fresh() { var d = Path.Combine(temp, "ws" + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(d); return d; }
void Write(string root, string rel, string text) { var f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
CodePrint Print(string ws) => WorkspacePrint.Of(ws, []).Print!;

try
{
    Console.WriteLine("1. the code fingerprint");
    {
        var ws = Fresh();
        Write(ws, "src/a.php", "<?php echo 1;");
        var first = Print(ws);
        Check(Print(ws) == first, "the same files give the same fingerprint");
        Write(ws, "src/a.php", "<?php  echo 1;\n");
        Check(Print(ws).Strict != first.Strict && Print(ws).Meaning == first.Meaning, "whitespace only: another exact fingerprint, the same meaning");
        Write(ws, "src/a.php", "<?php echo 2;");
        Check(Print(ws).Meaning != first.Meaning, "another content: another meaning");
        var now = Print(ws);
        Write(ws, "database/database.sqlite", "rows");
        Write(ws, "storage/framework/cache/x", "cache");
        Write(ws, "vendor/lib/x.php", "dependency");
        Write(ws, ".aio-tmp/run/t/x", "temp");
        Write(ws, ".phpunit.result.cache", "{}");
        Write(ws, "public/build/app.js", "built");
        Check(Print(ws) == now, "data, caches, dependencies, temporary files and build output are not part of the code");
        Write(ws, "tests/b.php", "<?php // test");
        Check(Print(ws).Strict != now.Strict, "a new source file changes it");
        Check(WorkspacePrint.Of(Path.Combine(ws, "nowhere"), []) is { Print: null, Why: not null }, "no workspace: no fingerprint, and why");
        using (new FileStream(Path.Combine(ws, "src/a.php"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(WorkspacePrint.Of(ws, []) is { Print: null, Why: not null }, "a file that cannot be read: no fingerprint (nothing is claimed)");
    }

    Console.WriteLine("2. the authorized commands");
    {
        var (list, error) = VerifyCommands.Parse("build: npm run build\ntest: php artisan test\n\nnpm test");
        Check(error is null && list.Select(c => $"{c.Id} {c.Kind} {c.Command}").SequenceEqual(["V1 build npm run build", "V2 test php artisan test", "V3 test npm test"]), "one command per line, build or test (test when not said)");
        Check(VerifyCommands.Parse("test: git push origin main").Error is not null && VerifyCommands.Parse("build: npm publish").Error is not null, "an external action is never an authorized verification");
        Check(VerifyCommands.Parse(string.Join("\n", Enumerable.Range(1, 11).Select(i => "test: t" + i))).Error is not null && VerifyCommands.Parse(new string('x', 400)).Error is not null, "at most 10 commands of 300 characters");
        Check(VerifyCommands.Parse("").Error is null && VerifyCommands.Parse("  ").Commands.Count == 0, "empty is none");
        var board = new TaskBoard("wf", Fresh());
        board.Add(new TaskInput("Cart", "d", TaskPriority.Medium, ["works"], [], null, TaskState.Pending), null, out var t);
        t!.Tests = [new TaskCheck { Id = "T1", Text = "php artisan test" }, new TaskCheck { Id = "T2", Text = "check the page by eye" }];
        board.Project.Architecture = Contracts.ToJson(new ArchitectContract("s", [], [], [], [], [], new ArchCommands("npm run build", "php artisan test", "php artisan serve"), [], []));
        Check(VerifyCommands.Suggest(board) == "build: npm run build\ntest: php artisan test", "suggested from the Architect's commands and the required tests that are commands: " + VerifyCommands.Suggest(board));
    }

    Console.WriteLine("3. running them: passed, failed, reuse, environment");
    {
        var ws = Fresh();
        Write(ws, "src/a.php", "v1");
        var store = new VerificationStore(Path.Combine(temp, "records-" + Guid.NewGuid().ToString("N")[..6] + ".json"));
        var fake = new FakeSandbox();
        var commands = VerifyCommands.Parse("test: php artisan test\nbuild: npm run build").Commands;
        var service = new VerificationService(fake, store, ws, []);
        var ok = await service.RunAsync(commands, CancellationToken.None);
        Check(ok is { Passed: true, Infra: null } && ok.Records.Count == 2 && ok.Print == Print(ws), "both pass: Passed, stamped with the code they ran on");
        Check(fake.Ran.SequenceEqual(["npm run build", "php artisan test"]), "builds run before tests");
        fake.Ran.Clear();
        var again = await service.RunAsync(commands, CancellationToken.None);
        Check(again.Passed && fake.Ran.Count == 0, "the same code: the passing results are reused, nothing runs");
        Write(ws, "src/a.php", "v2");
        fake.Answer = c => c.Contains("artisan") ? new SandboxRun(1, "FAILED  Tests\\CartTest > adds an item\nTests: 1 failed, 62 passed", null, 5) : new SandboxRun(0, "built", null, 5);
        var bad = await service.RunAsync(commands, CancellationToken.None);
        Check(!bad.Passed && bad.Infra is null && fake.Ran.Count == 2, "changed code: run again; a non-zero exit is a failure of the application");
        var failed = bad.Records.Single(r => r.Outcome == VerificationOutcome.Failed);
        Check(failed.Tail.Contains("1 failed") && failed.Exit == 1 && bad.Failures.Single().Command == "php artisan test", "with the output tail and the exit code");
        fake.Ran.Clear();
        await service.RunAsync(commands, CancellationToken.None);
        Check(fake.Ran.SequenceEqual(["php artisan test"]), "a failure is not reused: it runs again (it costs no tokens)");
        Check(store.Load().Count >= 2 && store.Load().All(r => r.Id.StartsWith('V')), "the records are stored");

        fake.Answer = _ => new SandboxRun(1, "npm error getaddrinfo ENOTFOUND registry.npmjs.org", null, 5);
        Write(ws, "src/a.php", "v3");
        var offline = await service.RunAsync(commands, CancellationToken.None);
        Check(!offline.Passed && offline.Infra is not null && offline.Failures.Count == 0 && offline.Infra.Contains("npm run build"), "a download that cannot happen is the environment, not a defect, and names the command");
        fake.Answer = _ => new SandboxRun(1, "'php' is not recognized as an internal or external command", null, 5);
        Check((await service.RunAsync(commands, CancellationToken.None)) is { Infra: not null, Failures.Count: 0 }, "a missing tool is the environment too");
        fake.Answer = _ => new SandboxRun(null, "", "timed out after 600 s", 5);
        Check((await service.RunAsync(commands, CancellationToken.None)) is { Infra: not null, Passed: false }, "a run that could not finish is the environment");

        var blocked = new FakeSandbox { Probe = "writing outside the project was not blocked" };
        var refused = await new VerificationService(blocked, store, ws, []).RunAsync(commands, CancellationToken.None);
        Check(refused is { Passed: false, Infra: not null } && blocked.Ran.Count == 0 && refused.Infra.Contains("not blocked"), "a sandbox that cannot be confirmed: no command is started");

        var writes = new FakeSandbox();
        writes.Answer = _ => { Write(ws, "src/generated.php", "stamp"); return new SandboxRun(0, "ok", null, 1); };
        var generated = await new VerificationService(writes, store, ws, []).RunAsync(commands, CancellationToken.None);
        Check(generated.Passed && generated.Print == Print(ws), "a command that writes a source file: the results are for the code as it is afterwards");

        Write(ws, "src/a.php", "v4");
        var edits = new FakeSandbox();
        var ran = 0;
        edits.Answer = _ => { if (++ran == 1) Write(ws, "src/a.php", "edited while it ran"); return new SandboxRun(0, "ok", null, 1); };
        var moved = await new VerificationService(edits, store, ws, []).RunAsync(commands, CancellationToken.None);
        Check(moved.Passed && edits.Ran.Count == 4 && moved.Print == Print(ws), $"files that change while the commands run: they all run again on the code that is there ({edits.Ran.Count} runs)");

        Write(ws, "src/a.php", "v5");
        var always = new FakeSandbox();
        var stamp = 0;
        always.Answer = _ => { Write(ws, "src/stamp.php", "run " + ++stamp); return new SandboxRun(0, "ok", null, 1); };
        var unstable = await new VerificationService(always, store, ws, []).RunAsync(commands, CancellationToken.None);
        Check(unstable is { Passed: false, Records.Count: 0, Infra: not null } && unstable.Infra.Contains("excluded") && store.Passed(commands[0].Command, Print(ws)!.Strict) is null,
            "files that keep changing: no result counts and none is stored");
        Check((await new VerificationService(fake, store, ws, []).RunAsync([], CancellationToken.None)) is { Passed: false, Records.Count: 0 }, "no authorized command: nothing is verified");

        Write(ws, "src/a.php", "v6");
        var refusing = new FakeSandbox { Answer = _ => new SandboxRun(null, "", "outgoing connections are not blocked", 1) { Refused = true } };
        var closed = await new VerificationService(refusing, store, ws, []).RunAsync(commands, CancellationToken.None);
        Check(closed is { Passed: false, Records.Count: 0, Infra: not null } && closed.Infra.Contains("cannot be run safely") && closed.Infra.Contains("not blocked") && refusing.Ran.Count == 1,
            $"a run the sandbox refuses ends the verification: nothing else is started and nothing is recorded ({refusing.Ran.Count} runs, {closed.Infra})");
    }

    Console.WriteLine("4. what the evidence says (for the review key)");
    {
        var a = VerificationSignature.Of([new VerificationRecord { Command = "t", Outcome = VerificationOutcome.Passed, Exit = 0, Tail = "10 s" }], []);
        var b = VerificationSignature.Of([new VerificationRecord { Command = "t", Outcome = VerificationOutcome.Passed, Exit = 0, Tail = "12 s", Ms = 9, At = DateTime.UtcNow }], []);
        var c = VerificationSignature.Of([new VerificationRecord { Command = "t", Outcome = VerificationOutcome.Failed, Exit = 1 }], []);
        var d = VerificationSignature.Of([new VerificationRecord { Command = "t", Outcome = VerificationOutcome.Passed, Exit = 0 }, new VerificationRecord { Command = "u", Outcome = VerificationOutcome.Passed, Exit = 0 }], []);
        Check(a == b && a != c && a != d, "timings and wording do not change it; another outcome or another check does");
    }

    Console.WriteLine("4b. the command starts only after the network check confirmed the block (no Codex)");
    {
        foreach (var (check, starts, what) in new[] { ("exit 0", false, "a check that ends well without confirming"), ("this is { not powershell", false, "a broken check"),
                 ("exit 1", false, "a check that found the network open"), ("exit 42", true, "only the check's own confirmation") })
        {
            var ws = Fresh();
            var folder = Path.Combine(ws, "run"); Directory.CreateDirectory(Path.Combine(folder, "t"));
            File.WriteAllText(Path.Combine(folder, "run.cmd"), CodexSandbox.Script("echo ran> ran.txt"));
            File.WriteAllText(Path.Combine(folder, "net.ps1"), check);
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c run\\run.cmd") { WorkingDirectory = ws, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit();
            Check(File.Exists(Path.Combine(ws, "ran.txt")) == starts, $"{what}: the command {(starts ? "starts" : "is not started")}");
        }
    }

    Console.WriteLine("5. the real command sandbox");
    {
        var ws = Fresh();
        var sandbox = new CodexSandbox();
        var probe = await sandbox.ProbeAsync(ws, CancellationToken.None);
        if (probe is not null && probe.Contains("Codex was not found")) Console.WriteLine("  SKIPPED: Codex is not installed here.");
        else
        {
            Check(probe is null, "writing inside works and writing outside is blocked: " + probe);
            var seven = await sandbox.RunAsync("cmd /c exit 7", ws, TimeSpan.FromSeconds(60), CancellationToken.None);
            Check(seven is { Exit: 7, Infra: null }, $"the exit code comes through ({seven.Exit} {seven.Infra} {seven.Output})");
            var temporary = await sandbox.RunAsync("echo %TEMP%", ws, TimeSpan.FromSeconds(60), CancellationToken.None);
            Check(temporary.Exit == 0 && temporary.Output.Contains(".aio-tmp") && !Directory.Exists(Path.Combine(ws, ".aio-tmp")), "TEMP is a folder inside the project, removed afterwards: " + temporary.Output.Trim());
            var net = await sandbox.RunAsync("curl.exe --noproxy * -s -m 8 -o NUL http://example.com", ws, TimeSpan.FromSeconds(60), CancellationToken.None);
            Check(net is { Exit: not 0, Refused: false } && net.Exit is not null, $"a direct connection (no proxy) cannot leave the computer ({net.Exit} {net.Output.Trim()})");
            Check(!temporary.Output.Contains("AIO-NETWORK"), "the check's own line is not part of a command's output");

            // the other Windows sandbox mode only points tools at a dead proxy: a direct connection leaves. It must be refused.
            var weak = new CodexSandbox(SecurityConfig.Overrides(SandboxMode.WorkspaceWrite) + " -c windows.sandbox=unelevated");
            var refused = await weak.ProbeAsync(ws, CancellationToken.None);
            Check(refused is not null && refused.Contains("not blocked") && refused.Contains("elevated"), "a sandbox that does not block connections is refused, and the message says what to set: " + refused);
            var held = await weak.RunAsync("echo ran> ran.txt", ws, TimeSpan.FromSeconds(60), CancellationToken.None);
            Check(held is { Refused: true, Exit: null, Infra: not null } && !File.Exists(Path.Combine(ws, "ran.txt")), $"and the command itself is never started there ({held.Refused} {held.Exit})");
            var slow = await sandbox.RunAsync("ping -n 30 127.0.0.1 >nul", ws, TimeSpan.FromSeconds(3), CancellationToken.None);
            Check(slow.Infra is not null && slow.Infra.Contains("timed out") && slow.TimedOut, "a command that runs too long is stopped");

            // the output is told while the command runs, each stream as itself, and never the network check's own line
            var seen = new List<(string Line, bool Error, DateTime At)>();
            var told = await sandbox.RunAsync("cmd /c \"echo first& echo oops 1>&2& ping -n 5 127.0.0.1 >nul& echo last\"", ws, TimeSpan.FromSeconds(60),
                (line, error) => { lock (seen) seen.Add((line.Trim(), error, DateTime.UtcNow)); }, CancellationToken.None);
            var end = DateTime.UtcNow;
            Check(told.Exit == 0 && seen.Any(s => s is { Line: "first", Error: false }) && seen.Any(s => s is { Line: "oops", Error: true }) && seen.Any(s => s.Line == "last") && !seen.Any(s => s.Line.Contains("AIO-NETWORK")),
                $"every line is told, stderr as stderr ({told.Exit}: {string.Join(" / ", seen.Select(s => s.Line))})");
            Check(seen.Count > 0 && end - seen.First(s => s.Line == "first").At > TimeSpan.FromSeconds(2), "and as it is printed, not when the command ends");
        }
    }
}
finally { try { Directory.Delete(temp, true); } catch { } }
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;

sealed class FakeSandbox : ICommandSandbox
{
    public List<string> Ran { get; } = [];
    public string? Probe { get; set; }
    public Func<string, SandboxRun> Answer { get; set; } = _ => new SandboxRun(0, "ok", null, 5);
    public Task<string?> ProbeAsync(string workspace, CancellationToken ct) => Task.FromResult(Probe);
    public Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct) { Ran.Add(command); return Task.FromResult(Answer(command)); }
}
