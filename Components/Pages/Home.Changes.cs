using AIOrchestrator.Components.Changes;

namespace AIOrchestrator.Components.Pages;

// The person's change request and bug report: described in plain words, what it concerns chosen by name or worked out by the app (ChangeResolver.cs), previewed in
// words (ChangePreview.cs) and started with one confirmation. A request that still waits for the person can be analysed again the same way.
public partial class Home
{
    private string projChgReqId = "", projChgReqText = "";
    private bool projChgFinal, projChgNew, projFinding;
    private List<string> projChgPicks = [];
    private string? projRedo;                                   // the request whose choice is open for another analysis
    private List<string> projRedoPicks = [];
    private bool projRedoNew;

    private IReadOnlyList<FeatureOption> ChangeOptions() => board is null ? [] : FeatureCatalog.Of(board, projMemory);

    private IReadOnlyList<FeatureOption> SuggestedFor(string text) => board is null ? [] : [.. FeatureCatalog.Suggest(board, projMemory, text).Where(m => m.Strong).Select(m => m.Option)];

    private string Readable(string? text) => board is null ? text ?? "" : ChangePreview.Readable(board, projMemory, text);

    private static string ChangeStatusText(ChangeStatus status) => status switch
    {
        ChangeStatus.NeedsPerson => "Needs your choice", ChangeStatus.Planned => "Waiting for your confirmation", ChangeStatus.Fixing => "Being done",
        ChangeStatus.Feedback => "Given to unfinished work", ChangeStatus.Accepted => "Accepted by you", _ => status.ToString(),
    };

    private void ResetChangeForm() => (projChgReqId, projChgReqText, projChgFinal, projChgNew, projChgPicks) = ("", "", false, false, []);

    // The names first: the person's choice, plain words, and only then one AI question (inside the usage budget).
    private Task<Resolution> ResolveChangeAsync(string text, IReadOnlyList<string> picks, string? requirementId, bool newWork) =>
        ChangeResolver.ResolveAsync(board!, projMemory, text, picks, requirementId, newWork, async (prompt, ids) =>
        {
            if (BudgetGate() is { } budget) return (null, "The usage budget does not allow an AI analysis now: " + budget);
            try { return await NewDirector().AnalyseImpactAsync(prompt, ids, CancellationToken.None); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { return (null, "The AI analysis could not run: " + ex.Message); }
        });

    private async Task SendChangeAsync(InterventionKind kind)
    {
        if (board is not { } sent || wfName is null || workspace is null || projFinding) return;
        var text = projReqText.Trim();
        var requirementId = kind == InterventionKind.Change && projChgReqId.Length > 0 ? projChgReqId : null;
        var changeKind = kind == InterventionKind.Bug ? ChangeKind.Bug : ChangeKind.Change;
        // the same words with nothing chosen are the same request: said before anything is analysed
        if (projChgPicks.Count == 0 && requirementId is null && sent.Project.Changes.FirstOrDefault(c => c.Kind == changeKind && ChangeFlow.InEffect(sent, c)
                && string.Equals(RequirementText.Normalize(c.Text), RequirementText.Normalize(text), StringComparison.OrdinalIgnoreCase)) is { } twin)
        { projSteerNotice = ChangeFlow.DuplicateMessage(twin); return; }

        projFinding = true;
        projSteerNotice = "Finding what your request concerns…";
        await InvokeAsync(StateHasChanged);
        try
        {
            var found = await ResolveChangeAsync(text, projChgPicks, requirementId, projChgNew);
            if (!ReferenceEquals(sent, board)) return;
            var (report, error) = sent.QueueChange(kind, projReqText, string.Join(", ", found.Ids), requirementId, requirementId is null ? null : projChgReqText, projChgFinal, BlueprintRevision, found.Analysis);
            if (error is not null) { projSteerNotice = error; return; }
            projReqText = "";
            ResetChangeForm();
            var notice = found.Notice is null ? "" : " " + found.Notice;
            if (ProjectActive) { projSteerNotice = "Your request is queued: it is analysed between agent runs (nothing that runs is interrupted), and you confirm it before anything changes." + notice; return; }
            await ApplyRequestsNow();
            if (sent.Project.Interventions.FirstOrDefault(i => i.Id == report!.Id) is { Status: InterventionStatus.Applied } && sent.Project.Changes.LastOrDefault() is { } made)
                projSteerNotice = (made.Status == ChangeStatus.Planned ? "Ready: check the preview and press \"Confirm and start\"." : "The app needs your choice: see the request below.") + notice;
        }
        finally { projFinding = false; }
    }

    private void StartRedo(string id)
    {
        if (board is null || ChangeFlow.Find(board, id) is not { } c) return;
        var known = ChangeOptions().Select(o => o.Id).ToHashSet();
        (projRedo, projRedoPicks, projRedoNew) = (id, [.. c.Hints.Where(known.Contains)], c.Analysis?.NewWork ?? false);
    }

    private async Task RedoChangeAsync(string id)
    {
        if (ProjectActive || projFinding || board is not { } sent || ChangeFlow.Find(sent, id) is not { } c) return;
        projFinding = true;
        await InvokeAsync(StateHasChanged);
        try
        {
            var found = await ResolveChangeAsync(c.Text, projRedoPicks, c.RequirementId, projRedoNew);
            if (!ReferenceEquals(sent, board) || ProjectActive) return;
            var error = NewDirector().RedoChange(id, found.Ids, found.Analysis);
            LoadProjectMemory(); LoadEvidence();
            if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
            projRedo = null;
            if (found.Notice is not null) (projNotice, projNoticeIsError) = (found.Notice, false);
        }
        finally { projFinding = false; }
    }
}
