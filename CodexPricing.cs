using System.Globalization;

// The model, reasoning effort and speed Codex reports for a run, from its EFFECTIVE configuration (`config/read`, see SecurityConfig).
// Null = Codex did not say. Speed is the service tier as reported: null/"default" = Standard, "priority" = Fast.
public sealed record ModelInfo(string? Model, string? Effort, string? Speed);

// What one agent run is estimated to cost. Credits/Usd are null when it cannot be priced; Unavailable then says why.
// An ESTIMATE from reported tokens and the public price list: never an actual subscription charge.
public sealed record RunCost(string? Model, string? Effort, string? Speed, double? Credits, double? Usd, string? Unavailable)
{
    // "gpt-6.2-sol · reasoning high · Standard", with "n/a" for what Codex did not report; "Not available" without a model.
    public string Describe() => Model is null ? "Not available"
        : $"{Model} · reasoning {Effort ?? "n/a"} · {CodexPricing.SpeedName(Speed)}";
}

// The estimated cost of a whole execution (the sum of the runs that could be priced).
public sealed record TotalCost(double Credits, double Usd, int PricedRuns, int UnpricedRuns, string Basis);

// Estimated cost from the OFFICIAL Codex price list (https://learn.chatgpt.com/docs/pricing, Standard speed, credits per 1M tokens),
// read on 2026-12-01. Cached and uncached input are priced separately; reasoning effort is shown but does not change the per-token price
// (the page does not say it does). Anything not on the list (unknown model, unknown speed multiplier, no token usage) is "Not available".
public static class CodexPricing
{
    public const string Source = "https://learn.chatgpt.com/docs/pricing";
    public const string AsOf = "2026-12-01";

    // The page publishes USD rates for two models next to their credit rates (GPT-6.2 Astra $8 / $0.40 / $40 against 200 / 10 / 1000 credits;
    // GPT-6.2 Sol $2 / $0.10 / $10 against 50 / 2.5 / 250): both are exactly 25 credits per USD. That ratio gives the USD-equivalent.
    public const double CreditsPerUsd = 25;

    public const string Note = "Estimate: tokens reported by Codex x the public Codex price list (" + Source + ", as of " + AsOf + "; 25 credits = $1 USD-equivalent). " +
        "It is NOT your actual subscription charge: ChatGPT plans have their own usage limits.";

    private sealed record Rate(double Input, double Cached, double Output, double? Fast);

    // model slug (as Codex reports it: the page's name in lower case with hyphens) -> credits per 1M tokens, and the Fast multiplier if the page gives one
    private static readonly Dictionary<string, Rate> Rates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-6.2-astra"] = new(200, 10, 1000, 2), ["gpt-6-astra"] = new(250, 25, 1250, 2),
        ["gpt-6.2-sol"] = new(50, 2.5, 250, 2), ["gpt-6.1-sol"] = new(50, 2.5, 250, 2), ["gpt-6-sol"] = new(50, 5, 250, 2),
        ["gpt-6.1-terra"] = new(25, 1.25, 125, 2), ["gpt-6-luna"] = new(2.5, 0.25, 12.5, 2),
        ["gpt-5.6-sol"] = new(100, 10, 500, null), ["gpt-5.6-terra"] = new(50, 5, 300, null), ["gpt-5.6-luna"] = new(5, 0.5, 30, null),
        ["daybreak-blue"] = new(100, 10, 500, null), ["daybreak-red"] = new(312.5, 31.25, 1875, null),
        ["gpt-6-rosalind-research"] = new(250, 25, 1250, null), ["gpt-5.5-rosalind-research"] = new(125, 12.5, 625, null), ["gpt-5.5-rosalind-discovery"] = new(125, 12.5, 625, null),
    };

    public static string SpeedName(string? tier) => tier switch
    {
        null or "" or "default" or "standard" => "Standard",
        "priority" or "fast" => "Fast",
        _ => tier,
    };

    // The estimate for one run. Never throws: whatever is unknown makes it "Not available" with the reason.
    public static RunCost Estimate(ModelInfo? info, TokenUsage? usage)
    {
        var (model, effort, speed) = (info?.Model, info?.Effort, info?.Speed);
        RunCost No(string why) => new(model, effort, speed, null, null, why);

        if (string.IsNullOrWhiteSpace(model)) return No("the model is not known");
        if (!Rates.TryGetValue(model.Trim(), out var rate)) return No($"no official price for model '{model}'");
        if (usage is null) return No("Codex reported no token usage");
        var multiplier = SpeedName(speed) switch
        {
            "Standard" => 1.0,
            "Fast" => rate.Fast,
            _ => null,
        };
        if (multiplier is null) return No($"no official price for {SpeedName(speed)} speed of {model}");

        // Codex reports the cached tokens as part of the input tokens: the rest is the uncached input.
        var cached = Math.Min(Math.Max(usage.CachedInputTokens, 0), usage.InputTokens);
        var uncached = usage.InputTokens - cached;
        var credits = (uncached * rate.Input + cached * rate.Cached + usage.OutputTokens * rate.Output) / 1_000_000 * multiplier.Value;
        return new(model, effort, speed, credits, credits / CreditsPerUsd, null);
    }

    public static string FormatCredits(double credits) => credits.ToString(credits >= 1 ? "0.00" : "0.0000", CultureInfo.InvariantCulture);
    public static string FormatUsd(double usd) => usd.ToString(usd >= 1 ? "0.00" : "0.0000", CultureInfo.InvariantCulture);
}
