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
        Check(Enum.GetValues<TaskState>().Select(TaskBoard.StateLabel).SequenceEqual(["Pending", "In Progress", "In Review", "Completed", "Blocked", "Proposed"]), "the five statuses exist, and Proposed (a plan waiting for approval)");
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

    Console.WriteLine("10. proposed tasks, the project mode and the plan approval");
    {
        // a board whose project produced a plan of <n> tasks that wait for the person (as the Project Manager leaves them: Proposed)
        TaskBoard Proposing(int n = 2, ProjectMode mode = ProjectMode.Waterfall)
        {
            var b = new TaskBoard("wf", WsA);
            b.SetMode(mode);
            if (mode == ProjectMode.Parallel) b.BeginProject("main", "0123456789abcdef"); else b.BeginProject();
            b.Project.Plan = "THE PLAN";
            for (var i = 1; i <= n; i++) Add(b, In("Step " + i, i > 1 ? ["task-" + (i - 1)] : [], "agent-2"));
            var json = JsonNode.Parse(b.ToJson())!;
            foreach (var t in json["tasks"]!.AsArray()) t!["state"] = "Proposed";
            return TaskBoard.Parse(json.ToJsonString(), "wf", WsA);
        }

        var b = new TaskBoard("wf", WsA);
        Check(b.EffectiveMode == ProjectMode.Waterfall && b.Project.Mode is null, "an idle project defaults to Waterfall");
        var legacy = TaskBoard.Parse("""{"version":1,"workflow":"wf","workspace":"C:\\Projects\\Alpha","nextNumber":1,"maxReviewRounds":3,"parallelTasks":3,"project":{"status":"Stopped","phase":"Execution"},"tasks":[]}""", "wf", WsA);
        Check(legacy.EffectiveMode == ProjectMode.Parallel, "legacy board keeps Parallel (a started project without a mode)");
        Check(legacy.SetMode(ProjectMode.Waterfall) is not null && legacy.EffectiveMode == ProjectMode.Parallel, "the mode cannot change once a project has started");

        Add(b, In("Open"));
        Check(b.BeginProject() is { } open && open.Contains("1 open task"), "a project does not start over open tasks");
        b.SetState("task-1", TaskState.Completed);
        Check(b.BeginProject() is null && b.Project.Mode == ProjectMode.Waterfall && b.Project.Status == ProjectStatus.Running && b.Project.Phase == ProjectPhase.Architect, "waterfall starts without Git");
        var p = new TaskBoard("wf", WsA);
        Check(p.SetMode(ProjectMode.Parallel) is null && p.BeginProject() is not null && p.BeginProject("main", "0123456789abcdef") is null && p.Project.Mode == ProjectMode.Parallel, "parallel still needs branch and commit");

        Check(b.Add(In("Sneaky", state: TaskState.Proposed), null, out _) is not null, "a task cannot be created as Proposed by hand");
        Check(b.Update("task-1", In("Open", state: TaskState.Proposed), null) is not null, "a task cannot be edited into Proposed by hand");

        var w = Proposing();
        Check(w.Proposed.Count == 2 && w.Tasks.All(t => t.State == TaskState.Proposed), "the proposal is on the board as Proposed");
        Check(w.SetState("task-2", TaskState.Pending) is not null && w.Get("task-2")!.State == TaskState.Proposed, "a proposed task cannot be moved by hand");
        Check(w.Update("task-2", In("Changed", agent: "agent-2"), null) is not null && w.Get("task-2")!.Title == "Step 2", "a proposed task cannot be edited by hand");
        Check(w.ApprovePlan() is not null && w.RejectPlan("x") is not null, "nothing to approve or reject before the plan waits");
        Check(new TaskBoard("wf", WsA).AwaitApproval("none") is not null, "no approval without proposed tasks");
        Check(w.AwaitApproval("2 tasks") is null && w.Project.Status == ProjectStatus.AwaitingApproval && w.Project.Phase == ProjectPhase.PlanApproval && w.Project.Message == "2 tasks", "awaiting approval");
        Add(w, In("By hand"));
        var round = TaskBoard.Parse(w.ToJson(), "wf", WsA);
        Check(round.Project.Status == ProjectStatus.AwaitingApproval && round.Project.Mode == ProjectMode.Waterfall && round.Proposed.Count == 2, "the waiting proposal survives a save and a load");
        Check(w.ApprovePlan() is null && w.Tasks.Where(t => t.Title.StartsWith("Step")).All(t => t.State == TaskState.Pending) && w.Proposed.Count == 0
              && w.Project.Phase == ProjectPhase.Execution && w.Project.Status == ProjectStatus.Running && w.Project.Message is null, "approve: Pending, Execution, Running (a task made by hand meanwhile does not get in the way)");

        var r = Proposing();
        r.AwaitApproval("2 tasks");
        Check(r.RejectPlan("  ") is not null && r.Proposed.Count == 2, "feedback is required to send a plan back");
        Check(r.RejectPlan("too big") is null && r.Proposed.Count == 0 && r.Count == 0 && r.Project.Plan is null && r.Project.RejectedPlan == "THE PLAN" && r.Project.PlanFeedback == "too big"
              && r.Project.Phase == ProjectPhase.Architect && r.Project.Status == ProjectStatus.Running && r.Project.PlanRejections == 1, "reject: proposal gone, back to the Architect with the feedback and the rejected plan");
        var rt = TaskBoard.Parse(r.ToJson(), "wf", WsA);
        Check(rt.Project.PlanFeedback == "too big" && rt.Project.RejectedPlan == "THE PLAN" && rt.Project.PlanRejections == 1, "the feedback, the rejected plan and the count are saved");

        var many = Proposing(1);
        for (var i = 1; i <= TaskBoard.MaxPlanRejections; i++)
        {
            many.Project.Plan = "plan " + i;
            Add(many, In("Again " + i, agent: "agent-2"));
            var j = JsonNode.Parse(many.ToJson())!; foreach (var t in j["tasks"]!.AsArray()) t!["state"] = "Proposed"; many = TaskBoard.Parse(j.ToJsonString(), "wf", WsA);
            many.AwaitApproval("plan " + i);
            many.RejectPlan("no " + i);
        }
        Check(many.Project.Status == ProjectStatus.Running && many.Project.PlanRejections == TaskBoard.MaxPlanRejections, $"the Architect re-plans after each of {TaskBoard.MaxPlanRejections} rejections");
        many.Project.Plan = "plan 4"; Add(many, In("Last", agent: "agent-2"));
        var last = JsonNode.Parse(many.ToJson())!; foreach (var t in last["tasks"]!.AsArray()) t!["state"] = "Proposed"; many = TaskBoard.Parse(last.ToJsonString(), "wf", WsA);
        many.AwaitApproval("plan 4");
        Check(many.RejectPlan("still no") is null && many.Project.Status == ProjectStatus.NeedsAttention && many.Project.Message!.Contains("4 times") && many.Proposed.Count == 0, "the 4th rejection ends as Needs attention");

        var corrective = Proposing(1, ProjectMode.Parallel);
        corrective.Project.FinalRounds = 1;
        corrective.AwaitApproval("1 task");
        Check(corrective.RejectPlan("not these") is null && corrective.Project.Status == ProjectStatus.NeedsAttention && corrective.Project.Message!.Contains("not these") && corrective.Proposed.Count == 0,
              "rejecting the corrections of a final review ends as Needs attention (the Architect is not asked again)");

        var reset = Proposing();
        reset.AwaitApproval("2 tasks");
        reset.ResetProject();
        Check(reset.Count == 0 && reset.Project.Status == ProjectStatus.Idle && reset.Project.Mode == ProjectMode.Waterfall, "a reset removes the proposal and keeps the mode");
        var bad = JsonNode.Parse(Proposing().ToJson())!; bad["project"]!["mode"] = "Sideways";
        Check(Throws(() => TaskBoard.Parse(bad.ToJsonString(), "wf", WsA)) is InvalidDataException, "an unknown mode in a file is refused");
    }

    Console.WriteLine("11. stable acceptance-criterion and test IDs; the contract fields of a task round-trip");
    {
        var b = new TaskBoard("wf", WsA);
        var t = Add(b, In("Cart", criteria: ["adds items", "removes items", "shows a total"]));
        Check(t.CriteriaIds.SequenceEqual(["AC1", "AC2", "AC3"]) && t.NextCheck == 4, "a new task's criteria are AC1..AC3");
        Check(b.Update(t.Id, In("Cart", criteria: ["shows a total", "removes items quickly", "adds items"]), null) is null && t.CriteriaIds.SequenceEqual(["AC3", "AC4", "AC1"]) && t.NextCheck == 5,
              "reordered and the 2nd edited: the unchanged keep their IDs, the edited one is AC4 (never reused): " + string.Join(",", t.CriteriaIds));
        (t.Requirements, t.Components, t.Files, t.Deliverables, t.Risk) = (["R1"], ["C2"], ["src/cart.ts"], ["cart page"], "medium");
        t.Tests = [new TaskCheck { Id = "T1", Text = "npm test" }];
        t.Evidence = [new CommandEvidence { Command = "npm test", ExitCode = 1, Role = "implement", Round = 0, At = DateTime.UtcNow }];
        t.TestResults = [new TaskTestResult { Id = "T1", Text = "npm test", Reported = "passed", ObservedCommand = "npm test", ObservedExit = 1 }];
        t.Report = new DeveloperReport("done", "built it", ["src/cart.ts"], [new CommandRun("npm test", "passed", "")], [], [], [], "");
        b.Project.Deferred = [new Deferral { Requirement = "R2", Reason = "later" }];
        b.Project.FinalRequirements = ["R1"];
        var back = TaskBoard.Parse(b.ToJson(), "wf", WsA);
        var u = back.Get(t.Id)!;
        Check(u.CriteriaIds.SequenceEqual(["AC3", "AC4", "AC1"]) && u.NextCheck == 5 && u.Requirements.SequenceEqual(["R1"]) && u.Components.SequenceEqual(["C2"]) && u.Files.SequenceEqual(["src/cart.ts"])
              && u.Deliverables.SequenceEqual(["cart page"]) && u.Risk == "medium" && u.Tests is [{ Id: "T1", Text: "npm test" }] && u.Evidence is [{ ExitCode: 1 }]
              && u.TestResults is [{ Reported: "passed", ObservedExit: 1 }] && u.Report is { Summary: "built it", Commands: [{ Outcome: "passed" }] }
              && back.Project.Deferred is [{ Requirement: "R2", Reason: "later" }] && back.Project.FinalRequirements.SequenceEqual(["R1"]), "every new field survives a save and a load");

        var old = JsonNode.Parse(b.ToJson())!;
        var item = old["tasks"]![0]!.AsObject();
        item.Remove("criteriaIds"); item.Remove("nextCheck");
        Check(TaskBoard.Parse(old.ToJsonString(), "wf", WsA).Get(t.Id) is { NextCheck: 4 } o && o.CriteriaIds.SequenceEqual(["AC1", "AC2", "AC3"]), "a board of the previous version gets AC1..n when it is loaded");
        item["criteriaIds"] = new JsonArray("AC1", "AC1", "AC2");
        Check(TaskBoard.Parse(old.ToJsonString(), "wf", WsA).Get(t.Id)!.CriteriaIds.SequenceEqual(["AC1", "AC2", "AC3"]), "repeated criterion IDs are given fresh ones");
        foreach (var (field, value) in new (string, JsonNode)[] { ("requirements", new JsonArray("X1")), ("risk", JsonValue.Create("huge")), ("files", new JsonArray("..\\x")),
                                                                  ("tests", new JsonArray(new JsonObject { ["id"] = "Q1", ["text"] = "x" })) })
        {
            var badFile = JsonNode.Parse(b.ToJson())!;
            badFile["tasks"]![0]![field] = value;
            Check(Throws(() => TaskBoard.Parse(badFile.ToJsonString(), "wf", WsA)) is InvalidDataException, $"a file with an invalid {field} is refused");
        }
        var proposal = new TaskBoard("wf", WsA);
        proposal.Project.Deferred = [new Deferral { Requirement = "R2", Reason = "later" }];
        (proposal.Project.Status, proposal.Project.Phase) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval);
        proposal.RejectPlan("no");
        Check(proposal.Project.Deferred.Count == 0, "a rejected plan's deferrals go with it");
    }

    Console.WriteLine("12. every contract answer the app accepts reloads; a task started over drops the evidence of its earlier attempt");
    {
        string Dev(string summary, string[]? decisions = null, string[]? openIssues = null) => JsonSerializer.Serialize(new { status = "done", summary, filesChanged = Array.Empty<string>(),
            commands = Array.Empty<object>(), decisions = decisions ?? [], limitations = Array.Empty<string>(), openIssues = openIssues ?? [], notesForNext = "" }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });   // UTF-8 as Codex writes it
        bool Reloads(DeveloperReport r) { var b = new TaskBoard("wf", WsA); var t = Add(b, In("one")); t.Report = r; return Throws(() => TaskBoard.Parse(b.ToJson(), "wf", WsA)) is null; }
        var greek = string.Concat(Enumerable.Repeat("Ελληνικό κείμενο ", 60))[..900];
        foreach (var (what, answer, mustAccept) in new (string, string, bool)[]
        {
            ("a summary near its limit with a secret in it", Dev(new string('a', 3985) + " token=abcd"), false),
            ("an open issue near its limit with a secret in it", Dev("ok", openIssues: [new string('b', 985) + " password: abcd"]), false),
            ("a long Greek report (48 decisions of 900 characters)", Dev("έγινε", decisions: [.. Enumerable.Repeat(greek, 48)]), true),
        })
        {
            var (report, error) = Contracts.ParseDeveloper(answer);
            Check(report is null ? !mustAccept : Reloads(report), $"{what}: refused as a mismatch, or stored so that the board reloads (accepted {report is not null}; {error})");
        }

        var b2 = new TaskBoard("wf", WsA);
        var t2 = Add(b2, In("rework"));
        t2.Evidence = [new CommandEvidence { Command = "npm test", ExitCode = 0, Role = "implement", Round = 0, At = DateTime.UtcNow }];
        t2.TestResults = [new TaskTestResult { Id = "T1", Text = "npm test", Reported = "passed", ObservedCommand = "npm test", ObservedExit = 0 }];
        b2.SetState(t2.Id, TaskState.Blocked);
        Check(b2.SetState(t2.Id, TaskState.Pending) is null && t2.Evidence.Count == 0 && t2.TestResults.Count == 0,
              "moved back to Pending by the person: the earlier attempt's evidence and test results are gone (its round 0 is not the new round 0)");
        t2.Evidence = [new CommandEvidence { Command = "npm test", ExitCode = 0, Role = "implement", Round = 0, At = DateTime.UtcNow }];
        b2.SetState(t2.Id, TaskState.Blocked);
        Check(b2.Update(t2.Id, In("rework", state: TaskState.Pending), null) is null && t2.Evidence.Count == 0, "... also when it is edited back to Pending");
    }

    Console.WriteLine("13. a board too large for its loader is never written: the save is refused and the last saved board stays loadable");
    {
        var big = TaskStore.Load("big", WsA);
        Add(big, In("small"));
        TaskStore.Save(big);
        for (var n = 0; n < 3; n++)
        {
            var t = Add(big, In("heavy " + n));
            t.Evidence = [.. Enumerable.Range(0, TaskBoard.MaxEvidence).Select(i => new CommandEvidence { Command = $"npm test {i} " + new string('x', 3900), ExitCode = 0, Role = "implement", At = DateTime.UtcNow })];
        }
        var refused = Throws(() => TaskStore.Save(big));
        Check(refused is IOException && refused.Message.Contains("too large") && refused.Message.Contains("not saved"), "the save is refused with a clear message: " + refused?.Message);
        Check(Throws(() => TaskStore.Load("big", WsA)) is null && TaskStore.Load("big", WsA).Count == 1, "the board saved before is still there and loads");
    }

    Console.WriteLine("14. per verified task: the app's estimate of the prompts it sent, and the tokens Codex reported, apart (retries and cached included)");
    {
        var b = new TaskBoard("wf", null);
        var (t1, t2, t3, t4) = (Add(b, In("one")), Add(b, In("two")), Add(b, In("three")), Add(b, In("four")));
        Check(b.PerVerifiedTask() is null, "nothing verified: no figure");
        StepRecord Run(TaskItem t, int attempt = 1) => new() { Type = "agent", TaskId = t.Id, Input = new string('a', 400), Usage = new TokenUsage(1_000, 400, 200), Attempt = attempt > 1 ? attempt : null,
                                                              Cost = new RunCost("m", "high", null, 0.5, 0.01, null) };
        foreach (var s in new[] { Run(t1), Run(t1, 2), Run(t2), Run(t3), Run(t4) }) b.AddStepUsage(s);
        (t1.State, t1.ReviewApproved, t2.State, t2.ReviewApproved, t3.State, t4.State) = (TaskState.Completed, true, TaskState.Completed, true, TaskState.Blocked, TaskState.Completed);
        Check(t1.Cost!.EstimatedPrompt == 200 && t1.Cost.Input == 2_000 && t1.Cost.Runs == 2, "a task's cost holds the estimated prompt tokens of every run (a retry too) next to the reported ones");
        var per = b.PerVerifiedTask()!;
        Check(per is { Verified: 2, EstimatedPrompt: 250, Input: 2_500, Cached: 1_000, Output: 500, Runs: 2.5 } && Math.Abs(per.Credits - 1.25) < 1e-9,
              "everything spent (the blocked task and the one completed without review too) over the 2 verified tasks: " + per);
        var back = TaskBoard.Parse(b.ToJson(), "wf", null);
        Check(back.Get(t1.Id)!.Cost!.EstimatedPrompt == 200 && back.PerVerifiedTask() == per, "kept in the board file");
        Check(Throws(() => TaskBoard.Parse(b.ToJson().Replace("\"estimatedPrompt\": 200", "\"estimatedPrompt\": -1"), "wf", null)) is InvalidDataException, "a negative estimate is refused on load");
    }
}
finally
{
    try { Directory.Delete(root, true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
