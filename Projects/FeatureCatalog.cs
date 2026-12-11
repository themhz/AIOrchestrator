// What a person can point at when asking for a change: the features and rules of the blueprint, the parts of the application and the work that was done, each by a
// readable name (internal ids are the values behind the names, never what is read or typed). And the suggestion of features from the words of a description:
// plain C#, no agent. A suggestion is only a suggestion: it is shown in the impact preview and nothing starts before the person confirms it.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

public enum FeatureKind { Feature, Rule, Part, Work }
public sealed record FeatureOption(string Id, string Name, string Detail, FeatureKind Kind, string Area);
// Strong: enough words of the description point at it to use it without asking an AI.
public sealed record FeatureMatch(FeatureOption Option, double Score, IReadOnlyList<string> Words, bool Strong);

public static partial class FeatureCatalog
{
    public const string PartsArea = "Parts of the application", WorkArea = "Work done";
    private const int MaxName = 90;

    [GeneratedRegex(@"(?<=[.!?;])\s")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")] private static partial Regex Camel();
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();

    // The first sentence of a text without the app's ids, cut at a word.
    public static string Name(string? text)
    {
        var plain = ReportText.Plain(text);
        if (SentenceEnd().Match(plain) is { Success: true, Index: >= 15 } end) plain = plain[..end.Index];
        plain = plain.TrimEnd('.', ';', ':', ' ');
        if (plain.Length > MaxName) plain = plain[..(plain.LastIndexOf(' ', MaxName) is var space and > 40 ? space : MaxName)] + "…";
        return plain.Length == 0 ? "(no name)" : plain;
    }

    public static IReadOnlyList<FeatureOption> Of(TaskBoard board, ProjectMemory? memory)
    {
        var list = new List<FeatureOption>();
        foreach (var (item, area, rule) in ProjectReport.Requirements(memory))
            list.Add(new(item.Id, Name(item.Text), item.Text, rule ? FeatureKind.Rule : FeatureKind.Feature, area));
        foreach (var c in (memory?.Blueprint ?? []).Where(i => i.Kind == BlueprintKind.Component))
            list.Add(new(c.Id, Name(ProjectManager.ComponentName(c.Text)), c.Text, FeatureKind.Part, PartsArea));
        var corrective = board.Project.Changes.SelectMany(c => c.Corrective.Concat(c.Rechecks.Select(x => x.Split('=').Last()))).ToHashSet();
        foreach (var t in board.Tasks.Where(t => t.State != TaskState.Proposed && !corrective.Contains(t.Id)))
            list.Add(new(t.Id, Name(t.Title), t.Title, FeatureKind.Work, WorkArea));
        // two things with the same name are told apart by their area and a number
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Count; i++)
        {
            var name = list[i].Name;
            if (!seen.TryAdd(name, 1)) list[i] = list[i] with { Name = $"{name} ({list[i].Area}, {++seen[name]})" };
        }
        return list;
    }

    // ---- suggestions -----------------------------------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Stop = new(("a an the and or of to in on for with by be is are was can could must should shall will may might it its as at from that this these those all any each has have had " +
        "i we you they my our their me us them not no but when after before so if then than also very more most some one two new add make made want need show please fix change update work better good bad thing " +
        "wrong problem issue bug feature application app system user page button screen does doesn don isn cannot can now still again only just like get use see something anything everything here there what which " +
        "who how why where into over under about during keep every other instead does did done way able lets let " +
        "το τα η ο οι και να με σε στο στη στην στον στα για που από ότι δεν θα του της των τον την ένα μια ένας είναι θέλω πρέπει κάνει κάνω όταν μετά πριν όχι αλλά πως μου μας σας τους αυτό αυτή αυτός").Split(' ').Select(Stem));

    // A word in the form two spellings of it share: no accents, lower-case, no English ending; a long Greek word keeps only its beginning.
    private static string Stem(string word)
    {
        var plain = new string([.. word.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
        if (plain.Length == 0) return plain;
        if (plain[0] > 'z') return plain.Length > 5 ? plain[..^2] : plain;
        if (plain.Length > 4 && plain.EndsWith("ies", StringComparison.Ordinal)) plain = plain[..^3] + "y";
        else if (plain.Length > 5 && plain.EndsWith("ing", StringComparison.Ordinal)) plain = plain[..^3];
        else if (plain.Length > 4 && plain.EndsWith("ed", StringComparison.Ordinal)) plain = plain[..^2];
        else if (plain.Length > 3 && plain.EndsWith('s') && !plain.EndsWith("ss", StringComparison.Ordinal)) plain = plain[..^1];
        if (plain.Length > 3 && plain.EndsWith('e')) plain = plain[..^1];
        if (plain.Length > 3 && plain[^1] == plain[^2] && !"aeiouls".Contains(plain[^1])) plain = plain[..^1];   // shopping -> shop
        return plain;
    }

    private static HashSet<string> Words(string? text) =>
        [.. Word().Matches(Camel().Replace(text ?? "", " ")).Select(m => Stem(m.Value)).Where(w => w.Length >= 3 && !w.All(char.IsDigit) && !Stop.Contains(w))];

    public static IReadOnlyList<FeatureMatch> Suggest(TaskBoard board, ProjectMemory? memory, string? text, int max = 6)
    {
        var query = Words(text);
        if (query.Count == 0) return [];
        var tasks = board.Tasks.Where(t => t.State != TaskState.Proposed).ToList();
        // what each candidate says about itself, and what the work that builds it says (task titles, file names)
        var candidates = Of(board, memory).Where(o => o.Kind is FeatureKind.Feature or FeatureKind.Part).Select(o =>
        {
            var builders = tasks.Where(t => (o.Kind == FeatureKind.Part ? t.Components : t.Requirements).Contains(o.Id)).ToList();
            var related = Words(string.Join(' ', builders.Select(t => t.Title).Concat(builders.SelectMany(ImpactAnalysis.FilesOf).Select(f => Path.GetFileNameWithoutExtension(f)))));
            var own = Words(o.Detail);
            related.ExceptWith(own);
            return (Option: o, Own: own, Related: related);
        }).ToList();
        if (candidates.Count == 0) return [];
        var frequency = query.ToDictionary(w => w, w => candidates.Count(c => c.Own.Contains(w)));
        double Weight(string w) => Math.Log(1 + (double)candidates.Count / Math.Max(1, frequency[w]));
        var matches = candidates.Select(c =>
        {
            var own = query.Where(c.Own.Contains).ToList();
            var related = query.Where(c.Related.Contains).ToList();
            var strong = own.Count >= 2 || own.Count == 1 && frequency[own[0]] == 1 && own[0].Length >= 4 || own.Count + related.Count >= 3;
            return new FeatureMatch(c.Option, own.Sum(w => 2 * Weight(w)) + related.Sum(Weight), [.. own, .. related], strong);
        }).Where(m => m.Score > 0).OrderByDescending(m => m.Score).ToList();
        if (matches.Count == 0) return [];
        var floor = matches[0].Score * 0.4;
        return [.. matches.Where(m => m.Score >= floor).Take(max)];
    }
}
