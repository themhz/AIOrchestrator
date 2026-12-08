// The files of the Project Workspace that a checkpoint captures: found by this app (never by Git), so CheckpointPolicy alone decides what is
// in and a .gitignore (which could even un-ignore a secret) has no say. The walk never enters an excluded folder, never follows a link
// (reparse point), skips a folder that is a repository of its own (it has a .git) and caps the size and the number of files. What is skipped
// is listed with the reason: a checkpoint says what it left out, and a restore never deletes a file the checkpoint did not capture.
public sealed record ScanResult(IReadOnlyList<string> Files, IReadOnlyList<string> Skipped, string? Error);

public static class WorkspaceScan
{
    public const long MaxFileBytes = 5 * 1024 * 1024;
    public const int MaxFiles = 20_000, MaxSkippedListed = 50;

    // Relative paths with / separators, sorted ordinally. Error is set (and the lists are empty) when the workspace has too many files.
    public static ScanResult Run(string workspace, IReadOnlyList<string>? userExcludes = null)
    {
        var files = new List<string>();
        var skipped = new List<string>();
        var more = 0;
        void Skip(string why) { if (skipped.Count < MaxSkippedListed) skipped.Add(why); else more++; }
        try
        {
            if (!Directory.Exists(workspace)) return new([], [], $"The workspace {workspace} does not exist.");
            var stack = new Stack<(string Dir, string Rel)>();
            stack.Push((workspace, ""));
            while (stack.Count > 0)
            {
                var (dir, rel) = stack.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Skip($"{(rel.Length == 0 ? "." : rel)}: cannot be read"); continue; }
                if (rel.Length > 0 && entries.Any(e => e.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))) { Skip($"{rel}: a repository of its own"); continue; }
                foreach (var entry in entries)
                {
                    var childRel = rel.Length == 0 ? entry.Name : rel + "/" + entry.Name;
                    if (CheckpointPolicy.IsExcluded(childRel, userExcludes)) continue;           // never listed: excluded on purpose
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Skip($"{childRel}: a link"); continue; }
                    if (entry is DirectoryInfo) { stack.Push((entry.FullName, childRel)); continue; }
                    var length = ((FileInfo)entry).Length;
                    if (length > MaxFileBytes) { Skip($"{childRel}: larger than {MaxFileBytes / 1024 / 1024} MB"); continue; }
                    files.Add(childRel);
                    if (files.Count > MaxFiles) return new([], [], $"The workspace has more than {MaxFiles:N0} files to capture: add folders of generated files to the exclude list of the project.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], [], "The workspace cannot be read: " + ex.Message);
        }
        files.Sort(StringComparer.Ordinal);
        if (more > 0) skipped.Add($"… and {more} more");
        return new(files, skipped, null);
    }
}
