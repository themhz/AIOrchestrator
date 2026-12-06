// No-progress detection (Part 2, Phase 4, amendment A8): counts MEANINGFUL progress, not activity. After each rejection of a task the Reviewer's
// assessment is boiled down to a signature (the criteria not met, the tests failed, the problems with their file), and the task's covered files
// are fingerprinted. A round is progress when ANY of these holds against the previous rejection:
//   - a criterion is met now that was not;
//   - the failure is a different one (another signature);
//   - a meaningful file change: the content of a covered file changed. Touching a file without changing it, or changing only its whitespace, is not.
// Otherwise the same failure came back: `Repeats` counts those rounds, and when it reaches the project's limit (ProjectInfo.StallRounds, 0 = off, 2 to 5,
// default 2) the task is Blocked with the reason instead of burning more rounds. Deterministic C# only: no agent is asked.
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public sealed class ProgressState
{
    public string Signature { get; set; } = "";                   // sha256 of the failure
    public string Summary { get; set; } = "";                     // the first thing that failed, for the message
    public int Repeats { get; set; }                              // consecutive rejections with this failure and no progress (1 = the first)
    public List<string> Met { get; set; } = [];                   // the criteria the last assessment found met
    public Dictionary<string, string>? Hashes { get; set; }       // whitespace-insensitive content hashes of the covered files at the last rejection
}

public static partial class ProgressTracker
{
    public const int MaxHashes = 500, MaxFileBytes = 1_000_000;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public static bool Valid(ProgressState s) =>
        s is not null && Regex.IsMatch(s.Signature ?? "", "^[0-9a-f]{64}$") && (s.Summary?.Length ?? 0) <= 300 && s.Repeats is >= 0 and <= 1000
        && s.Met is { Count: <= 100 } && s.Met.All(m => Regex.IsMatch(m ?? "", @"^AC[1-9][0-9]{0,2}$"))
        && (s.Hashes is null || s.Hashes.Count <= MaxHashes && s.Hashes.All(kv => CheckpointPolicy.SafeRelative(kv.Key) == kv.Key && Regex.IsMatch(kv.Value ?? "", "^[0-9a-f]{64}$|^absent$")));

    // The files a task covers: its planned files and the files its Developer reported (safe, relative, not excluded).
    public static IReadOnlyList<string> TaskFiles(TaskItem task, IReadOnlyList<string>? excludes) =>
        [.. task.Files.Concat(task.Report?.FilesChanged ?? []).Select(CheckpointPolicy.Listed).Where(f => f is not null && !CheckpointPolicy.IsExcluded(f, excludes)).Select(f => f!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // What failed, as one string and a short summary of the first item. A report decides; without one (an approval that contradicted itself) the feedback does.
    public static (string Signature, string Summary) Signature(ReviewReport? report, string feedback)
    {
        var parts = new List<string>();
        var first = "";
        if (report is not null)
        {
            parts.AddRange(report.Criteria.Where(c => !c.Met).Select(c => "unmet:" + c.Id));
            parts.AddRange(report.Tests.Where(t => t.Result == "failed").Select(t => "failed:" + t.Id));
            parts.AddRange(report.Problems.Select(p => $"problem:{p.Criterion}|{p.File}|{Normalize(p.Problem)}"));
            first = report.Problems.FirstOrDefault()?.Problem ?? (report.Criteria.FirstOrDefault(c => !c.Met) is { } c ? c.Id + " is not met" : report.Tests.FirstOrDefault(t => t.Result == "failed") is { } t ? t.Id + " failed" : report.Feedback);
        }
        if (parts.Count == 0) { parts.Add("feedback:" + Normalize(feedback)); first = feedback; }
        parts.Sort(StringComparer.Ordinal);
        return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts)))).ToLowerInvariant(), Short(first));
    }

    private static string Normalize(string text) => Spaces().Replace(text.Trim().ToLowerInvariant(), " ");
    private static string Short(string text) { text = Spaces().Replace(text.Trim(), " "); return text.Length <= 160 ? text : text[..159] + "…"; }

    // The whitespace-insensitive content hashes of these files under <root> (the workspace, or a task's worktree). A file that is missing is "absent";
    // one that cannot be read is left out (no signal). Text up to 1 MB is hashed without its whitespace; anything else (binary, larger) as it is.
    public static Dictionary<string, string> HashFiles(string root, IEnumerable<string> files)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var top = Path.GetFullPath(root).TrimEnd('\\', '/');
        foreach (var rel in files.Take(MaxHashes))
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(top, rel.Replace('/', '\\')));
                if (!full.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                var info = new FileInfo(full);
                if (!info.Exists) { result[rel] = "absent"; continue; }
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > 5 * 1024 * 1024) continue;
                var bytes = File.ReadAllBytes(full);
                if (bytes.Length <= MaxFileBytes && !bytes.Contains((byte)0))
                    bytes = Encoding.UTF8.GetBytes(Spaces().Replace(Encoding.UTF8.GetString(bytes), ""));
                result[rel] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { /* no signal for this file */ }
        }
        return result;
    }

    // Judges the rejection that just happened. limit: the project's no-progress limit (0 = off). Returns the new state, whether it was progress, and
    // - when the limit is reached - why the task should be Blocked.
    public static (ProgressState Next, bool Progress, string? Stall) Judge(ProgressState? previous, ReviewReport? report, string feedback, IReadOnlyDictionary<string, string>? hashes, int limit)
    {
        var (signature, summary) = Signature(report, feedback);
        var met = report is null ? (previous?.Met ?? []) : [.. report.Criteria.Where(c => c.Met).Select(c => c.Id).Order(StringComparer.Ordinal)];
        var progress = previous is null
            || met.Except(previous.Met).Any()
            || signature != previous.Signature
            || (hashes is not null && previous.Hashes is not null && !SameHashes(hashes, previous.Hashes));
        var next = new ProgressState { Signature = signature, Summary = summary, Met = met, Hashes = hashes is null ? null : new(hashes), Repeats = progress ? 1 : previous!.Repeats + 1 };
        var stall = limit >= 2 && !progress && next.Repeats >= limit
            ? $"No progress: the same failure (\"{summary}\") came back {next.Repeats} times in a row with no criterion newly met and no meaningful file change. Change something (or the plan), then move the task back to Pending; the limit is in the project panel."
            : null;
        return (next, progress, stall);
    }

    private static bool SameHashes(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
}
