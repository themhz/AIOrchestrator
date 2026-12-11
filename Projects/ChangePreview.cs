// What a planned change would do, in words, before the person confirms it: names of features and of the work, never ids (those stay in the technical details).
using System.Text.RegularExpressions;

public sealed record PreviewTask(string Id, string Title, IReadOnlyList<string> Criteria);
public sealed record ChangePreview(string HowFound, IReadOnlyList<string> Features, IReadOnlyList<string> Parts, IReadOnlyList<string> Redo, IReadOnlyList<string> Check,
                                   IReadOnlyList<string> Told, IReadOnlyList<PreviewTask> Tasks, int MemoryNotes, int TestResults, int Untouched, string? Rewrite)
{
    private static readonly Regex Prefix = new(@"\A(?:Fix|Re-check) CH\d+(?: \((\d+/\d+)\))?: ", RegexOptions.CultureInvariant);

    // A stored note or line with each task and requirement or component id that exists replaced by its name (the ids stay in the technical details).
    private static readonly Regex Ids = new(@"\btask-[1-9]\d{0,5}\b|\b[RC][1-9]\d{0,5}\b", RegexOptions.CultureInvariant);

    public static string Readable(TaskBoard board, ProjectMemory? memory, string? text)
    {
        if (string.IsNullOrEmpty(text) || !Ids.IsMatch(text)) return text ?? "";
        var names = new Dictionary<string, string>();
        foreach (var o in FeatureCatalog.Of(board, memory)) names.TryAdd(o.Id, o.Name);
        return Ids.Replace(text, m => names.TryGetValue(m.Value, out var name) ? $"\"{name}\""
            : board.Get(m.Value) is { } t ? $"\"{FeatureCatalog.Name(Prefix.Replace(t.Title, ""))}\"" : m.Value);
    }

    public static ChangePreview Of(TaskBoard board, ProjectMemory? memory, Change c)
    {
        var names = new Dictionary<string, string>();
        foreach (var o in FeatureCatalog.Of(board, memory)) names.TryAdd(o.Id, o.Name);
        string Work(string id) => board.Get(id) is { } t ? FeatureCatalog.Name(Prefix.Replace(t.Title, "")) : "work that is no longer on the board";
        IReadOnlyList<string> Named(IEnumerable<string> ids) => [.. ids.Distinct().Where(names.ContainsKey).Select(id => names[id])];

        var direct = c.Direct.Select(board.Get).Where(t => t is not null).Select(t => t!).ToList();
        var how = c.Analysis?.FoundBy switch
        {
            "you" => "You chose them.",
            "words" => "Suggested from the words of your description.",
            "text" => "Named in your description.",
            "ai" => "An AI analysis of your description" + (string.IsNullOrWhiteSpace(c.Analysis.Why) ? "." : ": " + ReportText.Plain(c.Analysis.Why)),
            "new" => "You said this is something new.",
            _ => "Worked out from what the request names.",
        };
        var redone = c.Direct.Concat(c.AtRisk.Select(r => r.TaskId)).ToHashSet();
        var tasks = c.Corrective.Select(board.Get).Where(t => t is not null).Select(t => t!).ToList();
        var fixes = board.Project.Changes.SelectMany(x => x.Corrective.Concat(x.Rechecks.Select(r => r.Split('=').Last()))).ToHashSet();
        return new ChangePreview(how,
            Named(c.Requirements.Concat(direct.SelectMany(t => t.Requirements))),
            Named(c.Components.Concat(direct.SelectMany(t => t.Components))),
            [.. c.Direct.Select(Work)],
            [.. c.AtRisk.Where(r => r.State != AtRiskTask.Cleared).Select(r => Work(r.TaskId))],
            [.. c.Open.Select(Work)],
            [.. tasks.Select(t => new PreviewTask(t.Id, (Prefix.Match(t.Title) is { Success: true } m && m.Groups[1].Success ? $"Part {m.Groups[1].Value}: " : "") + Work(t.Id),
                                                  [.. t.AcceptanceCriteria.Select(ReportText.Plain)]))],
            c.Entries.Count, c.Evidence.Count,
            board.Tasks.Count(t => t.State == TaskState.Completed && !fixes.Contains(t.Id) && !redone.Contains(t.Id)),
            c.RequirementId is { } id && c.RequirementText is { } reads ? $"\"{(names.TryGetValue(id, out var name) ? name : "A requirement")}\" will read: {reads}" : null);
    }
}
