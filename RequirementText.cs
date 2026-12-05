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

    // What two texts are compared by: whitespace collapsed, ends trimmed (case and words as written).
    public static string Normalize(string text) => Spaces().Replace(text ?? "", " ").Trim();

    // How alike two texts are: the Jaccard index of their lower-case word sets (0..1).
    public static double Similarity(string a, string b)
    {
        var x = Word().Matches(a.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        var y = Word().Matches(b.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (x.Count == 0 && y.Count == 0) return 1;
        return (double)x.Intersect(y).Count() / x.Union(y).Count();
    }
}
