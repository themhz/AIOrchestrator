using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace AIOrchestrator.Components.Pages;

// Usage Budget Control (see UsageBudget.cs): an optional budget in credits for one execution. It is saved with the workflow and can be raised
// (or turned off) at any time, also while the execution is paused because the budget was reached. The execution's consumed credits come from the
// steps of its own history record, so they add up across Retry, Continue Loop and the runs of the tasks. When nothing new may start, the
// PauseControl of the run pauses itself (running agents finish); Resume goes on once the budget allows it.
public partial class Home
{
    private sealed record BudgetSetting(double? Credits);
    private volatile BudgetSetting budgetSetting = new(null);   // read from the threads of the running agents
    private double? budgetCredits => budgetSetting.Credits;
    private string? budgetError;
    private int budgetEpoch;                                     // bumped after a rejected entry so that the field shows the real value again
    private Func<List<StepRecord>>? budgetSteps;                 // the steps that count for the budget of the current / last execution
    private ExecutionRecorder? budgetRecorder;                   // its history recorder: the budget and its changes are recorded there
    private string? pauseReason;                                 // why the running execution paused itself (null: it did not)

    private BudgetSnapshot BudgetNow => UsageBudget.Compute(budgetCredits, budgetSteps?.Invoke() ?? []);

    // Why nothing new may start, or null (also called from the threads of the running agents).
    private string? BudgetGate() => budgetCredits is null ? null : UsageBudget.Gate(budgetCredits, budgetSteps?.Invoke() ?? []);

    private string BudgetText => budgetCredits is { } c ? c.ToString("0.####", CultureInfo.InvariantCulture) : "";

    private void SetBudget(ChangeEventArgs e)
    {
        var text = (e.Value?.ToString() ?? "").Trim().Replace(',', '.');
        double? value = null;
        if (text.Length > 0)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) { (budgetError, budgetEpoch) = ("Enter a number of credits, or leave it empty for no budget.", budgetEpoch + 1); return; }
            value = parsed;
        }
        if (UsageBudget.Validate(value) is { } error) { (budgetError, budgetEpoch) = (error, budgetEpoch + 1); return; }
        (budgetError, budgetSetting) = (null, new BudgetSetting(value));
        if (running) budgetRecorder?.NoteBudget(value); // changed during the execution (for example raised while it waits): recorded
        budgetEpoch++;
    }

    // The execution that is about to run (or run again): its steps are what the budget counts, and its record keeps the budget.
    private void UseBudget(ExecutionRecorder recorder)
    {
        (budgetSteps, budgetRecorder, budgetError) = (recorder.BudgetSteps, recorder, null);
        recorder.NoteBudget(budgetCredits);
    }

    // The Pause / Resume control of a run, with the budget as its gate: when nothing new may start it pauses itself.
    private PauseControl NewPause(ExecutionRecorder recorder)
    {
        var pause = pauseCtl = new PauseControl { Gate = BudgetGate };
        (pauseState, pauseReason) = (PauseState.Running, null);
        pause.AutoPaused += reason => recorder.NoteBudgetPause(reason);
        pause.Changed += state => { (pauseState, pauseReason) = (state, pause.Reason); _ = InvokeAsync(StateHasChanged); };
        return pause;
    }

    private static string Credits(double c) => CodexPricing.FormatCredits(c);
}
