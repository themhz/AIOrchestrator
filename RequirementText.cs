// Splits the Requirements text into requirement items, deterministically (no AI): one item per bullet or numbered line, per Markdown heading
// and per paragraph. The words are kept as written: only the bullet marker, the heading's '#'s and the whitespace around lines go.
//   - a line starting with -, *, •, + or "1." / "1)" starts an item (its continuation lines join it);
//   - a line starting with # is an item of its own;
//   - other lines form paragraphs: they join the current item, and a blank line ends it.
using System.Text.RegularExpressions;

public static partial class RequirementText
{
    [GeneratedRegex(@"^(?:[-*•+]|\d{1,4}[.)])\s+")] private static partial Regex Bullet();
    [GeneratedRegex(@"^#+\s*")] private static partial Regex Heading();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\w+")] private static partial Regex Word();

    // The Requirements as the person wrote them, for the agents that plan and judge (Architect, Project Manager, final review): each item is
    // marked with its ID ("[R3] ") where it starts - same text, same order, same headings; a repeated item shows its one ID in each place.
    // Nothing is redacted or reordered here (the stored items are). Recorded IDs that no item of the text matches are listed after it.
    public static string Annotate(string text, IEnumerable<BlueprintItem> blueprint)
    {
        var requirements = blueprint.Where(i => i.Kind == BlueprintKind.Requirement).OrderBy(i => i.Id.Length).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        var byText = new Dictionary<string, string>();
        foreach (var r in requirements) byText.TryAdd(Normalize(r.Text), r.Id);
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var shown = new HashSet<string>();
        foreach (var (item, line) in Split(text ?? ""))
        {
            if (!byText.TryGetValue(Normalize(Redaction.Redact(item).Trim()), out var id)) continue;
            shown.Add(id);
            var raw = lines[line - 1];
            var indent = raw.Length - raw.TrimStart().Length;
            var body = raw[indent..];
            var marker = Heading().Match(body) is { Success: true } h ? h : Bullet().Match(body);
            var at = indent + (marker.Success ? marker.Length : 0);
            lines[line - 1] = raw[..at] + $"[{id}] " + raw[at..];
        }
        var sb = new System.Text.StringBuilder(string.Join("\n", lines).Trim());
        var missing = requirements.Where(r => !shown.Contains(r.Id)).ToList();
        if (missing.Count > 0)
        {
            sb.Append("\n\nRecorded requirements not in the text above:");
            foreach (var r in missing) sb.Append($"\n- [{r.Id}] {r.Text}");
        }
        return sb.ToString();
    }

    public static IReadOnlyList<(string Text, int Line)> Split(string text)
    {
        var items = new List<(string Text, int Line)>();
        string? current = null;
        var start = 0;
        void Flush() { if (current is { Length: > 0 }) items.Add((current, start)); current = null; }
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) { Flush(); continue; }
            if (Heading().Match(line) is { Success: true } h)
            {
                Flush();
                (current, start) = (line[h.Length..].Trim(), i + 1);
                Flush();
                continue;
            }
            if (Bullet().Match(line) is { Success: true } b)
            {
                Flush();
                (current, start) = (line[b.Length..].Trim(), i + 1);
                continue;
            }
            if (current is null) (current, start) = (line, i + 1);
            else current += " " + line;
        }
        Flush();
        return items;
    }

    // ---- which requirements are mandatory (Phase 2: the Project Manager must cover each one with a task, or defer it with a reason) ----

    [GeneratedRegex(@"(?i)\b(optional|nice[- ]to[- ]have|if time permits)\b")] private static partial Regex OptionalWords();

    // The items that are Markdown headings (normalised): a heading names a part of the requirements, it is not one to build.
    public static IReadOnlySet<string> Headings(string text)
    {
        var set = new HashSet<string>();
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (Heading().Match(line) is { Success: true } h && Normalize(line[h.Length..]) is { Length: > 0 } name) set.Add(name);
        }
        return set;
    }

    // Mandatory unless it is a heading, introduces a list (ends with ':'), or says it is optional ("optional", "nice to have", "if time permits").
    public static bool IsMandatory(string itemText, IReadOnlySet<string> headings)
    {
        var text = Normalize(itemText);
        return text.Length > 0 && !headings.Contains(text) && !text.EndsWith(':') && !OptionalWords().IsMatch(text);
    }

    // A requirement that says it is optional (not a heading or a list label, which are not requirements to build at all).
    public static bool IsOptional(string itemText, IReadOnlySet<string> headings)
    {
        var text = Normalize(itemText);
        return text.Length > 0 && !headings.Contains(text) && !text.EndsWith(':') && OptionalWords().IsMatch(text);
    }

    // What two texts are compared by: whitespace collapsed, ends trimmed (case and words as written).
    public static string Normalize(string text) => Spaces().Replace(text ?? "", " ").Trim();

    // Words that every requirement shares ("the app must ..."): they say nothing about WHICH requirement it is, so they do not count as alike.
    private static readonly HashSet<string> Filler = ["a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "by", "be", "is", "are", "can", "could",
        "must", "should", "shall", "will", "may", "it", "its", "as", "at", "from", "that", "this", "these", "those", "all", "any", "each", "has", "have"];

    // The words of a text, lower-case, in order: two texts with the same words differ only in case, punctuation, spacing or bullet style.
    public static string WordKey(string text) => string.Join(' ', Word().Matches((text ?? "").ToLowerInvariant()).Select(m => m.Value));

    // The words that tell one requirement from another (lower-case, without the filler words).
    public static HashSet<string> ContentWords(string text) => Word().Matches((text ?? "").ToLowerInvariant()).Select(m => m.Value).Where(w => !Filler.Contains(w)).ToHashSet();

    // How alike two texts are: the Jaccard index of their content-word sets (0..1), and how many content words they share.
    public static (double Similarity, int Shared) Compare(string a, string b)
    {
        var (x, y) = (ContentWords(a), ContentWords(b));
        if (x.Count == 0 || y.Count == 0) return (0, 0);
        var shared = x.Intersect(y).Count();
        return ((double)shared / x.Union(y).Count(), shared);
    }
}
