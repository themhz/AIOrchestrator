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

    // The adaptive budget: what the task needs and a tenth more, never past the maximum the person approved. null: it does not grow.
    public static ContextBudget? Expand(ContextBudget current, int needed, int? ceiling)
    {
        if (ceiling is not { } max || needed > max) return null;
        var t = (int)Math.Min(max, (needed * 11L + 9) / 10);
        return t > current.Tokens ? new(t, t * 4) : null;
    }
}

public enum ContextKeep { Essential, Keep, Optional }

// What a project contract run builds its prompts from: the memory (with the approved blueprint) and the budget.
// Ceiling: the most the budget may grow to (null: it does not); Expanded is told the budget a task ran with when it grew.
public sealed record PromptContext(ProjectMemory Memory, ContextBudget Budget, int? Ceiling = null, Action<int>? Expanded = null);

// The essentials of a task do not fit its budget: the step is refused (the task is Blocked with this reason), never cut.
public sealed class ContextRefusedException(string reason) : Exception(reason);

public sealed record ContextItem(string Id, string Section, string Title, string Body, ContextKeep Keep, int Priority, string? Label = null);

public sealed record BuiltContext(string Text, IReadOnlyList<string> Ids, int Tokens, int Chars, string? Refusal)
{
    public int NeededTokens { get; init; }       // when refused: the budget the essentials and the rest of the prompt would need
}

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
                    $"the task's essential context does not fit: with the rest of the prompt it needs {EstimateTokens(text) + fixedTokens:N0} estimated tokens ({text.Length + fixedChars:N0} characters), and the context budget is {budget.Tokens:N0} estimated tokens ({budget.Chars:N0} characters). Essential items are never cut: shorten {(largest is null ? "the task" : largest.Id)}, or raise the project's context budget."))
                { NeededTokens = Math.Max(EstimateTokens(text) + fixedTokens, (text.Length + fixedChars + 3) / 4) };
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

    // What a role needs for a task (role: implement or review), or null when the task names no requirement (a manual task, a board from before the
    // contracts): its prompt stays as it was. Without a board (a review prompt) the dependencies are not walked. Only APPROVED blueprint items are used for the architecture; never the plan text or an agent's prose.
    public static IReadOnlyList<ContextItem>? Select(string role, TaskItem task, TaskBoard? board, ProjectMemory memory)
    {
        if (task.Requirements.Count == 0) return null;
        var blueprint = memory.Blueprint;
        var byId = blueprint.ToDictionary(i => i.Id);
        // a requirement the blueprint no longer holds (reworded since the plan): today's prompt, never a context that lacks it
        if (task.Requirements.Any(id => !byId.TryGetValue(id, out var r) || r.Kind != BlueprintKind.Requirement)) return null;
        var reqs = task.Requirements.ToHashSet();
        var items = new List<ContextItem>();
        foreach (var id in task.Requirements.Distinct()) items.Add(new(id, "Requirements", byId[id].Text, "", ContextKeep.Essential, 0));

        var approved = blueprint.Where(i => i.Status == MemoryStatus.Approved).ToList();
        bool Touches(BlueprintItem i) => i.Refs.Count == 0 || i.Refs.Any(r => reqs.Contains(r) || task.Components.Contains(r));
        // the Architect's constraints name no requirement: each one holds for the whole project, so each is essential (a security one too)
        foreach (var k in approved.Where(i => i.Kind == BlueprintKind.Constraint && (i.Essential || Touches(i))))
            items.Add(new(k.Id, "Constraints", k.Text, "", ContextKeep.Essential, 0, k.Essential ? "security" : null));
        foreach (var d in approved.Where(i => i.Kind == BlueprintKind.Decision && Touches(i)))
            items.Add(Split(d.Id, "Decisions", d.Text, ContextKeep.Optional, 2));
        var components = task.Components.Distinct().Select(id => byId.GetValueOrDefault(id)).Where(c => c is { Kind: BlueprintKind.Component, Status: MemoryStatus.Approved }).ToList();
        foreach (var c in components)
            items.Add(new(c!.Id, "Components", ProjectManager.ComponentName(c.Text), c.Text + (c.Files.Count > 0 ? "\nFiles: " + string.Join(", ", c.Files) : ""), ContextKeep.Keep, 4));
        var names = components.Select(c => ProjectManager.ComponentName(c!.Text)).ToList();
        foreach (var x in approved.Where(i => i.Kind == BlueprintKind.Interface && names.Any(n => i.Text.Contains(n, StringComparison.Ordinal))))
            items.Add(Split(x.Id, "Interfaces", x.Text, ContextKeep.Optional, 1));

        // the dependencies, direct and indirect (every task the task builds on): their reports, labelled as reports - never their raw results
        var closure = new List<(TaskItem Task, bool Direct)>();
        var seen = new HashSet<string> { task.Id };
        var queue = new Queue<(string Id, bool Direct)>(task.Dependencies.Select(d => (d, true)));
        while (queue.Count > 0)
        {
            var (id, direct) = queue.Dequeue();
            if (!seen.Add(id) || board?.Get(id) is not { } dep) continue;
            closure.Add((dep, direct));
            foreach (var next in dep.Dependencies) queue.Enqueue((next, false));
        }
        if (role == "implement")
            foreach (var (dep, direct) in closure)
                // an indirect dependency: its title and files (what this task builds on, through the direct ones) - its summary is the direct ones' job
                items.Add(new(dep.Id, "Dependencies", dep.Title, dep.Report is not { } rep ? "" : direct ? ReportText(rep) : rep.FilesChanged.Count > 0 ? "Files: " + string.Join(", ", rep.FilesChanged) : "",
                              ContextKeep.Keep, direct ? 5 : 3,
                              (direct ? "" : "indirect dependency; ") + ReportLabel(dep, memory)));

        // the knowledge that concerns it (its requirements, its files, its dependencies), with its status; Outdated knowledge is left out
        var related = closure.Select(c => c.Task.Id).Append(task.Id).ToHashSet();
        foreach (var e in memory.Entries.Where(e => e.Layer == MemoryLayer.Knowledge && e.Status != MemoryStatus.Outdated
                                                     && (e.Refs.Any(reqs.Contains) || e.Files.Any(task.Files.Contains) || e.TaskId is { } t && related.Contains(t))))
            items.Add(Split(e.Id, "Knowledge", e.Text, ContextKeep.Optional, 0) with { Label = e.Status.ToString() });
        return items;
    }

    private static string ReportText(DeveloperReport r)
    {
        var sb = new StringBuilder("Summary: ").Append(r.Summary);
        if (r.FilesChanged.Count > 0) sb.Append("\nFiles: ").Append(string.Join(", ", r.FilesChanged));
        if (r.NotesForNext.Length > 0) sb.Append("\nNotes for the next task: ").Append(r.NotesForNext);
        return sb.ToString();
    }

    // What a dependency's report is worth: a report is the Developer's claim; the Reviewer's approval is what the app recorded, and it no longer
    // stands once freshness found the task's files changed
    private static string ReportLabel(TaskItem dep, ProjectMemory memory) =>
        (dep.Report is null ? "no report; " : "reported by its Developer; ")
        + (memory.CompletionOf(dep) is { Status: MemoryStatus.Outdated, OutdatedBecause: not null } ? "its files changed since its review"
           : dep.ReviewApproved ? "approved by the Reviewer" + (dep.BrowserNote is null ? "" : "; " + dep.BrowserNote) : dep.BrowserWaived ? "browser verification waived (not verified in a browser)" : "not reviewed");

    // A long text: its first 100 characters as the title, the whole text as the body (shown when it fits)
    private static ContextItem Split(string id, string section, string text, ContextKeep keep, int priority)
    {
        var line = OneLine(text);
        return line.Length <= 100 ? new(id, section, line, "", keep, priority) : new(id, section, line[..100].TrimEnd() + "…", text, keep, priority);
    }

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();
}
