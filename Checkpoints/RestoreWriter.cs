// Puts the files of a checkpoint back into the Project Workspace (shared by the shadow repository and the file snapshots). This app writes
// every file itself, so nothing depends on Git's checkout rules:
//   - only relative, safe, not-excluded paths are written (CheckpointPolicy), so an excluded file (a secret, node_modules...) is never touched;
//   - a path whose folders contain a link (reparse point) is refused, so a restore can never write outside the workspace;
//   - a file is written to a temporary file and moved over the old one; a file that cannot be written (locked) is reported, and the restore goes on;
//   - the files the workspace has NOW (that a checkpoint would capture) but the checkpoint does not have are deleted. Excluded files and files
//     the scan skipped (too large, in a repository of their own, links) are never deleted.
// The caller takes a PreRestore checkpoint first, so everything this does can be undone.
using System.Security.Cryptography;

public sealed record RestoreResult(IReadOnlyList<string> Restored, IReadOnlyList<string> Removed, IReadOnlyList<string> Failed)
{
    public bool Complete => Failed.Count == 0;
}

public static class RestoreWriter
{
    public static RestoreResult Apply(string workspace, IReadOnlyList<string>? userExcludes, IEnumerable<(string Rel, Func<byte[]> Data)> target)
    {
        var restored = new List<string>(); var removed = new List<string>(); var failed = new List<string>();
        var before = WorkspaceScan.Run(workspace, userExcludes);
        if (before.Error is not null) return new([], [], [before.Error]);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var root = Path.GetFullPath(workspace).TrimEnd('\\', '/');

        foreach (var (rel, data) in target)
        {
            if (CheckpointPolicy.SafeRelative(rel) is not { } safe || CheckpointPolicy.IsExcluded(safe, userExcludes)) continue;   // never written
            wanted.Add(safe);
            try
            {
                var dest = Path.GetFullPath(Path.Combine(root, safe.Replace('/', '\\')));
                if (!dest.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) { failed.Add($"{safe}: outside the workspace"); continue; }
                if (LinkInPath(root, dest) is { } link) { failed.Add($"{safe}: {link} is a link"); continue; }
                var bytes = data();
                if (File.Exists(dest) && new FileInfo(dest).Length == bytes.Length && SHA256.HashData(File.ReadAllBytes(dest)).AsSpan().SequenceEqual(SHA256.HashData(bytes))) continue;   // already as it was
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var temp = dest + ".aio-restore.tmp";
                File.WriteAllBytes(temp, bytes);
                try { File.Move(temp, dest, overwrite: true); }
                catch (Exception) { try { File.Delete(temp); } catch (Exception) { /* left */ } throw; }
                restored.Add(safe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                failed.Add($"{safe}: {ex.Message.TrimEnd('.')}");
            }
        }

        foreach (var rel in before.Files.Where(f => !wanted.Contains(f)))
        {
            try
            {
                var dest = Path.GetFullPath(Path.Combine(root, rel.Replace('/', '\\')));
                if (!dest.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || LinkInPath(root, dest) is not null || !File.Exists(dest)) continue;
                File.Delete(dest);
                removed.Add(rel);
                for (var dir = Path.GetDirectoryName(dest); dir is not null && dir.Length > root.Length && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir))
                    Directory.Delete(dir);   // folders that became empty
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{rel}: {ex.Message.TrimEnd('.')}");
            }
        }
        return new(restored, removed, failed);
    }

    // The first existing folder between the workspace and the file that is a link, or null.
    private static string? LinkInPath(string root, string dest)
    {
        var dir = Path.GetDirectoryName(dest);
        while (dir is not null && dir.Length > root.Length)
        {
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) return dir[(root.Length + 1)..];
            dir = Path.GetDirectoryName(dir);
        }
        return File.Exists(dest) && File.GetAttributes(dest).HasFlag(FileAttributes.ReparsePoint) ? dest[(root.Length + 1)..] : null;
    }
}
