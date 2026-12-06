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
    var b = store.Add("wf", null, "T1", CheckpointKind.Shadow, "def456", 5, "T1: password=hunter2secret done", "includes external changes");
    Check(a.Id == "C1" && b.Id == "C2" && store.List("wf", null).Count == 2 && store.Latest("wf", null)!.Id == "C2", "ids count up; the index round-trips");
    Check(!store.Find("wf", null, "C2")!.Summary.Contains("hunter2secret"), "texts are redacted: " + store.Find("wf", null, "C2")!.Summary);
    store.SaveCopy("wf", null, "C2", "board.json", "{\"a\":1}");
    Check(store.ReadCopy("wf", null, "C2", "board.json") == "{\"a\":1}" && store.ReadCopy("wf", null, "C2", "memory.json") is null, "the board copy round-trips; a missing copy is null");
    var threw = false; try { store.SaveCopy("wf", null, "..\\x", "board.json", "{}"); } catch (ArgumentException) { threw = true; }
    Check(threw, "a copy outside the checkpoint folder is refused");
    for (var i = 3; i <= 9; i++) store.Add("wf", null, "T" + i, CheckpointKind.Shadow, "r" + i, 1, "s");
    store.SaveCopy("wf", null, "C1", "board.json", "{}");
    var removed = store.Prune("wf", null, 5);
    Check(removed.Count == 4 && store.List("wf", null).Select(c => c.Id).SequenceEqual(["C5", "C6", "C7", "C8", "C9"]) && !Directory.Exists(Path.Combine(store.CopiesFolder("wf", null), "C1")), "prune keeps the newest N and deletes the old copies");
    Check(store.Add("wf", null, "T10", CheckpointKind.Shadow, "r", 1, "s").Id == "C10", "an id is never reused after a prune");
    var undo = store.Add("wf", null, "T11", CheckpointKind.PreRestore, "u", 1, "before restore");
    for (var i = 0; i < 8; i++) store.Add("wf", null, "T12", CheckpointKind.Shadow, "r", 1, "s");
    store.Prune("wf", null, 5);
    Check(store.Find("wf", null, undo.Id) is not null, "the undo of the latest restore survives a prune");
    File.WriteAllText(store.IndexPath("wf", null), "{ not json");
    var damaged = false; try { store.List("wf", null); } catch (InvalidDataException) { damaged = true; }
    var thrownOnAdd = false; try { store.Add("wf", null, "T1", CheckpointKind.Shadow, "x", 1, "s"); } catch (InvalidDataException) { thrownOnAdd = true; }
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

try { Directory.Delete(temp, true); } catch (Exception) { /* the temp folder is left */ }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
