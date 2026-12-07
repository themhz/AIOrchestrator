using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// What a browser run found, kept as project evidence (Part 3), the way TestEvidence keeps the tests the app observed passing:
//  - one record per run (BE1, BE2, ...) with the verdict per viewport, the findings (redacted, cut) and the screenshots' file names;
//  - a fingerprint of the files the task covers (TestEvidence's own hashing), so a record stops holding when they change: it is kept for the history and never
//    counted as evidence again;
//  - only a record whose outcome is Passed, that still holds, ever verifies an acceptance criterion (Passing). A Failed or Infrastructure record never does.
// The records are redacted, capped (200 records, 100 screenshots, oldest first) and written atomically; a damaged file is ignored and never overwritten.
// The screenshots are PNG files in this app's own project folder (never in the workspace, never in a checkpoint); a name is checked before any file is read.
public sealed class BrowserViewportRecord
{
    public int Width { get; set; }
    public bool Passed { get; set; }
    public int StepsDone { get; set; }
    public int StepsTotal { get; set; }
    public List<BrowserFinding> Findings { get; set; } = [];
}

public sealed class BrowserShotRecord { public int Width { get; set; } public string Name { get; set; } = ""; public string File { get; set; } = ""; }

public sealed class BrowserRecord
{
    public string Id { get; set; } = "";                     // BE1, BE2, ...
    public string TaskId { get; set; } = "";
    public string Spec { get; set; } = "";                   // the spec file's name
    public List<string> Covers { get; set; } = [];           // the acceptance criteria the spec says it is evidence for
    public string Outcome { get; set; } = "";                // Passed | Failed | Infrastructure
    public string? Infra { get; set; }
    public string? InfraDetail { get; set; }
    public DateTime At { get; set; }
    public long Ms { get; set; }
    public List<BrowserViewportRecord> Viewports { get; set; } = [];
    public List<BrowserShotRecord> Shots { get; set; } = [];
    public List<string> Expected { get; set; } = [];             // pages the run expected to answer with an error status (declared by the spec or accepted by the person)
    public Dictionary<string, string> Files { get; set; } = [];   // fingerprint of the task's files when it ran
    public string? InvalidatedBy { get; set; }
    public string? Print { get; set; }                           // the whole project's code it ran on (a sweep before the final review); none for a task's own check

    public bool Passed => Outcome == nameof(BrowserOutcome.Passed);
}

public sealed class BrowserEvidence(string indexPath, string shotsFolder, string workspace, IReadOnlyList<string>? userExcludes = null)
{
    public const int MaxRecords = 200, MaxShots = 100;
    public const long MaxShotBytes = 1_500_000;
    private static readonly object Gate = new();
    private static readonly Regex IdPattern = new(@"\ABE\d{1,7}\z"), FilePattern = new(@"\ABE\d{1,7}-\d{3,4}-[A-Za-z0-9_-]{1,40}\.png\z");

    public bool Damaged { get; private set; }
    private sealed class IndexFile { public int NextNumber { get; set; } = 1; public List<BrowserRecord> Items { get; set; } = []; }

    private IndexFile Read()
    {
        Damaged = false;
        if (!File.Exists(indexPath)) return new IndexFile();
        try
        {
            if (new FileInfo(indexPath).Length > 20_000_000) { Damaged = true; return new IndexFile(); }
            var index = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(indexPath));
            if (index?.Items is null || index.Items.Any(r => !Valid(r))) { Damaged = true; return new IndexFile(); }
            return index;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Damaged = true; return new IndexFile(); }
    }

    private static bool Valid(BrowserRecord r) =>
        r is not null && IdPattern.IsMatch(r.Id ?? "") && Regex.IsMatch(r.TaskId ?? "", @"^task-\d{1,6}$") && Enum.TryParse<BrowserOutcome>(r.Outcome, out _)
        && r.Viewports is { Count: <= 3 } && r.Shots is { Count: <= 30 } && r.Shots.All(s => FilePattern.IsMatch(s.File ?? "")) && r.Files is { Count: <= 2000 } && r.Covers is { Count: <= 20 } && r.Expected is { Count: <= BrowserSpec.MaxSteps };

    public IReadOnlyList<BrowserRecord> Load() { lock (Gate) return [.. Read().Items]; }

    private (IReadOnlyDictionary<string, string>? Print, string? Why) Fingerprint(IReadOnlyCollection<string> files)
    {
        if (files.Count == 0) return (null, "no files are known for the task");
        var helper = new TestEvidence("", workspace);
        var print = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var (hash, why) = helper.HashFile(f);
            if (why is not null) return (null, why);
            print[f] = hash!;
        }
        return (print, null);
    }

    // Stores one run. The fingerprint is best effort: with none (no files known) the record is kept but never "holds".
    public BrowserRecord? Record(TaskItem task, string specName, BrowserSpec spec, BrowserRunResult result, string? codePrint = null)
    {
        var (print, _) = Fingerprint(ProgressTracker.TaskFiles(task, userExcludes));
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return null;
            var id = "BE" + index.NextNumber++;
            var record = new BrowserRecord
            {
                Id = id, Print = codePrint, TaskId = task.Id, Spec = Alert.Clean(specName, 80), Covers = [.. spec.Covers], Outcome = result.Outcome.ToString(), Infra = result.Infra?.ToString(),
                InfraDetail = result.InfraDetail is null ? null : Alert.Clean(result.InfraDetail, 400), At = DateTime.UtcNow, Ms = result.Ms,
                Files = print is null ? [] : new Dictionary<string, string>(print),
                Expected = [.. spec.Steps.Where(s => s is { Op: "goto", Status: not null }).Select(s => BrowserStatus.Text(s.Status!.Value, s.Url!)).Distinct()],
                Viewports = [.. result.Viewports.Select(v => new BrowserViewportRecord { Width = v.Width, Passed = v.Passed, StepsDone = v.StepsDone, StepsTotal = v.StepsTotal, Findings = [.. v.Findings.Select(f => new BrowserFinding(f.Kind, Alert.Clean(f.Text, 300)))] })],
            };
            try
            {
                Directory.CreateDirectory(shotsFolder);
                foreach (var shot in result.Shots.Where(s => s.Png.Length <= MaxShotBytes).Take(30))
                {
                    var file = $"{id}-{shot.Width:000}-{shot.Name}.png";
                    if (!FilePattern.IsMatch(file)) continue;
                    File.WriteAllBytes(Path.Combine(shotsFolder, file), shot.Png);
                    record.Shots.Add(new BrowserShotRecord { Width = shot.Width, Name = shot.Name, File = file });
                }
                index.Items.RemoveAll(r => r.TaskId == record.TaskId && r.Spec == record.Spec);   // the newest run of a task's spec replaces the older
                index.Items.Add(record);
                if (index.Items.Count > MaxRecords) index.Items.RemoveRange(0, index.Items.Count - MaxRecords);
                Trim(index);
                Directory.CreateDirectory(Path.GetDirectoryName(indexPath)!);
                AtomicFile.WriteAllText(indexPath, JsonSerializer.Serialize(index));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            return record;
        }
    }

    // Keeps the newest MaxShots screenshots that a record still names; deletes every other file of the folder.
    private void Trim(IndexFile index)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var r in Enumerable.Reverse(index.Items))
        {
            var kept = new List<BrowserShotRecord>();
            foreach (var s in r.Shots) if (count < MaxShots) { kept.Add(s); keep.Add(s.File); count++; }
            r.Shots = kept;
        }
        if (!Directory.Exists(shotsFolder)) return;
        foreach (var f in Directory.EnumerateFiles(shotsFolder, "*.png")) if (!keep.Contains(Path.GetFileName(f))) { try { File.Delete(f); } catch (Exception) { } }
    }

    // Is this record still true NOW (the task's files are as they were)? A record with no fingerprint never holds.
    public (bool Holds, string? Why) Check(BrowserRecord record)
    {
        if (record.InvalidatedBy is { } by) return (false, $"invalidated by change {by}");
        if (record.Files.Count == 0) return (false, "freshness cannot be established: no files were known for the task");
        var (now, why) = Fingerprint([.. record.Files.Keys.Order(StringComparer.Ordinal)]);
        if (now is null) return (false, "freshness cannot be established: " + why);
        var changed = record.Files.Keys.Where(k => !now.TryGetValue(k, out var h) || h != record.Files[k]).Order(StringComparer.Ordinal).Take(3).ToList();
        return changed.Count == 0 ? (true, null) : (false, "a file changed: " + string.Join(", ", changed));
    }

    // The record that verifies this acceptance criterion of this task: the newest Passed one that covers it and still holds.
    public BrowserRecord? Passing(string taskId, string acId)
    {
        foreach (var r in Load().Where(r => r.TaskId == taskId && r.Passed && r.Covers.Contains(acId, StringComparer.Ordinal)).OrderByDescending(r => r.At))
            if (Check(r).Holds) return r;
        return null;
    }

    // The newest record of a task (any outcome), for the Reviewer and the dashboard.
    public IReadOnlyList<BrowserRecord> ForTask(string taskId) => [.. Load().Where(r => r.TaskId == taskId).OrderByDescending(r => r.At)];

    public int Invalidate(IEnumerable<string> taskIds, string change)
    {
        var ids = taskIds.ToHashSet();
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return 0;
            var hit = index.Items.Where(r => ids.Contains(r.TaskId) && r.InvalidatedBy is null).ToList();
            foreach (var r in hit) r.InvalidatedBy = change;
            if (hit.Count > 0) try { AtomicFile.WriteAllText(indexPath, JsonSerializer.Serialize(index)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
            return hit.Count;
        }
    }

    public IReadOnlyList<(BrowserRecord Record, bool Holds, string? Why)> Status() => [.. Load().Select(r => { var (holds, why) = Check(r); return (r, holds, why); })];

    // The PNG of a screenshot, or null. The name is checked against the pattern AND the record list before any file is touched.
    public byte[]? Screenshot(string recordId, string file)
    {
        if (!IdPattern.IsMatch(recordId) || !FilePattern.IsMatch(file) || !file.StartsWith(recordId + "-", StringComparison.Ordinal)) return null;
        var record = Load().FirstOrDefault(r => r.Id == recordId);
        if (record is null || !record.Shots.Any(s => s.File == file)) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(shotsFolder, file));
            if (!full.StartsWith(Path.GetFullPath(shotsFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            var info = new FileInfo(full);
            return info.Exists && info.Length <= MaxShotBytes && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) ? File.ReadAllBytes(full) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
