// Restore and undo (Part 2, Phase 4). A restore puts the files, the board and the memory back to a checkpoint, and is always undoable:
//   - it needs the person's typed confirmation of the checkpoint id, and a SECOND explicit confirmation when the workspace has changes since the last
//     checkpoint that no unfinished task accounts for (a person's own edits): those are never overwritten silently, and are listed first;
//   - it refuses in worktree (Parallel) runs: there the checkpoints are only recorded for now;
//   - before anything changes it takes a PreRestore checkpoint of the current state: that is the Undo (restoring it undoes the restore). When it
//     cannot be taken, nothing is changed;
//   - the files come back through RestoreWriter (excluded files are never touched). When some files cannot be written (locked), the board is left as
//     it is and the outcome lists what was and was not restored: the same restore can be repeated, or undone;
//   - the board is replaced by the checkpoint's (TaskBoard.RestoreFromCheckpoint) and the project is Stopped, so that Continue goes on from there.
// After a successful restore a new checkpoint records the restored state, so the next external-change check compares with it.
public sealed record RestoreOutcome(bool Ok, string? Message, IReadOnlyList<string> Restored, IReadOnlyList<string> Removed, IReadOnlyList<string> Failed, string? UndoId,
                                    IReadOnlyList<string> ExternalFiles, bool NeedsExternalConfirmation)
{
    public static RestoreOutcome Refuse(string why, IReadOnlyList<string>? external = null, bool needsConfirmation = false, string? undoId = null) =>
        new(false, why, [], [], [], undoId, external ?? [], needsConfirmation);
}

public sealed partial class CheckpointService
{
    // The files that differ from the last checkpoint (A added, M modified, D deleted), and those of them that no unfinished task accounts for (External).
    public async Task<(string? Error, IReadOnlyList<ChangedFile> All, IReadOnlyList<ChangedFile> External)> ChangesSinceLastAsync(CancellationToken ct)
    {
        var last = store.Latest(Workflow, Key, c => c.Kind != CheckpointKind.Integration);
        if (last is null) return (null, [], []);
        IReadOnlyList<ChangedFile> all;
        if (IsSnapshot(last))
        {
            var (error, files) = Snapshots().ChangedSince(last.Ref);
            if (error is not null) return (error, [], []);
            all = files;
        }
        else
        {
            var (error, files) = await Shadow().ChangedSinceAsync(last.Ref, ct);
            if (error is not null) return (error, [], []);
            all = files;
        }
        // the work the app itself did and has not checkpointed yet is expected: tasks not finished, and finished ones that still lack their checkpoint
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var covered = store.List(Workflow, Key).Select(c => c.TaskId).ToHashSet();
        // (a task a cancellation took off the plan since that checkpoint still accounts for what it changed)
        foreach (var t in board.Tasks.Where(t => t.State != TaskState.Completed || !covered.Contains(t.Id)).Concat(board.Project.CancelledTasks.Where(x => x.At > last.At).Select(x => x.Task)))
            foreach (var f in t.Files.Concat(t.Report?.FilesChanged ?? []))
                if (CheckpointPolicy.Listed(f) is { } rel) expected.Add(rel);
        return (null, all, [.. all.Where(f => !expected.Contains(f.Path))]);
    }

    public async Task<RestoreOutcome> RestoreAsync(string checkpointId, string confirmation, bool confirmExternal, CancellationToken ct)
    {
        try
        {
            var c = store.Find(Workflow, Key, checkpointId);
            if (c is null) return RestoreOutcome.Refuse($"There is no checkpoint {checkpointId}.");
            if (board.UseWorktrees || c.Kind == CheckpointKind.Integration)
                return RestoreOutcome.Refuse("Restoring is not available in a Parallel (worktree) project yet: its checkpoints are the integration commits, which stay in Git. Use Git on the integration branch.");
            if (!string.Equals(confirmation?.Trim(), c.Id, StringComparison.OrdinalIgnoreCase)) return RestoreOutcome.Refuse($"Type the checkpoint id ({c.Id}) to confirm the restore.");
            var copy = store.ReadCopy(Workflow, Key, c.Id, "board.json");
            if (copy is null) return RestoreOutcome.Refuse($"Checkpoint {c.Id} has no board copy: it cannot be restored.");
            try { TaskBoard.Parse(copy, Workflow, Key); }
            catch (InvalidDataException ex) { return RestoreOutcome.Refuse($"The board copy of checkpoint {c.Id} is damaged ({ex.Message.TrimEnd('.')}): nothing was changed."); }

            var (changesError, _, external) = await ChangesSinceLastAsync(ct);
            if (changesError is not null) return RestoreOutcome.Refuse("The workspace could not be compared with the last checkpoint, so nothing was changed: " + changesError);
            if (external.Count > 0 && !confirmExternal)
                return RestoreOutcome.Refuse($"{external.Count} file(s) in the workspace changed since the last checkpoint and no task of this project accounts for them. A restore would overwrite or delete them (Undo brings them back). Confirm again to go on.",
                    [.. external.Select(f => f.Status + " " + f.Path).Take(50)], needsConfirmation: true);

            var before = await CaptureAsync("", $"Before restoring {c.Id}", null, null, ct, CheckpointKind.PreRestore);
            if (before is not null) return RestoreOutcome.Refuse("The current state could not be saved first, so nothing was changed: " + before);
            if (ct.IsCancellationRequested || store.Latest(Workflow, Key, x => x.Kind == CheckpointKind.PreRestore) is not { } saved) return RestoreOutcome.Refuse("Stopped before anything was changed.");
            var undo = saved.Id;

            string? error; RestoreResult? result;
            if (IsSnapshot(c)) (error, result) = Snapshots().Restore(c.Ref);
            else (error, result) = await Shadow().RestoreAsync(c.Ref, ct);
            if (result is null) return RestoreOutcome.Refuse("The files could not be restored: " + error, undoId: undo);
            if (!result.Complete)
                return new(false, $"{result.Failed.Count} file(s) could not be written (a file may be locked): {string.Join("; ", result.Failed.Take(5))}. The board was not changed. Close what holds them and restore again, or undo ({undo}).",
                    result.Restored, result.Removed, result.Failed, undo, [], false);

            board.RestoreFromCheckpoint(copy, $"Restored to checkpoint {c.Id} ({c.Summary}). Continue to go on from there; {undo} undoes the restore.");
            var after = await CaptureAsync(c.TaskId, $"Restored to {c.Id}", null, null, ct);   // the baseline for the next external-change check
            return new(true, after is null ? $"Restored to {c.Id}. {undo} undoes it." : $"Restored to {c.Id} ({undo} undoes it). The new baseline checkpoint could not be taken: {after}", result.Restored, result.Removed, [], undo, [], false);
        }
        catch (OperationCanceledException) { return RestoreOutcome.Refuse("Stopped."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { return RestoreOutcome.Refuse("The restore failed: " + ex.Message); }
    }
}
