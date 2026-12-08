// Takes and restores the checkpoints of one project (Part 2, Phase 4). A checkpoint is the files, the board and the memory as they were right
// after a task was approved:
//   Waterfall (no worktrees)  the shadow Git repository (ShadowRepo) or, without git.exe, a file snapshot (FileSnapshots);
//   Parallel (worktrees)      the existing integration commit, only RECORDED (restoring the integration branch is not part of Phase 4).
// Taking one never throws and never changes the workspace. A failure is returned as text: the runner then stops BEFORE the next task (the task
// stays Completed, the board is saved, nothing is lost) and the next Continue tries again (EnsureAsync). There is also an "initial" checkpoint,
// taken before the first task runs, as the baseline a person can return to.
public sealed partial class CheckpointService(CheckpointStore store, TaskBoard board, string workspace, Func<string?> memoryJson)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string Workflow => board.Workflow;
    private string? Key => board.Workspace;

    public IReadOnlyList<Checkpoint> List() => store.List(Workflow, Key);

    private ShadowRepo Shadow() => new(workspace, store.ShadowFolder(Workflow, Key), store.FolderOf(Workflow), board.Project.CheckpointExcludes);
    private FileSnapshots Snapshots() => new(workspace, store.SnapshotsFolder(Workflow, Key), store.FolderOf(Workflow), board.Project.CheckpointExcludes);

    // Takes one checkpoint for a task that was just approved (integrationCommit: the merge commit of a Parallel run). Returns why not, or null.
    public async Task<string?> TakeAsync(TaskItem task, string? integrationCommit, CancellationToken ct)
    {
        // what the task really changed: the difference from the previous checkpoint, looked at before this one is taken
        if (!board.UseWorktrees)
            try
            {
                if (List().Count > 0 && await ChangesSinceLastAsync(ct) is (null, var all, _))
                    task.ActualFiles = [.. all.Select(f => f.Path).Where(f => f.Length <= 260).Take(200)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or OperationCanceledException) { }   // (then not known)
        return await CaptureAsync(task.Id, $"{task.Id}: {task.Title}", integrationCommit, null, ct);
    }

    // The state as it is now, belonging to no task (taken before an operation the person may want to undo). Returns why not, or null.
    public Task<string?> TakeNowAsync(string summary, CancellationToken ct) => CaptureAsync("", summary, null, null, ct);

    private static readonly System.Text.RegularExpressions.Regex SnapshotRef = new(@"^S\d{1,6}$");
    private static bool IsSnapshot(Checkpoint c) => SnapshotRef.IsMatch(c.Ref);

    // The baseline before the first task, and - after a failed checkpoint or a restart - the checkpoint a completed task still lacks. Returns why not, or null.
    public async Task<string?> EnsureAsync(CancellationToken ct)
    {
        try
        {
            var existing = store.List(Workflow, Key);
            var done = board.Tasks.Where(t => t.State == TaskState.Completed).OrderBy(t => t.CompletedAt ?? DateTime.MinValue).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
            if (existing.Count == 0)
            {
                // Parallel: the baseline is the integration branch's base commit, which exists only once the first run has set the integration up (the integration commits record the rest)
                if (board.UseWorktrees && string.IsNullOrWhiteSpace(board.BaseCommit) && done.Count == 0) return null;
                return await CaptureAsync("initial", done.Count == 0 ? "Before the first task" : "Before checkpoints were kept", board.UseWorktrees ? board.BaseCommit : null, null, ct);
            }
            var covered = existing.Select(c => c.TaskId).ToHashSet();
            var missing = done.Where(t => !covered.Contains(t.Id)).ToList();
            if (missing.Count == 0) return null;
            var last = missing[^1];
            return await CaptureAsync(last.Id, $"{last.Id}: {last.Title}", board.UseWorktrees ? last.IntegratedCommit : null,
                missing.Count > 1 ? "Also covers " + string.Join(", ", missing.Take(missing.Count - 1).Select(t => t.Id)) + " (their own checkpoints could not be taken)." : null, ct);
        }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    private async Task<string?> CaptureAsync(string taskId, string summary, string? integrationCommit, string? extraNote, CancellationToken ct, CheckpointKind kind = CheckpointKind.Shadow)
    {
        try { await gate.WaitAsync(ct); } catch (OperationCanceledException) { return null; }
        try
        {
            string? boardJson = board.ToJson(), memory = memoryJson();
            var keep = board.CheckpointKeepEffective;
            if (board.UseWorktrees)
            {
                if (string.IsNullOrWhiteSpace(integrationCommit)) return "The integration commit is not known, so no checkpoint could be recorded.";
                store.Add(Workflow, Key, taskId, CheckpointKind.Integration, integrationCommit, 0, summary, extraNote, boardJson, memory);
                store.Prune(Workflow, Key, keep);
                return null;
            }
            string? note = extraNote;
            if (ShadowRepo.Available)
            {
                var shadow = Shadow();
                var (error, commit, files, skipped) = await shadow.CommitAsync(summary, ct);
                if (error is null && commit is not null)
                {
                    store.Add(Workflow, Key, taskId, kind, commit, files, summary, Note(note, skipped), boardJson, memory);
                    store.Prune(Workflow, Key, keep);
                    return null;
                }
                if (ct.IsCancellationRequested) return null;
                return "The checkpoint could not be taken: " + error;
            }
            var snaps = Snapshots();
            var made = snaps.Take();
            if (made.Error is not null || made.Id is null) return "The checkpoint could not be taken: " + made.Error;
            store.Add(Workflow, Key, taskId, kind == CheckpointKind.Shadow ? CheckpointKind.Snapshot : kind, made.Id, made.Files, summary, Note(note, made.Skipped), boardJson, memory);
            store.Prune(Workflow, Key, keep);
            snaps.Retain([.. store.List(Workflow, Key).Where(IsSnapshot).Select(c => c.Ref)]);
            return null;
        }
        catch (OperationCanceledException) { return null; }   // stopped: the next Continue takes it (EnsureAsync)
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return "The checkpoint could not be taken: " + ex.Message;
        }
        finally { gate.Release(); }
    }

    private static string? Note(string? note, IReadOnlyList<string> skipped)
    {
        var left = skipped.Count == 0 ? null : "Left out: " + string.Join("; ", skipped.Take(3)) + (skipped.Count > 3 ? $"; and {skipped.Count - 3} more" : "") + ".";
        return note is null ? left : left is null ? note : note + " " + left;
    }
}
