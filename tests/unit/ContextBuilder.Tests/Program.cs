// Tests of the Context Builder (ContextBuilder.cs): the budget in estimated tokens and characters, the deterministic fitting (Essential never
// shortened, Keep shrinks to its ID line, Optional may go), the refusal when the essentials do not fit, and the selection per role from the
// approved blueprint, the memory and the board. No agents, no network; the freshness tests use a temporary folder.
// Run: dotnet run --project tests/unit/ContextBuilder.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

Console.WriteLine("1. the budget and the fitting");
{
    Check(ContextBuilder.EstimateTokens("abcd") == 1 && ContextBuilder.EstimateTokens("abcde") == 2 && ContextBuilder.EstimateTokens("αβγδ") == 2 && ContextBuilder.EstimateTokens("") == 0,
          "estimated tokens = UTF-8 bytes / 4, rounded up (Greek counts double)");
    Check(ContextBudget.For(ExecutionProfile.Economy) == new ContextBudget(1_500, 6_000) && ContextBudget.For(ExecutionProfile.Balanced) == new ContextBudget(3_000, 12_000)
          && ContextBudget.For(ExecutionProfile.Quality) == new ContextBudget(6_000, 24_000) && ContextBudget.For(ExecutionProfile.Economy, 2_000) == new ContextBudget(2_000, 8_000),
          "the profile's budget, or the project's own (characters = 4 x tokens)");

    ContextItem It(string id, string section, int priority, ContextKeep keep = ContextKeep.Optional, int body = 100, string? label = null) =>
        new(id, section, "title " + id, new string('b', body), keep, priority, label);
    var items = new[] { It("R1", "Requirements", 0, ContextKeep.Essential), It("D1", "Decisions", 2), It("D2", "Decisions", 1), It("C1", "Components", 4, ContextKeep.Keep) };
    var roomy = ContextBuilder.Fit(items, new ContextBudget(10_000, 40_000));
    Check(roomy.Refusal is null && roomy.Text.Contains("[R1] title R1") && roomy.Text.Split(new string('b', 100)).Length - 1 == 4 && roomy.Ids.SequenceEqual(["R1", "D1", "D2", "C1"]),
          "under budget: every item whole, its ID listed: " + string.Join(",", roomy.Ids));
    Check(roomy.Tokens == ContextBuilder.EstimateTokens(roomy.Text) && roomy.Chars == roomy.Text.Length, "the sizes are the text's");
    Check(roomy.Text.IndexOf("Requirements:") < roomy.Text.IndexOf("Decisions:") && roomy.Text.IndexOf("Decisions:") < roomy.Text.IndexOf("Components:"), "sections in a fixed order");

    var full = ContextBuilder.Fit(items, new ContextBudget(10_000, 40_000)).Chars;
    var tight = ContextBuilder.Fit(items, new ContextBudget(10_000, full - 50));
    Check(tight.Refusal is null && tight.Chars <= full - 50 && tight.Text.Contains("[D2] title D2") && !tight.Text.Contains("[D2] title D2\n  b") && tight.Text.Contains("[D1] title D1\n  b"),
          "over budget: the lowest priority shrinks to its ID line first:\n" + tight.Text);
    var tighter = ContextBuilder.Fit(items, new ContextBudget(10_000, 190));
    Check(tighter.Refusal is null && tighter.Chars <= 190 && tighter.Text.Contains("[R1] title R1\n  " + new string('b', 100)) && tighter.Text.Contains("[C1] title C1") && !tighter.Text.Contains("[D2]"),
          "then Optional items go, Keep stays as its ID line, Essential stays whole:\n" + tighter.Text);
    var fixedText = new string('f', 200);
    var withFixed = ContextBuilder.Fit(items, new ContextBudget(10_000, full + 100), fixedText);
    Check(withFixed.Chars + fixedText.Length <= full + 100 && withFixed.Chars < full, "the fixed part of the prompt counts against the budget");

    var refused = ContextBuilder.Fit([It("R1", "Requirements", 0, ContextKeep.Essential, 2_000), It("K1", "Constraints", 0, ContextKeep.Essential, 50)], new ContextBudget(300, 1_200));
    Check(refused.Refusal is { } why && why.Contains("R1") && why.Contains("estimated tokens") && why.Contains("300") && why.Contains("1,200") && refused.Text == "",
          "essentials that do not fit: refused, naming the largest one and both budgets: " + refused.Refusal);
    var tokensBind = ContextBuilder.Fit([It("R1", "Requirements", 0, ContextKeep.Essential, 0) with { Body = new string('α', 600) }], new ContextBudget(200, 10_000));
    Check(tokensBind.Refusal is not null, "the token budget binds on its own (600 Greek letters = 300 tokens > 200)");

    Check(ContextBuilder.Fit(items, new ContextBudget(10_000, full - 50)).Text == tight.Text, "deterministic: the same input gives the same text");
    Check(tight.Text.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("  ")).All(l => l.StartsWith('[') || l.EndsWith(':')), "every line is a section header, an [ID] line or its indented body");
    Check(ContextBuilder.Fit([It("E4", "Knowledge", 0, label: "Assumed")], new ContextBudget(10_000, 40_000)).Text.Contains("[E4] title E4 (Assumed)"), "a label stays on the ID line");
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
