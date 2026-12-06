namespace AIOrchestrator.Components.Dashboard;

// What the dashboard selects: a lifecycle stage, a task, an agent, a memory entry, the Blueprint (centre) or a change. Kind = "stage" | "task" | "agent" | "memory" | "blueprint" | "change".
public sealed record DashSel(string Kind, string Id);

// Words, icons and numbers of the dashboard: one place, so the same state looks the same everywhere (colour is never the only signal: every state also has an icon and a word).
public static class DashFormat
{
    public static string Label(Standing s) => s switch
    {
        Standing.Pending => "Waiting", Standing.Active => "In progress", Standing.InReview => "In review", Standing.Blocked => "Blocked", Standing.Completed => "Completed",
        Standing.Verified => "Verified", Standing.Accepted => "Accepted", Standing.Outdated => "Outdated", Standing.AtRisk => "At risk", _ => s.ToString(),
    };

    public static string Icon(Standing s) => s switch
    {
        Standing.Pending => "○", Standing.Active => "▶", Standing.InReview => "◎", Standing.Blocked => "■", Standing.Completed => "●",
        Standing.Verified => "✔", Standing.Accepted => "☑", Standing.Outdated => "↻", Standing.AtRisk => "▲", _ => "·",
    };

    // The one-line meaning, for the legend and the tooltips.
    public static string Meaning(Standing s) => s switch
    {
        Standing.Completed => "The work is done, but the Reviewer has not approved it or its memory is not Verified.",
        Standing.Verified => "The Reviewer approved it and its memory entry is Verified.",
        Standing.Accepted => "You accepted a change without full re-verification of this task.",
        Standing.Outdated => "What it was verified against changed: its memory entry is Outdated.",
        Standing.AtRisk => "A bug or change may have broken it and the impact is not settled yet.",
        Standing.Pending => "Waits to run.", Standing.Active => "A Developer is working on it.", Standing.InReview => "The Reviewer is checking it.", Standing.Blocked => "It cannot go on without you.",
        _ => "",
    };

    public static string Css(Standing s) => s.ToString().ToLowerInvariant();
    public static string Css(StageState s) => s.ToString().ToLowerInvariant();

    public static string Label(StageState s) => s switch
    {
        StageState.Idle => "Available", StageState.Waiting => "Waiting", StageState.Done => "Done", StageState.Current => "Active now", StageState.NeedsYou => "Needs you", StageState.Open => "Open cycle", _ => s.ToString(),
    };

    public static string Label(MemoryStatus s) => s.ToString();
    public static string Credits(double c) => CodexPricing.FormatCredits(c);
    public static string Usd(double credits) => CodexPricing.FormatUsd(credits / CodexPricing.CreditsPerUsd);
    public static string Tokens(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    public static string Elapsed(DateTime? since)
    {
        if (since is not { } s) return "";
        var d = DateTime.UtcNow - s.ToUniversalTime();
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes} min {d.Seconds} s" : $"{(int)d.TotalSeconds} s";
    }

    public static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
