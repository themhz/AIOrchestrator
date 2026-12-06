// The shadow Git repository (Part 2, Phase 4): a Git directory in the app's own data folder that tracks the Project Workspace WITHOUT touching it.
// It needs git.exe; without it ShadowRepo.Available is false and the checkpoints fall back to file snapshots (FileSnapshots.cs).
//   - Git is started through GitCli (hardened: no hooks, no repository programs, one command at a time) with --git-dir = the shadow folder and
//     --work-tree = the workspace, so the workspace's own .git is never read, written or consulted; it is always excluded by name.
//   - WHAT is captured is decided by this app (WorkspaceScan + CheckpointPolicy), not by Git: the file list is handed to `git add -f`, so a
//     .gitignore of the workspace (which could even un-ignore a secret) has no say, and Git's attributes are switched off for the shadow
//     ($GIT_DIR/info/attributes), so no line-ending conversion, filter or export-ignore changes what is stored or restored.
//   - Restore writes the files itself (RestoreWriter) from `git archive` of the commit; Git never checks out into the workspace.
using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;

public sealed partial class ShadowRepo(string workspace, string shadowDir, string home, IReadOnlyList<string>? userExcludes = null)
{
    public static bool Available => GitCli.GitAvailable;

    [GeneratedRegex("^[0-9a-f]{40}([0-9a-f]{24})?$")] private static partial Regex CommitId();

    private static readonly string[] Config =
    [
        "-c", "core.autocrlf=false", "-c", "core.safecrlf=false", "-c", "core.longpaths=true", "-c", "core.symlinks=false", "-c", "core.ignorecase=false",
        "-c", "core.filemode=false", "-c", "core.excludesFile=", "-c", "core.attributesFile=", "-c", "core.quotepath=false",
    ];

    private Task<GitResult> Git(CancellationToken ct, params string[] args) => GitCli.RunShadowAsync(workspace, shadowDir, home, [.. Config, .. args], ct);

    // Creates the shadow repository once, and (every time) makes sure Git's attributes are off for it. Returns why it cannot, or null.
    public async Task<string?> EnsureAsync(CancellationToken ct)
    {
        if (!Available) return "Git was not found: the checkpoints use file snapshots instead.";
        var init = await GitCli.InitShadowAsync(workspace, shadowDir, home, ct);
        if (!init.Ok) return init.Message;
        try
        {
            var info = Path.Combine(shadowDir, "info");
            Directory.CreateDirectory(info);
            var attributes = Path.Combine(info, "attributes");
            const string off = "* -text -eol -ident -filter -working-tree-encoding -export-ignore -export-subst\n";
            if (!File.Exists(attributes) || File.ReadAllText(attributes) != off) File.WriteAllText(attributes, off, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "The shadow repository cannot be prepared: " + ex.Message; }
        return null;
    }

    // Brings the shadow's index in line with the workspace's capturable files. Returns the scan, or why it failed.
    private async Task<(ScanResult? Scan, string? Error)> StageAsync(CancellationToken ct)
    {
        var scan = WorkspaceScan.Run(workspace, userExcludes);
        if (scan.Error is not null) return (null, scan.Error);
        var tracked = await Git(ct, "ls-files", "-z");
        if (!tracked.Ok) return (null, "The shadow repository could not list its files: " + tracked.Message);
        var present = new HashSet<string>(scan.Files, StringComparer.Ordinal);
        var stale = tracked.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(f => !present.Contains(f)).ToList();
        if (stale.Count > 0)
        {
            var remove = await GitWithPaths(ct, stale, "rm", "--cached", "-q", "--ignore-unmatch");
            if (!remove.Ok) return (null, "The shadow repository could not forget removed files: " + remove.Message);
        }
        if (scan.Files.Count > 0)
        {
            var add = await GitWithPaths(ct, scan.Files, "add", "-f", "--ignore-errors");
            if (!add.Ok) return (null, "Some files could not be captured (a file may be locked): " + add.Message);
        }
        return (scan, null);
    }

    private async Task<GitResult> GitWithPaths(CancellationToken ct, IEnumerable<string> paths, params string[] command)
    {
        var list = Path.Combine(shadowDir, "aio-paths.txt");
        await File.WriteAllTextAsync(list, string.Join('\0', paths) + "\0", new UTF8Encoding(false), ct);
        try { return await Git(ct, ["--literal-pathspecs", .. command, "--pathspec-from-file=" + list, "--pathspec-file-nul"]); }
        finally { try { File.Delete(list); } catch (Exception) { /* a later run replaces it */ } }
    }

    // Captures the workspace now. Files = how many were captured; Skipped = what the scan left out (too large, a link, a repository of its own).
    public async Task<(string? Error, string? Commit, int Files, IReadOnlyList<string> Skipped)> CommitAsync(string message, CancellationToken ct)
    {
        if (await EnsureAsync(ct) is { } problem) return (problem, null, 0, []);
        var (scan, error) = await StageAsync(ct);
        if (scan is null) return (error, null, 0, []);
        var commit = await Git(ct, "commit", "-q", "--allow-empty", "--no-verify", "-m", string.IsNullOrWhiteSpace(message) ? "checkpoint" : message);
        if (!commit.Ok) return ("The shadow repository could not commit: " + commit.Message, null, 0, []);
        var head = await Git(ct, "rev-parse", "HEAD");
        return head.Ok && CommitId().IsMatch(head.Out.Trim()) ? (null, head.Out.Trim(), scan.Files.Count, scan.Skipped) : ("The shadow repository gave no commit id.", null, 0, []);
    }

    // The files that differ between a commit and the workspace now (A added, M modified, D deleted since the commit). Reads only; the index is brought up to date.
    public async Task<(string? Error, IReadOnlyList<ChangedFile> Files)> ChangedSinceAsync(string commit, CancellationToken ct)
    {
        if (!CommitId().IsMatch(commit)) return ("Not a commit id.", []);
        if (await EnsureAsync(ct) is { } problem) return (problem, []);
        var (scan, error) = await StageAsync(ct);
        if (scan is null) return (error, []);
        var diff = await Git(ct, "diff", "--cached", "--name-status", "-z", "--no-renames", commit);
        if (!diff.Ok) return ("The shadow repository could not compare: " + diff.Message, []);
        var parts = diff.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i + 1 < parts.Length; i += 2) files.Add(new ChangedFile(parts[i], parts[i + 1], null));
        return (null, files);
    }

    // Puts the files of a commit back (see RestoreWriter). The shadow's own history is not changed.
    public async Task<(string? Error, RestoreResult? Result)> RestoreAsync(string commit, CancellationToken ct)
    {
        if (!CommitId().IsMatch(commit)) return ("Not a commit id.", null);
        if (await EnsureAsync(ct) is { } problem) return (problem, null);
        var tar = Path.Combine(shadowDir, "aio-restore.tar");
        try
        {
            if (File.Exists(tar)) File.Delete(tar);
            var archive = await Git(ct, "archive", "--format=tar", "-o", tar, commit);
            if (!archive.Ok || !File.Exists(tar)) return ("The shadow repository could not read the checkpoint: " + archive.Message, null);
            using var stream = File.OpenRead(tar);
            using var reader = new TarReader(stream);
            IEnumerable<(string, Func<byte[]>)> Entries()
            {
                while (reader.GetNextEntry(copyData: false) is { } entry)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) continue;   // links and others are never restored
                    var name = entry.Name;
                    yield return (name, () => { using var ms = new MemoryStream(); entry.DataStream.CopyTo(ms); return ms.ToArray(); });
                }
            }
            return (null, RestoreWriter.Apply(workspace, userExcludes, Entries()));
        }
        finally { try { if (File.Exists(tar)) File.Delete(tar); } catch (Exception) { /* a later restore replaces it */ } }
    }
}
