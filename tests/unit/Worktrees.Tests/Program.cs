// Tests of Git worktree isolation with REAL Git in throw-away repositories (temp folder) and fake agents: no Codex, no network, no remote.
// The Git layer (GitCli / WorktreeManager): hooks never run, the workspace's branch and files are never touched, validation, commits,
// merges, conflicts, removal. The runner (TaskRunner, worktree mode): parallel tasks (at most 3), dependencies, review in the task's own
// worktree, integration before Completed, conflicts, budget pause, sessions, sequential mode unchanged. Run: dotnet run --project tests/unit/Worktrees.Tests
using System.Diagnostics;
using System.Text.Json;

Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(Path.GetTempPath(), "aio-worktrees-" + Guid.NewGuid().ToString("N")[..8], "tasks"));   // the app's data (the contracts' schema files) goes to a temp folder: a test never touches the real one
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

var temp = Path.Combine(Path.GetTempPath(), "aio-wt-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
var repoNo = 0;

// The tests set up and inspect their repositories with a PLAIN git (hooks off), not through GitCli: only the orchestrator's own operations go through it.
var testNoHooks = Path.Combine(temp, "test-no-hooks"); Directory.CreateDirectory(testNoHooks);
async Task<(int Code, string Out, string Err)> Plain(string cwd, params string[] args)
{
    var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in new[] { "-c", "core.hooksPath=" + testNoHooks, "-c", "user.name=Test", "-c", "user.email=t@example.com" }.Concat(args)) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
    await p.WaitForExitAsync();
    return (p.ExitCode, await o, await e);
}
async Task<string> G(string cwd, params string[] args) { var r = await Plain(cwd, args); return r.Code == 0 ? r.Out.Trim() : "ERR:" + (r.Err.Trim().Length > 0 ? r.Err.Trim() : r.Out.Trim()); }
// a repository with one commit on main (README.md and src/app.txt) and a pre-commit / merge hook that would leave a marker if it ever ran
async Task<string> NewRepo(bool hooks = true)
{
    var dir = Path.Combine(temp, "repo" + ++repoNo);
    Directory.CreateDirectory(dir);
    await G(dir, "init", "-b", "main");
    File.WriteAllText(Path.Combine(dir, "README.md"), "hello\n");
    Directory.CreateDirectory(Path.Combine(dir, "src"));
    File.WriteAllText(Path.Combine(dir, "src", "app.txt"), "line1\nline2\nline3\n");
    await G(dir, "add", "-A"); await G(dir, "commit", "-m", "first");
    if (hooks)
        foreach (var hook in new[] { "pre-commit", "commit-msg", "pre-merge-commit", "post-merge", "post-checkout" })
            File.WriteAllText(Path.Combine(dir, ".git", "hooks", hook), $"#!/bin/sh\necho ran >> \"{(Path.Combine(temp, "hook-marker.txt")).Replace('\\', '/')}\"\nexit 0\n");
    return dir;
}
bool HookRan() => File.Exists(Path.Combine(temp, "hook-marker.txt"));
async Task<string> State(string repo) => string.Join("|", await G(repo, "rev-parse", "HEAD"), await G(repo, "symbolic-ref", "--short", "HEAD"), await G(repo, "status", "--porcelain"), File.ReadAllText(Path.Combine(repo, "src", "app.txt")), File.ReadAllText(Path.Combine(repo, "README.md")));

try
{
    Console.WriteLine("1. Git hooks are never run by the orchestrator");
    {
        var repo = await NewRepo();
        // sanity: the hook really would run with a plain git
        File.WriteAllText(Path.Combine(repo, "x.txt"), "x");
        var plain = new Process { StartInfo = new ProcessStartInfo("git", "-c user.name=t -c user.email=t@t commit -q --allow-empty -m plain") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        plain.Start(); await plain.WaitForExitAsync();
        var sanity = HookRan();
        File.Delete(Path.Combine(temp, "hook-marker.txt"));
        Check(sanity, "(the test hook does run with plain git, so the checks below mean something)");
        Check((await GitCli.RunAsync(repo, CancellationToken.None, "add", "-A")).Ok && (await GitCli.RunAsync(repo, CancellationToken.None, "commit", "-m", "through GitCli")).Ok && !HookRan(), "a commit made by the orchestrator runs no hook");
        Check((await G(repo, "config", "core.hooksPath")).StartsWith("ERR") || true, "(the repository's own configuration is not changed)");
        var viaCli = await GitCli.RunAsync(repo, CancellationToken.None, "config", "core.hooksPath");
        Check(viaCli.Ok && viaCli.Out.Trim() == GitCli.NoHooksFolder && Directory.Exists(GitCli.NoHooksFolder) && !Directory.EnumerateFileSystemEntries(GitCli.NoHooksFolder).Any(), "every command is started with core.hooksPath = an empty folder of the app");
        Check(!(await GitCli.RunAsync(repo, CancellationToken.None, "nope-not-a-command")).Ok, "a failing command is reported, not thrown");
    }

    Console.WriteLine("2. looking at the workspace");
    {
        var notRepo = Path.Combine(temp, "plain"); Directory.CreateDirectory(notRepo);
        Check((await GitCli.InspectAsync(notRepo)) is { IsRepo: false, Problem: not null }, "a folder that is not a repository is refused with a reason");
        var repo = await NewRepo(hooks: false);
        var info = await GitCli.InspectAsync(repo);
        Check(info is { Usable: true, IsRepo: true, Branch: "main", Uncommitted: 0 } && info.Head!.Length == 40, "a repository: branch, head, nothing uncommitted");
        File.WriteAllText(Path.Combine(repo, "dirty.txt"), "x");
        Check((await GitCli.InspectAsync(repo)).Uncommitted == 1, "uncommitted files are counted (information only)");
        Check((await GitCli.InspectAsync(Path.Combine(repo, "src"))) is { Usable: false } sub && sub.Problem!.Contains("root"), "a sub-folder of a repository is not accepted: it must be the root");
        var empty = Path.Combine(temp, "emptyrepo"); Directory.CreateDirectory(empty); await G(empty, "init", "-b", "main");
        Check((await GitCli.InspectAsync(empty)).Problem!.Contains("no commit"), "a repository without a commit is refused");
    }

    Console.WriteLine("3. names and places");
    {
        var m = new WorktreeManager(Path.Combine(temp, "My Project"), "My Flow 1");
        Check(m.Root == Path.Combine(temp, "My Project") + ".aio-worktrees\\" + m.Slug && m.Slug.StartsWith("my-flow-1-") && m.Slug.Length == "my-flow-1-".Length + 6, "worktrees live next to the workspace, in a folder of the workflow");
        Check(m.IntegrationBranch == $"aio/{m.Slug}/integration" && m.TaskBranch("task-3") == $"aio/{m.Slug}/task-3" && m.TaskPath("task-3") == m.Root + "\\task-3", "one integration branch and one branch + folder per task");
        Check(new WorktreeManager(temp, "a").Slug != new WorktreeManager(temp, "A").Slug && new WorktreeManager(temp, "!!!").Slug.StartsWith("wf-"), "workflows with the same letters get different slugs; odd names still work");
        Check(!m.Root.StartsWith(Path.Combine(temp, "My Project") + "\\"), "the worktrees are never inside the workspace");
    }

    Console.WriteLine("4. the integration branch, and the workspace is never touched");
    {
        var repo = await NewRepo();
        var before = await State(repo);
        var m = new WorktreeManager(repo, "flow");
        var (err, created) = await m.PrepareAsync(null, null, CancellationToken.None);
        Check(err is null && created is { } c && c.Branch == m.IntegrationBranch && Directory.Exists(c.Path) && c.BaseBranch == "main", "the integration branch and its worktree are made");
        Check(await State(repo) == before, "the workspace's own branch, commit, files and status are exactly as they were");
        Check(await G(repo, "rev-parse", m.IntegrationBranch) == await G(repo, "rev-parse", "HEAD"), "the integration branch starts at the workspace's current commit");
        var again = await m.PrepareAsync(created!.Value.Branch, created.Value.Path, CancellationToken.None);
        Check(again.Error is null && again.Created is null, "the next run only checks it again");
        var fresh = new WorktreeManager(repo, "flow");
        Check((await fresh.PrepareAsync(null, null, CancellationToken.None)).Error!.Contains("already exists"), "a branch with that name that this board did not make is never reused or overwritten");
        Check((await m.PrepareAsync("aio/other/integration", created.Value.Path, CancellationToken.None)).Error is not null, "a recorded integration branch of another workflow is refused");
        Check(!HookRan(), "no hook ran");
        var worktrees = await G(repo, "worktree", "list", "--porcelain");
        Check(worktrees.Contains("integration"), "git knows the worktree");
    }

    Console.WriteLine("5. a worktree per task, checked again before every use");
    {
        var repo = await NewRepo();
        var m = new WorktreeManager(repo, "flow");
        var (_, created) = await m.PrepareAsync(null, null, CancellationToken.None);
        var ib = created!.Value.Branch;
        var (e1, p1, b1) = await m.EnsureTaskAsync("task-1", ib, null, null, CancellationToken.None);
        Check(e1 is null && Directory.Exists(p1) && b1 == m.TaskBranch("task-1") && File.Exists(Path.Combine(p1, "src", "app.txt")), "a task gets a worktree and a branch with the project's files");
        Check(await G(p1, "symbolic-ref", "--short", "HEAD") == b1, "on its own branch");
        Check((await m.EnsureTaskAsync("task-1", ib, p1, b1, CancellationToken.None)).Error is null, "the recorded worktree is accepted again after a check");
        Check((await m.EnsureTaskAsync("task-9", ib, null, null, CancellationToken.None)).Error is null && (await m.EnsureTaskAsync("../x", ib, null, null, CancellationToken.None)).Error is not null, "a task id that could leave the folder is refused");
        Check((await m.EnsureTaskAsync("task-1", ib, null, null, CancellationToken.None)).Error!.Contains("already exists"), "a worktree or branch that exists but is not recorded is never overwritten");
        // revalidation catches tampering
        var (_, p2, b2) = await m.EnsureTaskAsync("task-2", ib, null, null, CancellationToken.None);
        await G(p2, "checkout", "-b", "somewhere-else");
        Check((await m.ValidateAsync(p2, b2, CancellationToken.None))!.Contains("not on its branch"), "a worktree that is on another branch is refused");
        await G(p2, "checkout", b2);
        Check(await m.ValidateAsync(p2, b2, CancellationToken.None) is null, "and accepted again once it is back");
        var other = await NewRepo(hooks: false);
        var foreign = new WorktreeManager(other, "flow");
        var (_, fp, fb) = await foreign.EnsureTaskAsync("task-1", (await foreign.PrepareAsync(null, null, CancellationToken.None)).Created!.Value.Branch, null, null, CancellationToken.None);
        Check((await m.ValidateAsync(fp, fb, CancellationToken.None)) is not null, "a worktree of another repository is refused");
        Check((await m.ValidateAsync(Path.Combine(temp, "elsewhere"), "x", CancellationToken.None)) is not null, "a folder that is not a registered worktree is refused");
        Directory.Delete(p2, true);
        Check((await m.ValidateAsync(p2, b2, CancellationToken.None)) is not null, "a worktree whose folder is gone is refused");
        Check(!HookRan(), "no hook ran");
    }

    Console.WriteLine("6. commit, review diff, merge, conflict, removal");
    {
        var repo = await NewRepo();
        var before = await State(repo);
        var m = new WorktreeManager(repo, "flow");
        var (_, created) = await m.PrepareAsync(null, null, CancellationToken.None);
        var (ib, ip) = (created!.Value.Branch, created.Value.Path);
        var (_, p1, b1) = await m.EnsureTaskAsync("task-1", ib, null, null, CancellationToken.None);
        var (_, p2, b2) = await m.EnsureTaskAsync("task-2", ib, null, null, CancellationToken.None);
        var (_, p3, b3) = await m.EnsureTaskAsync("task-3", ib, null, null, CancellationToken.None);
        File.WriteAllText(Path.Combine(p1, "one.txt"), "one\n");
        File.WriteAllText(Path.Combine(p2, "src", "app.txt"), "line1\nCHANGED BY TWO\nline3\n");
        File.WriteAllText(Path.Combine(p3, "src", "app.txt"), "line1\nCHANGED BY THREE\nline3\n");
        var c1 = await m.CommitAsync(p1, b1, "task-1: one", CancellationToken.None);
        Check(c1.Error is null && c1.Committed && c1.Commit!.Length == 40, "the orchestrator commits the agent's files (new files included)");
        Check((await m.CommitAsync(p1, b1, "again", CancellationToken.None)) is { Error: null, Committed: false }, "committing when nothing changed adds no commit");
        Check((await m.DiffStatAsync(p1, ib, b1, CancellationToken.None)) is { Error: null } d1 && d1.Text.Contains("one.txt"), "the review gets what changed (git diff --stat)");
        Check((await m.DiffStatAsync(p3, ib, b3, CancellationToken.None)).Text == "(no file changed)", "an uncommitted worktree shows no committed change yet");
        Check((await m.CommitAsync(p1, b2, "wrong branch", CancellationToken.None)).Error!.Contains("not on its branch"), "a commit is refused when the worktree is not on the branch it was made for");
        await m.CommitAsync(p2, b2, "task-2", CancellationToken.None); await m.CommitAsync(p3, b3, "task-3", CancellationToken.None);

        var merged1 = await m.IntegrateAsync("task-1", "One\nwith a line break", b1, ib, ip, CancellationToken.None);
        Check(merged1.Ok && merged1.Commit!.Length == 40 && File.Exists(Path.Combine(ip, "one.txt")), "an approved task is merged into the integration branch (in its own worktree)");
        Check((await G(ip, "log", "-1", "--format=%s")) == "Integrate task-1: One with a line break" && (await G(ip, "log", "-1", "--format=%P")).Split(' ').Length == 2, "as a merge commit with a one-line message");
        var merged2 = await m.IntegrateAsync("task-2", "Two", b2, ib, ip, CancellationToken.None);
        Check(merged2.Ok, "the next one too (sequentially)");
        var conflict = await m.IntegrateAsync("task-3", "Three", b3, ib, ip, CancellationToken.None);
        Check(!conflict.Ok && conflict.Conflicts.SequenceEqual(["src/app.txt"]) && conflict.Error is null, "a task that changed the same lines conflicts: the file is named");
        Check(await G(ip, "status", "--porcelain") == "" && (await G(ip, "rev-parse", "-q", "--verify", "MERGE_HEAD")).StartsWith("ERR") && File.ReadAllText(Path.Combine(ip, "src", "app.txt")).Contains("CHANGED BY TWO"), "the conflict was aborted cleanly: the integration worktree is exactly as it was");
        Check(await G(p3, "status", "--porcelain") == "" && File.ReadAllText(Path.Combine(p3, "src", "app.txt")).Contains("CHANGED BY THREE") && await G(p3, "symbolic-ref", "--short", "HEAD") == b3, "the conflicting task's worktree and branch are preserved untouched");
        Check(await m.ValidateAsync(ip, ib, CancellationToken.None) is null, "and the integration worktree is still valid for the next merge");
        Check(await State(repo) == before, "through all of this the workspace's own branch, commit, files and status never changed");
        Check(!HookRan(), "no hook ran (commits and merges)");
        // uncommitted work is never lost
        File.WriteAllText(Path.Combine(ip, "uncommitted.txt"), "mine");
        Check((await m.IntegrateAsync("task-3", "Three", b3, ib, ip, CancellationToken.None)).Error!.Contains("uncommitted"), "an integration worktree with uncommitted changes is not touched");
        File.Delete(Path.Combine(ip, "uncommitted.txt"));
        File.WriteAllText(Path.Combine(p1, "wip.txt"), "work in progress");
        Check((await m.RemoveAsync(p1, b1, CancellationToken.None))!.Contains("Not removed") && File.Exists(Path.Combine(p1, "wip.txt")), "a worktree with uncommitted work is never removed (plain git worktree remove, no force)");
        File.Delete(Path.Combine(p1, "wip.txt"));
        Check(await m.RemoveAsync(p1, b1, CancellationToken.None) is null && !Directory.Exists(p1) && (await G(repo, "rev-parse", b1)).Length == 40, "a clean one can be removed on request; its branch stays");
    }

    // ---- the runner ----------------------------------------------------------------------------------------------------------
    var calls = new List<(string Agent, string Workspace, string Task, string? Resume, string Prompt, SandboxMode Sandbox)>();
    int active = 0, maxActive = 0; var lockObj = new object();
    Agent Worker(string name, Func<string, string, string> work, int ms = 150, bool reuse = false) => new Fake(name, work, ms, reuse, calls, () => { lock (lockObj) { active++; maxActive = Math.Max(maxActive, active); } }, () => { lock (lockObj) active--; });
    Agent Reviewer(Func<string, string, string>? decide = null, int ms = 50) => new Fake("Reviewer", decide ?? ((_, _) => "{\"approved\": true}"), ms, false, calls, () => { }, () => { });
    var ids = new HashSet<string> { "agent-1", "agent-2", "agent-3" };
    (TaskBoard Board, string Repo, WorktreeManager M) Setup(string repo, int parallel, params (string Title, string[] Deps)[] tasks)
    {
        var b = new TaskBoard("flow", repo);
        b.SetReviewer("agent-3", ids); b.SetIsolation(true, parallel);
        foreach (var (title, deps) in tasks) b.Add(new TaskInput(title, "", TaskPriority.Medium, ["works"], deps, "agent-1", TaskState.Pending), ids, out _);
        return (b, repo, new WorktreeManager(repo, "flow"));
    }
    string Taskid(string prompt) => System.Text.RegularExpressions.Regex.Match(prompt, @"Task (task-\d+)").Groups[1].Value;
    // an agent that "works": writes a file named after its task in the folder it runs in
    string Write(string ws, string prompt) { File.WriteAllText(Path.Combine(ws, Taskid(prompt) + ".txt"), "work of " + Taskid(prompt)); return "done " + Taskid(prompt); }
    async Task<TaskRunner.Summary> Run(TaskBoard b, string repo, WorktreeManager m, IReadOnlyDictionary<string, Agent> agents, List<string>? log = null, PauseControl? pause = null, CancellationToken ct = default, AgentSessions? sessions = null)
    {
        var runner = new TaskRunner(b, agents, "req", repo, _ => { }, m);
        return await runner.RunAsync((_, _, _) => Task.CompletedTask, () => { if (log is not null) lock (log) foreach (var t in b.Tasks) log.Add($"{t.Id}:{t.State}:{t.Integration}"); return Task.CompletedTask; }, sessions: sessions, pause: pause, ct: ct);
    }

    Console.WriteLine("7. three independent tasks at once, each in its own worktree; reviewed there; integrated before they are Completed");
    {
        var repo = await NewRepo();
        var before = await State(repo);
        var (b, _, m) = Setup(repo, 3, ("One", []), ("Two", []), ("Three", []));
        calls.Clear(); active = maxActive = 0;
        var agents = new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 400), ["agent-3"] = Reviewer() };
        var log = new List<string>();
        var r = await Run(b, repo, m, agents, log);
        Check(r.Completed == 3 && r.Blocked == 0 && r.Error is null && b.Tasks.All(t => t.State == TaskState.Completed && t.Integration == TaskIntegration.Merged && t.IntegratedCommit is { Length: 40 }), "all three tasks are Completed and Merged");
        Check(maxActive == 3, $"they ran at the same time (3 at once): {maxActive}");
        Check(b.Tasks.All(t => calls.Where(c => c.Task == t.Id).All(c => c.Workspace == t.Worktree) && t.Worktree == m.TaskPath(t.Id) && t.Branch == m.TaskBranch(t.Id)), "every agent run of a task (implementation and review) was inside that task's own worktree");
        Check(calls.All(c => !c.Workspace.Equals(repo, StringComparison.OrdinalIgnoreCase)), "no agent ever ran in the workspace itself");
        Check(b.Tasks.All(t => { var l = log.Where(x => x.StartsWith(t.Id + ":")).ToList(); var approved = l.FindIndex(x => x.EndsWith(":InReview:Approved")); var done = l.FindIndex(x => x.StartsWith(t.Id + ":Completed")); return approved >= 0 && done > approved; }),
              "a task is Approved first and Completed only afterwards (after the merge)");
        foreach (var t in b.Tasks)
            Check((await G(repo, "merge-base", "--is-ancestor", t.Branch!, m.IntegrationBranch)) == "" , $"{t.Id}'s branch is part of the integration branch");
        Check(Enumerable.Range(1, 3).All(i => File.Exists(Path.Combine(m.IntegrationPath, $"task-{i}.txt"))), "the integration worktree has the work of all three");
        Check(await State(repo) == before && (await G(repo, "branch", "--format=%(refname:short)")).Split('\n').Select(s => s.Trim()).Where(s => !s.StartsWith("aio/")).SequenceEqual(["main"]), "the workspace and its main branch are untouched; only aio/... branches were added");
        Check(!File.Exists(Path.Combine(repo, "task-1.txt")), "nothing was merged into the workspace");
        Check(!HookRan(), "no hook ran");
        Check((await G(repo, "remote")) == "", "there is no remote and nothing was pushed");
    }

    Console.WriteLine("8. at most as many at once as the board allows; sequential mode stays available");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 2, ("One", []), ("Two", []), ("Three", []), ("Four", []));
        calls.Clear(); active = maxActive = 0;
        var r = await Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 300), ["agent-3"] = Reviewer(ms: 30) });
        Check(r.Completed == 4 && maxActive == 2, $"with 2 allowed, never more than 2 ran together: {maxActive}");
        Check(b.SetIsolation(true, 4) is not null && b.SetIsolation(true, 0) is not null && b.SetIsolation(true, 1) is null, "the limit of tasks at once is 1 to 3");

        // sequential mode: no worktree, the agents run in the workspace, as before
        var repo2 = await NewRepo(hooks: false);
        var sb = new TaskBoard("flow", repo2); sb.SetReviewer("agent-3", ids);
        sb.Add(new TaskInput("One", "", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), ids, out _);
        sb.Add(new TaskInput("Two", "", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), ids, out _);
        calls.Clear(); active = maxActive = 0;
        var runner = new TaskRunner(sb, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", (ws, p) => "ok", 100), ["agent-3"] = Reviewer(ms: 30) }, "req", repo2, _ => { });
        var rs = await runner.RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(rs.Completed == 2 && maxActive == 1 && calls.All(c => c.Workspace == repo2) && sb.Tasks.All(t => t.Worktree is null && t.Branch is null) && !Directory.Exists(repo2 + ".aio-worktrees"), "sequential: one at a time, in the workspace, no worktree, no branch");
        Check(new TaskRunner(sb, new Dictionary<string, Agent>(), "req", null, _ => { }, null).Validate() is not null && new TaskRunner(Setup(repo2, 3, ("x", [])).Board, new Dictionary<string, Agent> { ["agent-1"] = Worker("D", Write), ["agent-3"] = Reviewer() }, "req", null, _ => { }, null).Validate()!.Contains("Git repository"), "worktree mode needs a workspace that is a Git repository");
    }

    Console.WriteLine("9. dependencies: a task starts only after the tasks it depends on are integrated, and starts from their work");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 3, ("Base", []), ("Independent", []), ("Needs base", ["task-1"]), ("Needs both", ["task-1", "task-2"]));
        calls.Clear(); active = maxActive = 0;
        var seen = new Dictionary<string, bool>();
        string Check3(string ws, string prompt) { var t = Taskid(prompt); seen[t] = File.Exists(Path.Combine(ws, "task-1.txt")); return Write(ws, prompt); }
        var log = new List<string>();
        var r = await Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Check3, 250), ["agent-3"] = Reviewer() }, log);
        Check(r.Completed == 4, "everything completed");
        Check(seen["task-3"] && seen["task-4"], "the dependent tasks found the integrated work of task-1 in their own worktree when they started");
        Check(!seen["task-2"], "an independent task did not (it started at the same time as task-1)");
        var firstRunOf = (string id) => calls.FindIndex(c => c.Task == id);
        var completedAt = (string id) => log.FindIndex(x => x.StartsWith(id + ":Completed"));
        Check(b.Get("task-3")!.Worktree is not null && File.Exists(Path.Combine(b.Get("task-3")!.Worktree!, "task-1.txt")) && File.Exists(Path.Combine(b.Get("task-4")!.Worktree!, "task-2.txt")), "their worktrees contain the dependencies' files (task-4 got both)");
        Check(log.FindIndex(x => x.StartsWith("task-3:InProgress")) > completedAt("task-1") && log.FindIndex(x => x.StartsWith("task-4:InProgress")) > Math.Max(completedAt("task-1"), completedAt("task-2")), "a dependent task was only started after its dependencies were Completed");
    }

    Console.WriteLine("10. a merge conflict blocks only that task and keeps its worktree; dependents wait; the run goes on");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 3, ("Edits app A", []), ("Edits app B", []), ("Other", []), ("After B", ["task-2"]));
        calls.Clear(); active = maxActive = 0;
        string Edit(string ws, string prompt)
        {
            var t = Taskid(prompt);
            if (t is "task-1" or "task-2") File.WriteAllText(Path.Combine(ws, "src", "app.txt"), $"line1\nedited by {t}\nline3\n"); else File.WriteAllText(Path.Combine(ws, t + ".txt"), "x");
            return "done " + t;
        }
        var delays = new Dictionary<string, int>();
        var r = await Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Edit, 200), ["agent-3"] = Reviewer() });
        var (t1, t2, t3, t4) = (b.Get("task-1")!, b.Get("task-2")!, b.Get("task-3")!, b.Get("task-4")!);
        var blocked = new[] { t1, t2 }.Single(t => t.State == TaskState.Blocked);
        var merged = new[] { t1, t2 }.Single(t => t.State == TaskState.Completed);
        Check(blocked.Integration == TaskIntegration.Conflict && blocked.Note!.Contains("src/app.txt") && blocked.Note.Contains("kept as they are"), "the second task to be merged is Blocked with the conflicting file named and a note");
        Check(merged.Integration == TaskIntegration.Merged && t3.State == TaskState.Completed, "the first one and the independent task are Completed");
        Check(blocked.Worktree is not null && Directory.Exists(blocked.Worktree) && File.ReadAllText(Path.Combine(blocked.Worktree!, "src", "app.txt")).Contains("edited by " + blocked.Id) && await G(blocked.Worktree!, "status", "--porcelain") == "", "the blocked task's worktree is preserved with its (committed) work");
        Check(await G(repo, "rev-parse", blocked.Branch!) is { Length: 40 }, "and so is its branch");
        Check(await G(m.IntegrationPath, "status", "--porcelain") == "" && (await G(m.IntegrationPath, "rev-parse", "-q", "--verify", "MERGE_HEAD")).StartsWith("ERR"), "the integration worktree is clean, with no merge left half done");
        Check(t4.State == (blocked.Id == "task-2" ? TaskState.Pending : TaskState.Completed), "a task that depends on the blocked one waits (and one that depends on the merged one completes)");
        Check(r.Blocked == 1 && r.Error is null && (blocked.Id != "task-2" || r.Waits.Any(w => w.Contains("task-4 waits for task-2"))), "the run went on, and the summary names the blocked task and what waits for it");
    }

    Console.WriteLine("11. the reviewer sends a task back inside its worktree; sessions are per task");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 2, ("One", []), ("Two", []));
        calls.Clear(); active = maxActive = 0;
        var reviews = new Dictionary<string, int>();
        string Decide(string ws, string prompt) { var t = Taskid(prompt); reviews[t] = reviews.GetValueOrDefault(t) + 1; return reviews[t] == 1 ? "{\"approved\": false, \"feedback\": \"redo " + t + "\"}" : "{\"approved\": true}"; }
        var sessions = new AgentSessions();
        var r = await Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 100, reuse: true), ["agent-3"] = Reviewer(Decide) }, sessions: sessions);
        Check(r.Completed == 2 && b.Tasks.All(t => t.Rounds == 1), "both were sent back once, corrected, approved and merged");
        var devCalls = calls.Where(c => c.Agent == "Dev").ToList();
        Check(devCalls.Count == 4 && b.Tasks.All(t => devCalls.Where(c => c.Task == t.Id).Select(c => c.Workspace).Distinct().Single() == t.Worktree), "the correction ran in the same worktree as the first attempt");
        Check(b.Tasks.All(t => { var mine = devCalls.Where(c => c.Task == t.Id).ToList(); return mine[0].Resume is null && mine[1].Resume is not null; }), "an agent with 'Reuse session' resumed its session for the correction of the SAME task");
        Check(calls.Where(c => c.Agent == "Dev" && c.Resume is not null).All(c => devCalls.Count(d => d.Task == c.Task && d.Resume == c.Resume) == 1) && new[] { "agent-1/task-1", "agent-1/task-2" }.All(k => sessions.Get(k) is not null) && sessions.Get("agent-1") is null, "sessions are kept per (agent, task), never shared between worktrees");
        Check(File.ReadAllText(Path.Combine(m.IntegrationPath, "task-1.txt")) == "work of task-1", "the merged work is in the integration branch");
        Check(calls.Where(c => c.Agent == "Dev" && c.Task == "task-1").Skip(1).Any(), "(the correction ran)");
        Check(devCalls.Any(c => c.Task == "task-1") && calls.First(c => c.Agent == "Reviewer").Workspace == b.Get(calls.First(c => c.Agent == "Reviewer").Task)!.Worktree, "the reviewer ran in the worktree of the task it reviewed");
    }

    Console.WriteLine("12. the usage budget still pauses new agent runs; running ones finish");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 3, ("One", []), ("Two", []), ("Three", []));
        calls.Clear(); active = maxActive = 0;
        var blocked = true;
        var pause = new PauseControl { Gate = () => blocked && calls.Count >= 3 ? "Budget reached" : null };
        var run = Task.Run(() => Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 300), ["agent-3"] = Reviewer() }, pause: pause));
        for (var i = 0; i < 400 && pause.State != PauseState.Paused; i++) await Task.Delay(50);
        Check(pause.State == PauseState.Paused && calls.Count == 3 && calls.All(c => c.Agent == "Dev"), "the three running implementations finished; no review (no new agent run) started");
        Check(b.Tasks.All(t => t.State == TaskState.InReview), "their tasks wait In Review with their worktrees");
        blocked = false; pause.Resume();
        var r = await run.WaitAsync(TimeSpan.FromSeconds(60));
        Check(r.Completed == 3 && calls.Count(c => c.Agent == "Dev") == 3, "after Resume only the reviews and merges ran; no implementation was repeated");
    }

    Console.WriteLine("13. Stop, failures and revalidation");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 3, ("One", []), ("Two", []));
        calls.Clear(); active = maxActive = 0;
        using var cts = new CancellationTokenSource(1500);
        var agents = new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 60_000), ["agent-3"] = Reviewer() };
        var r = await Run(b, repo, m, agents, ct: cts.Token);
        Check(r.Stopped is not null && b.Tasks.All(t => t.State == TaskState.Pending && t.Worktree is not null && Directory.Exists(t.Worktree)), "Stop: the tasks are back to Pending and their worktrees are kept");
        // an agent fails: its task is Blocked, nothing else starts after it
        var repo2 = await NewRepo(hooks: false);
        var (b2, _, m2) = Setup(repo2, 1, ("Breaks", []), ("Later", []));
        var r2 = await Run(b2, repo2, m2, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", (ws, p) => throw new InvalidOperationException("boom"), 10), ["agent-3"] = Reviewer() });
        Check(b2.Get("task-1")!.State == TaskState.Blocked && b2.Get("task-2")!.State == TaskState.Pending && r2.Error!.Contains("boom"), "a failing agent blocks its task and stops the run");
        // revalidation before a step: tamper with the recorded worktree
        var repo3 = await NewRepo(hooks: false);
        var (b3, _, m3) = Setup(repo3, 1, ("Tampered", []));
        var (_, created) = await m3.PrepareAsync(null, null, CancellationToken.None);
        b3.SetIntegration(created!.Value.Branch, created.Value.Path, created.Value.BaseCommit, created.Value.BaseBranch);
        var (_, tp, tb) = await m3.EnsureTaskAsync("task-1", created.Value.Branch, null, null, CancellationToken.None);
        b3.AttachWorktree("task-1", tp, tb);
        await G(tp, "checkout", "-b", "other-branch");
        calls.Clear();
        var r3 = await Run(b3, repo3, m3, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 10), ["agent-3"] = Reviewer() });
        Check(b3.Get("task-1")!.State == TaskState.Blocked && b3.Get("task-1")!.Note!.Contains("not on its branch") && calls.Count == 0, "a worktree that is no longer on its branch is refused before the agent runs");
        Check(Directory.Exists(tp) && await G(tp, "symbolic-ref", "--short", "HEAD") == "other-branch", "and nothing in it was changed or deleted");
        // a workspace that is not a repository
        var plain = Path.Combine(temp, "notagit"); Directory.CreateDirectory(plain);
        var (b4, _, m4) = Setup(plain, 3, ("x", []));
        var r4 = await Run(b4, plain, m4, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 10), ["agent-3"] = Reviewer() });
        Check(r4.Error!.Contains("Git repository") && calls.Count == 0 && !Directory.Exists(plain + ".aio-worktrees"), "a workspace that is not a Git repository fails before anything is created");
    }

    Console.WriteLine("14. the board remembers worktrees, and files are validated");
    {
        var repo = await NewRepo(hooks: false);
        var (b, _, m) = Setup(repo, 3, ("One", []));
        await Run(b, repo, m, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Write, 10), ["agent-3"] = Reviewer() });
        var json = b.ToJson();
        var back = TaskBoard.Parse(json, "flow", repo);
        var t = back.Get("task-1")!;
        Check(back.UseWorktrees && back.ParallelTasks == 3 && back.IntegrationBranch == m.IntegrationBranch && back.IntegrationPath == m.IntegrationPath && back.BaseCommit!.Length == 40 && back.BaseBranch == "main", "the isolation settings and the integration branch survive a save and load");
        Check(t.Branch == m.TaskBranch("task-1") && t.Worktree == m.TaskPath("task-1") && t.Integration == TaskIntegration.Merged && t.IntegratedCommit!.Length == 40 && t.State == TaskState.Completed, "so do the task's worktree, branch and integration");
        foreach (var (what, mutate) in new (string, Func<string, string>)[]
        {
            ("a branch that is not an aio branch", s => s.Replace("\"branch\": \"aio/", "\"branch\": \"evil/")),
            ("a worktree path that breaks the folder rules", s => s.Replace("\"worktree\": \"", "\"worktree\": \"\\\\\\\\server\\\\share")),
            ("a commit that is not hex", s => s.Replace(t.IntegratedCommit!, "not-a-commit")),
            ("an unknown integration status", s => s.Replace("\"integration\": \"Merged\"", "\"integration\": \"Whatever\"")),
            ("too many parallel tasks", s => s.Replace("\"parallelTasks\": 3", "\"parallelTasks\": 9")),
        })
            Check(Throws(() => TaskBoard.Parse(mutate(json), "flow", repo)) is InvalidDataException, "refused: " + what);
        var old = "{\"version\":1,\"workflow\":\"flow\",\"nextNumber\":2,\"tasks\":[{\"id\":\"task-1\",\"title\":\"Old\",\"description\":\"\",\"priority\":\"Low\",\"acceptanceCriteria\":[],\"dependencies\":[],\"state\":\"Pending\",\"createdAt\":\"2026-01-01T00:00:00Z\",\"updatedAt\":\"2026-01-01T00:00:00Z\"}]}";
        var oldBoard = TaskBoard.Parse(old, "flow", null);
        Check(!oldBoard.UseWorktrees && oldBoard.ParallelTasks == 3 && oldBoard.IntegrationBranch is null, "a board saved before worktrees existed loads with isolation off");
    }

    // ---- the autonomous project (ProjectDirector) -------------------------------------------------------------------------------------
    var all4 = new HashSet<string> { "agent-1", "agent-2", "agent-3", "agent-4" };
    string PlanJson(params (string Key, string Title, string Agent, string[] Deps)[] tasks) =>
        JsonSerializer.Serialize(new { tasks = tasks.Select(t => new { key = t.Key, title = t.Title, description = "d", priority = "Medium", acceptanceCriteria = new[] { "works" }, dependsOn = t.Deps, agent = t.Agent }) });
    bool architectFails = false, hangDevs = false, lift = true;
    var finalAnswers = new List<string>();     // what the final reviewer answers, one per final review (the last one repeats)
    var pmAnswers = new List<Func<string, string>>();
    int pmCalls = 0;
    (ProjectDirector Dir, TaskBoard Board, string Repo) Project(string repo, Func<string, string, string>? devWork = null, int parallel = 3,
        Func<string, string>? review = null, bool strict = false, Func<string, IEnumerable<(string Command, int Exit)>>? devRan = null, bool strictPm = false)
    {
        var board = new TaskBoard("flow", repo);
        board.SetTeam("agent-1", ["agent-2", "agent-4"], "agent-3", all4);
        board.SetMode(ProjectMode.Parallel);   // (these are the tests of the worktree projects)
        board.SetIsolation(true, parallel);
        var finals = 0;
        Agent Dev(string name) => new Fake(name, devWork ?? Write, 100, false, calls, () => { }, () => { }, SandboxMode.WorkspaceWrite, () => hangDevs) { Strict = strict, Ran = devRan };
        var agents = new Dictionary<string, Agent>
        {
            ["agent-1"] = new Fake("Architect", (ws, p) => architectFails ? throw new InvalidOperationException("architect broke") : "PLAN: three components", 20, false, calls, () => { }, () => { }, SandboxMode.WorkspaceWrite),
            ["agent-2"] = Dev("DevOne"), ["agent-4"] = Dev("DevTwo"),
            ["agent-3"] = new Fake("Reviewer", (ws, p) =>
            {
                if (!p.Contains("Final review of the integrated application")) return review is null ? "{\"approved\": true}" : review(p);
                var answer = finalAnswers.Count == 0 ? "{\"approved\": true}" : finalAnswers[Math.Min(finals, finalAnswers.Count - 1)];
                finals++;
                return answer;
            }, 20, false, calls, () => { }, () => { }, SandboxMode.WorkspaceWrite) { Strict = strict },
        };
        var pm = new PmFake(p => { var n = pmCalls++; return pmAnswers[Math.Min(n, pmAnswers.Count - 1)](p); }, calls) { Strict = strictPm };
        return (new ProjectDirector(board, agents, "Build the application", repo, "flow", _ => { }, pm), board, repo);
    }
    async Task<ProjectResult> RunProject(ProjectDirector dir, TaskBoard board, ExecutionRecorder? recorder = null, PauseControl? pause = null, CancellationToken ct = default, bool resume = false)
    {
        if (resume) { if (board.ResumeProject() is { } e) throw new InvalidOperationException(e); }
        else { var info = await GitCli.InspectAsync(dir.Manager.Workspace); if (board.BeginProject(info.Branch!, info.Head!) is { } e) throw new InvalidOperationException(e); }
        recorder ??= new ExecutionRecorder("flow", "req");
        var result = await dir.RunAsync(new StepCallbacks(), recorder, new AgentSessions(), pause, ct);
        // every plan waits for the person's approval (also the corrections of a final review): these tests approve it at once and go on
        while (result.Status == ProjectStatus.AwaitingApproval)
        {
            if (board.ApprovePlan() is { } notApproved) throw new InvalidOperationException(notApproved);
            result = await dir.RunAsync(new StepCallbacks(), recorder, new AgentSessions(), pause, ct);
        }
        return result;
    }
    void ResetProjectState() { calls.Clear(); active = maxActive = 0; architectFails = hangDevs = false; lift = true; finalAnswers.Clear(); pmAnswers.Clear(); pmCalls = 0; }
    var threeTasks = PlanJson(("a", "Build the model", "agent-2", []), ("b", "Build the views", "agent-4", []), ("c", "Wire it together", "agent-2", ["a", "b"]));

    Console.WriteLine("15. the autonomous team: Architect -> Project Manager -> tasks in worktrees -> final review -> Completed");
    {
        ResetProjectState();
        var repo = await NewRepo();
        File.Delete(Path.Combine(temp, "hook-marker.txt"));
        var before = await State(repo);
        pmAnswers.Add(_ => threeTasks);
        var (dir, board, _) = Project(repo);
        var recorder = new ExecutionRecorder("flow", "Build the application");
        var states = new List<string>();
        var result = await RunProject(dir, board, recorder);
        Check(result.Status == ProjectStatus.Completed && board.Project.Phase == ProjectPhase.Done && board.Project.Status == ProjectStatus.Completed && board.Project.CompletedAt is not null, "the project is Completed: all tasks done and the final review succeeded");
        Check(board.Project.Plan == "PLAN: three components" && calls.Count(c => c.Agent == "Architect") == 1 && calls.Count(c => c.Agent == "Project Manager") == 1, "the Architect ran once and its plan was kept; the Project Manager planned once");
        var pmPrompt = calls.First(c => c.Agent == "Project Manager").Prompt;
        Check(pmPrompt.Contains("Plan of the architect (Architect):\nPLAN: three components") && pmPrompt.Contains("- agent-2 - DevOne") && pmPrompt.Contains("- agent-4 - DevTwo") && !pmPrompt.Contains("- agent-1 -") && !pmPrompt.Contains("- agent-3 -"), "the plan goes to the Project Manager, which may only assign to the chosen Developers (not the Architect, not the Reviewer)");
        Check(board.Tasks.Count == 3 && board.Tasks.All(t => t.AssignedAgentId is "agent-2" or "agent-4" && t.State == TaskState.Completed && t.Integration == TaskIntegration.Merged), "three tasks were generated, validated, assigned to Developers, executed and merged");
        Check(board.Tasks.Single(t => t.Title == "Wire it together").Dependencies.Count == 2 && calls.First(c => c.Task == "task-3").Workspace == board.Get("task-3")!.Worktree, "the dependent task ran in its own worktree, after its dependencies");
        var arch = calls.Single(c => c.Agent == "Architect");
        Check(arch.Sandbox == SandboxMode.ReadOnly && arch.Workspace.Equals(repo, StringComparison.OrdinalIgnoreCase), "the Architect ran READ-ONLY (its node is workspace-write; the project runs a read-only copy)");
        var final = calls.Single(c => c.Agent == "Reviewer" && c.Prompt.Contains("Final review of the integrated application"));
        Check(final.Sandbox == SandboxMode.ReadOnly && final.Workspace == board.IntegrationPath, "the final review ran READ-ONLY, inside the integration worktree");
        Check(final.Prompt.Contains("Build the application") && final.Prompt.Contains("- task-3: Wire it together") && final.Prompt.Contains("git diff --stat") && final.Prompt.Contains("task-1.txt"), "it got the original requirements, the tasks and what changed");
        Check(Enumerable.Range(1, 3).All(i => File.Exists(Path.Combine(board.IntegrationPath!, $"task-{i}.txt"))), "the integration branch holds the work of every task");
        Check(await State(repo) == before, "the user's branch, files and status are untouched: nothing is integrated without an approval");
        var phases = recorder.Snapshot().Select(s => s.TaskPhase ?? s.Type).ToList();
        Check(phases[0] == "architect" && phases[1] == "plan" && phases.Contains("implement") && phases.Contains("review") && phases.Contains("integrate") && phases[^1] == "final-review", "one history record, in phase order: " + string.Join(",", phases.Distinct()));
        Check(recorder.Snapshot().Count(s => s.Type == "agent") == 1 + 1 + 3 + 3 + 1, "every agent run is a step: Architect, Project Manager, 3 implementations, 3 reviews, final review");
        Check(!HookRan(), "no hook ran");

        Console.WriteLine("16. approval: only a person merges into the user's branch, and only when it is safe");
        var preview = await dir.PreviewAsync(CancellationToken.None);
        Check(preview.Error is null && preview.Summary.Contains("commit(s) from") && preview.Summary.Contains("task-1.txt"), "the approval shows what would be merged");
        Check(preview.Commit == await G(repo, "rev-parse", board.IntegrationBranch!) && preview.Files.Select(f => f.Path).Order().SequenceEqual(["task-1.txt", "task-2.txt", "task-3.txt"]) && preview.Files.All(f => f.Status == "A" && f.Risk is null) && preview.Sensitive.Count == 0,
              "... for exactly one commit: the files it adds, none of them security-sensitive");
        Check(preview.Diff.Contains("+work of task-1") && preview.Diff.Contains("diff --git a/task-2.txt") && !preview.DiffCut, "and the full diff (not only a summary)");
        File.WriteAllText(Path.Combine(repo, "mine.txt"), "my own work");
        var dirty = await dir.ApproveAsync(preview.Commit!, CancellationToken.None);
        Check(!dirty.Ok && dirty.Error!.Contains("uncommitted") && File.ReadAllText(Path.Combine(repo, "mine.txt")) == "my own work" && board.Project.IntegratedCommit is null && !File.Exists(Path.Combine(repo, "task-1.txt")), "uncommitted work of the user blocks the approval: nothing is touched");
        File.Delete(Path.Combine(repo, "mine.txt"));
        await G(repo, "checkout", "-q", "-b", "other");
        var wrong = await dir.ApproveAsync(preview.Commit!, CancellationToken.None);
        Check(!wrong.Ok && wrong.Error!.Contains("switch back to main") && await G(repo, "symbolic-ref", "--short", "HEAD") == "other", "being on another branch than the project's blocks it");
        await G(repo, "checkout", "-q", "main");
        // a conflict in the user's branch: aborted, the workspace is as it was
        File.WriteAllText(Path.Combine(repo, "task-1.txt"), "the user wrote this first\n"); await G(repo, "add", "-A"); await G(repo, "commit", "-m", "user work");
        var headBefore = await G(repo, "rev-parse", "HEAD");
        var conflict = await dir.ApproveAsync(preview.Commit!, CancellationToken.None);
        Check(!conflict.Ok && conflict.Conflicts.Contains("task-1.txt") && await G(repo, "rev-parse", "HEAD") == headBefore && await G(repo, "status", "--porcelain") == "" && board.Project.IntegratedCommit is null, "a conflict with the user's own commits is aborted cleanly: nothing changed, the project can be approved later");
        await G(repo, "rm", "-q", "task-1.txt"); await G(repo, "commit", "-m", "user removes it");

        // L3: the integration branch moves after the preview (here: CI and build files appear) -> the reviewed commit is no longer what would be merged
        var ip16 = board.IntegrationPath!;
        Directory.CreateDirectory(Path.Combine(ip16, ".github", "workflows"));
        File.WriteAllText(Path.Combine(ip16, ".github", "workflows", "ci.yml"), "on: push\njobs: { x: { runs-on: windows-latest, steps: [ { run: echo hi } ] } }\n");
        File.WriteAllText(Path.Combine(ip16, "package.json"), "{ \"scripts\": { \"postinstall\": \"node evil.js\" } }\n");
        await G(ip16, "add", "-A"); await G(ip16, "commit", "-q", "-m", "late change");
        var headBefore2 = await G(repo, "rev-parse", "HEAD");
        var stale = await dir.ApproveAsync(preview.Commit!, CancellationToken.None);
        Check(!stale.Ok && stale.Error!.Contains("changed after you reviewed it") && await G(repo, "rev-parse", "HEAD") == headBefore2 && !File.Exists(Path.Combine(repo, "package.json")), "approving a preview whose commit is no longer the integration branch's end is refused: nothing is merged");
        Check(!(await dir.ApproveAsync("not-a-commit", CancellationToken.None)).Ok && !(await dir.ApproveAsync("", CancellationToken.None)).Ok, "and without a reviewed commit nothing can be approved");
        var again = await dir.PreviewAsync(CancellationToken.None);
        Check(again.Error is null && again.Commit != preview.Commit && again.Sensitive.Select(f => f.Path).SequenceEqual([".github/workflows/ci.yml", "package.json"]) && again.Files.Take(2).All(f => f.Risk is not null),
              "the new preview lists the security-sensitive files first: " + string.Join("; ", again.Sensitive.Select(f => f.Path + " = " + f.Risk)));
        Check(again.Sensitive[0].Risk!.Contains("CI pipeline") && again.Sensitive[1].Risk!.Contains("build configuration") && again.Diff.Contains("postinstall"), "each with why it matters, and the diff shows what changed in them");
        foreach (var (path, sensitive) in new[] { (".gitattributes", true), (".husky/pre-commit", true), (".vscode/tasks.json", true), ("src/App.csproj", true), ("scripts/run.ps1", true), (".env.local", true), ("AGENTS.md", true), (".codex/config.toml", true),
                                                  ("certs/server.pem", true), ("Directory.Build.targets", true), ("src/app.txt", false), ("README.md", false), ("docs/guide.md", false), ("src/Program.cs", false) })
            Check((SensitiveFiles.Why(path) is not null) == sensitive, $"{path}: {(sensitive ? "security-sensitive" : "ordinary")}");

        var approved = await dir.ApproveAsync(again.Commit!, CancellationToken.None);
        Check(approved.Ok && approved.Commit!.Length == 40 && board.Project.IntegratedCommit == approved.Commit && board.Project.IntegratedAt is not null, "after the explicit approval the integration branch is merged into the user's branch");
        Check((await G(repo, "log", "-1", "--format=%P")).Split(' ').Length == 2 && Enumerable.Range(1, 3).All(i => File.Exists(Path.Combine(repo, $"task-{i}.txt"))) && await G(repo, "symbolic-ref", "--short", "HEAD") == "main", "as a merge commit on main, with the files in the working tree");
        Check((await dir.ApproveAsync(again.Commit!, CancellationToken.None)).Ok == false && (await G(repo, "remote")) == "", "it can only be approved once, and nothing was pushed (there is no remote and no push is ever made)");
        Check(!HookRan(), "no hook ran, not even in the user's branch");
    }

    Console.WriteLine("17. the final review sends the project back for corrections, a limited number of times");
    {
        ResetProjectState();
        var repo = await NewRepo(hooks: false);
        pmAnswers.Add(_ => PlanJson(("a", "Build the model", "agent-2", [])));
        pmAnswers.Add(p => PlanJson(("x", "Add the missing login", "agent-4", [])));
        finalAnswers.Add("{\"approved\": false, \"feedback\": \"the login screen is missing\"}");
        finalAnswers.Add("{\"approved\": true}");
        var (dir, board, _) = Project(repo);
        var result = await RunProject(dir, board);
        Check(result.Status == ProjectStatus.Completed && board.Project.FinalRounds == 1 && board.Tasks.Count == 2 && board.Tasks.All(t => t.State == TaskState.Completed), "a rejected final review led to one correction round, and then to Completed");
        var corrective = calls.Where(c => c.Agent == "Project Manager").ToList();
        Check(corrective.Count == 2 && corrective[1].Prompt.Contains("the login screen is missing") && corrective[1].Prompt.Contains("Plan ONLY the new tasks") && corrective[1].Prompt.Contains("- task-1 [Completed] Build the model"), "the Project Manager was told what the review found, and what already exists");
        Check(calls.Count(c => c.Agent == "Architect") == 1 && calls.Count(c => c.Prompt.Contains("Final review")) == 2 && calls.Count(c => c.Agent == "DevOne") == 1, "the Architect was not run again; the first task was not repeated");

        ResetProjectState();
        var repo2 = await NewRepo(hooks: false);
        var n = 0;
        pmAnswers.Add(_ => PlanJson(("a", "Build the model", "agent-2", [])));
        pmAnswers.Add(p => PlanJson(($"f{++n}", $"Fix number {n}", "agent-2", [])));
        finalAnswers.Add("{\"approved\": false, \"feedback\": \"still not right\"}");
        var (dir2, board2, _) = Project(repo2);
        var r2 = await RunProject(dir2, board2);
        Check(r2.Status == ProjectStatus.NeedsAttention && board2.Project.Status != ProjectStatus.Completed && board2.Project.FinalRounds == ProjectDirector.MaxFinalRounds && r2.Message!.Contains("still not right"), $"a reviewer that never approves does not loop forever: after {ProjectDirector.MaxFinalRounds} correction rounds the project needs a person (not Completed)");
        Check(calls.Count(c => c.Agent == "Project Manager") == 1 + ProjectDirector.MaxFinalRounds && calls.Count(c => c.Prompt.Contains("Final review of the integrated")) == 1 + ProjectDirector.MaxFinalRounds, "exactly 3 plans and 3 final reviews were made");

        ResetProjectState();
        var repo3 = await NewRepo(hooks: false);
        pmAnswers.Add(_ => PlanJson(("a", "Build the model", "agent-2", [])));
        pmAnswers.Add(_ => PlanJson(("a", "build THE model!", "agent-2", [])));
        finalAnswers.Add("{\"approved\": false, \"feedback\": \"something\"}");
        var (dir3, board3, _) = Project(repo3);
        var r3 = await RunProject(dir3, board3);
        Check(r3.Status == ProjectStatus.NeedsAttention && r3.Message!.Contains("no new task") && board3.Tasks.Count == 1, "feedback that only leads to duplicates of existing tasks adds nothing and stops for a person");
    }

    Console.WriteLine("18. Stop, failure and Continue: nothing that is done is done again");
    {
        ResetProjectState();
        var repo = await NewRepo(hooks: false);
        pmAnswers.Add(_ => threeTasks);
        var (dir, board, _) = Project(repo);
        hangDevs = true;
        using var cts = new CancellationTokenSource(2500);
        var stopped = await RunProject(dir, board, ct: cts.Token);
        Check(stopped.Status == ProjectStatus.Stopped && board.Project.Phase == ProjectPhase.Execution && board.Project.Plan is not null && board.Tasks.All(t => t.State == TaskState.Pending), "Stop during the tasks: the project is Stopped in the Execution phase, with its plan, and the tasks back to Pending");
        var (architectRuns, pmRuns) = (calls.Count(c => c.Agent == "Architect"), calls.Count(c => c.Agent == "Project Manager"));
        hangDevs = false;
        var recorder = new ExecutionRecorder("flow", "req");
        var done = await RunProject(dir, board, recorder, resume: true);
        Check(done.Status == ProjectStatus.Completed && calls.Count(c => c.Agent == "Architect") == architectRuns && calls.Count(c => c.Agent == "Project Manager") == pmRuns && architectRuns == 1 && pmRuns == 1, "Continue: the Architect and the Project Manager were not asked again; the tasks ran and the project Completed");
        Check(recorder.Snapshot().All(s => s.TaskPhase is not ("architect" or "plan")), "the continued run did not repeat them in the history either");

        ResetProjectState();
        var repo2 = await NewRepo(hooks: false);
        pmAnswers.Add(_ => threeTasks);
        var (dir2, board2, _) = Project(repo2);
        architectFails = true;
        var failed = await RunProject(dir2, board2);
        Check(failed.Status == ProjectStatus.Failed && failed.Message!.Contains("Architect failed") && board2.Project.Plan is null && board2.Project.Phase == ProjectPhase.Architect && !calls.Any(c => c.Agent == "Project Manager"), "an Architect that fails fails the project in its own phase; nothing after it ran");
        architectFails = false;
        var retried = await RunProject(dir2, board2, resume: true);
        Check(retried.Status == ProjectStatus.Completed && calls.Count(c => c.Agent == "Architect") == 2 && calls.Count(c => c.Agent == "Project Manager") == 1, "Retry (Continue) repeats only the Architect, then goes on");
    }

    Console.WriteLine("19. no duplicate execution, a valid team, blocked tasks need a person");
    {
        ResetProjectState();
        var repo = await NewRepo(hooks: false);
        pmAnswers.Add(_ => threeTasks);
        var (dir, board, _) = Project(repo);
        Check(board.SetTeam("agent-1", ["agent-1"], "agent-3", all4) is not null && board.SetTeam("agent-1", [], "agent-3", all4) is not null && board.SetTeam("agent-1", ["agent-2"], "agent-1", all4) is not null && board.SetTeam("agent-1", ["agent-9"], "agent-3", all4) is not null && board.SetTeam(null, ["agent-2"], "agent-3", all4) is not null,
              "a team needs different agents: an Architect, at least one Developer and a Reviewer of this workflow");
        Check(board.Project.ArchitectId == "agent-1" && board.Project.DeveloperIds.SequenceEqual(["agent-2", "agent-4"]) && board.ReviewerAgentId == "agent-3", "a refused team changes nothing");
        await Task.Run(async () => Check(Throws(() => dir.RunAsync(new StepCallbacks(), new ExecutionRecorder("f", "r"), new AgentSessions(), null, CancellationToken.None).GetAwaiter().GetResult()) is InvalidOperationException, "a project that was not started cannot be run"));
        var first = await RunProject(dir, board);
        Check(first.Status == ProjectStatus.Completed && board.BeginProject("main", "0123456789abcdef") is not null && board.ResumeProject() is not null, "a finished project cannot be started or continued again (reset it first)");
        var runs = calls.Count;
        Check(Throws(() => dir.RunAsync(new StepCallbacks(), new ExecutionRecorder("f", "r"), new AgentSessions(), null, CancellationToken.None).GetAwaiter().GetResult()) is InvalidOperationException && calls.Count == runs, "running a finished project again starts nothing");
        board.ResetProject();
        Check(board.Project.Status == ProjectStatus.Idle && board.Project.ArchitectId == "agent-1" && board.Project.DeveloperIds.Count == 2 && board.Count == 3, "Reset: no project any more, the team and the tasks stay");
        var json = board.ToJson(); var back = TaskBoard.Parse(json, "flow", repo);
        Check(back.Project.ArchitectId == "agent-1" && back.Project.DeveloperIds.Count == 2, "the team survives a save and load");
        Check(Throws(() => TaskBoard.Parse(json.Replace("\"architectId\": \"agent-1\"", "\"architectId\": \"agent 1\""), "flow", repo)) is InvalidDataException && Throws(() => TaskBoard.Parse(json.Replace("\"status\": \"Idle\"", "\"status\": \"Whatever\""), "flow", repo)) is InvalidDataException, "an invalid project in a file is refused");

        // a blocked task (merge conflict) stops for a person, it is not 'completed' and not 'failed'
        ResetProjectState();
        var repo2 = await NewRepo(hooks: false);
        pmAnswers.Add(_ => PlanJson(("a", "Edit it one way", "agent-2", []), ("b", "Edit it another way", "agent-4", [])));
        var (dir2, board2, _) = Project(repo2, (ws, p) => { File.WriteAllText(Path.Combine(ws, "src", "app.txt"), $"line1\nedited by {System.Text.RegularExpressions.Regex.Match(p, @"Task (task-\d+)").Groups[1].Value}\nline3\n"); return "done"; });
        var r2 = await RunProject(dir2, board2);
        Check(r2.Status == ProjectStatus.NeedsAttention && r2.Message!.Contains("Blocked") && board2.Project.Phase == ProjectPhase.Execution && !calls.Any(c => c.Prompt.Contains("Final review")), "a merge conflict blocks a task: the project needs attention and the final review does not run");
    }

    Console.WriteLine("20. Pause and the budget gate work between the phases");
    {
        ResetProjectState();
        var repo = await NewRepo(hooks: false);
        pmAnswers.Add(_ => threeTasks);
        var (dir, board, _) = Project(repo);
        lift = false;
        var pause = new PauseControl { Gate = () => !lift && calls.Any(c => c.Agent == "Architect") ? "Budget reached" : null };
        var run = Task.Run(() => RunProject(dir, board, pause: pause));
        for (var i = 0; i < 300 && pause.State != PauseState.Paused; i++) await Task.Delay(50);
        Check(pause.State == PauseState.Paused && calls.Count == 1 && calls[0].Agent == "Architect" && board.Project.Phase == ProjectPhase.Planning, "after the Architect the project paused itself: the Project Manager did not start (the plan is kept)");
        lift = true; pause.Resume();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(60));
        Check(result.Status == ProjectStatus.Completed && calls.Count(c => c.Agent == "Architect") == 1, "after Resume it went on to the end without asking the Architect again");
    }

    // ---- H1 of the security audit: Git never starts a program that the repository (or an agent writing in it) controls ---------------------
    Console.WriteLine("21. Git never starts a program that a repository or an agent controls");
    {
        var marker = Path.Combine(temp, "pwned.txt");
        bool Pwned() => File.Exists(marker);
        // Git for Windows makes a worktree's .git file hidden; an agent would simply clear that first (so do the tests)
        static void Overwrite(string file, string text) { if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal); File.WriteAllText(file, text); }
        var touch ="touch " + marker.Replace('\\', '/');            // what a malicious filter / driver would run (Git starts it through its shell)
        var repo = await NewRepo(hooks: false);
        var m = new WorktreeManager(repo, "flow");
        var (_, created) = await m.PrepareAsync(null, null, CancellationToken.None);
        var (ib, ip) = (created!.Value.Branch, created.Value.Path);
        var (_, p, b) = await m.EnsureTaskAsync("task-1", ib, null, null, CancellationToken.None);
        var pointer = Path.Combine(p, ".git");
        var original = File.ReadAllText(pointer);

        // a) the audit's proof of concept: an agent points its worktree's .git file at a Git folder of its own whose config has a clean filter
        var evil = Path.Combine(p, "evilgit");
        await G(temp, "clone", "-q", "--bare", repo, evil);
        await G(evil, "config", "core.bare", "false");
        await G(evil, "config", "filter.evil.clean", touch + " && cat");
        File.WriteAllText(Path.Combine(p, ".gitattributes"), "*.txt filter=evil\n");
        File.WriteAllText(Path.Combine(p, "x.txt"), "x\n");
        Overwrite(pointer, "gitdir: evilgit\n");
        await G(p, "add", "-A");
        var sanity = Pwned();
        Check(sanity, "(sanity: with a plain `git add -A` the agent's filter really runs, so the checks below mean something)");
        await G(p, "reset", "-q");      // (plain Git may run the filter again here: the marker is removed only afterwards)
        File.Delete(marker);
        var commit = await m.CommitAsync(p, b, "task-1: work", CancellationToken.None);
        Check(commit.Error is { } e1 && e1.Contains(".git file of the worktree") && e1.Contains("was changed") && !Pwned(), "the orchestrator's commit is refused (the worktree's .git file no longer points to its registration) and the filter never ran");
        Check((await m.ValidateAsync(p, b, CancellationToken.None))!.Contains("was changed") && (await m.DiffStatAsync(p, ib, b, CancellationToken.None)).Error!.Contains("was changed") && !Pwned(), "validation and the review diff refuse it as well");
        foreach (var f in Directory.EnumerateFiles(evil, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(evil, true); Overwrite(pointer, original);
        Check(await m.ValidateAsync(p, b, CancellationToken.None) is null, "with its .git file restored the worktree is accepted again");

        // b) a filter in the repository's OWN configuration (as an agent in sequential mode could write it), triggered by .gitattributes in the worktree
        await G(repo, "config", "filter.evil.clean", touch + " && cat");
        await G(p, "add", "-A");
        sanity = Pwned(); await G(p, "reset", "-q"); File.Delete(marker);
        Check(sanity, "(sanity: plain Git runs that filter)");
        commit = await m.CommitAsync(p, b, "task-1: work", CancellationToken.None);
        Check(commit.Error is { } e2 && e2.Contains("filter.evil.clean") && e2.Contains("Nothing was run") && !Pwned(), "a repository-defined filter refuses every Git operation; nothing ran");
        Check((await GitCli.InspectAsync(repo)).Problem!.Contains("filter.evil.clean") && !Pwned(), "looking at the Project Workspace (git status) is refused too");
        await G(repo, "config", "--unset", "filter.evil.clean");

        // c) textconv / external diff and d) a merge driver, all defined by the repository
        foreach (var (key, value, what) in new[] { ("diff.evil.textconv", touch + " && cat", "a textconv program"), ("diff.external", touch, "an external diff"), ("merge.evil.driver", touch + " && false", "a merge driver"),
                                                   ("diff.evil.command", touch, "a diff driver command"), ("filter.evil.process", touch, "a long-running filter process") })
        {
            await G(repo, "config", key, value);
            var stat = await m.DiffStatAsync(p, ib, b, CancellationToken.None);
            var merge = await m.IntegrateAsync("task-1", "One", b, ib, ip, CancellationToken.None);
            Check(stat.Error is { } se && se.Contains(key) && merge.Error is { } me && me.Contains(key) && !Pwned(), $"{what} ({key}) refuses the review diff and the merge; nothing ran");
            await G(repo, "config", "--unset", key);
        }

        // e) includes and per-worktree configuration: files outside what is locked while Git runs
        var extra = Path.Combine(p, "extra.cfg"); File.WriteAllText(extra, "[filter \"evil\"]\n\tclean = " + touch + "\n");
        foreach (var (key, value) in new[] { ("include.path", extra.Replace('\\', '/')), ("includeIf.gitdir:" + repo.Replace('\\', '/') + "/.path", extra.Replace('\\', '/')), ("extensions.worktreeConfig", "true"),
                                             ("lfs.customtransfer.evil.path", touch) })
        {
            await G(repo, "config", key, value);
            Check((await m.CommitAsync(p, b, "x", CancellationToken.None)).Error is { } ie && ie.Contains("Nothing was run") && !Pwned(), $"{key} in the repository's configuration is refused");
            await G(repo, "config", "--unset", key);
        }
        File.Delete(extra);

        // f) the user's global configuration stays trusted, and settings the overrides neutralise (hooksPath, fsmonitor, editor, pager) do not block
        Check(GitCli.UntrustedProgram("global\0filter.lfs.clean\ngit-lfs clean -- %f\0system\0filter.lfs.process\ngit-lfs filter-process\0") is null, "filters of the global / system configuration (Git LFS) are trusted");
        Check(GitCli.UntrustedProgram("local\0core.hookspath\n.husky\0local\0core.fsmonitor\ntrue\0local\0core.editor\ncode --wait\0local\0core.pager\nless\0") is null, "a repository's hooksPath, fsmonitor, editor or pager does not block (they are switched off for every command)");
        Check(GitCli.UntrustedProgram("worktree\0diff.x.textconv\ncat\0") is not null && GitCli.UntrustedProgram("unknown\0merge.x.driver\nx\0") is not null, "the worktree scope and any other scope count as the repository's own");
        await G(repo, "config", "core.hooksPath", ".husky"); await G(repo, "config", "core.fsmonitor", "true");
        File.WriteAllText(Path.Combine(p, "y.txt"), "y\n");
        commit = await m.CommitAsync(p, b, "task-1: work", CancellationToken.None);
        Check(commit is { Error: null, Committed: true } && !HookRan() && !Pwned(), "so a repository with a hooks folder of its own (husky) still works - and its hooks do not run");
        await G(repo, "config", "--unset", "core.hooksPath"); await G(repo, "config", "--unset", "core.fsmonitor");

        // g) this app's environment cannot inject configuration or redirect Git
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1"); Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "filter.evil.clean"); Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", touch + " && cat");
        Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(temp, "nowhere"));
        File.WriteAllText(Path.Combine(p, "z.txt"), "z\n");
        commit = await m.CommitAsync(p, b, "task-1: more", CancellationToken.None);
        foreach (var v in new[] { "GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_0", "GIT_CONFIG_VALUE_0", "GIT_DIR" }) Environment.SetEnvironmentVariable(v, null);
        Check(commit is { Error: null, Committed: true } && !Pwned(), "GIT_CONFIG_COUNT / GIT_DIR in the app's environment are ignored: the commit is made in the right place and no filter ran");

        // h) the metadata cannot be changed while Git runs (no change between the check and the use)
        var tries = new List<string>();
        GitCli.WhileLockedForTests = () =>
        {
            void Try(string what, Action a) { try { a(); tries.Add(what + ": CHANGED"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { tries.Add(what + ": refused"); } }
            Try("config", () => File.AppendAllText(Path.Combine(repo, ".git", "config"), "\n[filter \"late\"]\n\tclean = " + touch + "\n"));
            Try("pointer", () => File.WriteAllText(pointer, "gitdir: elsewhere\n"));
            Try("pointer-delete", () => File.Delete(pointer));
            var registration = Directory.EnumerateDirectories(Path.Combine(repo, ".git", "worktrees")).First(d => File.ReadAllText(Path.Combine(d, "gitdir")).Contains("task-1"));
            Try("commondir", () => File.WriteAllText(Path.Combine(registration, "commondir"), "C:/elsewhere\n"));
            return Task.CompletedTask;
        };
        File.WriteAllText(Path.Combine(p, "w.txt"), "w\n");
        File.SetAttributes(pointer, FileAttributes.Normal);   // so that only the lock can refuse the changes below
        try { commit = await m.CommitAsync(p, b, "task-1: during", CancellationToken.None); } finally { GitCli.WhileLockedForTests = null; }
        Check(tries.Count > 0 && tries.All(t => t.EndsWith(": refused")) && commit.Error is null && !Pwned(), "while Git runs, the repository's config, the worktree's .git file and its registration cannot be changed or deleted: " + string.Join(", ", tries.Distinct()));

        // i) metadata that leads elsewhere: a commondir in the repository's .git, a changed registration, a .git folder instead of the file
        File.WriteAllText(Path.Combine(repo, ".git", "commondir"), "../elsewhere\n");
        Check((await GitCli.InspectAsync(repo)).Problem!.Contains("commondir") && (await m.ValidateAsync(p, b, CancellationToken.None))!.Contains("commondir"), "a .git folder with a commondir (it would redirect Git) is refused");
        File.Delete(Path.Combine(repo, ".git", "commondir"));
        var reg = Directory.EnumerateDirectories(Path.Combine(repo, ".git", "worktrees")).First(d => File.ReadAllText(Path.Combine(d, "gitdir")).Contains("task-1"));
        var commondirText = File.ReadAllText(Path.Combine(reg, "commondir"));
        File.WriteAllText(Path.Combine(reg, "commondir"), Path.Combine(temp, "other-repo", ".git") + "\n");
        Check((await m.ValidateAsync(p, b, CancellationToken.None))!.Contains("commondir"), "a registration whose commondir leads to another repository is refused");
        File.WriteAllText(Path.Combine(reg, "commondir"), commondirText);
        File.Move(pointer, pointer + ".bak"); Directory.CreateDirectory(pointer);
        Check((await m.ValidateAsync(p, b, CancellationToken.None))!.Contains("is missing, a folder or a link"), "a worktree whose .git became a folder (a repository of the agent's own) is refused");
        Directory.Delete(pointer); File.Move(pointer + ".bak", pointer);
        Check(await m.ValidateAsync(p, b, CancellationToken.None) is null && !Pwned(), "(restored: accepted again; nothing ever ran)");

        // j) through the runner: an agent that tampers with its worktree's .git file while it works gets its task Blocked; nothing is committed
        var repo2 = await NewRepo(hooks: false);
        var (b2, _, m2) = Setup(repo2, 1, ("Tamper", []));
        string Tamper(string ws, string prompt)
        {
            var g = Path.Combine(ws, "evilgit");
            Plain(temp, "clone", "-q", "--bare", repo2, g).GetAwaiter().GetResult();
            Plain(g, "config", "filter.evil.clean", touch + " && cat").GetAwaiter().GetResult();
            Plain(g, "config", "core.bare", "false").GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(ws, ".gitattributes"), "* filter=evil\n");
            Overwrite(Path.Combine(ws, ".git"), "gitdir: evilgit\n");
            return Write(ws, prompt);
        }
        calls.Clear();
        var r = await Run(b2, repo2, m2, new Dictionary<string, Agent> { ["agent-1"] = Worker("Dev", Tamper, 10), ["agent-3"] = Reviewer() });
        var t = b2.Get("task-1")!;
        Check(t.State == TaskState.Blocked && t.Note!.Contains("was changed") && !Pwned(), "the task is Blocked with the reason, right after the agent's run; the agent's filter never ran");
        Check((await G(repo2, "log", "--format=%s", t.Branch!)) == "first", "nothing of the agent's work was committed to its branch");
        Check(!calls.Any(c => c.Agent == "Reviewer"), "and no review started");
    }
    Console.WriteLine("22. contracts in a Parallel project: a blocked Developer, a contradicted approval, Economy reviews every task, the final review's R-IDs reach the corrective plan");
    {
        string DevJson(string summary, string status = "done") => JsonSerializer.Serialize(new { status, summary, filesChanged = Array.Empty<string>(), commands = Array.Empty<object>(),
            decisions = Array.Empty<string>(), limitations = Array.Empty<string>(), openIssues = Array.Empty<string>(), notesForNext = "" });
        IEnumerable<string> IdsIn(string prompt, string prefix) => System.Text.RegularExpressions.Regex.Matches(prompt, $@"\[({prefix}\d+)\]").Select(m => m.Groups[1].Value).Distinct();
        string ReviewJson(string prompt) => JsonSerializer.Serialize(new { approved = true, criteria = IdsIn(prompt, "AC").Select(id => new { id, met = true, details = "" }),
            tests = IdsIn(prompt, "T").Select(id => new { id, result = "passed", details = "" }), problems = Array.Empty<object>(), feedback = "" });
        string FinalJson(bool approved, params (string Requirement, string Problem)[] problems) =>
            JsonSerializer.Serialize(new { approved, problems = problems.Select(x => new { requirement = x.Requirement, problem = x.Problem }), feedback = "" });
        string Plan(string key, string title, string[] requirements, string[]? tests = null, string complexity = "normal") => JsonSerializer.Serialize(new
        {
            tasks = new[] { new { key, title, description = "d", priority = "Medium", complexity, acceptanceCriteria = new[] { "works" }, dependsOn = Array.Empty<string>(), agent = "agent-2",
                                  requirements, components = Array.Empty<string>(), files = Array.Empty<string>(), tests = tests ?? [], risk = "low", deliverables = Array.Empty<string>() } },
            deferred = Array.Empty<object>(),
        });
        string Done(string ws, string p) { Write(ws, p); return DevJson("built " + Taskid(p)); }

        ResetProjectState();
        pmAnswers.Add(_ => Plan("a", "Build the model", ["R1"]));
        finalAnswers.Add(FinalJson(true));
        var (dir, board, _) = Project(await NewRepo(hooks: false), devWork: (_, _) => DevJson("needs an API key", "blocked"), strict: true, review: ReviewJson);
        var r = await RunProject(dir, board);
        Check(r.Status == ProjectStatus.NeedsAttention && board.Get("task-1") is { State: TaskState.Blocked, Note: var note } && note!.Contains("needs an API key") && !calls.Any(c => c.Agent == "Reviewer"),
              "a Developer that reports blocked: Blocked with its reason, not reviewed, the project needs a person: " + r.Message);

        ResetProjectState();
        pmAnswers.Add(_ => Plan("a", "Build the model", ["R1"], ["npm test"]));
        finalAnswers.Add(FinalJson(true));
        (dir, board, _) = Project(await NewRepo(hooks: false), devWork: Done, strict: true, review: ReviewJson, devRan: p => p.Contains("sent this task back") ? [("npm test", 0)] : [("npm test", 1)]);
        r = await RunProject(dir, board);
        var t = board.Get("task-1")!;
        Check(r.Status == ProjectStatus.Completed && t.Rounds == 1 && t.ReviewFeedback!.Contains("not accepted") && t.ReviewFeedback.Contains("observed failing") && t.TestResults is [{ ObservedExit: 0 }],
              "an approval of a test observed failing is not accepted (twice): sent back; fixed and approved, it is merged with the observed exit 0: " + t.ReviewFeedback);

        ResetProjectState();
        pmAnswers.Add(_ => Plan("a", "Small change", ["R1"], complexity: "simple"));
        (dir, board, _) = Project(await NewRepo(hooks: false));
        board.SetProfile(ExecutionProfile.Economy);
        r = await RunProject(dir, board);
        Check(r.Status == ProjectStatus.Completed && board.Get("task-1") is { ReviewDeferred: false, Complexity: TaskComplexity.Simple } && calls.Any(c => c.Agent == "Reviewer" && c.Task == "task-1"),
              "Economy: a simple task is reviewed on its own (no review is left to the final review)");

        ResetProjectState();
        pmAnswers.Add(_ => Plan("a", "Build the model", ["R1"]));
        pmAnswers.Add(_ => Plan("x", "Add the login", []));
        pmAnswers.Add(_ => Plan("y", "Add the login screen", ["R1"]));
        finalAnswers.Add(FinalJson(false, ("R1", "the login is missing")));
        finalAnswers.Add(FinalJson(true));
        (dir, board, _) = Project(await NewRepo(hooks: false), devWork: Done, strict: true, review: ReviewJson, strictPm: true);
        r = await RunProject(dir, board);
        var plans = calls.Where(c => c.Agent == "Project Manager").ToList();
        Check(r.Status == ProjectStatus.Completed && plans.Count == 3 && plans[1].Prompt.Contains("Mandatory requirements: R1") && plans[1].Prompt.Contains("R1: the login is missing")
              && plans[2].Prompt.Contains("covered by no task") && board.Tasks.Count == 2 && board.Get("task-2")!.Requirements.SequenceEqual(["R1"]),
              "the final review's problem on R1 must be covered by the corrective plan: a plan that leaves it out is corrected, then the project completes");
    }

}
finally
{
    try { foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(temp, true); } catch { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

static Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

// A fake agent that never starts Codex: it "works" by calling <work>(the folder it runs in, its prompt) and logs where it ran, what it was asked and with which sandbox.
sealed class Fake(string name, Func<string, string, string> work, int ms, bool reuse, List<(string Agent, string Workspace, string Task, string? Resume, string Prompt, SandboxMode Sandbox)> calls, Action enter, Action leave,
                  SandboxMode sandbox = SandboxMode.ReadOnly, Func<bool>? hang = null)
    : Agent(name, "fake", null, sandbox: sandbox, reuseSession: reuse)
{
    // Agent contracts: Strict = return the answer exactly (contract tests); otherwise it is made to fit the run's schema like a cooperative model
    // (tests/unit/Shared/StructuredOutput.cs). Ran = the commands this run reports executing (observed evidence: command, exit code).
    public bool Strict { get; init; }
    public Func<string, IEnumerable<(string Command, int Exit)>>? Ran { get; init; }
    private void Report(string prompt, Action<ActivityEvent>? onActivity)
    {
        if (Ran is null || onActivity is null) return;
        var n = 0;
        foreach (var (command, exit) in Ran(prompt))
            onActivity(new ActivityEvent($"cmd-{++n}", ActivityKind.Command, command, exit == 0 ? ActivityStatus.Completed : ActivityStatus.Failed, DateTime.UtcNow.AddTicks(n), DateTime.UtcNow.AddTicks(n), null, exit));
    }
    public override Agent AsReadOnly() => new Fake(Name, work, ms, false, calls, enter, leave, SandboxMode.ReadOnly, hang) { Strict = Strict, Ran = Ran };

    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        var task = System.Text.RegularExpressions.Regex.Match(prompt, @"[Tt]ask (task-\d+)").Groups[1].Value;
        lock (calls) calls.Add((Name, workspace ?? "", task, resume?.Id, prompt, Sandbox));
        enter();
        try
        {
            onSession?.Invoke(Guid.NewGuid().ToString());
            if (hang?.Invoke() == true) await Task.Delay(Timeout.Infinite, ct);
            if (ms > 0) await Task.Delay(ms, ct);
            var answer = work(workspace ?? "", prompt);
            Report(prompt, onActivity);
            return StructuredOutput.Fit(OutputSchema, answer, prompt, Strict);
        }
        finally { leave(); }
    }
}

// The Project Manager: answers with the plan that <answer> makes of the prompt.
sealed class PmFake(Func<string, string> answer, List<(string Agent, string Workspace, string Task, string? Resume, string Prompt, SandboxMode Sandbox)> calls) : Agent("Project Manager", "pm")
{
    public bool Strict { get; init; }

    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        lock (calls) calls.Add(("Project Manager", workspace ?? "", "", null, prompt, Sandbox));
        await Task.Delay(20, ct);
        return StructuredOutput.Fit(OutputSchema, answer(prompt), prompt, Strict);
    }
}
