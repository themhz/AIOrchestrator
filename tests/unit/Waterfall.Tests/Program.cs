// Tests of the waterfall project and the plan approval (ProjectDirector + TaskBoard + TaskRunner): the project stops at the plan, nothing reaches the backlog
// before the person approves, rejections go back to the Architect, the tasks then run one at a time in the plan's order in the project folder (no Git),
// a blocked task stops the project, and the final review is read-only in the folder. Fake agents only: no Codex, no network, no Git.
// Run: dotnet run --project tests/unit/Waterfall.Tests
using System.Text.Json;

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

var temp = Path.Combine(Path.GetTempPath(), "aio-waterfall-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
var folderNo = 0;
string NewFolder() { var d = Path.Combine(temp, "ws" + ++folderNo); Directory.CreateDirectory(d); return d; }

var all = new HashSet<string> { "agent-1", "agent-2", "agent-3" };
var calls = new List<Call>();
int active = 0, maxActive = 0;
void Enter() { lock (calls) maxActive = Math.Max(maxActive, ++active); }
void Leave() { lock (calls) active--; }
string PlanJson(params (string Key, string Title, string[] Deps)[] tasks) =>
    JsonSerializer.Serialize(new { tasks = tasks.Select(t => new { key = t.Key, title = t.Title, description = "d", priority = t.Key == "b" ? "Critical" : "Low", acceptanceCriteria = new[] { "works" }, dependsOn = t.Deps, agent = "agent-2" }) });
var twoTasks = PlanJson(("a", "First step", []), ("b", "Second step", []));

// The team: the Architect answers "PLAN #n", the Developer writes task-N.txt into the folder it runs in, the Reviewer answers with <review> (task reviews) or
// <final> (the final review). The Project Manager answers with <pm>.
(ProjectDirector Dir, TaskBoard Board, string Folder) Team(Func<string, string>? review = null, Func<string, string>? final = null, Func<string, string>? pm = null, TaskBoard? board = null, string? folder = null)
{
    folder ??= NewFolder();
    if (board is null)
    {
        board = new TaskBoard("flow", folder);
        board.SetTeam("agent-1", ["agent-2"], "agent-3", all);
    }
    var plans = calls.Count(c => c.Agent == "Architect");
    var agents = new Dictionary<string, Agent>
    {
        ["agent-1"] = new Fake("Architect", (_, _) => "PLAN #" + ++plans, calls, Enter, Leave, SandboxMode.ReadOnly),
        ["agent-2"] = new Fake("DevOne", (ws, p) =>
        {
            var id = System.Text.RegularExpressions.Regex.Match(p, @"[Tt]ask (task-\d+)").Groups[1].Value;
            File.WriteAllText(Path.Combine(ws, id + ".txt"), "work of " + id);
            return "done " + id;
        }, calls, Enter, Leave, SandboxMode.WorkspaceWrite),
        ["agent-3"] = new Fake("Reviewer", (_, p) => p.Contains("Final review") ? (final ?? (_ => "{\"approved\": true}"))(p) : (review ?? (_ => "{\"approved\": true}"))(p),
            calls, Enter, Leave, SandboxMode.WorkspaceWrite),
    };
    var manager = new PmFake(pm ?? (_ => twoTasks), calls);
    return (new ProjectDirector(board, agents, "Build the shop", folder, "flow", _ => { }, manager), board, folder);
}
Task<ProjectResult> Run(ProjectDirector dir) => dir.RunAsync(new StepCallbacks(), new ExecutionRecorder("flow", "Build the shop"), new AgentSessions(), null, CancellationToken.None);
void Reset() { calls.Clear(); active = maxActive = 0; }
List<string> Names() { lock (calls) return calls.Select(c => c.Agent + (c.Task.Length > 0 ? ":" + c.Task : "")).ToList(); }

try
{
    Console.WriteLine("1. the run stops at the plan: nothing is Pending and no Developer ran");
    {
        Reset();
        var (dir, board, _) = Team();
        Check(board.BeginProject() is null && board.Project.Mode == ProjectMode.Waterfall, "a waterfall project starts without Git");
        var r = await Run(dir);
        Check(r.Status == ProjectStatus.AwaitingApproval && board.Project.Status == ProjectStatus.AwaitingApproval && board.Project.Phase == ProjectPhase.PlanApproval, "the project waits for the person's approval");
        Check(board.Count == 2 && board.Tasks.All(t => t.State == TaskState.Proposed) && board.Project.Plan == "PLAN #1", "the plan and its two tasks are kept as a proposal, not in the backlog");
        Check(Names().SequenceEqual(["Architect", "Project Manager"]), "only the Architect and the Project Manager ran");

        Console.WriteLine("2. the Architect is told it is a waterfall");
        var prompt = calls.First(c => c.Agent == "Architect").Prompt;
        Check(prompt.Contains("one task at a time") && !prompt.Contains("Git worktree"), "its prompt describes one developer working task after task in the folder");

        Console.WriteLine("3. approve: one task at a time in id order, each reviewed, then a read-only final review in the folder; Completed without Git");
        Reset();
        Check(board.ApprovePlan() is null, "the plan is approved");
        var done = await Run(dir);
        Check(done.Status == ProjectStatus.Completed && board.Tasks.All(t => t.State == TaskState.Completed), "the project is Completed and every task too");
        Check(Names().SequenceEqual(["DevOne:task-1", "Reviewer:task-1", "DevOne:task-2", "Reviewer:task-2", "Reviewer"]) && maxActive == 1,
              "task-1 (Low) before task-2 (Critical): the plan's order; one agent at a time; the final review last  [" + string.Join(", ", Names()) + "]");
        var final = calls.Last();
        Check(final.Prompt.Contains("Final review") && final.Sandbox == SandboxMode.ReadOnly && final.Workspace == board.Workspace && !final.Prompt.Contains("git diff"), "the final review is read-only, in the project folder, without a Git diff");
        Check(File.Exists(Path.Combine(board.Workspace!, "task-1.txt")) && !Directory.Exists(Path.Combine(board.Workspace!, ".git")) && board.IntegrationBranch is null && !board.UseWorktrees,
              "the work is in the folder itself; no Git repository, branch or worktree was made");
        Check((await dir.PreviewAsync(CancellationToken.None)).Error is not null, "there is no merge to approve in a waterfall");
    }

    Console.WriteLine("4. reject: the Architect gets the feedback and the previous plan; the new proposal replaces the old");
    {
        Reset();
        var (dir, board, _) = Team();
        board.BeginProject();
        await Run(dir);
        Check(board.RejectPlan("smaller tasks please") is null, "the plan is sent back");
        var r = await Run(dir);
        var second = calls.Where(c => c.Agent == "Architect").ElementAt(1).Prompt;
        Check(r.Status == ProjectStatus.AwaitingApproval && second.Contains("smaller tasks please") && second.Contains("PLAN #1"), "the Architect planned again with the feedback and its rejected plan");
        Check(board.Count == 2 && board.Proposed.Count == 2 && board.Project.Plan == "PLAN #2", "the new proposal replaced the old one");

        Console.WriteLine("5. the 4th rejection ends as Needs attention");
        for (var i = 2; i <= TaskBoard.MaxPlanRejections; i++) { board.RejectPlan("no " + i); await Run(dir); }
        Check(board.Project.Status == ProjectStatus.AwaitingApproval && board.Project.PlanRejections == TaskBoard.MaxPlanRejections, $"{TaskBoard.MaxPlanRejections} rejections: the Architect planned again each time");
        board.RejectPlan("still no");
        Check(board.Project.Status == ProjectStatus.NeedsAttention && board.Proposed.Count == 0 && !calls.Any(c => c.Agent == "DevOne"), "the next one waits for a person; nothing was built");
    }

    Console.WriteLine("6. a Blocked task stops the project at once");
    {
        Reset();
        var (dir, board, _) = Team(review: p => p.Contains("First step") ? "{\"approved\": false, \"feedback\": \"wrong colours\"}" : "{\"approved\": true}");
        board.SetMaxReviewRounds(1);
        board.BeginProject(); await Run(dir); board.ApprovePlan();
        var r = await Run(dir);
        Check(r.Status == ProjectStatus.NeedsAttention && r.Message!.Contains("task-1") && r.Message.Contains("wrong colours"), "Needs attention, naming the task and the reviewer's feedback: " + r.Message);
        Check(!Names().Contains("DevOne:task-2") && board.Get("task-2")!.State == TaskState.Pending, "the next task never started");
    }

    Console.WriteLine("7. a rejected final review ends as Needs attention and adds no task");
    {
        Reset();
        var (dir, board, _) = Team(final: _ => "{\"approved\": false, \"feedback\": \"checkout is missing\"}");
        board.BeginProject(); await Run(dir); board.ApprovePlan();
        var r = await Run(dir);
        Check(r.Status == ProjectStatus.NeedsAttention && r.Message!.Contains("checkout is missing") && board.Count == 2 && calls.Count(c => c.Agent == "Project Manager") == 1, "Needs attention with the feedback; no new planning: " + r.Message);
    }

    Console.WriteLine("8. approval survives a reload of the board");
    {
        Reset();
        var (dir, board, folder) = Team();
        board.BeginProject(); await Run(dir);
        var reloaded = TaskBoard.Parse(board.ToJson(), "flow", folder);
        var (dir2, _, _) = Team(board: reloaded, folder: folder);
        Check(reloaded.Project.Status == ProjectStatus.AwaitingApproval && reloaded.Proposed.Count == 2, "the waiting plan is read back");
        Check(reloaded.ApprovePlan() is null && (await Run(dir2)).Status == ProjectStatus.Completed, "approving it after the reload completes the project");
    }

    Console.WriteLine("9. a project does not start over open tasks");
    {
        var (_, board, _) = Team();
        board.Add(new TaskInput("Left over", "", TaskPriority.Medium, ["x"], [], "agent-2", TaskState.Pending), all, out _);
        Check(board.BeginProject() is { } why && why.Contains("open task"), "refused: " + board.BeginProject());
    }

    Console.WriteLine("10. a parallel project also waits for the approval of its plan");
    {
        Reset();
        var (dir, board, _) = Team();
        board.SetMode(ProjectMode.Parallel);
        board.BeginProject("main", "0123456789abcdef");
        var r = await Run(dir);
        Check(r.Status == ProjectStatus.AwaitingApproval && board.Proposed.Count == 2 && !calls.Any(c => c.Agent == "DevOne"), "it stops at the plan too");
        Check(calls.First(c => c.Agent == "Architect").Prompt.Contains("Git worktree"), "its Architect prompt is unchanged");
    }

    Console.WriteLine("11. Continue with a task still Blocked does not start later tasks");
    {
        Reset();
        var (dir, board, _) = Team(review: p => p.Contains("First step") ? "{\"approved\": false, \"feedback\": \"wrong colours\"}" : "{\"approved\": true}");
        board.SetMaxReviewRounds(1);
        board.BeginProject(); await Run(dir); board.ApprovePlan();
        await Run(dir);
        Reset();
        Check(board.ResumeProject() is null, "Continue is accepted");
        var r = await Run(dir);
        Check(r.Status == ProjectStatus.NeedsAttention && r.Message!.Contains("task-1"), "Needs attention again, naming the blocked task: " + r.Message);
        Check(!Names().Contains("DevOne:task-2") && board.Get("task-2")!.State == TaskState.Pending, "the next task still never started  [" + string.Join(", ", Names()) + "]");
    }

    Console.WriteLine("12. after the last allowed rejection Continue is refused");
    {
        Reset();
        var (dir, board, _) = Team();
        board.BeginProject(); await Run(dir);
        for (var i = 1; i <= TaskBoard.MaxPlanRejections; i++) { board.RejectPlan("no " + i); await Run(dir); }
        board.RejectPlan("still no");
        Check(board.ResumeBlocker is { } why && why.Contains("reset"), "the board says why it cannot continue: " + board.ResumeBlocker);
        Check(board.ResumeProject() is not null && board.Project.Status == ProjectStatus.NeedsAttention, "Continue is refused; the project still needs attention");
    }

    Console.WriteLine("13. rejecting the corrections of a final review goes back to the final review, not to a missing plan");
    {
        Reset();
        var (dir, board, _) = Team();
        board.BeginProject(); await Run(dir);
        board.Project.FinalRounds = 1;                    // the proposal stands for the corrections of a final review
        board.RejectPlan("not these corrections");
        Check(board.Project.Status == ProjectStatus.NeedsAttention && board.Project.Phase == ProjectPhase.FinalReview && board.ResumeBlocker is null,
              $"Needs attention at the final review, and it can continue ({board.Project.Phase})");

        Console.WriteLine("14. a project found at the plan approval while running waits for the approval again (or plans again without a proposal)");
        Reset();
        var (dir2, board2, _) = Team();
        board2.BeginProject(); await Run(dir2); Reset();
        board2.Project.Status = ProjectStatus.Running;
        var again = await Run(dir2);
        Check(again.Status == ProjectStatus.AwaitingApproval && board2.Proposed.Count == 2 && Names().Count == 0, "the same proposal waits again; nobody ran: " + again.Message);
        foreach (var t in board2.Proposed.ToList()) board2.Delete(t.Id, out _);
        board2.Project.Status = ProjectStatus.Running;
        var replanned = await Run(dir2);
        Check(replanned.Status == ProjectStatus.AwaitingApproval && board2.Proposed.Count == 2 && Names().SequenceEqual(["Project Manager"]), "without a proposal the Project Manager plans again: " + string.Join(", ", Names()));
    }

    Console.WriteLine("15. Generate tasks and Run tasks wait while a plan waits for the approval");
    {
        Reset();
        var (dir, board, folder) = Team();
        board.BeginProject(); await Run(dir);
        Check(board.ApprovalBlocker is { } why && why.Contains("approval"), "the board says a plan waits for the approval: " + board.ApprovalBlocker);
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Agent("DevOne", "x"), ["agent-3"] = new Agent("Reviewer", "x") };
        var runner = new TaskRunner(board, agents, "Build the shop", folder, _ => { });
        Check(runner.Validate() is { } cannot && cannot.Contains("approval"), "the task runner refuses to run a proposal: " + runner.Validate());
        board.ApprovePlan();
        Check(board.ApprovalBlocker is null && runner.Validate() is null, "after the approval both are free");
    }
}
finally
{
    try { Directory.Delete(temp, true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

record Call(string Agent, string Workspace, string Task, string Prompt, SandboxMode Sandbox);

// A fake agent that never starts Codex: it "works" by calling <work>(the folder it runs in, its prompt) and logs where it ran, what it was asked and with which sandbox.
sealed class Fake(string name, Func<string, string, string> work, List<Call> calls, Action enter, Action leave, SandboxMode sandbox)
    : Agent(name, "fake", null, sandbox: sandbox)
{
    public override Agent AsReadOnly() => new Fake(Name, work, calls, enter, leave, SandboxMode.ReadOnly);

    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        var task = System.Text.RegularExpressions.Regex.Match(prompt, @"[Tt]ask (task-\d+)").Groups[1].Value;
        lock (calls) calls.Add(new Call(Name, workspace ?? "", task, prompt, Sandbox));
        enter();
        try
        {
            onSession?.Invoke(Guid.NewGuid().ToString());
            await Task.Delay(20, ct);
            return work(workspace ?? "", prompt);
        }
        finally { leave(); }
    }
}

// The Project Manager: answers with the plan that <answer> makes of the prompt.
sealed class PmFake(Func<string, string> answer, List<Call> calls) : Agent("Project Manager", "pm")
{
    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        lock (calls) calls.Add(new Call("Project Manager", workspace ?? "", "", prompt, Sandbox));
        await Task.Delay(20, ct);
        return answer(prompt);
    }
}
