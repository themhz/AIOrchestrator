// Tests of the Task Board: validation, stable ids, circular dependencies, persistence, isolation per workflow and workspace,
// untrusted files and the storage location. A throw-away folder in the temp directory; no Codex, no network, no real data.
// Run: dotnet run --project tests/unit/TaskBoard.Tests
using System.Text.Json;
using System.Text.Json.Nodes;

var root = Path.Combine(Path.GetTempPath(), "aio-taskboard-test-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", root); // before TaskStore is first used

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

TaskInput In(string title, string[]? deps = null, string? agent = null, TaskState state = TaskState.Pending, TaskPriority prio = TaskPriority.Medium,
    string description = "", string[]? criteria = null) => new(title, description, prio, criteria ?? [], deps ?? [], agent, state);
TaskItem Add(TaskBoard b, TaskInput i) { var e = b.Add(i, null, out var t); if (e is not null) throw new Exception(e); return t!; }
Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

const string WsA = @"C:\Projects\Alpha", WsB = @"C:\Projects\Beta";

try
{
    Console.WriteLine("1. fields, statuses, priorities and validation");
    {
        var b = new TaskBoard("wf", WsA);
        var t = Add(b, In("Build the API", [], "agent-2", TaskState.InReview, TaskPriority.Critical, "Details", ["returns 200", "has tests"]));
        Check(t.Id == "task-1" && t.Title == "Build the API" && t.Description == "Details" && t.Priority == TaskPriority.Critical, "a task has an id, title, description and priority");
        Check(t.AcceptanceCriteria.SequenceEqual(["returns 200", "has tests"]) && t.AssignedAgentId == "agent-2" && t.State == TaskState.InReview, "acceptance criteria, assigned agent and status are kept");
        Check(Enum.GetValues<TaskState>().Select(TaskBoard.StateLabel).SequenceEqual(["Pending", "In Progress", "In Review", "Completed", "Blocked"]), "the five statuses exist");
        Check(Enum.GetValues<TaskPriority>().Length == 4, "four priorities");
        Check(b.Add(In("  "), null, out _) is not null, "an empty title is refused");
        Check(b.Add(In(new string('x', 121)), null, out _) is not null && b.Add(In(new string('x', 120)), null, out _) is null, "the title is limited to 120 characters");
        Check(b.Add(In("a\nb"), null, out _) is not null, "a title cannot contain a line break");
        Check(b.Add(In("d", description: new string('d', 5_001)), null, out _) is not null, "the description is limited");
        Check(b.Add(In("c", criteria: [.. Enumerable.Repeat("x", 21)]), null, out _) is not null, "at most 20 acceptance criteria");
        Check(b.Add(In("c", criteria: [new string('x', 501)]), null, out _) is not null, "a criterion is limited to 500 characters");
        Check(b.Add(In("p", prio: (TaskPriority)99), null, out _) is not null && b.Add(In("s", state: (TaskState)99), null, out _) is not null, "unknown priority / status are refused");
        Check(b.Add(In("a", agent: "agent-1;x"), null, out _) is not null && b.Add(In("a", agent: "../x"), null, out _) is not null, "an assigned agent id must be an agent-N id");
        Check(b.Add(In("a", agent: "agent-9"), new HashSet<string> { "agent-1" }, out _) is not null, "an agent that is not in the workflow cannot be assigned");
        Check(b.Add(In("a", agent: "agent-1"), new HashSet<string> { "agent-1" }, out _) is null, "an agent of the workflow can be assigned");
        Check(b.Add(In("a", agent: ""), null, out var unassigned) is null && unassigned!.AssignedAgentId is null, "an empty agent means unassigned");
        var before = b.Count;
        Check(b.Add(In("x", deps: ["task-99"]), null, out _) is not null && b.Count == before, "a dependency on a missing task is refused and changes nothing");
        Check(b.Add(In("x", deps: ["not-a-task"]), null, out _) is not null, "a malformed dependency id is refused");
        Check(b.Add(In(" Trim me "), null, out var trimmed) is null && trimmed!.Title == "Trim me", "text is trimmed");
        Check(b.Add(In("Key sk" + "-abcdefghijklmnopqrstuvwxyz0123456789 end", description: "Bearer abcdefghijklmnopqrstuvwxyz123456"), null, out var secret) is null
              && !secret!.Title.Contains("sk-abc") && !secret.Description.Contains("abcdefghijklmnop") && secret.Title.Contains("[redacted]"), "credential-like text is redacted");
        var big = new TaskBoard("wf", null);
        for (var i = 0; i < TaskBoard.MaxTasks; i++) Add(big, In("t" + i));
        Check(big.Add(In("one more"), null, out _) is not null && big.Count == TaskBoard.MaxTasks, $"a board holds at most {TaskBoard.MaxTasks} tasks");
    }

    Console.WriteLine("2. stable ids");
    {
        var b = new TaskBoard("wf", WsA);
        var t1 = Add(b, In("one")); var t2 = Add(b, In("two")); var t3 = Add(b, In("three"));
        b.Delete("task-3", out _);
        var t4 = Add(b, In("four"));
        Check(t1.Id == "task-1" && t2.Id == "task-2" && t3.Id == "task-3" && t4.Id == "task-4", "ids are task-1, task-2, ... and a deleted id is never reused");
        b.Update("task-2", In("two renamed", state: TaskState.Completed), null);
        Check(b.Get("task-2")!.Id == "task-2" && b.Get("task-2")!.Title == "two renamed" && b.Get("task-2")!.CreatedAt == t2.CreatedAt, "editing keeps the id and the creation time");
        Check(b.Update("task-77", In("x"), null) is not null && b.Delete("task-77", out _) is not null && b.SetState("task-77", TaskState.Blocked) is not null, "editing / deleting / moving an unknown task is refused");
        Check(b.SetState("task-1", TaskState.Blocked) is null && b.Get("task-1")!.State == TaskState.Blocked && b.SetState("task-1", (TaskState)42) is not null, "the status can be changed to a known status only");
    }

    Console.WriteLine("3. dependencies and circles");
    {
        var b = new TaskBoard("wf", null);
        Add(b, In("a")); Add(b, In("b", deps: ["task-1"])); Add(b, In("c", deps: ["task-2"]));
        Check(b.Update("task-1", In("a", deps: ["task-1"]), null) is { } self && self.Contains("itself"), "a task cannot depend on itself");
        Check(b.Update("task-1", In("a", deps: ["task-2"]), null) is { } two && two.Contains("Circular"), "a direct circle (a -> b -> a) is refused");
        var long3 = b.Update("task-1", In("a", deps: ["task-3"]), null);
        Check(long3 is { } && long3.Contains("task-1 → task-3 → task-2 → task-1"), "a longer circle is refused and the chain is shown: " + long3);
        Check(b.Get("task-1")!.Dependencies.Count == 0, "a refused change leaves the task as it was");
        Check(b.Update("task-3", In("c", deps: ["task-1", "task-2"]), null) is null, "a diamond (c -> a, c -> b -> a) is not a circle");
        Add(b, In("d", deps: ["task-3", "task-1"]));
        Check(b.Get("task-4")!.Dependencies.SequenceEqual(["task-3", "task-1"]), "several dependencies are kept");
        Check(b.FindCycle("task-1", ["task-4"]) is not null && b.FindCycle("task-4", ["task-1"]) is null, "FindCycle tells which direction would close a circle");
        Check(b.Delete("task-1", out var unlinked) is null && unlinked == 3 && b.Tasks.All(t => !t.Dependencies.Contains("task-1")), "deleting a task removes it from the dependencies of the others");
        Check(b.Tasks.First(t => t.Id == "task-4").Dependencies.SequenceEqual(["task-3"]), "the other dependencies stay");
        Check(b.Update("task-2", In("b", deps: ["task-2", "task-2"]), null) is not null, "a duplicate self-dependency is refused");
        Check(b.Update("task-4", In("d", deps: ["task-3", "task-3"]), null) is null && b.Get("task-4")!.Dependencies.Count == 1, "a dependency listed twice is stored once");
    }

    Console.WriteLine("4. persistence");
    {
        var b = TaskStore.Load("persist", WsA);
        Check(b.Count == 0, "a workflow without a file has an empty board");
        Add(b, In("first", agent: "agent-3", state: TaskState.InProgress, prio: TaskPriority.High, description: "line1\nline2 ünï", criteria: ["ok"]));
        Add(b, In("second", deps: ["task-1"], state: TaskState.Blocked));
        b.Delete("task-2", out _);
        Add(b, In("third", deps: ["task-1"]));
        TaskStore.Save(b);
        var c = TaskStore.Load("persist", WsA); // a new instance reads the file: what an application restart does
        Check(c.Count == 2 && c.Get("task-1")!.Title == "first" && c.Get("task-1")!.Description == "line1\nline2 ünï" && c.Get("task-1")!.State == TaskState.InProgress, "tasks survive a reload");
        Check(c.Get("task-1")!.Priority == TaskPriority.High && c.Get("task-1")!.AssignedAgentId == "agent-3" && c.Get("task-1")!.AcceptanceCriteria.SequenceEqual(["ok"]), "priority, agent and criteria survive");
        Check(c.Get("task-3")!.Dependencies.SequenceEqual(["task-1"]) && c.Get("task-3")!.CreatedAt == b.Get("task-3")!.CreatedAt, "dependencies and timestamps survive");
        Check(Add(c, In("fourth")).Id == "task-4", "the next id continues after a reload (task-2 stays retired)");
        var file = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Single(f => f.Contains("persist"));
        var raw = File.ReadAllText(file);
        Check(raw.Contains("\"state\": \"InProgress\"") && raw.Contains("\"priority\": \"High\""), "the file is readable JSON with named statuses");
        Check(!raw.Contains("SECRET"), "the file holds task data only");
        Check(!Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "no temporary file is left behind");
    }

    Console.WriteLine("5. isolation by workflow and workspace");
    {
        var a = TaskStore.Load("iso", WsA); Add(a, In("alpha task")); TaskStore.Save(a);
        Check(TaskStore.Load("iso", WsA).Count == 1, "the board is found again for the same workflow + workspace");
        Check(TaskStore.Load("iso", WsB).Count == 0, "another workspace of the same workflow has its own (empty) board");
        Check(TaskStore.Load("iso", null).Count == 0, "no workspace is a board of its own");
        Check(TaskStore.Load("other", WsA).Count == 0, "another workflow with the same workspace sees nothing");
        Check(TaskStore.Load("iso", @"c:\projects\ALPHA").Count == 1, "the workspace is matched like Windows paths: case-insensitive");
        var bb = TaskStore.Load("iso", WsB); Add(bb, In("beta task")); Add(bb, In("beta 2")); TaskStore.Save(bb);
        Check(TaskStore.Load("iso", WsA).Count == 1 && TaskStore.Load("iso", WsB).Count == 2, "saving one board never touches the other");
        Check(TaskStore.KeyOf(WsA) != TaskStore.KeyOf(WsB) && TaskStore.KeyOf(null) == "no-workspace" && TaskStore.KeyOf(WsA).StartsWith("ws-"), "each workspace has its own file name");
        Check(!TaskStore.KeyOf(WsA).Contains("Alpha") && !TaskStore.KeyOf(WsA).Contains('\\'), "no path text is used in a file name");
        // a board file copied under the name of another workspace / workflow is not accepted
        var folder = Path.Combine(root, "iso");
        File.Copy(Path.Combine(folder, TaskStore.KeyOf(WsA) + ".json"), Path.Combine(folder, TaskStore.KeyOf(@"C:\Projects\Gamma") + ".json"));
        Check(Throws(() => TaskStore.Load("iso", @"C:\Projects\Gamma")) is InvalidDataException, "a board file that belongs to another workspace is refused");
        Directory.CreateDirectory(Path.Combine(root, "stolen"));
        File.Copy(Path.Combine(folder, TaskStore.KeyOf(WsA) + ".json"), Path.Combine(root, "stolen", TaskStore.KeyOf(WsA) + ".json"));
        Check(Throws(() => TaskStore.Load("stolen", WsA)) is InvalidDataException, "a board file that belongs to another workflow is refused");
        Check(Throws(() => TaskStore.Load(@"..\evil", WsA)) is ArgumentException && Throws(() => TaskStore.Load("a/b", WsA)) is ArgumentException
              && Throws(() => TaskStore.Load("CON", null)) is ArgumentException, "a workflow name that could leave the folder is refused");
        TaskStore.DeleteWorkflow("iso");
        Check(TaskStore.Load("iso", WsA).Count == 0 && TaskStore.Load("iso", WsB).Count == 0 && TaskStore.Load("other", WsA).Count == 0, "deleting a workflow removes its boards only");
        Check(TaskStore.Load("persist", WsA).Count == 2, "the boards of other workflows stay");
    }

    Console.WriteLine("6. files are untrusted input");
    {
        string Good() { var b = new TaskBoard("bad", null); Add(b, In("one")); Add(b, In("two", deps: ["task-1"])); return b.ToJson(); }
        void Put(string json) { Directory.CreateDirectory(Path.Combine(root, "bad")); File.WriteAllText(Path.Combine(root, "bad", "no-workspace.json"), json); }
        bool Refused(Func<JsonObject, JsonObject> tamper, string what)
        {
            var node = JsonNode.Parse(Good())!.AsObject();
            Put(tamper(node).ToJsonString());
            var ex = Throws(() => TaskStore.Load("bad", null));
            var ok = ex is InvalidDataException;
            Check(ok, "refused: " + what);
            return ok;
        }
        Put(Good()); Check(Throws(() => TaskStore.Load("bad", null)) is null, "the untouched file loads");
        Refused(o => { o["tasks"]![1]!["dependencies"] = new JsonArray("task-9"); return o; }, "a dependency on a task that does not exist");
        Refused(o => { o["tasks"]![0]!["dependencies"] = new JsonArray("task-2"); return o; }, "a circular dependency");
        Refused(o => { o["tasks"]![0]!["dependencies"] = new JsonArray("task-1"); return o; }, "a task that depends on itself");
        Refused(o => { o["tasks"]![1]!["id"] = "task-1"; return o; }, "duplicate ids");
        Refused(o => { o["tasks"]![1]!["id"] = "..\\x"; return o; }, "an invalid id");
        Refused(o => { o["nextNumber"] = 1; return o; }, "a next number that would reuse an id");
        Refused(o => { o["tasks"]![0]!["state"] = "Doing"; return o; }, "an unknown status");
        Refused(o => { o["tasks"]![0]!["priority"] = "Urgent"; return o; }, "an unknown priority");
        Refused(o => { o["tasks"]![0]!["title"] = ""; return o; }, "an empty title");
        Refused(o => { o["tasks"]![0]!["assignedAgentId"] = "agent-1 & calc"; return o; }, "an invalid agent id");
        Refused(o => { o["version"] = 2; return o; }, "an unsupported version");
        Refused(o => { o["workflow"] = "someone-else"; return o; }, "another workflow's board");
        Refused(o => { o["tasks"]![0]!["acceptanceCriteria"] = new JsonArray(Enumerable.Range(0, 30).Select(i => (JsonNode)JsonValue.Create("x")!).ToArray()); return o; }, "too many acceptance criteria");
        Put("{ not json"); Check(Throws(() => TaskStore.Load("bad", null)) is InvalidDataException, "refused: damaged JSON");
        Put(""); Check(Throws(() => TaskStore.Load("bad", null)) is InvalidDataException, "refused: an empty file");
        Put(new string('x', 2_100_000)); Check(Throws(() => TaskStore.Load("bad", null)) is InvalidDataException, "refused: a file that is far too large");
        var msg = Throws(() => TaskStore.Load("bad", null))!.Message;
        Check(msg.Contains("damaged") && !msg.Contains(root.Replace('\\', '/')), "the message is readable");
        Check(File.ReadAllText(Path.Combine(root, "bad", "no-workspace.json")).Length == 2_100_000, "a damaged file is never overwritten by loading it");
    }

    Console.WriteLine("7. agents that no longer exist");
    {
        var a = TaskStore.Load("agents", WsA); Add(a, In("x", agent: "agent-1")); Add(a, In("y", agent: "agent-2")); Add(a, In("z")); TaskStore.Save(a);
        var n = TaskStore.Load("agents", null); Add(n, In("w", agent: "agent-2")); TaskStore.Save(n);
        TaskStore.UnassignMissingAgents("agents", ["agent-1"]);
        var after = TaskStore.Load("agents", WsA);
        Check(after.Get("task-1")!.AssignedAgentId == "agent-1" && after.Get("task-2")!.AssignedAgentId is null && after.Get("task-3")!.AssignedAgentId is null, "tasks of a removed agent become unassigned, the others stay");
        Check(TaskStore.Load("agents", null).Get("task-1")!.AssignedAgentId is null, "every board of the workflow is updated");
        Check(TaskStore.CountTasks("agents") == 4 && TaskStore.CountTasks("nothing-here") == 0, "the stored tasks of a workflow can be counted");
    }

    Console.WriteLine("8. storage is outside the project workspace");
    {
        Check(Path.GetFullPath(TaskStore.Directory) == Path.GetFullPath(root), "AIORCHESTRATOR_TASKS moves the folder");
        Check(ProjectWorkspace.Check(root) is not null, "the task folder itself cannot be a Project Workspace");
        Check(ProjectWorkspace.Check(Path.Combine(root, "persist")) is not null, "a folder inside the task folder cannot be a Project Workspace");
        Check(ProjectWorkspace.Check(Path.GetDirectoryName(root)!) is not null || Path.GetDirectoryName(root) is null, "a folder that contains the task folder cannot be a Project Workspace");
        var defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "tasks");
        Check(!Path.GetFullPath(defaultFolder).StartsWith(Path.GetFullPath(WsA)) && defaultFolder.Contains("AIOrchestrator"), "by default the boards are in the app's own data folder");
    }

    Console.WriteLine("9. saving while another reader has the file open (antivirus, sync tools, a test polling the file)");
    {
        var board = TaskStore.Load("busy", WsA); Add(board, In("one")); TaskStore.Save(board);
        var file = Directory.EnumerateFiles(Path.Combine(root, "busy")).Single(f => f.EndsWith(".json"));
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() => { var n = 0; while (!stop.IsCancellationRequested) { try { File.ReadAllText(file); n++; } catch (IOException) { } } return n; });
        // the plain replace (what the stores did before) fails now and then while the file is being read: this is the intermittent failure
        var plainFailures = 0;
        for (var i = 0; i < 300; i++) { var temp = file + ".probe"; File.WriteAllText(temp, board.ToJson()); try { File.Move(temp, file, overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { plainFailures++; File.Delete(temp); } }
        var storeFailures = 0;
        for (var i = 0; i < 300; i++) { board.SetState("task-1", i % 2 == 0 ? TaskState.InProgress : TaskState.Pending); try { TaskStore.Save(board); } catch (Exception) { storeFailures++; } }
        stop.Cancel();
        var reads = await reader;
        Check(plainFailures > 0, $"(the conflict is real: {plainFailures} of 300 plain replaces failed during {reads} reads)");
        Check(storeFailures == 0, "every save of the store succeeded meanwhile: the replace is tried again for a moment");
        Check(TaskStore.Load("busy", WsA).Get("task-1")!.State == TaskState.Pending && !Directory.EnumerateFiles(Path.Combine(root, "busy"), "*.tmp").Any(), "the last save is on disk and no temporary file is left behind");
    }
}
finally
{
    try { Directory.Delete(root, true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
