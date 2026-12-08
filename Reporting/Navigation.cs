// Where a button of a warning, an error or a question leads: which panel opens and which element is shown and marked. Going there changes nothing:
// no setting, no authorization, no run. The page does the going (Home.Navigation.cs).
using System.Text.RegularExpressions;

public enum NavPlace
{
    RepairBudget, RepairRounds, ContextBudget, Verification, RepeatReview, ProjectBudget, BrowserSettings, BrowserQuestion, ReviewFailed, PlanApproval,
    Acceptance, Authorization, Change, Task, Team, Agent, Requirements, Workspace, SaveWorkflow, Alerts, Problems, Problem, BrowserResult, FinalReview, Continue, ProjectPanel, RunBudget,
}
public enum NavPanel { Main, Project, Dashboard, Tasks, Workspace, Alerts, Agent, SaveDialog, History }

public sealed partial record NavTarget(NavPlace Place, string? Id = null)
{
    public string? Text { get; init; }          // the button's words, when the situation says it better than the default

    [GeneratedRegex(@"[^A-Za-z0-9_.-]")] private static partial Regex Unsafe();

    // Where an operation of the app that failed is put right: a repair that gave up leaves problems; a verification that failed was set up somewhere.
    public static NavTarget For(OperationView o) => new(o.Kind == OperationKind.Repair ? NavPlace.Problems
        : o.Kind == OperationKind.BrowserCheck || o.Stages.Any(s => s.Id == "browser" && s.Status == StepStatus.Failed) ? NavPlace.BrowserSettings
        : NavPlace.Verification);

    public NavPanel Panel => Place switch
    {
        NavPlace.Problems or NavPlace.Problem or NavPlace.BrowserResult => NavPanel.Dashboard,
        NavPlace.Task => NavPanel.Tasks,
        NavPlace.Workspace => NavPanel.Workspace,
        NavPlace.Alerts => NavPanel.Alerts,
        NavPlace.Agent => NavPanel.Agent,
        NavPlace.SaveWorkflow => NavPanel.SaveDialog,
        NavPlace.FinalReview => NavPanel.History,
        NavPlace.Requirements or NavPlace.RunBudget => NavPanel.Main,
        _ => NavPanel.Project,                 // (Continue: the dashboard's button when the dashboard is open)
    };

    public string Label => Text ?? Place switch
    {
        NavPlace.RepairBudget => "Adjust repair budget", NavPlace.RepairRounds => "Adjust repair rounds", NavPlace.ContextBudget => "Adjust context limit",
        NavPlace.Verification => "Open verification settings", NavPlace.RepeatReview => "Go to \"Repeat the final review\"", NavPlace.ProjectBudget => "Adjust project budget",
        NavPlace.BrowserSettings => "Open browser settings", NavPlace.BrowserQuestion => "Answer the browser check", NavPlace.ReviewFailed => "Open the failed review",
        NavPlace.PlanApproval => "Review the plan", NavPlace.Acceptance => "Open the task waiting for you", NavPlace.Authorization => "Open the authorization request",
        NavPlace.Change => "Review the proposed correction", NavPlace.Task => "Open task", NavPlace.Team => "Choose the team", NavPlace.Agent => "Open agent settings",
        NavPlace.Requirements => "Enter the requirements", NavPlace.Workspace => "Set the project folder", NavPlace.SaveWorkflow => "Save the workflow",
        NavPlace.Alerts => "Open notification settings", NavPlace.Problems => "View remaining problems", NavPlace.Problem => "View the problem",
        NavPlace.BrowserResult => "View failed test", NavPlace.FinalReview => "Read the final review", NavPlace.Continue => "Go to Continue", NavPlace.RunBudget => "Adjust budget", _ => "Open the project panel",
    };

    // CSS selectors, "|" between them: the first that exists is shown (a field that is only there when a setting is on falls back to that setting).
    public string Selector
    {
        get
        {
            var id = Unsafe().Replace(Id ?? "", "");
            static string In(params string[] selectors) => string.Join('|', selectors);
            const string P = ".project-panel ", D = ".dash-panel ";
            return Place switch
            {
                NavPlace.RepairBudget => In(P + ".rp-credits", P + ".rp-on"),
                NavPlace.RepairRounds => In(P + ".rp-rounds", P + ".rp-on"),
                NavPlace.ContextBudget => P + ".proj-context",
                NavPlace.Verification => In(P + ".vf-commands", P + ".proj-mode"),
                NavPlace.RepeatReview => In(P + ".vf-again", P + ".vf-commands"),
                NavPlace.ProjectBudget => P + ".budget-input",
                NavPlace.BrowserSettings => P + ".bw-enabled",
                NavPlace.BrowserQuestion => In(P + $".proj-browser-wait-row[data-task=\"{id}\"]", P + ".proj-browser-wait"),
                NavPlace.ReviewFailed => In(P + $".proj-review-failed-row[data-task=\"{id}\"]", P + ".proj-review-failed"),
                NavPlace.PlanApproval => P + ".proj-plan-approval",
                NavPlace.Acceptance => In(P + $".proj-accept-task[data-task=\"{id}\"]", P + ".proj-accept-box"),
                NavPlace.Authorization => In(P + $".proj-authorize-box[data-task=\"{id}\"]", P + ".proj-status"),
                NavPlace.Change => In(P + $".proj-change[data-id=\"{id}\"]", P + ".proj-changes"),
                NavPlace.Task => In(".task-panel .task-title", $".task-panel .task-card[data-task=\"{id}\"]"),
                NavPlace.RunBudget => ".budget-input",
                NavPlace.Team => P + ".proj-team",
                NavPlace.Agent => ".agent-form .sandbox-select",
                NavPlace.Requirements => ".requirements-input",
                NavPlace.Workspace => ".ws-panel input",
                NavPlace.SaveWorkflow => ".wf-panel input",
                NavPlace.Alerts => ".alerts-panel input",
                NavPlace.Problems => D + ".dash-problems",
                NavPlace.Problem => In(D + $"[data-issue=\"{id}\"]", D + ".dash-problems"),
                NavPlace.BrowserResult => In(D + $".dash-brow[data-id=\"{id}\"]", D + ".dash-browser"),
                NavPlace.FinalReview => ".hist-panel",
                NavPlace.Continue => In(D + ".dash-continue", P + ".proj-continue"),
                _ => P + ".proj-status",
            };
        }
    }
}
