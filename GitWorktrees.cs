using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Git worktree isolation for the tasks of a Task Board (optional; see TaskRunner.RunAsync). When it is on, every task works in a worktree of
// its own, on a branch of its own, so up to three independent tasks can run at once without touching each other's files. Approved work is
// merged, one task at a time, into a dedicated INTEGRATION branch (which has its own worktree); a task is Completed only after that merge
// succeeded. What this code will never do:
//   - merge into, check out, reset or otherwise change the branch or the working tree of the Project Workspace (it only reads it, and adds
//     the aio/... branches and the worktrees, which live in a folder next to the workspace) - EXCEPT the one merge a person approves
//     explicitly at the end of an autonomous project (MergeIntoUserBranchAsync), which refuses unless the workspace is clean and on the right branch,
//   - push, fetch or talk to any remote,
//   - delete a branch, or remove / reset / clean / force anything that has uncommitted work (a worktree is only ever removed by the plain
//     `git worktree remove`, which refuses when there is anything uncommitted, and only when the user asks),
//   - run a Git hook: every Git command of the orchestrator is started with core.hooksPath pointing at an empty folder of this app.
// A worktree is checked again before every agent run (it must still be the registered worktree of this repository, on its own branch, a plain
// local folder passing every Project Workspace rule). A merge conflict blocks the task and keeps its worktree and branch exactly as they are.

public sealed record GitResult(int Code, string Out, string Err)
{
    public bool Ok => Code == 0;
    public string Message => string.IsNullOrWhiteSpace(Err) ? Out.Trim() : Err.Trim();
}

// The result of looking at the Project Workspace as a Git repository.
public sealed record GitInfo(bool Available, bool IsRepo, string? Branch, string? Head, int Uncommitted, string? Problem)
{
    public bool Usable => Problem is null;
}

public static class GitCli
{
    private static readonly SemaphoreSlim Gate = new(1, 1);   // Git is asked one question at a time: worktree, branch and merge operations never race on the repository's locks

    // An empty folder of this app: every Git command is started with core.hooksPath pointing here, so no hook of the repository (or of the
    // user's global configuration) is ever run by an orchestrator-managed Git operation.
    public static string NoHooksFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "git-no-hooks");

    private static readonly string[] Safety =
    [
        "-c", "core.fsmonitor=false", "-c", "core.quotepath=false", "-c", "commit.gpgsign=false", "-c", "merge.autoEdit=no",
        "-c", "user.name=AI Orchestrator", "-c", "user.email=orchestrator@localhost", "-c", "core.editor=true",
    ];

    public static async Task<GitResult> RunAsync(string cwd, IEnumerable<string> args, CancellationToken ct = default, int timeoutMs = 120_000)
    {
        Directory.CreateDirectory(NoHooksFolder);
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd };
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = CodexProcess.Utf8;
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.hooksPath=" + NoHooksFolder);   // no hook of any kind is ever run
        foreach (var a in Safety) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        // nothing from the environment may redirect Git to another repository, index or editor, or make it wait for a person
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_COMMON_DIR", "GIT_NAMESPACE", "GIT_CONFIG", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM" })
            psi.Environment.Remove(name);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["GIT_MERGE_AUTOEDIT"] = "no";
        psi.Environment["LC_ALL"] = "C";

        await Gate.WaitAsync(ct);
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("git did not start.");
            using var stopper = ct.Register(() => CodexProcess.KillTree(p));
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(timeoutMs);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { CodexProcess.KillTree(p); return new GitResult(-2, "", "git took too long and was stopped."); }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            return new GitResult(p.ExitCode, await stdout, await stderr);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new GitResult(-1, "", "Git was not found: install Git for Windows and make sure `git` is on the PATH.");
        }
        finally
        {
            Gate.Release();
        }
    }

    public static Task<GitResult> RunAsync(string cwd, CancellationToken ct, params string[] args) => RunAsync(cwd, args, ct);

    // What the Project Workspace is as a Git repository (read-only questions).
    public static async Task<GitInfo> InspectAsync(string workspace, CancellationToken ct = default)
    {
        var folder = ProjectWorkspace.Normalize(workspace);
        var version = await RunAsync(folder, ct, "--version");
        if (!version.Ok) return new GitInfo(false, false, null, null, 0, version.Message);
        var top = await RunAsync(folder, ct, "rev-parse", "--show-toplevel");
        if (!top.Ok) return new GitInfo(true, false, null, null, 0, "The Project Workspace is not a Git repository (git init it first).");
        if (!SamePath(top.Out.Trim(), folder)) return new GitInfo(true, false, null, null, 0, $"The Project Workspace must be the root folder of the repository: the root is {top.Out.Trim()}.");
        var head = await RunAsync(folder, ct, "rev-parse", "--verify", "HEAD");
        if (!head.Ok) return new GitInfo(true, true, null, null, 0, "The repository has no commit yet: make a first commit.");
        var branch = await RunAsync(folder, ct, "symbolic-ref", "--short", "-q", "HEAD");
        var status = await RunAsync(folder, ct, "status", "--porcelain");
        return new GitInfo(true, true, branch.Ok ? branch.Out.Trim() : null, head.Out.Trim(), status.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, null);
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a.Trim()).TrimEnd('\\', '/'), Path.GetFullPath(b.Trim()).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

public sealed record IntegrationResult(bool Ok, string? Commit, IReadOnlyList<string> Conflicts, string? Error);

// The worktrees of ONE workflow in ONE Project Workspace (a Git repository). It holds no state: what exists is recorded on the Task Board, and every
// call checks the real state of the repository again.
public sealed class WorktreeManager
{
    public string Workspace { get; }
    public string Workflow { get; }
    public string Slug { get; }

    public WorktreeManager(string workspace, string workflow)
    {
        Workspace = ProjectWorkspace.Normalize(workspace);
        Workflow = workflow;
        var words = Regex.Replace(workflow.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (words.Length > 24) words = words[..24].Trim('-');
        Slug = (words.Length == 0 ? "wf" : words) + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workflow)))[..6].ToLowerInvariant();
    }

    // The worktrees live next to the workspace, never inside it and never in this app's own data: <workspace>.aio-worktrees\<workflow>\task-N
    public string Root => $"{Workspace}.aio-worktrees\\{Slug}";
    public string IntegrationBranch => $"aio/{Slug}/integration";
    public string IntegrationPath => $"{Root}\\integration";
    public string TaskBranch(string taskId) => $"aio/{Slug}/{taskId}";
    public string TaskPath(string taskId) => $"{Root}\\{taskId}";

    private static readonly Regex TaskIdPattern = new(@"\Atask-[1-9][0-9]{0,5}\z");

    // Why worktrees cannot be used, or null.
    public async Task<string?> CheckWorkspaceAsync(CancellationToken ct)
    {
        if (ProjectWorkspace.Check(Root) is { } rootProblem) return $"The worktree folder {Root} cannot be used: {rootProblem}";
        var info = await GitCli.InspectAsync(Workspace, ct);
        return info.Problem;
    }

    // Revalidates a worktree before it is used (every agent run, every merge): the same folder rules as a Project Workspace, and it must still be
    // a worktree of THIS repository, on the branch it was made for, without a merge in progress. Returns the problem, or null.
    public async Task<string?> ValidateAsync(string path, string branch, CancellationToken ct)
    {
        if (ProjectWorkspace.Validate(path) is { } folder) return $"The worktree {path}: {folder}";
        if (!path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase)) return $"The worktree {path} is not inside {Root}.";
        var top = await GitCli.RunAsync(path, ct, "rev-parse", "--show-toplevel");
        if (!top.Ok || !GitCli.SamePath(top.Out.Trim(), path)) return $"The folder {path} is not a Git worktree root any more.";
        var common = await GitCli.RunAsync(path, ct, "rev-parse", "--path-format=absolute", "--git-common-dir");
        if (!common.Ok || !GitCli.SamePath(common.Out.Trim(), Workspace + "\\.git")) return $"The worktree {path} does not belong to the repository of the Project Workspace.";
        var head = await GitCli.RunAsync(path, ct, "symbolic-ref", "--short", "-q", "HEAD");
        if (!head.Ok || head.Out.Trim() != branch) return $"The worktree {path} is not on its branch {branch} (it is on {(head.Ok ? head.Out.Trim() : "no branch")}).";
        var merging = await GitCli.RunAsync(path, ct, "rev-parse", "-q", "--verify", "MERGE_HEAD");
        if (merging.Ok) return $"A merge is in progress in {path}: finish or abort it first.";
        return null;
    }

    private async Task<bool> BranchExistsAsync(string branch, CancellationToken ct) =>
        (await GitCli.RunAsync(Workspace, ct, "show-ref", "--verify", "--quiet", "refs/heads/" + branch)).Ok;

    // The integration branch and its worktree: created from the current commit of the workspace the first time, checked again afterwards.
    // <recorded> = what the board remembers (null: nothing yet). Returns the problem, or the (new) integration info to record.
    public async Task<(string? Error, (string Branch, string Path, string BaseCommit, string? BaseBranch)? Created)> PrepareAsync(string? recordedBranch, string? recordedPath, CancellationToken ct)
    {
        if (await CheckWorkspaceAsync(ct) is { } problem) return (problem, null);
        if (recordedBranch is not null && recordedPath is not null)
        {
            if (recordedBranch != IntegrationBranch || !GitCli.SamePath(recordedPath, IntegrationPath)) return ("The recorded integration branch does not belong to this workflow and workspace.", null);
            return (await ValidateAsync(recordedPath, recordedBranch, ct), null);
        }
        if (await BranchExistsAsync(IntegrationBranch, ct)) return ($"The branch {IntegrationBranch} already exists but this board did not make it: rename or remove it yourself first (nothing is deleted automatically).", null);
        if (Directory.Exists(IntegrationPath)) return ($"The folder {IntegrationPath} already exists: nothing is overwritten.", null);
        var info = await GitCli.InspectAsync(Workspace, ct);
        Directory.CreateDirectory(Root);
        var add = await GitCli.RunAsync(Workspace, ct, "worktree", "add", "-b", IntegrationBranch, IntegrationPath, info.Head!);
        if (!add.Ok) return ($"Could not create the integration worktree: {add.Message}", null);
        return (await ValidateAsync(IntegrationPath, IntegrationBranch, ct), (IntegrationBranch, IntegrationPath, info.Head!, info.Branch));
    }

    // A worktree and a branch for one task, made from the CURRENT end of the integration branch (so a task starts with everything integrated so far,
    // which includes the tasks it depends on). Reuses the recorded one after checking it again.
    public async Task<(string? Error, string Path, string Branch)> EnsureTaskAsync(string taskId, string integrationBranch, string? recordedPath, string? recordedBranch, CancellationToken ct)
    {
        if (!TaskIdPattern.IsMatch(taskId)) return ("Invalid task id.", "", "");
        var (path, branch) = (TaskPath(taskId), TaskBranch(taskId));
        if (recordedPath is not null && recordedBranch is not null)
        {
            if (!GitCli.SamePath(recordedPath, path) || recordedBranch != branch) return ($"The recorded worktree of {taskId} does not belong to this workflow.", path, branch);
            return (await ValidateAsync(path, branch, ct), path, branch);
        }
        if (await BranchExistsAsync(branch, ct)) return ($"The branch {branch} already exists but this board did not make it: nothing is overwritten.", path, branch);
        if (Directory.Exists(path)) return ($"The folder {path} already exists: nothing is overwritten.", path, branch);
        var add = await GitCli.RunAsync(Workspace, ct, "worktree", "add", "-b", branch, path, integrationBranch);
        if (!add.Ok) return ($"Could not create the worktree of {taskId}: {add.Message}", path, branch);
        return (await ValidateAsync(path, branch, ct), path, branch);
    }

    private static string OneLine(string text) { var t = Regex.Replace(text, @"\s+", " ").Trim(); return t.Length <= 100 ? t : t[..100]; }

    // Commits whatever is in a task's worktree (the orchestrator does it: the agent does not need Git). Returns (error, committed, commit).
    public async Task<(string? Error, bool Committed, string? Commit)> CommitAsync(string path, string message, CancellationToken ct)
    {
        var add = await GitCli.RunAsync(path, ct, "add", "-A");
        if (!add.Ok) return ($"git add failed: {add.Message}", false, null);
        var status = await GitCli.RunAsync(path, ct, "status", "--porcelain");
        if (!status.Ok) return ($"git status failed: {status.Message}", false, null);
        var committed = status.Out.Trim().Length > 0;
        if (committed)
        {
            var commit = await GitCli.RunAsync(path, ct, "commit", "-m", OneLine(message));
            if (!commit.Ok) return ($"git commit failed: {commit.Message}", false, null);
        }
        var head = await GitCli.RunAsync(path, ct, "rev-parse", "HEAD");
        return (head.Ok ? null : head.Message, committed, head.Ok ? head.Out.Trim() : null);
    }

    // What the task changed compared with the integration branch (for the reviewer and the board): `git diff --stat`, cut.
    public async Task<string> DiffStatAsync(string path, string integrationBranch, string branch, CancellationToken ct)
    {
        var diff = await GitCli.RunAsync(path, ct, "diff", "--stat", $"{integrationBranch}...{branch}");
        var text = diff.Ok ? diff.Out.Trim() : "";
        return text.Length == 0 ? "(no file changed)" : text.Length <= 3000 ? text : text[..3000] + "\n… (cut)";
    }

    // Merges a task's branch into the integration branch, in the integration worktree (never in the Project Workspace). A conflict is aborted
    // cleanly: the integration worktree is left exactly as it was, and the task's branch and worktree are not touched.
    public async Task<IntegrationResult> IntegrateAsync(string taskId, string title, string taskBranch, string integrationBranch, string integrationPath, CancellationToken ct)
    {
        if (await ValidateAsync(integrationPath, integrationBranch, ct) is { } invalid) return new(false, null, [], invalid);
        var dirty = await GitCli.RunAsync(integrationPath, ct, "status", "--porcelain");
        if (!dirty.Ok || dirty.Out.Trim().Length > 0) return new(false, null, [], "The integration worktree has uncommitted changes: it is not touched.");
        var merge = await GitCli.RunAsync(integrationPath, ct, "merge", "--no-ff", "--no-edit", "-m", $"Integrate {taskId}: {OneLine(title)}", taskBranch);
        if (merge.Ok)
        {
            var head = await GitCli.RunAsync(integrationPath, ct, "rev-parse", "HEAD");
            return new(true, head.Out.Trim(), [], null);
        }
        var conflicts = (await GitCli.RunAsync(integrationPath, ct, "diff", "--name-only", "--diff-filter=U")).Out
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var abort = await GitCli.RunAsync(integrationPath, ct, "merge", "--abort");
        var after = await GitCli.RunAsync(integrationPath, ct, "status", "--porcelain");
        if (!abort.Ok || after.Out.Trim().Length > 0) return new(false, null, conflicts, $"The merge could not be aborted cleanly in {integrationPath}: {abort.Message}");
        return new(false, null, conflicts, conflicts.Count == 0 ? $"git merge failed: {merge.Message}" : null);
    }

    // ---- the user's own branch: only after an explicit approval (see ProjectDirector.ApproveAsync) ----------------------------------------------------

    // The conditions for merging into the user's branch; null = they hold. The workspace must be on <targetBranch>, with nothing uncommitted and no merge
    // in progress, and the integration worktree must be valid and fully committed.
    private async Task<string?> CheckUserBranchAsync(string integrationBranch, string integrationPath, string targetBranch, CancellationToken ct)
    {
        var info = await GitCli.InspectAsync(Workspace, ct);
        if (info.Problem is not null) return info.Problem;
        if (info.Branch != targetBranch) return $"The workspace is on {info.Branch ?? "a detached HEAD"}, but the project was made for {targetBranch}: switch back to {targetBranch} first (nothing was changed).";
        if (info.Uncommitted > 0) return $"The workspace has {info.Uncommitted} uncommitted file(s): commit or stash them first, so that nothing of yours is touched (nothing was changed).";
        if ((await GitCli.RunAsync(Workspace, ct, "rev-parse", "-q", "--verify", "MERGE_HEAD")).Ok) return "A merge is already in progress in the workspace: finish or abort it first.";
        if (!(await GitCli.RunAsync(Workspace, ct, "show-ref", "--verify", "--quiet", "refs/heads/" + integrationBranch)).Ok) return $"The integration branch {integrationBranch} does not exist.";
        if (await ValidateAsync(integrationPath, integrationBranch, ct) is { } invalid) return invalid;
        var dirty = await GitCli.RunAsync(integrationPath, ct, "status", "--porcelain");
        if (!dirty.Ok || dirty.Out.Trim().Length > 0) return "The integration worktree has uncommitted changes: they would not be part of the merge.";
        return null;
    }

    // What the approval would bring into the user's branch: the commits and the changed files (read-only).
    public async Task<(string? Error, string Summary)> PreviewIntoUserBranchAsync(string integrationBranch, string targetBranch, CancellationToken ct)
    {
        var info = await GitCli.InspectAsync(Workspace, ct);
        if (info.Problem is not null) return (info.Problem, "");
        var count = await GitCli.RunAsync(Workspace, ct, "rev-list", "--count", $"{targetBranch}..{integrationBranch}");
        var stat = await GitCli.RunAsync(Workspace, ct, "diff", "--stat", $"{targetBranch}...{integrationBranch}");
        if (!count.Ok || !stat.Ok) return ($"Could not compare {targetBranch} with {integrationBranch}: {(count.Ok ? stat.Message : count.Message)}", "");
        var text = stat.Out.Trim();
        return (null, $"{count.Out.Trim()} commit(s) from {integrationBranch} would be merged into {targetBranch}:\n{(text.Length == 0 ? "(no file changed)" : text.Length <= 3000 ? text : text[..3000] + "\n… (cut)")}");
    }

    // Merges the integration branch into the user's branch (a merge commit, no fast-forward). Never pushes. A conflict is aborted and the workspace is left as it was.
    public async Task<IntegrationResult> MergeIntoUserBranchAsync(string integrationBranch, string integrationPath, string targetBranch, string message, CancellationToken ct)
    {
        if (await CheckUserBranchAsync(integrationBranch, integrationPath, targetBranch, ct) is { } problem) return new(false, null, [], problem);
        var merge = await GitCli.RunAsync(Workspace, ct, "merge", "--no-ff", "--no-edit", "-m", OneLine(message), integrationBranch);
        if (merge.Ok)
        {
            var head = await GitCli.RunAsync(Workspace, ct, "rev-parse", "HEAD");
            return new(true, head.Out.Trim(), [], null);
        }
        var conflicts = (await GitCli.RunAsync(Workspace, ct, "diff", "--name-only", "--diff-filter=U")).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var abort = await GitCli.RunAsync(Workspace, ct, "merge", "--abort");
        var after = await GitCli.RunAsync(Workspace, ct, "status", "--porcelain");
        if (!abort.Ok || after.Out.Trim().Length > 0) return new(false, null, conflicts, $"The merge could not be aborted cleanly in the workspace: {abort.Message}");
        return new(false, null, conflicts, conflicts.Count == 0 ? $"git merge failed: {merge.Message}" : null);
    }

    // Removes the worktree of a finished task with the plain `git worktree remove`: Git refuses when anything is uncommitted. The branch stays.
    public async Task<string?> RemoveAsync(string path, string branch, CancellationToken ct)
    {
        if (await ValidateAsync(path, branch, ct) is { } invalid) return invalid;
        var remove = await GitCli.RunAsync(Workspace, ct, "worktree", "remove", path);
        return remove.Ok ? null : $"Not removed: {remove.Message}";
    }
}
