// Test evidence and its reuse (Part 2, Phase 4, amendment A5). When a task is approved, each required test the app OBSERVED passing (command and
// exit code from Codex's own events, and reported passed by the Reviewer) is stored with a fingerprint of what it depended on:
//   Files      the SHA-256 of every file the task covers (its planned files and the files its Developer reported changing; an excluded file is never read);
//   Manifests  the dependency manifests and lock files (package.json, *.csproj, lock files...) in the folders of those files and at the workspace root;
//   Config     the test and build configuration files there (tsconfig, jest.config, pytest.ini, .editorconfig...);
//   Tools      the SHA-256 of the executable of every tool the test command starts (found on the PATH, never inside the workspace), and the OS version.
// A record is REUSED (the Reviewer is told not to run that test again) only while ALL of it still holds, and only for a task whose own files it covers.
// When freshness cannot be established (a tool not found, a file unreadable or larger than 5 MB, no files known) there is no evidence and the test is
// simply run again. No program is started to find a version: a changed executable is a changed hash. Nothing is stored for a Parallel (worktree) run.
// Records are redacted, capped (200) and written atomically; a damaged file is ignored and never overwritten.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed class EvidenceRecord
{
    public string Id { get; set; } = "";                 // E1, E2, ...
    public string TaskId { get; set; } = "";
    public string TestId { get; set; } = "";             // T1
    public string Test { get; set; } = "";               // the required test as the plan wrote it
    public string Command { get; set; } = "";            // the command Codex reported running (redacted)
    public string? InvalidatedBy { get; set; }           // a change (CH2) that made the record untrustworthy without changing a file: it is kept for the history, never reused
    public DateTime At { get; set; }
    public string Os { get; set; } = "";
    public Dictionary<string, string> Files { get; set; } = [];
    public Dictionary<string, string> Manifests { get; set; } = [];
    public Dictionary<string, string> Config { get; set; } = [];
    public Dictionary<string, string> Tools { get; set; } = [];
}

public sealed partial class TestEvidence(string path, string workspace, IReadOnlyList<string>? userExcludes = null)
{
    public const int MaxRecords = 200;
    public const long MaxFileBytes = 5 * 1024 * 1024, MaxToolBytes = 300L * 1024 * 1024;
    public const string Absent = "absent";

    private static readonly string[] ManifestNames =
    [
        "package.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "npm-shrinkwrap.json", "*.csproj", "*.fsproj", "*.sln", "packages.lock.json", "global.json", "nuget.config",
        "Directory.Packages.props", "requirements*.txt", "pyproject.toml", "poetry.lock", "Pipfile", "Pipfile.lock", "setup.py", "setup.cfg", "go.mod", "go.sum", "Cargo.toml", "Cargo.lock", "pom.xml", "build.gradle",
    ];
    private static readonly string[] ConfigNames =
    [
        "tsconfig*.json", "jest.config.*", "vitest.config.*", "babel.config.*", ".babelrc", "pytest.ini", "tox.ini", "conftest.py", ".editorconfig", "Directory.Build.props", "Directory.Build.targets", ".mocharc.*", "karma.conf.*", "playwright.config.*",
    ];

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^[A-Za-z0-9_.+-]{1,40}$")] private static partial Regex ToolName();

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, (long Size, long Ticks, string Hash)> ToolHashes = new(StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string test) => Spaces().Replace(test.Trim().ToLowerInvariant(), " ");

    // ---- the fingerprint ----------------------------------------------------------------------------------------------------------------------

    // The files a task covers: its planned files and the files its Developer reported (safe, relative, not excluded).
    public IReadOnlyList<string> Covered(TaskItem task) => ProgressTracker.TaskFiles(task, userExcludes);

    // The fingerprint of these files and this test command now, or why it cannot be established.
    private (EvidenceRecord? Print, string? Why) Fingerprint(IReadOnlyCollection<string> files, string test)
    {
        if (files.Count == 0) return (null, "no files are known for the task");
        var print = new EvidenceRecord { Test = test, Os = Environment.OSVersion.VersionString };
        foreach (var f in files)
        {
            var (hash, why) = HashFile(f);
            if (why is not null) return (null, why);
            print.Files[f] = hash!;
        }
        var dirs = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var f in files)
            for (var dir = Path.GetDirectoryName(f.Replace('/', '\\'))?.Replace('\\', '/'); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir.Replace('/', '\\'))?.Replace('\\', '/')) dirs.Add(dir);
        foreach (var (names, into) in new[] { (ManifestNames, print.Manifests), (ConfigNames, print.Config) })
            foreach (var dir in dirs.Order(StringComparer.Ordinal))
            {
                var folder = Path.Combine(workspace, dir.Replace('/', '\\'));
                if (!Directory.Exists(folder)) continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(folder).Where(file => names.Any(n => CheckpointPolicy.Glob(n).IsMatch(Path.GetFileName(file)))))
                    {
                        var rel = (dir.Length == 0 ? "" : dir + "/") + Path.GetFileName(file);
                        if (new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint)) return (null, $"{rel} is a link");
                        var (hash, why) = HashFile(rel);
                        if (why is not null) return (null, why);
                        into[rel] = hash!;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, $"{dir.DefaultIfEmpty('.').First()} cannot be read"); }
            }
        var (tools, toolWhy) = Executables(test);
        if (tools is null) return (null, toolWhy);
        print.Tools = tools;
        return (print, null);
    }

    public (string? Hash, string? Why) HashFile(string rel)   // (also used by BrowserEvidence: one way to fingerprint a file)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(workspace, rel.Replace('/', '\\')));
            var root = Path.GetFullPath(workspace).TrimEnd('\\', '/');
            if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return (null, $"{rel} is outside the workspace");
            var info = new FileInfo(full);
            if (!info.Exists) return (Absent, null);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return (null, $"{rel} is a link");
            if (info.Length > MaxFileBytes) return (null, $"{rel} is larger than {MaxFileBytes / 1024 / 1024} MB");
            return (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return (null, $"{rel} cannot be read"); }
    }

    // The tools a test command starts (the first word of each part of the command, and the runtime behind a package runner).
    public static IReadOnlyList<string> ToolsOf(string test)
    {
        var names = new List<string>();
        foreach (var part in Regex.Split(test, @"&&|\|\||;|\|"))
        {
            var word = part.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('"', '\'');
            if (word is null) continue;
            var name = word.Replace('\\', '/').Split('/').Last().ToLowerInvariant();
            foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com" }) if (name.EndsWith(ext, StringComparison.Ordinal)) name = name[..^ext.Length];
            if (name.Length == 0 || name is "cd" or "echo" or "set" or "call" or "cmd" or "powershell" or "pwsh" or "bash" or "sh") continue;
            names.Add(name);
            if (name is "npm" or "npx" or "yarn" or "pnpm" or "node") names.Add("node");
            if (name is "pytest" or "pip" or "python3" or "tox" or "poetry") names.Add("python");
        }
        return [.. names.Distinct().Order(StringComparer.Ordinal)];
    }

    // The hash of each tool's executable, or why that cannot be established. The PATH's absolute entries only, never the workspace.
    private (Dictionary<string, string>? Tools, string? Why) Executables(string test)
    {
        var tools = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = ToolsOf(test);
        if (names.Count == 0) return (null, "the test is not a command");
        var root = Path.GetFullPath(workspace).TrimEnd('\\', '/');
        foreach (var name in names)
        {
            if (!ToolName().IsMatch(name)) return (null, $"'{name}' is not a tool name");
            string? found = null;
            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = entry.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(dir) || Path.GetFullPath(dir).TrimEnd('\\', '/') is var full && (full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com" })
                    if (File.Exists(Path.Combine(dir, name + ext))) { found = Path.Combine(dir, name + ext); break; }
                if (found is not null) break;
            }
            if (found is null) return (null, $"the tool '{name}' was not found on the PATH");
            try
            {
                var info = new FileInfo(found);
                if (info.Length > MaxToolBytes) return (null, $"the tool '{name}' is too large to fingerprint");
                if (!ToolHashes.TryGetValue(found, out var known) || known.Size != info.Length || known.Ticks != info.LastWriteTimeUtc.Ticks)
                {
                    using var stream = File.OpenRead(found);
                    known = (info.Length, info.LastWriteTimeUtc.Ticks, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
                    ToolHashes[found] = known;
                }
                tools[name] = known.Hash;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, $"the tool '{name}' cannot be read"); }
        }
        return (tools, null);
    }

    // ---- records ------------------------------------------------------------------------------------------------------------------------------

    private IndexFile Read()
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4_000_000) return new();
            var file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(path, Encoding.UTF8));
            if (file is null || file.Items is null || file.Items.Count > MaxRecords || file.Items.Any(r => !Valid(r))) { Damaged = true; return new(); }
            return file;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Damaged = true; return new(); }
    }

    // true when the stored file could not be used (it is then ignored and never overwritten: evidence is only an optimisation)
    public bool Damaged { get; private set; }

    private sealed class IndexFile { public int NextNumber { get; set; } = 1; public List<EvidenceRecord> Items { get; set; } = []; }

    private static bool Valid(EvidenceRecord r) =>
        r is not null && Regex.IsMatch(r.Id ?? "", @"^E\d{1,7}$") && Regex.IsMatch(r.TaskId ?? "", @"^task-\d{1,6}$") && Regex.IsMatch(r.TestId ?? "", @"^T\d{1,6}$")
        && (r.InvalidatedBy is null || Regex.IsMatch(r.InvalidatedBy, @"^CH\d{1,6}$")) && (r.Test?.Length ?? 0) is > 0 and <= 500 && (r.Command?.Length ?? 0) <= 4000 && r.Files is { Count: <= 2000 } && r.Manifests is { Count: <= 500 } && r.Config is { Count: <= 500 } && r.Tools is { Count: > 0 and <= 20 } && (r.Os?.Length ?? 0) <= 200
        && r.Files.Concat(r.Manifests).Concat(r.Config).All(kv => CheckpointPolicy.SafeRelative(kv.Key) == kv.Key && (kv.Value == Absent || Regex.IsMatch(kv.Value ?? "", "^[0-9a-f]{64}$")))
        && r.Tools.All(kv => Regex.IsMatch(kv.Value ?? "", "^[0-9a-f]{64}$"));

    public IReadOnlyList<EvidenceRecord> Load() { lock (Gate) return [.. Read().Items]; }

    // Stores the evidence of an approved task's passed test. Returns the record, or null (with why) when none can be made.
    public (EvidenceRecord? Record, string? Why) Capture(TaskItem task, TaskCheck test, CommandEvidence observed)
    {
        var (print, why) = Fingerprint(Covered(task), test.Text);
        if (print is null) return (null, why);
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return (null, "the stored evidence is damaged");
            var record = new EvidenceRecord
            {
                Id = "E" + index.NextNumber++, TaskId = task.Id, TestId = test.Id, Test = test.Text.Length > 500 ? test.Text[..500] : test.Text, Command = Redaction.Redact(observed.Command), At = DateTime.UtcNow,
                Os = print.Os, Files = print.Files, Manifests = print.Manifests, Config = print.Config, Tools = print.Tools,
            };
            if (!Valid(record)) return (null, "the evidence is not valid");
            index.Items.RemoveAll(r => r.TaskId == record.TaskId && Normalize(r.Test) == Normalize(record.Test));   // the newest of a task's test replaces the older
            index.Items.Add(record);
            if (index.Items.Count > MaxRecords) index.Items.RemoveRange(0, index.Items.Count - MaxRecords);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(index));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, "the evidence could not be saved: " + ex.Message); }
            return (record, null);
        }
    }

    // Is this record still true NOW? Every part of its fingerprint is computed again and compared.
    public (bool Valid, string? Why) Check(EvidenceRecord record)
    {
        if (record.InvalidatedBy is { } by) return (false, $"invalidated by change {by}");
        var (now, why) = Fingerprint([.. record.Files.Keys.Order(StringComparer.Ordinal)], record.Test);
        if (now is null) return (false, "freshness cannot be established: " + why);
        string? Differs(string what, Dictionary<string, string> then, Dictionary<string, string> current)
        {
            var changed = then.Keys.Union(current.Keys).Where(k => !then.TryGetValue(k, out var a) || !current.TryGetValue(k, out var b) || a != b).Order(StringComparer.Ordinal).Take(3).ToList();
            return changed.Count == 0 ? null : $"{what} changed: {string.Join(", ", changed)}";
        }
        if (Differs("a file", record.Files, now.Files) is { } f) return (false, f);
        if (Differs("a dependency manifest", record.Manifests, now.Manifests) is { } m) return (false, m);
        if (Differs("a configuration file", record.Config, now.Config) is { } c) return (false, c);
        if (Differs("a tool", record.Tools, now.Tools) is { } t) return (false, t);
        if (record.Os != now.Os) return (false, "the operating system changed");
        return (true, null);
    }

    // The tests of a task that can be skipped: test id -> the record that still holds and covers the task's own files.
    public IReadOnlyDictionary<string, EvidenceRecord> Reusable(TaskItem task)
    {
        var result = new Dictionary<string, EvidenceRecord>();
        var covered = Covered(task);
        if (covered.Count == 0 || task.Tests.Count == 0) return result;
        var records = Load();
        foreach (var test in task.Tests)
        {
            var candidate = records.Where(r => Normalize(r.Test) == Normalize(test.Text) && covered.All(r.Files.ContainsKey)).OrderByDescending(r => r.At).FirstOrDefault();
            if (candidate is not null && Check(candidate).Valid) result[test.Id] = candidate;
        }
        return result;
    }

    // A change (Phase 6) makes the evidence of the tasks it touches untrustworthy even though no file changed (a rewritten requirement): those records stay for the history and are never reused,
    // so exactly those tests run again. Returns how many records were invalidated. Evidence is an optimisation: a damaged or unwritable file changes nothing.
    public int Invalidate(IEnumerable<string> taskIds, string change)
    {
        var ids = taskIds.ToHashSet();
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return 0;
            var hit = index.Items.Where(r => ids.Contains(r.TaskId) && r.InvalidatedBy is null).ToList();
            if (hit.Count == 0) return 0;
            foreach (var r in hit) r.InvalidatedBy = change;
            try { AtomicFile.WriteAllText(path, JsonSerializer.Serialize(index)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
            return hit.Count;
        }
    }

    // A cancelled change's invalidation is lifted only where the caller allows it AND the record is still true as it stands (every part of its fingerprint unchanged).
    public int Restore(IReadOnlySet<string> changes, Func<EvidenceRecord, bool> allowed)
    {
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return 0;
            var restored = 0;
            foreach (var r in index.Items.Where(r => r.InvalidatedBy is { } by && changes.Contains(by) && allowed(r)))
            {
                var by = r.InvalidatedBy;
                r.InvalidatedBy = null;
                if (Check(r).Valid) restored++; else r.InvalidatedBy = by;
            }
            if (restored == 0) return 0;
            try { AtomicFile.WriteAllText(path, JsonSerializer.Serialize(index)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
            return restored;
        }
    }

    // For the panel: every record with whether it still holds, and why not.
    public IReadOnlyList<(EvidenceRecord Record, bool Valid, string? Why)> Status() => [.. Load().Select(r => { var (valid, why) = Check(r); return (r, valid, why); })];
}
