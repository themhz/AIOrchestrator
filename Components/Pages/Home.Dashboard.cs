using AIOrchestrator.Components.Dashboard;

namespace AIOrchestrator.Components.Pages;

// The Live Dashboard (Phase 7): a full-screen view of the project built from the data the page already holds (the board, the memory, the evidence, the checkpoints and the agents' live activity).
// Nothing here asks an agent anything: it only reads, and every action is an existing handler.
public partial class Home
{
    private bool dashOpen;
    private DashSel? dashSel;
    private string dashTab = "tasks", dashFilter = "all";

    private void OpenDashboard() { if (board is null) return; LoadProjectMemory(); LoadCheckpoints(); LoadEvidence(); (dashOpen, dashSel) = (true, null); }
    private void CloseDashboard() => dashOpen = false;
    private void DashSelect(DashSel s) => dashSel = dashSel == s ? null : s;
    private void DashTab(string tab) => dashTab = tab;
    private void SetDashFilter(string f) => dashFilter = f;

    private const string AgentKind = "agent";
    private static readonly (string, string)[] DashTabs = [("tasks", "Tasks"), ("blueprint", "Blueprint"), ("memory", "Memory"), ("changes", "Changes"), ("safety", "Safety"), ("browser", "Browser"), ("cost", "Cost")];
    private string DashTabClass(string key) => dashTab == key ? "dash-tab is-on" : "dash-tab";
    private static string DashAgentClass(AgentRow a, DashSel? sel) => "dash-agent" + (a.Running ? " is-running" : "") + (sel is { Kind: AgentKind } s && s.Id == a.Id ? " is-selected" : "");
    // a small number on a tab: what is open there
    private static int? DashTabCount(DashboardModel m, string key) => key switch
    {
        "tasks" => m.Total > 0 ? m.Total : null,
        "memory" => m.Memory.Count > 0 ? m.Memory.Count : null,
        "browser" => m.Browser.Count > 0 ? m.Browser.Count : null,
        "changes" => m.Changes.Count(c => c.Status is ChangeStatus.NeedsPerson or ChangeStatus.Planned or ChangeStatus.Fixing || c.Status == ChangeStatus.Accepted) is > 0 and var n ? n : null,
        _ => null,
    };

    // The agents of the project team, with what each reports it is doing now (the same bounded, redacted text the live-activity panel shows).
    private IReadOnlyList<AgentLive> DashAgents()
    {
        var team = new HashSet<string>(pjDevs) { pjArchitect, pjReviewer };
        var list = new List<AgentLive>();
        foreach (var n in nodes.Where(n => team.Contains(n.Id)))
        {
            var run = n.Status == NodeStatus.Running;
            list.Add(new AgentLive(n.Id, n.Agent.Name, run, run && n.Live.Current is { } c ? ActivityText.Describe(c) : null, run ? n.RunStartedAt : null));
        }
        if (running && taskNowAgent is null && pmStartedAt is { } since) list.Add(new AgentLive("project-manager", "Project Manager", true, pmLive.Current is { } p ? ActivityText.Describe(p) : null, since));
        return list;
    }

    private DashboardModel DashModel() => DashboardModel.Build(board!, projMemory, projEvidence, projCheckpoints, DashAgents(), projBrowser, BrowserActivity.Get(board!.Workspace),
        projCode, VerificationActivity.Get(board!.Workspace), ProjectBudgetText);

    // the usage budget of the project's execution, as the report shows it
    private string ProjectBudgetText => BudgetNow is { State: not BudgetState.Off } b
        ? $"{Credits(b.Consumed)} credits used, {(b.Remaining is { } left && b.Over is null ? Credits(left) + " left" : "nothing left")}" : "none set";

    // the report outside the dashboard (the project panel's buttons): the same data, nothing read again
    private Situation? StoppedSituation => board is { Project.Status: ProjectStatus.Stopped or ProjectStatus.Failed or ProjectStatus.NeedsAttention }
        ? ProjectReport.Build(new ReportInput(board, projMemory, projCode, projBrowser)).Situation : null;

    private void DashConfirmIssue(string id) => DashIssue(() => IssueRegistry.Confirm(board!, id), $"{id} will be fixed. Continue the project.");
    private void DashDismissIssue(string id) => DashIssue(() => IssueRegistry.Dismiss(board!, id), $"{id} is dismissed.");
    private void DashMoreRound() => DashIssue(() => board!.AddRepairRound(), "One more repair round is authorized. Continue the project.");
    // the person's answer to the repair: refused while the project runs, saved with the board
    private void DashIssue(Func<string?> act, string done)
    {
        if (ProjectSettingsLocked || board is null) { (projNotice, projNoticeIsError) = ("Not while the project runs.", true); return; }
        if (act() is { } problem) { (projNotice, projNoticeIsError) = (problem, true); return; }
        // the state's reason answered what was asked: it is no longer shown
        if (board.Project.RepairState is { } state) (state.Reason, state.Text) = (null, null);
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = (done, false);
    }

    // "Request a change" on a requirement: the existing Bug / Change request form, pre-filled (the Blueprint changes only through the approved request).
    private void DashRequestChange(string requirementId)
    {
        projReqKind = "Change"; projChgReqId = requirementId; projChgPicks = [requirementId];
        projChgReqText = projMemory?.Blueprint.FirstOrDefault(i => i.Id == requirementId)?.Text ?? "";
    }
}
