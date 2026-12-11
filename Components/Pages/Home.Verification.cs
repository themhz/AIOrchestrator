using System.Globalization;

namespace AIOrchestrator.Components.Pages;

// Verification the Orchestrator runs itself (Verification.cs): the person sees the commands the plan proposes, edits them and saves them. Saving is the
// authorization: an unsaved proposal is never run.
public partial class Home
{
    private string vfText = "";
    private string? vfNotice, vfError;
    private TaskBoard? vfFor;
    // automatic repair (Repair.cs): the form proposes the limits; nothing is authorized until it is saved
    private bool rpOn;
    private string rpRounds = "", rpCredits = "", rpContext = "";
    private string? rpNotice, rpError;
    // recovery of a project that stopped before there was an issue registry (RepairRecovery.cs): a preview that reads only, then the person confirms
    private RecoveryPreview? rcPreview;
    private ExecutionRecord? rcRecord;
    private string? rcNotice, rcError;

    // recovery of a final review refused only for the length of a field (FinalReviewRecovery.cs): the same rule, a preview that reads only, then the person confirms
    private FinalRecoveryPreview? frPreview;
    private ExecutionRecord? frRecord;
    private string? frNotice, frError;

    private bool FinalRecoveryOffered => board is not null && ProjectDirector.StoppedAtRefusedReview(board) && ProjectExecutionId is not null;

    private void PreviewFinalRecovery()
    {
        (frPreview, frRecord, frNotice, frError) = (null, null, null, null);
        if (ProjectSettingsLocked || board is null || ProjectExecutionId is not { } id) return;
        try
        {
            frRecord = ExecutionStore.Load(id);
            frPreview = NewDirector().PreviewFinalReview(frRecord);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { frError = "The project's records could not be read: " + ex.Message; }
    }

    // As RecoverAsync: it runs on the server, on a copy of the board of its own, and goes on when this page is closed.
    private async Task RecoverFinalReviewAsync()
    {
        if (ProjectSettingsLocked || board is null || wfName is null || workspace is null || frRecord is null) return;
        if (frPreview is { NeedsAgent: true } && BudgetGate() is { } budget) { frError = "The usage budget does not allow a new agent run now: " + budget; return; }
        var key = RunKey;
        if (!BeginRestore(key)) { frError = "An agent run or a recovery of this workflow is in progress (it may be shown in another window): wait for it to finish."; return; }
        var (preview, record) = (frPreview, frRecord);
        Task<(string? Error, string? Summary)> work;
        try
        {
            var director = NewDirector(TaskStore.Load(wfName, workspace));
            work = Task.Run(async () =>
            {
                try { return await director.RecoverFinalReviewAsync(record, CancellationToken.None); }
                catch (Exception ex) { return ("The recovery failed: " + ex.Message, null); }
                finally { EndRestore(key); }
            });
        }
        catch (Exception ex) { EndRestore(key); frError = "The recovery could not start: " + ex.Message; return; }
        (projBusy, frError) = (true, null);
        var (error, done) = await work;
        projBusy = false;
        if (RunKey == key)
        {
            LoadBoard(); EnsureVerifyForm();
            recoveryRead = LiveOperations.Find(workspace)?.Id;
            (frError, frNotice) = (error, done);
            if (error is not null) (frPreview, frRecord) = (preview, record);      // it can be confirmed again
            LoadProjectMemory(); LoadEvidence(); LoadCheckpoints();
        }
        await SafeRenderAsync();
    }

    private bool RecoveryOffered => board is { Project: { Status: not (ProjectStatus.Idle or ProjectStatus.Running or ProjectStatus.Completed), Issues.Count: 0, FinalFeedback: not null } } && ProjectExecutionId is not null;

    private void PreviewRecovery()
    {
        (rcPreview, rcRecord, rcNotice, rcError) = (null, null, null, null);
        if (ProjectSettingsLocked || board is null || ProjectExecutionId is not { } id) return;
        try { rcRecord = ExecutionStore.Load(id); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { rcError = "The project's execution history could not be read: " + ex.Message; return; }
        rcPreview = RepairRecovery.Preview(board, rcRecord);
    }

    // after a setting the preview depends on was saved
    private void RefreshRecovery() { if (board is not null && rcRecord is not null) rcPreview = RepairRecovery.Preview(board, rcRecord); }

    // The recovery runs on the server, on a copy of the board of its own: closing, refreshing or leaving this page does not stop it, and every page of the
    // project shows its progress (OperationPanel) and stays locked until it ends.
    private async Task RecoverAsync()
    {
        if (ProjectSettingsLocked || board is null || wfName is null || workspace is null || rcRecord is null) return;
        var key = RunKey;
        if (!BeginRestore(key)) { rcError = "An agent run or a recovery of this workflow is in progress (it may be shown in another window): wait for it to finish."; return; }
        var (preview, record) = (rcPreview, rcRecord);
        Task<(string? Error, string? Summary)> work;
        try
        {
            var director = NewDirector(TaskStore.Load(wfName, workspace));
            work = Task.Run(async () =>
            {
                try { return await director.RecoverAsync(record, CancellationToken.None); }
                catch (Exception ex) { return ("The recovery failed: " + ex.Message, null); }
                finally { EndRestore(key); }
            });
        }
        catch (Exception ex) { EndRestore(key); rcError = "The recovery could not start: " + ex.Message; return; }
        (projBusy, rcError) = (true, null);
        var (error, done) = await work;
        projBusy = false;
        if (RunKey == key)
        {
            LoadBoard(); EnsureVerifyForm();
            recoveryRead = LiveOperations.Find(workspace)?.Id;
            (rcError, rcNotice) = (error, done);
            if (error is not null) (rcPreview, rcRecord) = (preview, record);      // it can be confirmed again
            LoadProjectMemory(); LoadEvidence(); LoadCheckpoints();
        }
        await SafeRenderAsync();
    }

    private string? recoveryRead;      // the recovery whose result this page already read (reading it again would drop its message)

    // A recovery this page did not run itself (another tab, or the page was refreshed while it ran) changed the project: read it again.
    private void OnOperationChanged(OperationView operation)
    {
        if (operation.Kind != OperationKind.Recovery || operation.Running || operation.Id == recoveryRead || busyHere || running) return;
        LoadBoard(); EnsureVerifyForm(); LoadProjectMemory(); LoadEvidence(); LoadCheckpoints();
    }

    private void EnsureVerifyForm()
    {
        if (board is null || ReferenceEquals(vfFor, board)) return;
        vfText = board.Project.VerifyCommands.Count > 0 ? VerifyCommands.Text(board.Project.VerifyCommands) : VerifyCommands.Suggest(board);
        (vfFor, vfNotice, vfError) = (board, null, null);
        var p = board.Project;
        rpOn = p.Repair is { Enabled: true };
        rpRounds = (p.Repair?.MaxRounds ?? RepairPolicy.DefaultRounds).ToString(CultureInfo.InvariantCulture);
        rpCredits = (p.Repair?.MaxCredits ?? RepairPolicy.ProposedCredits).ToString("0.##", CultureInfo.InvariantCulture);
        rpContext = (p.ContextCeiling ?? RepairPolicy.ProposedContext).ToString(CultureInfo.InvariantCulture);
        (rpNotice, rpError) = (null, null);
        (rcPreview, rcRecord, rcNotice, rcError) = (null, null, null, null);
        (frPreview, frRecord, frNotice, frError) = (null, null, null, null);
    }

    private void SaveRepair()
    {
        (rpNotice, rpError) = (null, null);
        if (ProjectSettingsLocked || board is null) { rpError = "Settings cannot be changed while the project runs."; return; }
        RepairPolicy? policy = null;
        int? context = board.Project.ContextCeiling;
        if (rpOn)
        {
            if (!int.TryParse(rpRounds.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var rounds)) { rpError = $"Repair rounds are 1 to {RepairPolicy.MaxRoundsLimit}."; return; }
            if (!double.TryParse(rpCredits.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var credits)) { rpError = "The additional repair budget is a number of estimated credits above 0."; return; }
            context = null;
            if (rpContext.Trim().Length > 0)
            {
                if (!int.TryParse(rpContext.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var tokens) || tokens < ContextBudget.MinTokens || tokens > ContextBudget.MaxTokens)
                { rpError = $"The maximum context is {ContextBudget.MinTokens:N0} to {ContextBudget.MaxTokens:N0} estimated tokens (or empty: it does not grow)."; return; }
                context = tokens;
            }
            policy = new RepairPolicy { Enabled = true, MaxRounds = rounds, MaxCredits = credits };
        }
        if (board.SetRepair(policy) is { } problem) { rpError = problem; return; }
        board.SetContextCeiling(context);
        if (!TrySaveBoard()) { rpError = projNotice; return; }
        RefreshRecovery();
        rpNotice = policy is null ? "Saved. The app repairs nothing by itself."
            : string.Create(CultureInfo.InvariantCulture, $"Saved. You authorized up to {policy.MaxRounds} repair round(s) and {policy.MaxCredits:0.##} estimated credits, counted from now. Continue the project to use it.");
    }

    private void SaveVerification()
    {
        (vfNotice, vfError) = (null, null);
        if (ProjectSettingsLocked || board is null) { vfError = "Settings cannot be changed while the project runs."; return; }
        if (board.SetVerifyCommands(vfText) is { } problem) { vfError = problem; return; }
        if (!TrySaveBoard()) { vfError = projNotice; return; }
        vfText = VerifyCommands.Text(board.Project.VerifyCommands);
        RefreshRecovery();
        vfNotice = board.Project.VerifyCommands.Count > 0 ? "Saved. The app runs these before the final review." : "Saved. The app runs no command for this project.";
    }

    private void SuggestVerification()
    {
        if (board is null) return;
        var suggested = VerifyCommands.Suggest(board);
        (vfNotice, vfError) = suggested.Length > 0 ? ("A proposal from the plan: check it, then save.", (string?)null) : (null, "The plan names no build or test command: write them here.");
        if (suggested.Length > 0) vfText = suggested;
    }

    private void RepeatFinalReview()
    {
        (vfNotice, vfError) = (null, null);
        if (board is null) return;
        if (board.RepeatFinalReview() is { } problem) { vfError = problem; return; }
        if (!TrySaveBoard()) { vfError = projNotice; return; }
        vfNotice = "The next run of the project asks the Reviewer again.";
    }
}
