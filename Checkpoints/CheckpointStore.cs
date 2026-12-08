// Where the checkpoints of a project are kept (Part 2, Phase 4): next to the project memory, outside the workspace, so no agent can read or
// change them:  <tasks folder>\<workflow>\project\<board key>.checkpoints.json        the index (this file)
//               <tasks folder>\<workflow>\project\<board key>.checkpoints\<id>\...    the board and the memory as they were at the checkpoint
//               <tasks folder>\<workflow>\project\<board key>.shadow                  the shadow Git repository (ShadowRepo.cs)
//               <tasks folder>\<workflow>\project\<board key>.snapshots               the file snapshots (FileSnapshots.cs)
// Writes are atomic; a damaged index is refused and NEVER overwritten (the person fixes or deletes it). Texts go through Redaction.
// The index only ever grows by Add (ids C1, C2, ... are never reused, also after Prune); Prune keeps the newest checkpoints.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public enum CheckpointKind { Shadow, Snapshot, Integration, PreRestore }

public sealed class Checkpoint
{
    public string Id { get; set; } = "";                 // C1, C2, ...
    public string TaskId { get; set; } = "";             // T3, or "initial" for the baseline taken before the first task
    public CheckpointKind Kind { get; set; }
    public string Ref { get; set; } = "";                // the commit (Shadow, Integration) or the snapshot id (Snapshot)
    public DateTime At { get; set; }
    public int Files { get; set; }                       // files captured (changed files for a snapshot)
    public string Summary { get; set; } = "";
    public string? Note { get; set; }                    // e.g. "includes external changes", files skipped
}

public sealed partial class CheckpointStore(string root)
{
    public const long MaxFileBytes = 2_000_000, MaxCopyBytes = 16_000_000;
    public const int MaxCheckpoints = 1000, DefaultKeep = 20, MinKeep = 5, MaxKeep = 100;

    public static CheckpointStore Default { get; } = new(TaskStore.Directory);

    private readonly string root = Path.GetFullPath(root);
    private readonly object gate = new();

    [GeneratedRegex(@"^C\d{1,6}$")] private static partial Regex IdPattern();
    [GeneratedRegex(@"^(initial|task-\d{1,6})$")] private static partial Regex TaskPattern();

    // Deletes a folder tree of this app even when it holds a shadow repository: Git writes its objects read-only, which a plain recursive delete refuses.
    public static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { entry.Delete(); continue; }   // a link is removed itself, its target is never entered
            if (entry is DirectoryInfo) { DeleteFolder(entry.FullName); continue; }
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
            entry.Delete();
        }
        Directory.Delete(folder, recursive: false);
    }

    public string FolderOf(string workflow)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(root, workflow));
        if (Path.GetDirectoryName(folder) != root) throw new ArgumentException("Invalid workflow name.");
        return Path.Combine(folder, "project");
    }

    private string Stem(string workflow, string? workspace) => Path.Combine(FolderOf(workflow), TaskStore.KeyOf(workspace));
    public string IndexPath(string workflow, string? workspace) => Stem(workflow, workspace) + ".checkpoints.json";
    public string EvidencePath(string workflow, string? workspace) => Stem(workflow, workspace) + ".evidence.json";
    public string VerificationPath(string workflow, string? workspace) => Stem(workflow, workspace) + ".verification.json";
    public string BrowserPath(string workflow, string? workspace) => Stem(workflow, workspace) + ".browser.json";
    public string BrowserFolder(string workflow, string? workspace) => Stem(workflow, workspace) + ".browser";
    public string CopiesFolder(string workflow, string? workspace) => Stem(workflow, workspace) + ".checkpoints";
    public string ShadowFolder(string workflow, string? workspace) => Stem(workflow, workspace) + ".shadow";
    public string SnapshotsFolder(string workflow, string? workspace) => Stem(workflow, workspace) + ".snapshots";

    private sealed class IndexFile
    {
        public int Version { get; set; } = 1;
        public int NextNumber { get; set; } = 1;
        public List<Checkpoint> Items { get; set; } = [];
    }

    // The checkpoints, oldest first (empty when there is no file). A damaged or oversized file throws InvalidDataException and is left as it is.
    public IReadOnlyList<Checkpoint> List(string workflow, string? workspace)
    {
        lock (gate) return [.. Read(workflow, workspace).Items];
    }

    public Checkpoint? Find(string workflow, string? workspace, string id) => List(workflow, workspace).FirstOrDefault(c => c.Id == id);
    public Checkpoint? Latest(string workflow, string? workspace, Func<Checkpoint, bool>? where = null) => List(workflow, workspace).LastOrDefault(c => where?.Invoke(c) ?? true);

    // Adds one checkpoint (its Id is given here) with its board and memory copies, and saves. The texts are redacted and cut.
    public Checkpoint Add(string workflow, string? workspace, string taskId, CheckpointKind kind, string reference, int files, string summary, string? note = null, string? boardJson = null, string? memoryJson = null)
    {
        lock (gate)
        {
            var index = Read(workflow, workspace);
            if (index.Items.Count >= MaxCheckpoints) throw new InvalidOperationException($"There are already {MaxCheckpoints} checkpoints: prune the old ones first.");
            var c = new Checkpoint
            {
                Id = "C" + index.NextNumber++, TaskId = taskId, Kind = kind, Ref = reference, At = DateTime.UtcNow, Files = Math.Max(0, files),
                Summary = Cut(Clean(Redaction.Redact(summary)), 300), Note = note is null ? null : Cut(Clean(Redaction.Redact(note)), 1000),
            };
            if (Validate(c) is { } why) throw new InvalidOperationException("The checkpoint is invalid: " + why);
            // the copies first: a checkpoint is only in the index when its board (and memory) can be restored
            if (boardJson is not null) SaveCopy(workflow, workspace, c.Id, "board.json", boardJson);
            if (memoryJson is not null) SaveCopy(workflow, workspace, c.Id, "memory.json", memoryJson);
            index.Items.Add(c);
            Write(workflow, workspace, index);
            return c;
        }
    }

    // Keeps the newest `keep` checkpoints (and the latest PreRestore, which is the undo of the latest restore); deletes the others' copies.
    // Returns the removed checkpoints (the caller may clean what only they used).
    public IReadOnlyList<Checkpoint> Prune(string workflow, string? workspace, int keep)
    {
        lock (gate)
        {
            var index = Read(workflow, workspace);
            if (keep < MinKeep) keep = MinKeep;
            if (index.Items.Count <= keep) return [];
            var removed = index.Items.Take(index.Items.Count - keep).ToList();
            if (index.Items.LastOrDefault(c => c.Kind == CheckpointKind.PreRestore) is { } undo) removed.Remove(undo);   // the undo of the latest restore stays
            if (removed.Count == 0) return [];
            index.Items = [.. index.Items.Where(c => !removed.Contains(c))];
            Write(workflow, workspace, index);
            foreach (var c in removed)
            {
                var folder = Path.Combine(CopiesFolder(workflow, workspace), c.Id);
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a later prune tries again */ }
            }
            return removed;
        }
    }

    // The board / memory copies of a checkpoint (already redacted by their own ToJson).
    public void SaveCopy(string workflow, string? workspace, string id, string name, string json)
    {
        if (!IdPattern().IsMatch(id) || name is not ("board.json" or "memory.json")) throw new ArgumentException("Invalid checkpoint copy.");
        if (Encoding.UTF8.GetByteCount(json) > MaxCopyBytes) throw new InvalidOperationException($"The {name} of the checkpoint would be larger than {MaxCopyBytes:N0} bytes.");
        lock (gate)
        {
            var folder = Path.Combine(CopiesFolder(workflow, workspace), id);
            Directory.CreateDirectory(folder);
            AtomicFile.WriteAllText(Path.Combine(folder, name), json);
        }
    }

    public string? ReadCopy(string workflow, string? workspace, string id, string name)
    {
        if (!IdPattern().IsMatch(id) || name is not ("board.json" or "memory.json")) throw new ArgumentException("Invalid checkpoint copy.");
        lock (gate)
        {
            var path = Path.Combine(CopiesFolder(workflow, workspace), id, name);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > MaxCopyBytes) throw new InvalidDataException($"The {name} of checkpoint {id} is too large.");
            return File.ReadAllText(path, Encoding.UTF8);
        }
    }

    private IndexFile Read(string workflow, string? workspace)
    {
        var path = IndexPath(workflow, workspace);
        if (!File.Exists(path)) return new IndexFile();
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
            IndexFile? file;
            try { file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(path, Encoding.UTF8)); }
            catch (JsonException ex) { throw new InvalidDataException("it is not valid JSON: " + ex.Message); }
            if (file is null || file.Version != 1 || file.Items is null || file.Items.Count > MaxCheckpoints || file.NextNumber is < 1 or > 10_000_000) throw new InvalidDataException("it has an invalid shape.");
            var seen = new HashSet<string>();
            foreach (var c in file.Items)
                if (c is null || Validate(c) is { } why || !seen.Add(c.Id)) throw new InvalidDataException("a checkpoint is invalid" + (c is null ? "." : $" ({c.Id}).")) ;
            return file;
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"The checkpoints of '{workflow}' are damaged ({ex.Message.TrimEnd('.')}). Fix or delete {path}.");
        }
    }

    private void Write(string workflow, string? workspace, IndexFile index)
    {
        var json = JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true });
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new InvalidOperationException("The checkpoint index would be too large.");
        var path = IndexPath(workflow, workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, json);
    }

    private static string? Validate(Checkpoint c)
    {
        if (c.Id is null || !IdPattern().IsMatch(c.Id)) return "id";
        if (c.TaskId is null || !(c.TaskId.Length == 0 || TaskPattern().IsMatch(c.TaskId))) return "task";
        if (!Enum.IsDefined(c.Kind)) return "kind";
        if (c.Ref is null || c.Ref.Length > 200 || c.Ref.Any(char.IsControl)) return "ref";
        if (c.Files is < 0 or > 10_000_000) return "files";
        if (c.Summary is null || c.Summary.Length > 320 || c.Summary.Any(ch => char.IsControl(ch) && ch != '\n')) return "summary";
        if (c.Note is { } note && (note.Length > 1020 || note.Any(ch => char.IsControl(ch) && ch != '\n'))) return "note";
        return null;
    }

    private static string Clean(string text) => new([.. text.Select(ch => char.IsControl(ch) && ch != '\n' ? ' ' : ch)]);
    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
