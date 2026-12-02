using Microsoft.AspNetCore.Components;

namespace AIOrchestrator.Components.Pages;

// Git worktree isolation of the Task Board (see GitWorktrees.cs and TaskRunner): the setting, what Git says about the Project Workspace, and the removal of
// the worktree of a finished task. Off by default: the tasks then run one at a time in the workspace itself, as before.
public partial class Home
{
    private GitInfo? taskGit;              // what Git says about the Project Workspace (null: not asked yet)
    private bool taskGitBusy;

    private async Task RefreshGitInfoAsync()
    {
        if (workspace is null || board is null || !board.UseWorktrees) { taskGit = null; return; }
        taskGitBusy = true;
        var folder = workspace;
        try
        {
            var info = await GitCli.InspectAsync(folder);
            if (folder == workspace) taskGit = info;   // the workspace may have changed meanwhile
        }
        catch (Exception ex)
        {
            taskGit = new GitInfo(false, false, null, null, 0, ex.Message);
        }
        finally
        {
            taskGitBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private void SetWorktrees(ChangeEventArgs e)
    {
        if (running || board is null) return;
        var on = e.Value is true;
        ApplyBoardChange(() => board.SetIsolation(on, board.ParallelTasks), () => on
            ? "Worktree isolation is on: every task gets its own Git branch and worktree; nothing is merged into the workspace's own branch."
            : "Worktree isolation is off: the tasks run one at a time in the Project Workspace.");
        taskGit = null;
        _ = RefreshGitInfoAsync();
    }

    private void SetParallel(ChangeEventArgs e)
    {
        if (running || board is null || !int.TryParse(e.Value?.ToString(), out var n)) return;
        ApplyBoardChange(() => board.SetIsolation(board.UseWorktrees, n), () => $"Up to {n} independent task(s) run at once.");
    }

    // The worktree folder of a Completed task, removed by the plain `git worktree remove` (it refuses when anything is uncommitted). The branch stays.
    private async Task RemoveWorktreeAsync(TaskItem t)
    {
        if (running || taskGitBusy || board is null || workspace is null || wfName is null || t is not { State: TaskState.Completed, Worktree: { } path, Branch: { } branch }) return;
        taskGitBusy = true;
        try
        {
            var error = await new WorktreeManager(workspace, wfName).RemoveAsync(path, branch, CancellationToken.None);
            if (error is not null) taskNotice = error;
            else ApplyBoardChange(() => { board.DetachWorktree(t.Id); return null; }, () => $"The worktree of {t.Id} was removed (its branch {branch} is kept).");
        }
        catch (Exception ex)
        {
            taskNotice = $"Could not remove the worktree: {ex.Message}";
        }
        finally
        {
            taskGitBusy = false;
        }
    }

    private string GitSummary() => taskGitBusy && taskGit is null ? "Asking Git…"
        : taskGit is null ? ""
        : taskGit.Problem is { } p ? p
        : $"Git repository on {taskGit.Branch ?? "a detached HEAD"} at {taskGit.Head![..8]}" + (taskGit.Uncommitted > 0 ? $" · {taskGit.Uncommitted} uncommitted file(s) in the workspace are NOT part of the worktrees (they start from the last commit)" : "");

    private static string Short(string? sha) => sha is null ? "" : sha[..Math.Min(8, sha.Length)];
    private static string FileStatus(string status) => status.FirstOrDefault() switch { 'A' => "added", 'M' => "changed", 'D' => "deleted", 'T' => "type changed", 'C' => "copied", 'R' => "renamed", _ => status };
}
