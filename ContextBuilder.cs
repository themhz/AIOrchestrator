using System.Globalization;
using System.Text;

// The Context Builder (Phase 3): deterministic C#, no agent, no AI call. For a project contract run it selects what a Developer or a Reviewer
// needs from the approved blueprint (the single source of truth), the project memory and the board, and fits it into a budget in estimated
// tokens AND characters:
//  - Essential items (the task's requirements, every security or global constraint) are never shortened: when they do not fit with the rest of
//    the prompt, the step is refused with the reason (Refusal), never cut;
//  - Keep items (the task's components, its dependencies' reports) may shrink to their "[ID] title" line, never go;
//  - Optional items shrink first, lowest priority first, and then go.
// Every line carries its ID; a memory-derived line carries its status, so nothing Assumed or Outdated reads as verified.
public sealed record ContextBudget(int Tokens, int Chars)
{
    public const int MinTokens = 500, MaxTokens = 50_000;

    // the project's own budget (ProjectInfo.ContextTokens) or the profile's; characters = 4 x tokens
    public static ContextBudget For(ExecutionProfile profile, int? tokens = null)
    {
        var t = tokens ?? profile switch { ExecutionProfile.Economy => 1_500, ExecutionProfile.Quality => 6_000, _ => 3_000 };
        return new(t, t * 4);
    }
}

public enum ContextKeep { Essential, Keep, Optional }

public sealed record ContextItem(string Id, string Section, string Title, string Body, ContextKeep Keep, int Priority, string? Label = null);

public sealed record BuiltContext(string Text, IReadOnlyList<string> Ids, int Tokens, int Chars, string? Refusal);

public static partial class ContextBuilder
{
    public static readonly string[] Sections = ["Requirements", "Constraints", "Decisions", "Components", "Interfaces", "Dependencies", "Knowledge"];

    // Conservative and deterministic: a token is at most 4 bytes of UTF-8 (non-ASCII text counts more).
    public static int EstimateTokens(string text) => (Encoding.UTF8.GetByteCount(text) + 3) / 4;

    private enum Shown { Full, Title, Gone }

    // Fits the items into the budget, counting fixedText (the rest of the prompt, which is never cut) against it.
    public static BuiltContext Fit(IReadOnlyList<ContextItem> items, ContextBudget budget, string fixedText = "")
    {
        var shown = items.Select(_ => Shown.Full).ToArray();
        var (fixedTokens, fixedChars) = (EstimateTokens(fixedText), fixedText.Length);
        bool Over(string text) => EstimateTokens(text) + fixedTokens > budget.Tokens || text.Length + fixedChars > budget.Chars;
        var text = Render(items, shown);
        while (Over(text))
        {
            // the lowest priority first; on a tie the later item
            int Pick(Func<int, bool> can) => Enumerable.Range(0, items.Count).Where(can).OrderBy(i => items[i].Priority).ThenByDescending(i => i).DefaultIfEmpty(-1).First();
            var i = Pick(i => shown[i] == Shown.Full && items[i].Keep != ContextKeep.Essential && items[i].Body.Length > 0);
            if (i >= 0) shown[i] = Shown.Title;
            else if ((i = Pick(i => shown[i] != Shown.Gone && items[i].Keep == ContextKeep.Optional)) >= 0) shown[i] = Shown.Gone;
            else
            {
                var largest = items.Where(x => x.Keep == ContextKeep.Essential).OrderByDescending(x => x.Body.Length + x.Title.Length).FirstOrDefault();
                var c = CultureInfo.InvariantCulture;
                return new("", [], 0, 0, string.Create(c,
                    $"the task's essential context does not fit: with the rest of the prompt it needs {EstimateTokens(text) + fixedTokens:N0} estimated tokens ({text.Length + fixedChars:N0} characters), and the context budget is {budget.Tokens:N0} estimated tokens ({budget.Chars:N0} characters). Essential items are never cut: shorten {(largest is null ? "the task" : largest.Id)}, or raise the project's context budget."));
            }
            text = Render(items, shown);
        }
        var ids = Order(items).Where(i => shown[i] != Shown.Gone).Select(i => items[i].Id).ToList();
        return new(text, ids, EstimateTokens(text), text.Length, null);
    }

    // The items by section (in the fixed order; an unknown section after them), then in their given order.
    private static IEnumerable<int> Order(IReadOnlyList<ContextItem> items) =>
        Enumerable.Range(0, items.Count).OrderBy(i => Array.IndexOf(Sections, items[i].Section) is var s && s >= 0 ? s : Sections.Length).ThenBy(i => i);

    private static string Render(IReadOnlyList<ContextItem> items, Shown[] shown)
    {
        var sb = new StringBuilder();
        string? section = null;
        foreach (var i in Order(items).Where(i => shown[i] != Shown.Gone))
        {
            var x = items[i];
            if (x.Section != section) sb.Append(section = x.Section).Append(":\n");
            sb.Append('[').Append(x.Id).Append("] ").Append(OneLine(x.Title));
            if (x.Label is { Length: > 0 }) sb.Append(" (").Append(x.Label).Append(')');
            sb.Append('\n');
            if (shown[i] == Shown.Full && x.Body.Length > 0) sb.Append("  ").Append(x.Body.Trim().Replace("\r\n", "\n").Replace("\n", "\n  ")).Append('\n');
        }
        return sb.ToString();
    }

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();
}
