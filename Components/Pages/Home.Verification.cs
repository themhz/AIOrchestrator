namespace AIOrchestrator.Components.Pages;

// Verification the Orchestrator runs itself (Verification.cs): the person sees the commands the plan proposes, edits them and saves them. Saving is the
// authorization: an unsaved proposal is never run.
public partial class Home
{
    private string vfText = "";
    private string? vfNotice, vfError;
    private TaskBoard? vfFor;

    private void EnsureVerifyForm()
    {
        if (board is null || ReferenceEquals(vfFor, board)) return;
        vfText = board.Project.VerifyCommands.Count > 0 ? VerifyCommands.Text(board.Project.VerifyCommands) : VerifyCommands.Suggest(board);
        (vfFor, vfNotice, vfError) = (board, null, null);
    }

    private void SaveVerification()
    {
        (vfNotice, vfError) = (null, null);
        if (ProjectSettingsLocked || board is null) { vfError = "Settings cannot be changed while the project runs."; return; }
        if (board.SetVerifyCommands(vfText) is { } problem) { vfError = problem; return; }
        if (!TrySaveBoard()) { vfError = projNotice; return; }
        vfText = VerifyCommands.Text(board.Project.VerifyCommands);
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
