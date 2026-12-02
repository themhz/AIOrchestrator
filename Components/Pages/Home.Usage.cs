using System.Globalization;

namespace AIOrchestrator.Components.Pages;

// Token usage monitoring. Tokens come from the usage Codex reports in its JSONL events (see ExecEvents), added up per agent
// (over loop iterations) and per workflow (over parallel branches); they are never estimated. The subscription limits and
// reset times come from the official Codex interface only (see CodexLimits): if Codex cannot tell, nothing is shown.
public partial class Home
{
    private UsageSummary? runUsage;          // all agents of the current / last run (null before the first run)
    private long? runWallMs;                 // wall-clock time of that run (parallel branches overlap): null while it runs

    private bool limOpen, limBusy;
    private IReadOnlyList<LimitWindow>? limits;   // null = not read (yet) or not available
    private string? limError;
    private DateTime? limReadAt;

    private void StartUsage()
    {
        foreach (var n in nodes) (n.Usage, n.SessionId, n.ResumedRuns) = (null, null, 0);
        (runUsage, runWallMs) = (null, null);
    }

    // Recomputed from the recorder after every finished agent: loop iterations and parallel branches simply add up.
    private void RefreshUsage(ExecutionRecorder recorder)
    {
        var steps = recorder.Snapshot();
        runUsage = UsageSummary.Of(steps);
        foreach (var n in nodes)
        {
            var own = steps.Where(s => s.Type == "agent" && s.NodeId == n.Id).ToList();
            n.Usage = own.Count > 0 ? UsageSummary.Of(own) : null;
            n.SessionId = own.LastOrDefault(s => s.SessionId is not null)?.SessionId; // steps are in the order they finished
            n.ResumedRuns = own.Count(s => s.Resumed);
        }
    }

    private static string Tokens(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private async Task OpenLimits()
    {
        (limOpen, formOpen, mcpOpen, histOpen, wfDialog) = (true, false, false, false, WfDialog.None);
        await RefreshLimits();
    }

    private void CloseLimits() => limOpen = false;

    // Asks Codex (read-only, no model request). A failure only means "not available": it never affects a workflow.
    private async Task RefreshLimits()
    {
        if (limBusy) return;
        (limBusy, limError) = (true, null);
        StateHasChanged();
        try
        {
            (limits, limReadAt) = (await CodexLimits.ReadAsync(), DateTime.Now);
        }
        catch (Exception ex)
        {
            (limits, limError) = (null, ex.Message);
        }
        finally
        {
            limBusy = false;
        }
    }
}
