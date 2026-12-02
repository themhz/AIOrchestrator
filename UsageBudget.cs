// Usage Budget Control: an optional budget, in credits, for ONE execution of a workflow (or of the tasks of a Task Board).
//
// The consumed credits are the ESTIMATED cost (reported tokens x the public Codex price list, see CodexPricing) of the agent runs of the
// execution so far: they add up across Retry, Continue Loop and the runs of the tasks, because they are computed from the steps of the
// execution's own history record. When the budget is reached nothing NEW starts (the execution pauses itself, see PauseControl.Gate): the agents
// that are running finish, and parallel agents may already have started together, so the real use can exceed the budget. After the user raises
// the budget the execution is resumed and nothing that completed is repeated.
// While a budget is on and the cost of a finished run cannot be estimated (unknown model or price, no token usage) the real use is no longer
// known: scheduling pauses as well, until the budget is turned off.
public enum BudgetState { Off, Within, Reached, Unknown }

public sealed record BudgetSnapshot(double? Budget, double Consumed, double Usd, int Priced, int Unknown, BudgetState State)
{
    public double? Remaining => Budget is { } b ? Math.Max(0, b - Consumed) : null;
    public double? Over => Budget is { } b && Consumed > b ? Consumed - b : null;
    public double Percent => Budget is { } b and > 0 ? Consumed / b * 100 : 0;          // can be above 100: runs that were active when the budget was reached
    public double BarPercent => Math.Min(100, Percent);
    public double? BudgetUsd => Budget is { } b ? b / CodexPricing.CreditsPerUsd : null;

    // Why nothing new may start (null: it may).
    public string? Reason => State switch
    {
        BudgetState.Reached => $"Budget reached: {CodexPricing.FormatCredits(Consumed)} of {CodexPricing.FormatCredits(Budget!.Value)} credits (estimated) are used.",
        BudgetState.Unknown => $"Cost information is not available for {Unknown} run(s), so the budget cannot be checked.",
        _ => null,
    };
}

public static class UsageBudget
{
    public const double MaxCredits = 10_000_000;

    // null (no budget) is valid; otherwise a finite number above 0 and at most MaxCredits.
    public static string? Validate(double? credits) =>
        credits is null ? null
        : double.IsNaN(credits.Value) || double.IsInfinity(credits.Value) || credits.Value <= 0 ? "The budget must be a number above 0 (leave it empty for no budget)."
        : credits.Value > MaxCredits ? $"The budget cannot be more than {MaxCredits:N0} credits."
        : null;

    // A finished run whose cost is not known, or a run that reported tokens that cannot be priced, makes the real use unknown. A run that failed or
    // was stopped before Codex reported anything cost nothing that is known, so it does not (a Retry must stay possible).
    // A run that was interrupted by the application stopping is unknown too: it may have used anything.
    private static bool CostUnknown(StepRecord s) => s.Cost?.Credits is null && (s.Status is "Completed" or "Interrupted" || s.Usage is not null);

    public static BudgetSnapshot Compute(double? budget, IEnumerable<StepRecord> steps)
    {
        var agents = steps.Where(s => s.Type == "agent").ToList();
        var consumed = agents.Sum(s => s.Cost?.Credits ?? 0);
        var usd = agents.Sum(s => s.Cost?.Usd ?? 0);
        var unknown = agents.Count(CostUnknown);
        var state = budget is not { } b ? BudgetState.Off
            : consumed >= b - 1e-9 ? BudgetState.Reached
            : unknown > 0 ? BudgetState.Unknown
            : BudgetState.Within;
        return new BudgetSnapshot(budget, consumed, usd, agents.Count(s => s.Cost?.Credits is not null), unknown, state);
    }

    // The reason nothing new may start, or null.
    public static string? Gate(double? budget, IEnumerable<StepRecord> steps) => budget is null ? null : Compute(budget, steps).Reason;
}

// What the history keeps about the budget of an execution.
public sealed class BudgetRecord
{
    public double? Credits { get; set; }          // the budget at the end (null: it was turned off)
    public double? InitialCredits { get; set; }   // the budget when the execution started
    public int Changes { get; set; }              // how many times the user changed it during the execution
    public double ConsumedCredits { get; set; }   // estimated, all runs of the execution (including the Project Manager's planning)
    public double Usd { get; set; }               // the same, as the USD-equivalent (25 credits = $1)
    public string State { get; set; } = "Off";    // Off | Within | Reached | Unknown, at the end
    public int Paused { get; set; }               // how many times scheduling paused itself because of the budget
    public string? LastReason { get; set; }
}
