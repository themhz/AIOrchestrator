// The project memory (Part 2, Phase 1): ONE authoritative, versioned record per project, kept by the app (never by an agent) next to the
// Task Board - see ProjectMemoryStore for the file.
//
//  - The BLUEPRINT is what is being built: requirements (R), objectives (O), constraints (K), decisions (D), components (C), interfaces (I)
//    and the data model (M). It is ONLY the replay of its revisions: a revision is appended (Commit) and never changed or removed, and an
//    ID is never used twice, even after its item was removed. A stored file whose history does not replay is damaged.
//  - The MEMORY is what is known about the project, in five layers. An entry's text never changes; only its status does (Verified, Assumed,
//    Proposed, Outdated), recorded with who changed it. Entries are never deleted.
//
// Everything is validated here (the only way in) and redacted with the app's credential rules. Essential texts - the blueprint's items,
// requirements above all - are never cut: one that is too long is refused. Entry texts are notes and may be cut.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

public enum BlueprintKind { Objective, Requirement, Constraint, Decision, Component, Interface, DataModel }
public enum ChangeOp { Add, Update, Remove }
public enum MemoryLayer { Requirements, Architecture, ProjectState, Task, Knowledge }
public enum MemoryStatus { Verified, Assumed, Proposed, Outdated }

public sealed class BlueprintItem
{
    public string Id { get; init; } = "";
    public BlueprintKind Kind { get; init; }
    public string Text { get; init; } = "";
    public bool Essential { get; init; }
    public MemoryStatus Status { get; init; }
    public IReadOnlyList<string> Files { get; init; } = [];
    public IReadOnlyList<string> Refs { get; init; } = [];
}

public sealed class BlueprintChange
{
    public ChangeOp Op { get; init; }
    public BlueprintKind Kind { get; init; }
    public string Id { get; init; } = "";
    public string? Text { get; init; }
    public bool Essential { get; init; }
    public MemoryStatus Status { get; init; }
    public IReadOnlyList<string> Files { get; init; } = [];
    public IReadOnlyList<string> Refs { get; init; } = [];
}

public sealed class BlueprintRevision
{
    public int Number { get; init; }
    public DateTime At { get; init; }
    public string Author { get; init; } = "";
    public string Reason { get; init; } = "";
    public string? SourceText { get; init; }                       // the full Requirements text a requirements revision was made from
    public IReadOnlyList<BlueprintChange> Changes { get; init; } = [];
}

public sealed class ProjectMemoryEntry
{
    public string Id { get; init; } = "";
    public MemoryLayer Layer { get; init; }
    [JsonInclude] public MemoryStatus Status { get; internal set; }
    public string Text { get; init; } = "";
    public string Source { get; init; } = "";
    public string? TaskId { get; init; }
    public IReadOnlyList<string> Refs { get; init; } = [];
    public IReadOnlyList<string> Files { get; init; } = [];
    public string Key { get; init; } = "";                        // what the entry stands for (plan, done:task-1, ...): makes recording idempotent
    public DateTime CreatedAt { get; init; }
    [JsonInclude] public DateTime UpdatedAt { get; internal set; }
    [JsonInclude] public string? StatusBy { get; internal set; }
}

public sealed partial class ProjectMemory(string workflow, string? workspace)
{
    public const int MaxRequirementText = WorkflowFile.MaxRequirements;   // a requirement may be as long as the Requirements themselves: never cut
    public const int MaxItemText = 4000;
    public const int MaxRequirements = 2000;
    public const int MaxRevisions = 2000;
    public const int MaxChanges = 2 * MaxRequirements;   // one revision can replace every requirement (all removed, all added)
    public const int MaxReason = 500;
    public const int MaxEntryText = 2000;
    public const int MaxEntries = 10000;
    public const int MaxFiles = 50;
    private const int MaxRefs = 50;
    private const string CutMark = "\n… (cut)";

    private static readonly Dictionary<BlueprintKind, char> Prefix = new()
    {
        [BlueprintKind.Objective] = 'O', [BlueprintKind.Requirement] = 'R', [BlueprintKind.Constraint] = 'K', [BlueprintKind.Decision] = 'D',
        [BlueprintKind.Component] = 'C', [BlueprintKind.Interface] = 'I', [BlueprintKind.DataModel] = 'M',
    };

    [GeneratedRegex(@"^[ORKDCIM][1-9]\d{0,5}$")] private static partial Regex ItemId();
    [GeneratedRegex(@"^(user|app|agent-\d{1,4}/[a-z-]{1,20})$")] private static partial Regex Author();
    [GeneratedRegex(@"^task-[1-9]\d{0,5}$")] private static partial Regex TaskId();
    [GeneratedRegex(@"^E([1-9]\d{0,5})$")] private static partial Regex EntryId();
    [GeneratedRegex(@"^[\x21-\x7E]{1,200}$")] private static partial Regex Key();

    public string Workflow { get; } = workflow;
    public string? Workspace { get; } = workspace;

    private readonly List<BlueprintRevision> revisions = [];
    private readonly List<ProjectMemoryEntry> entries = [];
    private readonly Dictionary<string, BlueprintItem> active = [];
    private readonly HashSet<string> used = [];
    private int nextEntry = 1;
    private readonly object gate = new();

    public IReadOnlyList<BlueprintRevision> Revisions { get { lock (gate) return [.. revisions]; } }
    public IReadOnlyList<ProjectMemoryEntry> Entries { get { lock (gate) return [.. entries]; } }

    // The current blueprint: the active items, by kind and then by number.
    public IReadOnlyList<BlueprintItem> Blueprint { get { lock (gate) return [.. active.Values.OrderBy(i => i.Kind).ThenBy(i => Number(i.Id))]; } }

    private static int Number(string id) => int.Parse(id.AsSpan(1));

    // The next free ID of a kind: one above the highest ever used (IDs are never reused).
    public string NextId(BlueprintKind kind)
    {
        lock (gate) return NextIdLocked(kind, used);
    }

    private static string NextIdLocked(BlueprintKind kind, IEnumerable<string> ids)
    {
        var prefix = Prefix[kind];
        return prefix + (ids.Where(id => id[0] == prefix).Select(Number).DefaultIfEmpty(0).Max() + 1).ToString();
    }

    // ---- the blueprint: append a revision (null = committed; otherwise why not, and nothing changed) ----

    public string? Commit(string author, string reason, IReadOnlyList<BlueprintChange> changes, string? sourceText = null)
    {
        lock (gate)
        {
            if (revisions.Count >= MaxRevisions) return $"The blueprint has {MaxRevisions} revisions: no more can be added.";
            var (revision, error) = Prepare(revisions.Count + 1, DateTime.UtcNow, author, reason, changes, sourceText, active, used);
            if (error is not null) return error;
            Apply(revision!);
            return null;
        }
    }

    private void Apply(BlueprintRevision revision)
    {
        revisions.Add(revision);
        foreach (var c in revision.Changes)
        {
            if (c.Op == ChangeOp.Remove) { active.Remove(c.Id); continue; }
            active[c.Id] = new BlueprintItem { Id = c.Id, Kind = c.Kind, Text = c.Text!, Essential = c.Essential, Status = c.Status, Files = c.Files, Refs = c.Refs };
            used.Add(c.Id);
        }
    }

    // Validates a revision against the current state (without changing it) and returns it with every text redacted.
    private static (BlueprintRevision? Revision, string? Error) Prepare(int number, DateTime at, string author, string reason, IReadOnlyList<BlueprintChange>? changes,
                                                                        string? sourceText, IReadOnlyDictionary<string, BlueprintItem> current, IReadOnlySet<string> usedIds)
    {
        if (author is null || !Author().IsMatch(author)) return (null, $"Unknown author '{author}'.");
        var why = Redaction.Redact(reason ?? "").Trim();
        if (why.Length == 0) return (null, "A revision needs a reason.");
        if (why.Length > MaxReason) why = why[..MaxReason] + CutMark;
        string? source = null;
        if (sourceText is not null)
        {
            source = Redaction.Redact(sourceText);
            if (source.Length > MaxRequirementText) return (null, $"The source text is longer than {MaxRequirementText} characters.");
        }
        if (changes is null || changes.Count == 0) return (null, "A revision needs at least one change.");
        if (changes.Count > MaxChanges) return (null, $"A revision may have at most {MaxChanges} changes.");

        var state = new Dictionary<string, BlueprintKind>(current.ToDictionary(p => p.Key, p => p.Value.Kind));
        var ids = new HashSet<string>(usedIds);
        var clean = new List<BlueprintChange>();
        for (var i = 0; i < changes.Count; i++)
        {
            var c = changes[i];
            string Err(string m) => $"Change {i + 1} ({c?.Id}): {m}";
            if (c is null) return (null, $"Change {i + 1} is empty.");
            if (!Enum.IsDefined(c.Op) || !Enum.IsDefined(c.Kind) || !Enum.IsDefined(c.Status)) return (null, Err("unknown operation, kind or status."));
            if (c.Id is null || !ItemId().IsMatch(c.Id) || c.Id[0] != Prefix[c.Kind]) return (null, Err($"the ID of a {c.Kind} must look like {Prefix[c.Kind]}1."));
            if (c.Op == ChangeOp.Add && ids.Contains(c.Id)) return (null, Err("this ID was already used (IDs are never reused)."));
            if (c.Op != ChangeOp.Add && (!state.TryGetValue(c.Id, out var kind) || kind != c.Kind)) return (null, Err("there is no such item."));
            if (c.Op == ChangeOp.Remove)
            {
                state.Remove(c.Id);
                clean.Add(new BlueprintChange { Op = ChangeOp.Remove, Kind = c.Kind, Id = c.Id });
                continue;
            }
            var text = Redaction.Redact(c.Text ?? "").Trim();
            var limit = c.Kind == BlueprintKind.Requirement ? MaxRequirementText : MaxItemText;
            if (text.Length == 0) return (null, Err("the text is empty."));
            if (text.Length > limit) return (null, Err($"the text is longer than {limit} characters (it is never cut: split it)."));
            if (FilesProblem(c.Files) is { } bad) return (null, Err(bad));
            if (c.Refs is null || c.Refs.Count > MaxRefs) return (null, Err($"at most {MaxRefs} refs."));
            if (c.Refs.FirstOrDefault(r => r is null || !(TaskId().IsMatch(r) || ids.Contains(r) || r == c.Id)) is { } unknown) return (null, Err($"unknown ref '{unknown}'."));
            state[c.Id] = c.Kind;
            ids.Add(c.Id);
            clean.Add(new BlueprintChange { Op = c.Op, Kind = c.Kind, Id = c.Id, Text = text, Essential = c.Essential, Status = c.Status, Files = [.. c.Files], Refs = [.. c.Refs] });
        }
        if (state.Values.Count(k => k == BlueprintKind.Requirement) > MaxRequirements) return (null, $"The blueprint may hold at most {MaxRequirements} requirements.");
        return (new BlueprintRevision { Number = number, At = at, Author = author, Reason = why, SourceText = source, Changes = clean }, null);
    }

    private static string? FilesProblem(IReadOnlyList<string>? files)
    {
        if (files is null || files.Count > MaxFiles) return $"at most {MaxFiles} files.";
        foreach (var f in files)
        {
            if (string.IsNullOrWhiteSpace(f) || f.Length > 260 || f.Any(char.IsControl)) return $"invalid file '{f}'.";
            if (Path.IsPathRooted(f) || f.Contains(':') || f.Split('/', '\\').Any(s => s == "..")) return $"the file '{f}' must be a path inside the project (relative, without '..').";
        }
        return null;
    }

    // ---- requirements: captured from the Requirements text (deterministic), with stable IDs ----

    public const double SameRequirement = 0.5;   // word-set similarity from which an edited line is the same requirement (an update keeps its ID)

    // Brings the blueprint's requirements in line with the Requirements text: unchanged items (whitespace, bullet style and order do not count)
    // keep their IDs, edited ones are paired with their old item by word similarity and keep its ID, the rest are added or removed. One revision,
    // only when something changed. Extracted requirements are Assumed: the split is the app's reading, not a confirmed meaning. null = done.
    public string? SyncRequirements(string requirementsText, string author)
    {
        lock (gate)
        {
            var source = Redaction.Redact(requirementsText ?? "");
            // split the text as written, then redact each item: a credential rule must never move where one requirement ends and the next begins
            var parts = RequirementText.Split(requirementsText ?? "").Select(p => (Text: Redaction.Redact(p.Text).Trim(), p.Line)).Where(p => p.Text.Length > 0).ToList();
            if (parts.FirstOrDefault(p => p.Text.Length > MaxRequirementText) is { Text: not null } longOne)
                return $"Requirement starting on line {longOne.Line} is longer than {MaxRequirementText} characters: split it.";
            var wanted = parts.DistinctBy(p => RequirementText.Normalize(p.Text)).ToList();
            var current = active.Values.Where(i => i.Kind == BlueprintKind.Requirement).OrderBy(i => Number(i.Id)).ToList();

            var keptOld = new HashSet<string>();
            var unmatched = new List<(string Text, int Position)>();
            for (var i = 0; i < wanted.Count; i++)
            {
                var norm = RequirementText.Normalize(wanted[i].Text);
                if (current.FirstOrDefault(o => !keptOld.Contains(o.Id) && RequirementText.Normalize(o.Text) == norm) is { } same) keptOld.Add(same.Id);
                else unmatched.Add((wanted[i].Text, i));
            }
            var leftOld = current.Where(o => !keptOld.Contains(o.Id)).ToList();
            // edited lines: the most similar pairs first (ties: the lower ID, then the earlier line)
            var pairs = (from o in leftOld from n in unmatched let sim = RequirementText.Similarity(o.Text, n.Text) where sim >= SameRequirement
                         orderby sim descending, Number(o.Id), n.Position select (o, n)).ToList();
            var changes = new List<BlueprintChange>();
            var (pairedOld, pairedNew) = (new HashSet<string>(), new HashSet<int>());
            foreach (var (o, n) in pairs)
            {
                if (pairedOld.Contains(o.Id) || pairedNew.Contains(n.Position)) continue;
                pairedOld.Add(o.Id);
                pairedNew.Add(n.Position);
                changes.Add(new BlueprintChange { Op = ChangeOp.Update, Kind = BlueprintKind.Requirement, Id = o.Id, Text = n.Text, Essential = true, Status = MemoryStatus.Assumed, Files = o.Files, Refs = o.Refs });
            }
            var next = Number(NextIdLocked(BlueprintKind.Requirement, used));
            foreach (var n in unmatched.Where(n => !pairedNew.Contains(n.Position)))
                changes.Add(new BlueprintChange { Op = ChangeOp.Add, Kind = BlueprintKind.Requirement, Id = "R" + next++, Text = n.Text, Essential = true, Status = MemoryStatus.Assumed });
            foreach (var o in leftOld.Where(o => !pairedOld.Contains(o.Id)))
                changes.Add(new BlueprintChange { Op = ChangeOp.Remove, Kind = BlueprintKind.Requirement, Id = o.Id });
            if (changes.Count == 0) return null;
            var first = !used.Any(id => id[0] == 'R');
            if (revisions.Count >= MaxRevisions) return $"The blueprint has {MaxRevisions} revisions: no more can be added.";
            var (revision, error) = Prepare(revisions.Count + 1, DateTime.UtcNow, author, first ? "Requirements captured" : "Requirements changed", changes, source, active, used);
            if (error is not null) return error;
            Apply(revision!);
            return null;
        }
    }


    // ---- what the board shows, recorded (deterministic and idempotent: the key of an entry says what it stands for) ----

    // Turns the board's facts into entries: the plan (Proposed while it waits, Verified once the person approved it, Outdated when it is
    // rejected, replaced or the project is reset), completed tasks, blocked tasks and the final review's problems (known issues), and the
    // completion of the project. Facts that no longer hold become Outdated; nothing is deleted. The board is the authority: observing it
    // again after a crash between the two saves records what was missed, and never twice. True when anything changed.
    public bool Observe(TaskBoard board)
    {
        lock (gate)
        {
            var changed = false;
            ProjectMemoryEntry? Latest(string key) => entries.FindLast(e => e.Key == key);
            void Add(MemoryLayer layer, MemoryStatus status, string text, string key, string? task = null)
            {
                if (Remember(layer, status, text, "app", key, task) is { } error) throw new InvalidOperationException(error);
                changed = true;
            }
            void Mark(ProjectMemoryEntry e, MemoryStatus status, string by)
            {
                if (e.Status == status) return;
                SetStatus(e.Id, status, by);
                changed = true;
            }

            var p = board.Project;
            var plan = Latest("plan");
            var executing = p.Phase is ProjectPhase.Execution or ProjectPhase.FinalReview or ProjectPhase.Done;
            // no plan, and the project is reset (Idle) or back at the Architect: what the previous plan led to no longer stands. The reset itself is
            // never observed (it is saved while nothing runs), so a project started again is recognised by this too.
            var restarted = p.Plan is null && (p.Status == ProjectStatus.Idle || p.Phase == ProjectPhase.Architect);
            if (p.Plan is { } planText && !string.IsNullOrWhiteSpace(planText))
            {
                if (plan is null || plan.Status == MemoryStatus.Outdated || plan.Text != StoredText(planText))
                {
                    if (plan is not null) Mark(plan, MemoryStatus.Outdated, "app");
                    Add(MemoryLayer.Architecture, executing ? MemoryStatus.Verified : MemoryStatus.Proposed, planText, "plan");
                }
                else if (executing && plan.Status == MemoryStatus.Proposed) Mark(plan, MemoryStatus.Verified, "user");
            }
            else if (plan is not null && plan.Status != MemoryStatus.Outdated && (restarted || p.PlanFeedback is not null && plan.Status == MemoryStatus.Proposed))
                Mark(plan, MemoryStatus.Outdated, "user");   // sent back, or the project was reset (and maybe started again)

            var tasks = board.Tasks.ToDictionary(t => t.Id);
            foreach (var (state, prefix) in new[] { (TaskState.Completed, "done:"), (TaskState.Blocked, "blocked:") })
            {
                foreach (var t in tasks.Values.Where(t => t.State == state))
                    if (Latest(prefix + t.Id) is not { Status: not MemoryStatus.Outdated })
                        Add(state == TaskState.Completed ? MemoryLayer.Task : MemoryLayer.Knowledge, MemoryStatus.Verified,
                            state == TaskState.Completed ? $"{t.Id} completed (approved by the Reviewer): {t.Title}" : $"{t.Id} is Blocked: {t.Note ?? "no reason given."}", prefix + t.Id, t.Id);
                foreach (var e in entries.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal) && e.Status != MemoryStatus.Outdated).ToList())
                    if (!tasks.TryGetValue(e.Key[prefix.Length..], out var t) || t.State != state) Mark(e, MemoryStatus.Outdated, "app");
            }

            if (p.Status == ProjectStatus.NeedsAttention && !string.IsNullOrWhiteSpace(p.FinalFeedback))
            {
                var key = "final:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.FinalFeedback)))[..12].ToLowerInvariant();
                if (Latest(key) is null) Add(MemoryLayer.Knowledge, MemoryStatus.Verified, "Final review found problems: " + p.FinalFeedback, key);
            }
            if (p.Status == ProjectStatus.Completed || restarted)
                foreach (var e in entries.Where(e => e.Key.StartsWith("final:", StringComparison.Ordinal) && e.Status != MemoryStatus.Outdated).ToList()) Mark(e, MemoryStatus.Outdated, "app");
            if (p.Status == ProjectStatus.Completed)
            {
                if (p.CompletedAt is { } at && Latest("completed:" + at.ToUniversalTime().ToString("O")) is null)
                    Add(MemoryLayer.ProjectState, MemoryStatus.Verified, "Project completed", "completed:" + at.ToUniversalTime().ToString("O"));
            }
            return changed;
        }
    }

    // The text as an entry stores it (redacted, trimmed, cut), to compare with what is stored.
    private static string StoredText(string text)
    {
        var clean = Redaction.Redact(text).Trim();
        return clean.Length > MaxEntryText ? clean[..MaxEntryText] + CutMark : clean;
    }

    // ---- the memory: entries are added and change status; nothing is deleted ----

    public string? Remember(MemoryLayer layer, MemoryStatus status, string text, string source, string key, string? taskId = null,
                            IReadOnlyList<string>? refs = null, IReadOnlyList<string>? files = null)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            var clean = StoredText(text ?? "");
            var entry = new ProjectMemoryEntry { Id = "E" + nextEntry, Layer = layer, Status = status, Text = clean, Source = source, TaskId = taskId, Refs = [.. refs ?? []], Files = [.. files ?? []],
                                          Key = key, CreatedAt = now, UpdatedAt = now };
            if (EntryProblem(entry, used) is { } error) return error;
            if (entries.Count >= MaxEntries) return $"The project memory is full ({MaxEntries} entries): nothing is deleted, so no entry can be added.";
            entries.Add(entry);
            nextEntry++;
            return null;
        }
    }

    public string? SetStatus(string entryId, MemoryStatus status, string by)
    {
        lock (gate)
        {
            if (entries.Find(e => e.Id == entryId) is not { } entry) return $"There is no entry {entryId}.";
            if (!Enum.IsDefined(status)) return "Unknown status.";
            if (by is null || !Author().IsMatch(by)) return $"Unknown author '{by}'.";
            (entry.Status, entry.StatusBy, entry.UpdatedAt) = (status, by, DateTime.UtcNow);
            return null;
        }
    }

    private static string? EntryProblem(ProjectMemoryEntry e, IReadOnlySet<string> usedIds)
    {
        if (!Enum.IsDefined(e.Layer) || !Enum.IsDefined(e.Status)) return "Unknown layer or status.";
        if (e.Source is null || !Author().IsMatch(e.Source)) return $"Unknown source '{e.Source}'.";
        if (e.StatusBy is not null && !Author().IsMatch(e.StatusBy)) return $"Unknown author '{e.StatusBy}'.";
        if (e.Key is null || !Key().IsMatch(e.Key)) return "An entry needs a key (printable, without spaces, at most 200 characters).";
        if (string.IsNullOrWhiteSpace(e.Text) || e.Text.Length > MaxEntryText + CutMark.Length) return "An entry needs a text of at most " + MaxEntryText + " characters.";
        if (e.TaskId is not null && !TaskId().IsMatch(e.TaskId)) return $"Unknown task '{e.TaskId}'.";
        if (e.Refs is null || e.Refs.Count > MaxRefs || e.Refs.Any(r => r is null || !(TaskId().IsMatch(r) || usedIds.Contains(r)))) return "An entry refers to an unknown ID.";
        return FilesProblem(e.Files);
    }

    // ---- JSON (untrusted on load: everything is validated again, and the history must replay) ----

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;
        public string? Workflow { get; set; }
        public string? Workspace { get; set; }
        public int NextEntry { get; set; }
        public List<BlueprintRevision>? Revisions { get; set; }
        public List<ProjectMemoryEntry>? Entries { get; set; }
    }

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson()
    {
        lock (gate) return JsonSerializer.Serialize(new StoreFile { Workflow = Workflow, Workspace = Workspace, NextEntry = nextEntry, Revisions = revisions, Entries = entries }, WriteOptions);
    }

    public static ProjectMemory Parse(string json, string workflow, string? workspace)
    {
        StoreFile file;
        try { file = JsonSerializer.Deserialize<StoreFile>(json, ReadOptions) ?? throw new InvalidDataException("the file is empty."); }
        catch (JsonException ex) { throw new InvalidDataException($"the file is not valid JSON ({ex.Message})."); }
        static InvalidDataException Bad(string m) => new(m);
        if (file.Version != 1) throw Bad($"unsupported version {file.Version}.");
        if (file.Workflow != workflow || !string.Equals(file.Workspace, workspace, StringComparison.OrdinalIgnoreCase)) throw Bad("it belongs to another workflow or workspace.");
        var memory = new ProjectMemory(workflow, workspace);
        var stored = file.Revisions ?? [];
        if (stored.Count > MaxRevisions) throw Bad($"more than {MaxRevisions} revisions.");
        for (var i = 0; i < stored.Count; i++)
        {
            var r = stored[i] ?? throw Bad($"revision {i + 1} is empty.");
            if (r.Number != i + 1) throw Bad($"revision {i + 1} is numbered {r.Number}: the history is not in order.");
            var (revision, error) = Prepare(r.Number, r.At, r.Author, r.Reason, r.Changes, r.SourceText, memory.active, memory.used);
            if (error is not null) throw Bad($"revision {r.Number} does not apply: {error}");
            memory.Apply(revision!);
        }
        var list = file.Entries ?? [];
        if (list.Count > MaxEntries) throw Bad($"more than {MaxEntries} entries.");
        var seen = new HashSet<string>();
        var highest = 0;
        foreach (var e in list)
        {
            if (e is null || EntryId().Match(e.Id ?? "") is not { Success: true } m || !seen.Add(e.Id!)) throw Bad($"an entry has an invalid or repeated id ({e?.Id}).");
            if (EntryProblem(e, memory.used) is { } error) throw Bad($"entry {e.Id}: {error}");
            highest = Math.Max(highest, int.Parse(m.Groups[1].Value));
            memory.entries.Add(e);
        }
        if (file.NextEntry <= highest || file.NextEntry < 1) throw Bad("the entry counter is behind its entries.");
        memory.nextEntry = file.NextEntry;
        return memory;
    }
}
