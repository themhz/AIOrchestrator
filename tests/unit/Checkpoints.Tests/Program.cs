// Tests of Phase 4 (checkpoints, recovery and test evidence): the policy of what is never captured, the index, the shadow repository, the file
// snapshots, taking and restoring checkpoints, test evidence and the no-progress rule. Temporary folders only; the shadow tests use the real git.exe.
// Run: dotnet run --project tests/unit/Checkpoints.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-checkpoints-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
string Fresh(string name) { var d = Path.Combine(temp, name); Directory.CreateDirectory(d); return d; }

Console.WriteLine("1. the policy: what is never captured");
{
    var secrets = new[] { ".env", ".env.local", "a/id_rsa", "x.pem", "k/server.key", "node_modules/a.js", ".git/config", "src/bin/x.dll", "a/b/.ssh/known_hosts", "appsettings.Production.local.json", "debug.log", "credentials.json" };
    Check(secrets.All(p => CheckpointPolicy.IsExcluded(p)), "secrets, keys, credentials, dependencies, build output and temp files are excluded: " + string.Join(" ", secrets.Where(p => !CheckpointPolicy.IsExcluded(p))));
    var normal = new[] { "src/app.cs", "environment.md", "README.md", "src/keyboard.cs", "docs/build-notes.md" };
    Check(normal.All(p => !CheckpointPolicy.IsExcluded(p)), "ordinary files are not: " + string.Join(" ", normal.Where(p => CheckpointPolicy.IsExcluded(p))));
    Check(CheckpointPolicy.IsExcluded("secret-plans/a.txt", ["secret-*"]) && CheckpointPolicy.IsExcluded("docs/private/a.txt", ["docs/private"]) && !CheckpointPolicy.IsExcluded("docs/public/a.txt", ["docs/private"]),
          "the person's patterns add exclusions (a name or a path)");
    Check(CheckpointPolicy.IsExcluded(".env", []) && CheckpointPolicy.IsExcluded("node_modules/x", ["something"]), "the defaults can never be removed (a user list only adds)");
    Check(new[] { "..\\x", "../x", "C:\\x", "/etc/passwd", "a/../../b", "\\\\server\\share\\f", "a/b:stream" }.All(p => CheckpointPolicy.SafeRelative(p) is null && CheckpointPolicy.IsExcluded(p)), "traversal, absolute, UNC and stream paths are never safe and never captured");
    Check(CheckpointPolicy.SafeRelative("src\\a\\b.cs") == "src/a/b.cs", "a relative Windows path is normalised");
    Check(new[] { "!keep", "#c", "/abs", "..\\x", "a:b", "" }.All(p => CheckpointPolicy.ValidatePattern(p) is not null) && CheckpointPolicy.ValidatePattern("*.bak") is null
          && CheckpointPolicy.ValidateUser(Enumerable.Range(0, 101).Select(i => "p" + i)) is not null, "a pattern can only exclude: no negation, comment, absolute path or traversal; at most 100");
    Check(CheckpointPolicy.GitExclude(["*.bak"]).Contains("node_modules/") && CheckpointPolicy.GitExclude(["*.bak"]).Contains("\n*.bak\n") && !CheckpointPolicy.GitExclude(["!x"]).Contains("!x"), "the Git exclude file carries the same rules, never a negation");
}

Console.WriteLine("2. the checkpoint index");
{
    var store = new CheckpointStore(Fresh("store1"));
    Check(store.List("wf", null).Count == 0, "no file: no checkpoints (an old project loads)");
    var a = store.Add("wf", null, "initial", CheckpointKind.Shadow, "abc123", 3, "Baseline");
    var b = store.Add("wf", null, "task-1", CheckpointKind.Shadow, "def456", 5, "T1: password=hunter2secret done", "includes external changes");
    Check(a.Id == "C1" && b.Id == "C2" && store.List("wf", null).Count == 2 && store.Latest("wf", null)!.Id == "C2", "ids count up; the index round-trips");
    Check(!store.Find("wf", null, "C2")!.Summary.Contains("hunter2secret"), "texts are redacted: " + store.Find("wf", null, "C2")!.Summary);
    store.SaveCopy("wf", null, "C2", "board.json", "{\"a\":1}");
    Check(store.ReadCopy("wf", null, "C2", "board.json") == "{\"a\":1}" && store.ReadCopy("wf", null, "C2", "memory.json") is null, "the board copy round-trips; a missing copy is null");
    var threw = false; try { store.SaveCopy("wf", null, "..\\x", "board.json", "{}"); } catch (ArgumentException) { threw = true; }
    Check(threw, "a copy outside the checkpoint folder is refused");
    for (var i = 3; i <= 9; i++) store.Add("wf", null, "task-" + i, CheckpointKind.Shadow, "r" + i, 1, "s");
    store.SaveCopy("wf", null, "C1", "board.json", "{}");
    var removed = store.Prune("wf", null, 5);
    Check(removed.Count == 4 && store.List("wf", null).Select(c => c.Id).SequenceEqual(["C5", "C6", "C7", "C8", "C9"]) && !Directory.Exists(Path.Combine(store.CopiesFolder("wf", null), "C1")), "prune keeps the newest N and deletes the old copies");
    Check(store.Add("wf", null, "task-10", CheckpointKind.Shadow, "r", 1, "s").Id == "C10", "an id is never reused after a prune");
    var undo = store.Add("wf", null, "task-11", CheckpointKind.PreRestore, "u", 1, "before restore");
    for (var i = 0; i < 8; i++) store.Add("wf", null, "task-12", CheckpointKind.Shadow, "r", 1, "s");
    store.Prune("wf", null, 5);
    Check(store.Find("wf", null, undo.Id) is not null, "the undo of the latest restore survives a prune");
    File.WriteAllText(store.IndexPath("wf", null), "{ not json");
    var damaged = false; try { store.List("wf", null); } catch (InvalidDataException) { damaged = true; }
    var thrownOnAdd = false; try { store.Add("wf", null, "task-1", CheckpointKind.Shadow, "x", 1, "s"); } catch (InvalidDataException) { thrownOnAdd = true; }
    Check(damaged && thrownOnAdd && File.ReadAllText(store.IndexPath("wf", null)) == "{ not json", "a damaged index is refused and never overwritten");
    File.WriteAllText(store.IndexPath("wf", null), "{\"Version\":1,\"NextNumber\":2,\"Items\":[{\"Id\":\"../x\",\"TaskId\":\"T1\",\"Kind\":0,\"Ref\":\"a\",\"At\":\"2026-01-01T00:00:00Z\",\"Files\":1,\"Summary\":\"s\"}]}");
    var badId = false; try { store.List("wf", null); } catch (InvalidDataException) { badId = true; }
    Check(badId, "an invalid id in the file is refused on load");
}

Console.WriteLine("3. the board's checkpoint settings");
{
    var b = new TaskBoard("wf", null);
    Check(b.CheckpointKeepEffective == 20 && b.StallRoundsEffective == 2, "defaults: 20 checkpoints, 2 identical failures");
    Check(b.SetCheckpointKeep(4) is not null && b.SetCheckpointKeep(101) is not null && b.SetCheckpointKeep(30) is null && b.CheckpointKeepEffective == 30 && b.SetCheckpointKeep(null) is null && b.CheckpointKeepEffective == 20, "checkpoints kept: 5 to 100 or empty");
    Check(b.SetStallRounds(1) is not null && b.SetStallRounds(6) is not null && b.SetStallRounds(0) is null && b.StallRoundsEffective == 0 && b.SetStallRounds(4) is null && b.StallRoundsEffective == 4, "no-progress limit: 0 or 2 to 5");
    Check(b.SetCheckpointExcludes(["*.bak", " docs/private ", "*.BAK"]) is null && b.Project.CheckpointExcludes.SequenceEqual(["*.bak", "docs/private"]) && b.SetCheckpointExcludes(["!x"]) is not null && b.Project.CheckpointExcludes.Count == 2, "exclude patterns are trimmed, deduplicated and validated");
    var again = TaskBoard.Parse(b.ToJson(), "wf", null);
    Check(again.Project.CheckpointKeep == null && again.StallRoundsEffective == 4 && again.Project.CheckpointExcludes.Count == 2, "the settings round-trip");
    var old = TaskBoard.Parse(new TaskBoard("wf", null).ToJson().Replace("\"checkpointExcludes\": [],", ""), "wf", null);
    Check(old.CheckpointKeepEffective == 20 && old.Project.CheckpointExcludes.Count == 0, "a board from before Phase 4 loads unchanged");
    Check(b.ToJson().Contains("\"stallRounds\": 4"), "(the stored name is camelCase)");
    var bad = false; try { TaskBoard.Parse(b.ToJson().Replace("\"stallRounds\": 4", "\"stallRounds\": 9"), "wf", null); } catch (InvalidDataException) { bad = true; }
    Check(bad, "an invalid stored setting is refused on load");
}

Console.WriteLine("4. the workspace scan and the shadow Git repository");
{
    string Sha(string dir) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Select(f => f[dir.Length..] + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))) : []))));
    void Write(string root, string rel, string text) { var f = Path.Combine(root, rel.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
    string Tree(string root) => string.Join(",", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => f[(root.Length + 1)..].Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal));
    async Task<string> Listed(string ws, string shadow, string home, string commit) => string.Join(",", (await GitCli.RunShadowAsync(ws, shadow, home, ["ls-tree", "-r", "--name-only", commit], default)).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).OrderBy(x => x, StringComparer.Ordinal));

    Check(ShadowRepo.Available, "git.exe is available for these tests");
    var ws = Fresh("ws1"); var home = Fresh("home1"); var shadow = Path.Combine(home, "k.shadow");
    Write(ws, "src/app.cs", "class A {}\r\n"); Write(ws, "README.md", "hi\n"); Write(ws, ".env", "KEY=1\n"); Write(ws, "node_modules/x/index.js", "x"); Write(ws, "secrets/id_rsa", "PRIVATE");
    Write(ws, "docs/.gitattributes", "* export-ignore\n"); Write(ws, "docs/a.txt", "a\n");
    Check(CheckpointPolicy.IsExcluded("secrets/id_rsa"), "(the fixture's secret is excluded)");
    var before = Tree(ws);
    var repo = new ShadowRepo(ws, shadow, home);
    var c1 = await repo.CommitAsync("initial", default);
    Check(c1.Error is null && c1.Commit is { Length: >= 40 } && c1.Files == 4, $"a commit captures the capturable files ({c1.Files}): {c1.Error}");
    Check(Tree(ws) == before && !Directory.Exists(Path.Combine(ws, ".git")), "the workspace is untouched (no .git, no new file)");
    var listed = await Listed(ws, shadow, home, c1.Commit!);
    Check(listed == "README.md,docs/.gitattributes,docs/a.txt,src/app.cs", "only capturable files are in the commit; no .env, key or node_modules: " + listed);

    // restore: change, add, delete; an excluded file is neither restored nor deleted
    Write(ws, "src/app.cs", "class B {}\n"); Write(ws, "src/new.cs", "new"); File.Delete(Path.Combine(ws, "README.md")); Write(ws, ".env", "KEY=2\n");
    var changed = await repo.ChangedSinceAsync(c1.Commit!, default);
    Check(changed.Error is null && string.Join(",", changed.Files.Select(f => f.Status + f.Path).OrderBy(x => x, StringComparer.Ordinal)) == "Asrc/new.cs,DREADME.md,Msrc/app.cs",
          "the changes since a checkpoint are listed (.env is not): " + string.Join(",", changed.Files.Select(f => f.Status + f.Path)));
    var restored = await repo.RestoreAsync(c1.Commit!, default);
    Check(restored.Error is null && restored.Result!.Complete && Tree(ws) == string.Join(",", new[] { "README.md", "docs/.gitattributes", "docs/a.txt", ".env", "node_modules/x/index.js", "secrets/id_rsa", "src/app.cs" }.OrderBy(x => x, StringComparer.Ordinal)),
          "restore returns changed and deleted files and removes files added later: " + Tree(ws));
    Check(File.ReadAllText(Path.Combine(ws, ".env")) == "KEY=2\n" && File.ReadAllText(Path.Combine(ws, "secrets", "id_rsa")) == "PRIVATE" && File.ReadAllText(Path.Combine(ws, "node_modules", "x", "index.js")) == "x", "excluded files are never restored over and never deleted");
    Check(File.ReadAllBytes(Path.Combine(ws, "src", "app.cs")).SequenceEqual("class A {}\r\n"u8.ToArray()) && File.Exists(Path.Combine(ws, "docs", "a.txt")), "bytes come back exactly (CRLF kept) and a .gitattributes with export-ignore changes nothing");

    // a workspace that is already a Git repository with a hook and its own core.hooksPath
    var ws2 = Fresh("ws2"); var home2 = Fresh("home2");
    foreach (var gitArgs in new[] { "init -q", "config core.hooksPath .githooks", "config user.name t", "config user.email t@t" })
    { var psi = new System.Diagnostics.ProcessStartInfo("git", gitArgs) { WorkingDirectory = ws2, CreateNoWindow = true, UseShellExecute = false }; System.Diagnostics.Process.Start(psi)!.WaitForExit(); }
    Write(ws2, ".githooks/pre-commit", "#!/bin/sh\necho ran > ../hook-ran.txt\n"); Write(ws2, ".githooks/post-checkout", "#!/bin/sh\necho ran > ../hook-ran.txt\n"); Write(ws2, "a.txt", "1");
    var gitBefore = Sha(Path.Combine(ws2, ".git"));
    var repo2 = new ShadowRepo(ws2, Path.Combine(home2, "k.shadow"), home2);
    var d1 = await repo2.CommitAsync("one", default);
    Write(ws2, "a.txt", "2"); var d2 = await repo2.CommitAsync("two", default);
    var rr = await repo2.RestoreAsync(d1.Commit!, default);
    Check(d1.Error is null && d2.Error is null && rr.Error is null && File.ReadAllText(Path.Combine(ws2, "a.txt")) == "1", $"commit, commit and restore work in a workspace that is a Git repository: {d1.Error}{d2.Error}{rr.Error}");
    Check(Sha(Path.Combine(ws2, ".git")) == gitBefore, "the workspace's own .git is byte-identical afterwards");
    Check(!File.Exists(Path.Combine(ws2, "hook-ran.txt")) && !File.Exists(Path.Combine(Path.GetDirectoryName(ws2)!, "hook-ran.txt")), "no hook of the workspace ran");
    Check(!(await Listed(ws2, Path.Combine(home2, "k.shadow"), home2, d1.Commit!)).Contains(".git/"), "nothing of the workspace's .git is in the shadow");

    // the scan: links, repositories of their own, large files, a workspace with too many files
    var ws3 = Fresh("ws3");
    Write(ws3, "ok.txt", "1"); Write(ws3, "sub/repo/.git/HEAD", "ref"); Write(ws3, "sub/repo/code.cs", "x"); File.WriteAllBytes(Path.Combine(ws3, "big.bin"), new byte[WorkspaceScan.MaxFileBytes + 1]);
    var outside = Fresh("outside"); Write(outside, "secret.txt", "s");
    var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{Path.Combine(ws3, "link")}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!; mk.WaitForExit();
    var scan = WorkspaceScan.Run(ws3);
    Check(scan.Error is null && string.Join(",", scan.Files) == "ok.txt", "the scan lists only ok.txt: " + string.Join(",", scan.Files));
    Check(scan.Skipped.Any(x => x.Contains("big.bin")) && scan.Skipped.Any(x => x.Contains("repository of its own")) && (!Directory.Exists(Path.Combine(ws3, "link")) || scan.Skipped.Any(x => x.Contains("link"))), "what it left out is listed with the reason: " + string.Join(" | ", scan.Skipped));
    var restoreBig = RestoreWriter.Apply(ws3, null, [("link/evil.txt", () => [1, 2, 3])]);
    Check(!File.Exists(Path.Combine(outside, "evil.txt")) && restoreBig.Failed.Count == 1, "a restore never writes through a link out of the workspace: " + string.Join(";", restoreBig.Failed));
    var ws4 = Fresh("ws4"); for (var i = 0; i <= WorkspaceScan.MaxFiles; i++) File.WriteAllText(Path.Combine(ws4, $"f{i}.txt"), "");
    Check(WorkspaceScan.Run(ws4).Error is { } tooMany && tooMany.Contains("20,000"), "too many files: refused with the reason, never a partial scan");
    var ws5 = Fresh("ws5"); Directory.CreateDirectory(Path.Combine(ws5, "node_modules")); for (var i = 0; i < 3000; i++) File.WriteAllText(Path.Combine(ws5, "node_modules", $"m{i}.js"), ""); Write(ws5, "a.cs", "x");
    var sw = System.Diagnostics.Stopwatch.StartNew(); var scan5 = WorkspaceScan.Run(ws5); sw.Stop();
    Check(string.Join(",", scan5.Files) == "a.cs" && sw.ElapsedMilliseconds < 500, $"a node_modules folder is never entered ({sw.ElapsedMilliseconds} ms)");

    // the shadow's place is validated like a worktree path
    var home6 = Fresh("home6");
    Check((await new ShadowRepo(ws, Path.Combine(ws, "inside.shadow"), ws).EnsureAsync(default)) is not null, "a shadow inside the workspace is refused");
    Check((await new ShadowRepo(ws, Path.Combine(home6, "sub", "k.shadow"), home6).EnsureAsync(default)) is not null, "a shadow that is not directly inside its home is refused");
    Check((await new ShadowRepo(ws, Path.Combine(home6, "k.git"), home6).EnsureAsync(default)) is not null, "a folder not named .shadow is refused");
    var target = Fresh("elsewhere");
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{Path.Combine(home6, "l.shadow")}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!.WaitForExit();
    Check((await new ShadowRepo(ws, Path.Combine(home6, "l.shadow"), home6).EnsureAsync(default)) is not null && !File.Exists(Path.Combine(target, "HEAD")), "a shadow that is a link is refused (nothing is created through it)");
    Check((await repo.ChangedSinceAsync("--output=x", default)).Error is not null && (await repo.RestoreAsync("HEAD; rm", default)).Error is not null, "a commit id that is not a hash is refused (no option injection)");
}

Console.WriteLine("5. file snapshots (no Git)");
{
    void Write(string root, string rel, string text) { var f = Path.Combine(root, rel.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
    string Tree(string root) => string.Join(",", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => f[(root.Length + 1)..].Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal));
    var ws = Fresh("sw1"); var home = Fresh("sh1"); var dir = Path.Combine(home, "k.snapshots");
    Write(ws, "a.cs", "A1"); Write(ws, "b.cs", "B1"); Write(ws, "sub/c.cs", "C1"); Write(ws, ".env", "KEY=1"); Write(ws, "node_modules/m.js", "m");
    var snaps = new FileSnapshots(ws, dir, home);
    var s1 = snaps.Take();
    Check(s1.Error is null && s1.Id == "S1" && s1.Files == 3, $"a snapshot holds the capturable files ({s1.Files}): {s1.Error}");
    var blobs = () => Directory.GetFiles(Path.Combine(dir, "blobs")).Length;
    Check(blobs() == 3, "three blobs");
    Write(ws, "b.cs", "B2");
    var s2 = snaps.Take();
    Check(s2.Id == "S2" && blobs() == 4, "only the changed file takes new space (4 blobs)");
    var changed = snaps.ChangedSince("S1");
    Write(ws, "new.cs", "N"); File.Delete(Path.Combine(ws, "sub", "c.cs"));
    var changed2 = snaps.ChangedSince("S2");
    Check(changed.Files.Count == 1 && changed.Files[0] is { Status: "M", Path: "b.cs" } && string.Join(",", changed2.Files.Select(f => f.Status + f.Path).OrderBy(x => x)) == "Anew.cs,Dsub/c.cs", "changes since a snapshot: " + string.Join(",", changed2.Files.Select(f => f.Status + f.Path)));
    Write(ws, ".env", "KEY=2");
    var r = snaps.Restore("S1");
    Check(r.Error is null && r.Result!.Complete && File.ReadAllText(Path.Combine(ws, "b.cs")) == "B1" && File.ReadAllText(Path.Combine(ws, "sub", "c.cs")) == "C1" && !File.Exists(Path.Combine(ws, "new.cs")), "restore round-trips: changed back, deleted returned, added removed");
    Check(File.ReadAllText(Path.Combine(ws, ".env")) == "KEY=2" && Tree(ws).Contains("node_modules/m.js"), "excluded files are neither restored over nor deleted");
    Check(snaps.Restore("S9").Error is not null && snaps.Restore("..\\x").Error is not null, "an unknown or invalid snapshot id is refused");
    var tooSmall = new FileSnapshots(Fresh("sw2"), Path.Combine(Fresh("sh2"), "k.snapshots"), Path.GetDirectoryName(Path.Combine(temp, "sh2", "k.snapshots"))!) { MaxStoreBytes = 5 };
    Check(tooSmall.Take().Error is null, "(an empty workspace fits any cap)");
    var ws3 = Fresh("sw3"); var home3 = Fresh("sh3"); Write(ws3, "big.txt", "0123456789");
    var capped = new FileSnapshots(ws3, Path.Combine(home3, "k.snapshots"), home3) { MaxStoreBytes = 5 }.Take();
    Check(capped.Error is not null && capped.Id is null && !Directory.GetFiles(Path.Combine(home3, "k.snapshots", "manifests")).Any(), "over the size cap: refused, and no partial snapshot is left: " + capped.Error);
    var ws4 = Fresh("sw4"); var home4 = Fresh("sh4"); Write(ws4, "locked.txt", "x");
    using (var hold = new FileStream(Path.Combine(ws4, "locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    { var locked = new FileSnapshots(ws4, Path.Combine(home4, "k.snapshots"), home4).Take(); Check(locked.Error is not null && locked.Id is null, "a locked file refuses the snapshot (never a partial one): " + locked.Error); }
    Check(new FileSnapshots(ws, Path.Combine(ws, "x.snapshots"), ws).Take().Error is not null, "snapshots inside the workspace are refused");
    File.WriteAllText(Path.Combine(dir, "manifests", "S3.json"), "{\"..\\x\":\"" + new string('a', 64) + "\"}");
    Check(snaps.Restore("S3").Error is not null, "a manifest with an unsafe path is refused");
    var freed = snaps.Retain(["S2"]);
    Check(!File.Exists(Path.Combine(dir, "manifests", "S1.json")) && File.Exists(Path.Combine(dir, "manifests", "S2.json")) && freed > 0 && blobs() == 3, "retain keeps the chosen snapshots and the blobs they use");
}

Console.WriteLine("6. test evidence and its reuse");
{
    void Write(string root, string rel, string text) { var f = Path.Combine(root, rel.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
    var ws = Fresh("ev1"); var home = Fresh("evh1"); var file = Path.Combine(home, "k.evidence.json");
    Write(ws, "src/a.cs", "A1"); Write(ws, "src/b.cs", "B1"); Write(ws, "package-lock.json", "{}"); Write(ws, "tsconfig.json", "{}"); Write(ws, ".env", "KEY");
    TaskItem Task(string id, params string[] files) => new() { Id = id, Title = "t", Files = [.. files], Tests = [new TaskCheck { Id = "T1", Text = "git --version" }] };
    var ev = new TestEvidence(file, ws);
    var seen = new CommandEvidence { Command = "git --version password=hunter2secret", ExitCode = 0, Role = "review", Round = 0, At = DateTime.UtcNow };
    var t1 = Task("task-1", "src/a.cs", "./src/b.cs", ".env");
    Check(ev.Covered(t1).SequenceEqual(["src/a.cs", "src/b.cs"]), "the covered files: planned ones, a leading ./ dropped, an excluded one (.env) never read");
    var (rec, why) = ev.Capture(t1, t1.Tests[0], seen);
    Check(rec is not null && rec.Id == "E1" && rec.Files.Count == 2 && rec.Manifests.ContainsKey("package-lock.json") && rec.Config.ContainsKey("tsconfig.json") && rec.Tools.ContainsKey("git") && !rec.Command.Contains("hunter2secret"), $"evidence is stored with files, manifests, config and tool hashes, redacted: {why}");
    Check(ev.Reusable(t1).ContainsKey("T1") && ev.Check(rec!).Valid, "unchanged: it is reused");
    Check(ev.Reusable(Task("task-1", "src/a.cs")).ContainsKey("T1"), "a task whose files it covers can reuse it");
    Check(!ev.Reusable(Task("task-2", "src/a.cs", "src/other.cs")).ContainsKey("T1") && ev.Reusable(Task("task-3")).Count == 0, "a task with a file the evidence did not cover, or with no known files: not reused");
    Check(!ev.Reusable(new TaskItem { Id = "task-4", Title = "t", Files = ["src/a.cs"], Tests = [new TaskCheck { Id = "T1", Text = "git status" }] }).ContainsKey("T1"), "another test command: not reused");

    Write(ws, "src/a.cs", "A2");
    var c1 = ev.Check(rec!);
    Check(!c1.Valid && c1.Why!.Contains("a file changed: src/a.cs") && ev.Reusable(t1).Count == 0, "a covered file changed: stale - " + c1.Why);
    Write(ws, "src/a.cs", "A1");
    Check(ev.Check(rec!).Valid, "(restored to the same bytes: valid again - the fingerprint is the content)");
    Write(ws, "package-lock.json", "{ \"v\": 2 }");
    Check(ev.Check(rec!) is { Valid: false, Why: var w2 } && w2!.Contains("dependency manifest changed: package-lock.json"), "a lock file changed: stale");
    Write(ws, "package-lock.json", "{}"); Write(ws, "package.json", "{}");
    Check(ev.Check(rec!) is { Valid: false, Why: var w3 } && w3!.Contains("package.json"), "a new manifest appeared: stale");
    File.Delete(Path.Combine(ws, "package.json")); Write(ws, "tsconfig.json", "{ \"strict\": true }");
    Check(ev.Check(rec!) is { Valid: false, Why: var w4 } && w4!.Contains("configuration file changed: tsconfig.json"), "a configuration file changed: stale");
    Write(ws, "tsconfig.json", "{}"); File.Delete(Path.Combine(ws, "src", "b.cs"));
    Check(ev.Check(rec!) is { Valid: false, Why: var w5 } && w5!.Contains("src/b.cs"), "a covered file was deleted: stale");
    Write(ws, "src/b.cs", "B1");
    Check(ev.Check(rec!).Valid && ev.Status().Count == 1 && ev.Status()[0].Valid, "(all back: valid; the panel's status lists it)");

    // tools: found on the PATH only outside the workspace; a changed executable is a changed hash; an unknown tool means no evidence
    var oldPath = Environment.GetEnvironmentVariable("PATH");
    var bin = Fresh("evbin"); File.WriteAllBytes(Path.Combine(bin, "faketool.exe"), [1, 2, 3]);
    var inside = Path.Combine(ws, "tools"); Directory.CreateDirectory(inside); File.WriteAllBytes(Path.Combine(inside, "insidetool.exe"), [9]);
    Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + inside + Path.PathSeparator + oldPath);
    try
    {
        var t5 = new TaskItem { Id = "task-5", Title = "t", Files = ["src/a.cs"], Tests = [new TaskCheck { Id = "T1", Text = "faketool run --all" }] };
        var (r5, why5) = ev.Capture(t5, t5.Tests[0], seen);
        Check(r5 is not null && r5.Tools.ContainsKey("faketool"), "a tool found on the PATH is fingerprinted by its executable's hash: " + why5);
        File.WriteAllBytes(Path.Combine(bin, "faketool.exe"), [1, 2, 3, 4]);
        Check(ev.Check(r5!) is { Valid: false, Why: var w6 } && w6!.Contains("a tool changed: faketool"), "the executable changed (same name): stale");
        var t6 = new TaskItem { Id = "task-6", Title = "t", Files = ["src/a.cs"], Tests = [new TaskCheck { Id = "T1", Text = "insidetool go" }] };
        var (r6, why6) = ev.Capture(t6, t6.Tests[0], seen);
        Check(r6 is null && why6!.Contains("was not found"), "a tool that lives inside the workspace is never used: no evidence: " + why6);
    }
    finally { Environment.SetEnvironmentVariable("PATH", oldPath); }
    var t7 = new TaskItem { Id = "task-7", Title = "t", Files = ["src/a.cs"], Tests = [new TaskCheck { Id = "T1", Text = "nosuchtool-xyz --run" }] };
    Check(ev.Capture(t7, t7.Tests[0], seen).Record is null, "freshness cannot be established (tool not found): no evidence, the test is simply run again");
    Check(TestEvidence.ToolsOf("cd app && npm test | tee out") is var tools && string.Join(",", tools) == "node,npm,tee", "the tools of a command line: " + string.Join(",", TestEvidence.ToolsOf("cd app && npm test | tee out")));

    // a file too large to fingerprint, a damaged store
    File.WriteAllBytes(Path.Combine(ws, "src", "huge.bin"), new byte[TestEvidence.MaxFileBytes + 1]);
    var t8 = new TaskItem { Id = "task-8", Title = "t", Files = ["src/huge.bin"], Tests = [new TaskCheck { Id = "T1", Text = "git --version" }] };
    Check(ev.Capture(t8, t8.Tests[0], seen).Record is null, "a covered file over 5 MB: freshness cannot be established, no evidence");
    var before = ev.Load().Count;
    File.WriteAllText(file, "{ damaged");
    var ev2 = new TestEvidence(file, ws);
    Check(ev2.Load().Count == 0 && ev2.Damaged && ev2.Capture(t1, t1.Tests[0], seen).Record is null && File.ReadAllText(file) == "{ damaged", "a damaged evidence file is ignored and never overwritten");

    // the Reviewer's prompt
    var task = new TaskItem { Id = "task-9", Title = "Cart", Description = "d", AcceptanceCriteria = ["works"], CriteriaIds = ["AC1"], Tests = [new TaskCheck { Id = "T1", Text = "git --version" }, new TaskCheck { Id = "T2", Text = "git status" }] };
    var plain = TaskPrompts.Review("Reqs", task, "Dev", contract: true);
    var withNull = TaskPrompts.Review("Reqs", task, "Dev", contract: true, reused: null);
    var withReuse = TaskPrompts.Review("Reqs", task, "Dev", contract: true, reused: new Dictionary<string, EvidenceRecord> { ["T1"] = new() { Id = "E7", Command = "git --version" } });
    Check(plain == withNull && plain.Contains("run the required tests T1, T2"), "without evidence the prompt is exactly as before");
    Check(withReuse.Contains("run the required tests T2") && withReuse.Contains("T1 passed earlier (E7: git --version, exit 0)") && withReuse.Contains("do not run it again"), "with evidence still valid the Reviewer is told not to run that test again");
}

Console.WriteLine("7. no-progress detection");
{
    ReviewReport Report(string[] unmet, string[] met, string problem = "", string file = "") =>
        new(false, [.. unmet.Select(i => new CriterionResult(i, false, "")), .. met.Select(i => new CriterionResult(i, true, ""))], [], problem.Length == 0 ? [] : [new ReviewProblem(unmet.FirstOrDefault() ?? "", file, problem)], "fix it");
    var same = new Dictionary<string, string> { ["a.cs"] = new string('1', 64) };
    var r1 = Report(["AC1"], ["AC2"], "the total is wrong", "a.cs");
    var (s1, p1, stall1) = ProgressTracker.Judge(null, r1, "fix it", same, 2);
    Check(p1 && s1.Repeats == 1 && stall1 is null, "the first rejection is the baseline");
    var (s2, p2, stall2) = ProgressTracker.Judge(s1, r1, "fix it", same, 2);
    Check(!p2 && s2.Repeats == 2 && stall2 is not null && stall2.Contains("No progress") && stall2.Contains("the total is wrong") && stall2.Contains("2 times"), "the same failure, nothing changed: it stops at the limit of 2: " + stall2);
    var (_, p3, st3) = ProgressTracker.Judge(s1, Report(["AC2"], ["AC1"], "the total is wrong", "a.cs"), "fix it", same, 2);
    Check(p3 && st3 is null, "a criterion newly met (and so a different failure) is progress");
    var (_, p4, st4) = ProgressTracker.Judge(s1, Report(["AC1"], ["AC2"], "the cart is empty", "a.cs"), "fix it", same, 2);
    Check(p4 && st4 is null, "a different failure is progress");
    var changed = new Dictionary<string, string> { ["a.cs"] = new string('2', 64) };
    var (_, p5, st5) = ProgressTracker.Judge(s1, r1, "fix it", changed, 2);
    Check(p5 && st5 is null, "the same failure but a meaningful file change is progress");
    var (_, _, atTwo) = ProgressTracker.Judge(s1, r1, "fix it", same, 3);
    var (_, _, atThree) = ProgressTracker.Judge(ProgressTracker.Judge(s1, r1, "fix it", same, 3).Next, r1, "fix it", same, 3);
    Check(atTwo is null && atThree is not null, "the limit is configurable: 3 stops at the third identical failure, not the second");
    Check(ProgressTracker.Judge(s2, r1, "fix it", same, 0).Stall is null && ProgressTracker.Judge(s2, r1, "fix it", same, 0).Next.Repeats == 3, "0 turns it off (still counted)");
    var (_, noHashProgress, noHashStall) = ProgressTracker.Judge(s1, r1, "fix it", null, 2);
    Check(!noHashProgress && noHashStall is not null, "without file hashes only the other two signals count: an identical failure stops");
    var (n1, _, _) = ProgressTracker.Judge(null, null, "the colours are wrong", null, 2);
    Check(ProgressTracker.Judge(n1, null, "the  colours are WRONG", null, 2).Stall is not null && ProgressTracker.Judge(n1, null, "the layout is wrong", null, 2).Stall is null, "without a report the (normalised) feedback is the failure");

    // the files: whitespace only is not meaningful; touching is not meaningful; a real change is
    var ws = Fresh("pr1"); File.WriteAllText(Path.Combine(ws, "a.cs"), "int x = 1;\r\nint y = 2;\r\n");
    var h0 = ProgressTracker.HashFiles(ws, ["a.cs", "missing.cs"]);
    File.WriteAllText(Path.Combine(ws, "a.cs"), "int   x = 1;\n\n\nint y   = 2;");
    var h1 = ProgressTracker.HashFiles(ws, ["a.cs", "missing.cs"]);
    File.SetLastWriteTimeUtc(Path.Combine(ws, "a.cs"), DateTime.UtcNow.AddDays(-3));
    var h2 = ProgressTracker.HashFiles(ws, ["a.cs", "missing.cs"]);
    File.WriteAllText(Path.Combine(ws, "a.cs"), "int x = 1;\nint y = 3;\n");
    var h3 = ProgressTracker.HashFiles(ws, ["a.cs", "missing.cs"]);
    Check(h0["missing.cs"] == "absent" && h0["a.cs"] == h1["a.cs"] && h1["a.cs"] == h2["a.cs"] && h2["a.cs"] != h3["a.cs"], "whitespace-only edits and a touch are not progress; changing the content is");
    var outside = ProgressTracker.HashFiles(ws, ["..\\x.cs", "C:\\Windows\\win.ini"]);
    Check(outside.Count == 0, "a path that leaves the folder is never read");
    var task = new TaskItem { Id = "task-1", Title = "t", Files = ["./src/a.cs", ".env", "src/a.cs"], Report = new DeveloperReport("done", "s", ["src/b.cs", "node_modules/x.js"], [], [], [], [], "") };
    Check(ProgressTracker.TaskFiles(task, null).SequenceEqual(["src/a.cs", "src/b.cs"]), "the files of a task: planned and reported, safe, not excluded, once each");

    // storage
    var b = new TaskBoard("wf", null);
    var json = b.ToJson();
    Check(TaskBoard.Parse(json, "wf", null).Count == 0, "(an empty board loads)");
    Check(ProgressTracker.Valid(s2) && !ProgressTracker.Valid(new ProgressState { Signature = "zz", Repeats = 1 }) && !ProgressTracker.Valid(new ProgressState { Signature = new string('a', 64), Repeats = 5000 }), "stored progress is validated");
}

Console.WriteLine("8. Parallel: no initial checkpoint before the integration exists");
{
    var store = new CheckpointStore(Fresh("par"));
    var wsPar = Fresh("parws");
    var pb = new TaskBoard("wf", wsPar);
    pb.SetIsolation(true, 2);
    var svc = new CheckpointService(store, pb, wsPar, () => null);
    Check(await svc.EnsureAsync(CancellationToken.None) is null && store.List("wf", wsPar).Count == 0, "before the first run set up the integration there is nothing to record, and no error (the project does not pause)");
    pb.SetIntegration("aio/wf/integration", Path.Combine(temp, "int"), "0123456789abcdef0123456789abcdef01234567", "main");
    Check(await svc.EnsureAsync(CancellationToken.None) is null && store.List("wf", wsPar) is [{ Kind: CheckpointKind.Integration, TaskId: "initial" }], "once the base commit is known the baseline is recorded as an integration checkpoint");
}

var removedAll = false;
try { CheckpointStore.DeleteFolder(temp); removedAll = !Directory.Exists(temp); } catch (Exception ex) { Console.WriteLine("  (delete: " + ex.Message + ")"); }
Check(removedAll, "a folder holding shadow repositories (read-only Git objects) is deleted completely");
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
