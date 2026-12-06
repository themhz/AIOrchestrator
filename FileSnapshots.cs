// The fallback checkpoint when git.exe is not installed (Part 2, Phase 4): a file snapshot kept in the app's own data folder,
//   <home>\<key>.snapshots\blobs\<sha256>          the content of each distinct file, stored once (so only CHANGED files take new space)
//   <home>\<key>.snapshots\manifests\S<n>.json     one snapshot: relative path -> sha256
// What is captured comes from WorkspaceScan + CheckpointPolicy (the same rules as the shadow repository); a restore goes through RestoreWriter.
// A snapshot is all or nothing: a file that cannot be read, or a store over its size cap, refuses the checkpoint with the reason - a partial
// snapshot is never presented as complete.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed partial class FileSnapshots(string workspace, string folder, string home, IReadOnlyList<string>? userExcludes = null)
{
    public long MaxStoreBytes { get; init; } = 200L * 1024 * 1024;   // (a property so a test can make it small)

    [GeneratedRegex(@"^S\d{1,6}$")] private static partial Regex IdPattern();
    [GeneratedRegex(@"^[0-9a-f]{64}$")] private static partial Regex HashPattern();

    private string Blobs => Path.Combine(folder, "blobs");
    private string Manifests => Path.Combine(folder, "manifests");

    private string? Place() => CheckpointPolicy.PlaceProblem(workspace, folder, home, ".snapshots");

    // Takes a snapshot of the workspace now. Returns its id (S1, S2, ...), how many files it holds and what the scan left out.
    public (string? Error, string? Id, int Files, IReadOnlyList<string> Skipped) Take()
    {
        if (Place() is { } place) return (place, null, 0, []);
        var scan = WorkspaceScan.Run(workspace, userExcludes);
        if (scan.Error is not null) return (scan.Error, null, 0, []);
        try
        {
            Directory.CreateDirectory(Blobs); Directory.CreateDirectory(Manifests);
            var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var used = StoreBytes();
            foreach (var rel in scan.Files)
            {
                var path = Path.Combine(workspace, rel.Replace('/', '\\'));
                var bytes = File.ReadAllBytes(path);
                var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                entries[rel] = hash;
                var blob = Path.Combine(Blobs, hash);
                if (File.Exists(blob)) continue;
                if ((used += bytes.Length) > MaxStoreBytes) return ($"The snapshots would be larger than {MaxStoreBytes / 1048576.0:0.#} MB: clean up old checkpoints or exclude folders of generated files.", null, 0, []);
                var temp = blob + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, blob, overwrite: true);
            }
            var id = "S" + (Ids().DefaultIfEmpty(0).Max() + 1);
            AtomicFile.WriteAllText(Path.Combine(Manifests, id + ".json"), JsonSerializer.Serialize(entries));
            return (null, id, entries.Count, scan.Skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ("The snapshot could not be made (a file may be locked): " + ex.Message, null, 0, []);
        }
    }

    // The files that differ between a snapshot and the workspace now (A added, M modified, D deleted since the snapshot).
    public (string? Error, IReadOnlyList<ChangedFile> Files) ChangedSince(string id)
    {
        if (Place() is { } place) return (place, []);
        var (manifest, error) = Read(id);
        if (manifest is null) return (error, []);
        var scan = WorkspaceScan.Run(workspace, userExcludes);
        if (scan.Error is not null) return (scan.Error, []);
        var files = new List<ChangedFile>();
        try
        {
            foreach (var rel in scan.Files)
            {
                if (!manifest.TryGetValue(rel, out var was)) { files.Add(new("A", rel, null)); continue; }
                var now = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(workspace, rel.Replace('/', '\\'))))).ToLowerInvariant();
                if (now != was) files.Add(new("M", rel, null));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ("A file could not be read: " + ex.Message, []); }
        var present = scan.Files.ToHashSet(StringComparer.Ordinal);
        files.AddRange(manifest.Keys.Where(k => !present.Contains(k)).Select(k => new ChangedFile("D", k, null)));
        return (null, files);
    }

    public (string? Error, RestoreResult? Result) Restore(string id)
    {
        if (Place() is { } place) return (place, null);
        var (manifest, error) = Read(id);
        if (manifest is null) return (error, null);
        IEnumerable<(string, Func<byte[]>)> Target() =>
            manifest.Select(kv => (kv.Key, (Func<byte[]>)(() =>
            {
                var bytes = File.ReadAllBytes(Path.Combine(Blobs, kv.Value));
                if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(kv.Value, StringComparison.OrdinalIgnoreCase)) throw new IOException("the stored copy is damaged");
                return bytes;
            })));
        return (null, RestoreWriter.Apply(workspace, userExcludes, Target()));
    }

    // Keeps only these snapshots (and the blobs they use); returns how many bytes were freed.
    public long Retain(IReadOnlyCollection<string> keepIds)
    {
        if (Place() is not null || !Directory.Exists(Manifests)) return 0;
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Manifests, "S*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (!keepIds.Contains(id)) { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a later cleanup */ } continue; }
            if (Read(id).Manifest is { } m) foreach (var h in m.Values) keep.Add(h);
        }
        long freed = 0;
        if (Directory.Exists(Blobs))
            foreach (var blob in Directory.EnumerateFiles(Blobs))
                if (!keep.Contains(Path.GetFileName(blob)))
                    try { var len = new FileInfo(blob).Length; File.Delete(blob); freed += len; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a later cleanup */ }
        return freed;
    }

    private IEnumerable<int> Ids() => Directory.Exists(Manifests) ? Directory.EnumerateFiles(Manifests, "S*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => IdPattern().IsMatch(n)).Select(n => int.Parse(n[1..])) : [];

    private long StoreBytes() => Directory.Exists(Blobs) ? Directory.EnumerateFiles(Blobs).Sum(f => new FileInfo(f).Length) : 0;

    // A stored manifest is untrusted input: its paths must be safe and its hashes well formed.
    private (Dictionary<string, string>? Manifest, string? Error) Read(string id)
    {
        if (!IdPattern().IsMatch(id)) return (null, "Not a snapshot id.");
        var path = Path.Combine(Manifests, id + ".json");
        if (!File.Exists(path)) return (null, $"The snapshot {id} is not there.");
        try
        {
            if (new FileInfo(path).Length > 5_000_000) return (null, $"The snapshot {id} is too large to be valid.");
            var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path, Encoding.UTF8));
            if (manifest is null || manifest.Count > WorkspaceScan.MaxFiles || manifest.Any(kv => CheckpointPolicy.SafeRelative(kv.Key) != kv.Key || !HashPattern().IsMatch(kv.Value)))
                return (null, $"The snapshot {id} is damaged.");
            return (manifest, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return (null, $"The snapshot {id} is damaged: {ex.Message}"); }
    }
}
