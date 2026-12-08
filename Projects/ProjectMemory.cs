// The project memory (Part 2, Phase 1): ONE authoritative, versioned record per project, kept by the app (never by an agent) next to the
// Task Board - see ProjectMemoryStore for the file.
//
//  - The BLUEPRINT is what is being built: requirements (R), objectives (O), constraints (K), decisions (D), components (C), interfaces (I)
//    and the data model (M). It is ONLY the replay of its revisions: a revision is appended (Commit) and never changed or removed, and an
//    ID is never used twice, even after its item was removed. A stored file whose history does not replay is damaged.
//  - The MEMORY is what is known about the project, in five layers. An entry's text never changes; only its status does (Verified, Assumed,
//    Proposed, Approved, Outdated), recorded with who changed it. Entries are never deleted.
//
// Three states are kept apart (Phase 2): PROPOSED is what an agent proposed (the Architect's plan and its blueprint items); APPROVED is what
// the person accepted (the plan approval: the plan entry and the Architect's items, by "user", in a "Plan approved" revision); VERIFIED is
// what the app itself observed. An approval is never a verification, and an agent's claim (the final review's findings) is only Assumed.
//
// Everything is validated here (the only way in) and redacted with the app's credential rules. Nothing authoritative is ever cut: a text
// that is too long is refused (display and prompts may shorten it; the record never does).
// VERIFIED is a claim only the app's own checks make: completed and blocked tasks and the completion, which it derives from the board. A
// blueprint item cannot be Verified (no evidence is recorded for it). A stored file is not trusted: on load every other Verified is read as
// Assumed, an Approved item that no approval made is read as Proposed, and every text is redacted again (LoadCorrections says what was
// corrected). A file of Phase 1.1, which recorded the approved plan and the final review's findings as Verified, is read as Approved and
// Assumed: that is what they always were, so it is no correction.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

public enum BlueprintKind { Objective, Requirement, Constraint, Decision, Component, Interface, DataModel }
public enum ChangeOp { Add, Update, Remove }
public enum MemoryLayer { Requirements, Architecture, ProjectState, Task, Knowledge }
public enum MemoryStatus { Verified, Assumed, Proposed, Outdated, Approved }   // (Approved last: the stored names, and the order of the others, are unchanged)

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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Essential { get; init; }
    public MemoryStatus? Status { get; init; }                     // Add / Update: Assumed when not given; a removal has none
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
    // freshness (Phase 3): the hash of each file when the entry was verified (SHA-256, or size:ticks for a file over 5 MB), and why it became
    // Outdated when one of them changed or went (Refresh). Absent in older files: such an entry is never outdated by freshness.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? Hashes { get; internal set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutdatedBecause { get; internal set; }
}

public sealed partial class ProjectMemory(string workflow, string? workspace)
{
    public const int MaxRequirementText = WorkflowFile.MaxRequirements;   // a requirement may be as long as the Requirements themselves: never cut
    public const int MaxItemText = 4000;
    public const int MaxRequirements = 2000;
    public const int MaxRevisions = 2000;
    public const int MaxChanges = 2 * MaxRequirements;   // one revision can replace every requirement (all removed, all added)
    public const int MaxReason = 500;
    public const int MaxEntryText = TaskBoard.MaxPlanText;   // an entry can hold the whole plan: never cut
    public const int MaxEntries = 10000;
    public const int MaxFiles = 50;
    private const int MaxRefs = 50;
    private const string CutMark = "\n… (cut)";

    // The reasons of the revisions that carry the Architect's blueprint, and who may write them
    public const string ArchitectReason = "Architect plan";   // the Architect's contract: Proposed items (author agent-N/architect)
    public const string ApprovedReason = "Plan approved";     // the person's approval: the same items Approved (author user)
    public const string AutoApprovedReason = "Plan approved automatically";   // Autonomous mode (Phase 5): the same items Approved by the app after validation, never by "user"
    public const string OutdatedReason = "Plan outdated";     // the plan was sent back or the project restarted: the items are removed (author app)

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
    public IReadOnlyList<string> LoadCorrections { get; private set; } = [];   // what Parse corrected in the file (unsupported Verified, unredacted text)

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
            var (revision, error) = Prepare(revisions.Count + 1, DateTime.UtcNow, author, reason, changes, sourceText, active, used, null);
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
            active[c.Id] = new BlueprintItem { Id = c.Id, Kind = c.Kind, Text = c.Text!, Essential = c.Essential, Status = c.Status ?? MemoryStatus.Assumed, Files = c.Files, Refs = c.Refs };
            used.Add(c.Id);
        }
    }

    // Validates a revision against the current state (without changing it) and returns it with every text redacted. <corrections> is given
    // when the revision is read from a file: an unsupported Verified is then read as Assumed (and noted) instead of refused.
    private static (BlueprintRevision? Revision, string? Error) Prepare(int number, DateTime at, string author, string reason, IReadOnlyList<BlueprintChange>? changes,
                                                                        string? sourceText, IReadOnlyDictionary<string, BlueprintItem> current, IReadOnlySet<string> usedIds, List<string>? corrections)
    {
        if (author is null || !Author().IsMatch(author)) return (null, $"Unknown author '{author}'.");
        var why = Redaction.Redact(reason ?? "").Trim();
        if (why.Length == 0) return (null, "A revision needs a reason.");
        // (a file of the first version may hold a reason cut with the cut mark)
        if (why.Length > MaxReason + (corrections is null ? 0 : CutMark.Length)) return (null, $"The reason is longer than {MaxReason} characters (it is never cut).");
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
            if (!Enum.IsDefined(c.Op) || !Enum.IsDefined(c.Kind) || (c.Status is { } s && !Enum.IsDefined(s))) return (null, Err("unknown operation, kind or status."));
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
            var status = c.Status ?? MemoryStatus.Assumed;
            if (status == MemoryStatus.Approved && !((author == "user" && why == ApprovedReason || author == "app" && why == AutoApprovedReason) && c.Op == ChangeOp.Update && c.Kind != BlueprintKind.Requirement))
            {
                if (corrections is null) return (null, Err("an item is Approved only by the person's plan approval (and a requirement never is)."));
                corrections.Add($"{c.Id} was Approved in the file without the person's approval: it is read as Proposed.");
                status = MemoryStatus.Proposed;
            }
            if (status == MemoryStatus.Verified)
            {
                if (corrections is null) return (null, Err("an item is Verified only by evidence the app records, and none is recorded yet: add it as Assumed or Proposed."));
                corrections.Add($"{c.Id} was Verified in the file without recorded evidence: it is read as Assumed.");
                status = MemoryStatus.Assumed;
            }
            state[c.Id] = c.Kind;
            ids.Add(c.Id);
            clean.Add(new BlueprintChange { Op = c.Op, Kind = c.Kind, Id = c.Id, Text = text, Essential = c.Essential, Status = status, Files = [.. c.Files], Refs = [.. c.Refs] });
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

    // ---- the Architect's contract: the blueprint's components, interfaces, data model, decisions and constraints ----

    // The revision a contract makes: every active item of the Architect's kinds is removed and the contract's items are added, Proposed, with
    // new IDs (never reused). The requirements stay. None when there is nothing to remove or add.
    private List<BlueprintChange> ArchitectureChanges(ArchitectContract c)
    {
        var changes = active.Values.Where(i => i.Kind != BlueprintKind.Requirement).OrderBy(i => i.Kind).ThenBy(i => Number(i.Id))
            .Select(i => new BlueprintChange { Op = ChangeOp.Remove, Kind = i.Kind, Id = i.Id }).ToList();
        var next = new Dictionary<BlueprintKind, int>();
        void Add(BlueprintKind kind, string text, bool essential = false, IReadOnlyList<string>? refs = null, IReadOnlyList<string>? files = null)
        {
            var n = next.TryGetValue(kind, out var x) ? x : Number(NextIdLocked(kind, used));
            next[kind] = n + 1;
            changes.Add(new BlueprintChange { Op = ChangeOp.Add, Kind = kind, Id = $"{Prefix[kind]}{n}", Text = text, Essential = essential, Status = MemoryStatus.Proposed, Refs = [.. refs ?? []], Files = [.. files ?? []] });
        }
        foreach (var x in c.Components) Add(BlueprintKind.Component, $"{x.Name}: {x.Responsibility}", refs: x.Requirements, files: x.Files);
        foreach (var x in c.Interfaces) Add(BlueprintKind.Interface, $"{x.Name}{(x.Between.Count > 0 ? " (" + string.Join(" ↔ ", x.Between) + ")" : "")}: {x.Description}");
        foreach (var x in c.DataModel) Add(BlueprintKind.DataModel, $"{x.Name}: {x.Description}");
        foreach (var x in c.Decisions) Add(BlueprintKind.Decision, x.Reason.Length > 0 ? $"{x.Decision} — {x.Reason}" : x.Decision, refs: x.Requirements);
        foreach (var x in c.Constraints) Add(BlueprintKind.Constraint, x.Constraint, essential: x.Kind == "security");
        return changes;
    }

    // Whether the contract can be committed (nothing changes): null = it can, otherwise why not. The director checks this before it shows the plan.
    public string? CheckArchitecture(ArchitectContract c)
    {
        lock (gate)
        {
            var changes = ArchitectureChanges(c);
            if (changes.Count == 0) return null;
            if (revisions.Count >= MaxRevisions) return $"The blueprint has {MaxRevisions} revisions: no more can be added.";
            return Prepare(revisions.Count + 1, DateTime.UtcNow, "app", ArchitectReason, changes, null, active, used, null).Error;
        }
    }

    // Commits the contract as one "Architect plan" revision (author: the Architect, agent-N/architect). null = committed (or nothing to do).
    public string? CommitArchitecture(ArchitectContract c, string author)
    {
        lock (gate)
        {
            var changes = ArchitectureChanges(c);
            return changes.Count == 0 ? null : Commit(author, ArchitectReason, changes);
        }
    }

    // ---- requirements: captured from the Requirements text (deterministic), with stable IDs ----

    // An edited line keeps its requirement's ID only when the match is reliable; anything unclear gets a new ID (the old one is removed), never a guess.
    public const double SameRequirement = 0.6;   // content-word similarity from which an edited line can be the same requirement
    public const int MinSharedWords = 2;         // ... sharing at least this many content words
    public const double ClearMargin = 0.1;       // ... and clearly closer to it than to any other old or new line

    // Brings the blueprint's requirements in line with the Requirements text, with stable IDs. One revision, only when something changed:
    //  1. the same text (whitespace and bullet style aside) is the same requirement, wherever it moved;
    //  2. the same words (case and punctuation aside) are the same requirement when no other old or new line has those words;
    //  3. an edited line is the same requirement when the two are each other's clear best match: similarity >= SameRequirement, at least
    //     MinSharedWords content words in common, and every other candidate on either side at least ClearMargin less similar;
    //  everything else is added (a new ID) or removed. The revision's reason counts what was edited, added and removed.
    // Extracted requirements are Assumed: the split is the app's reading, not a confirmed meaning. null = done.
    public string? SyncRequirements(string requirementsText, string author)
    {
        lock (gate)
        {
            var source = Redaction.Redact(requirementsText ?? "");
            // split the text as written, then redact each item: a credential rule must never move where one requirement ends and the next begins
            var parts = RequirementText.Split(requirementsText ?? "").Select(p => (Text: Redaction.Redact(p.Text).Trim(), p.Line)).Where(p => p.Text.Length > 0).ToList();
            if (parts.FirstOrDefault(p => p.Text.Length > MaxRequirementText) is { Text: not null } longOne)
                return $"Requirement starting on line {longOne.Line} is longer than {MaxRequirementText} characters: split it.";
            // what the person added or changed (Phase 5) is pinned: it is not matched, replaced or removed here, and the line it replaced is not a new requirement
            var (pinned, retired) = PersonState();
            var pinnedTexts = active.Values.Where(i => pinned.Contains(i.Id)).Select(i => RequirementText.Normalize(i.Text)).ToHashSet();
            var wanted = parts.DistinctBy(p => RequirementText.Normalize(p.Text)).Where(p => !retired.Contains(RequirementText.Normalize(p.Text)) && !pinnedTexts.Contains(RequirementText.Normalize(p.Text))).Select(p => p.Text).ToList();
            var current = active.Values.Where(i => i.Kind == BlueprintKind.Requirement && !pinned.Contains(i.Id)).OrderBy(i => Number(i.Id)).ToList();

            var leftOld = current.ToList();
            var leftNew = Enumerable.Range(0, wanted.Count).ToList();
            var updates = new List<(BlueprintItem Old, string Text)>();
            // 1. the same text
            foreach (var n in leftNew.ToList())
                if (leftOld.FirstOrDefault(o => RequirementText.Normalize(o.Text) == RequirementText.Normalize(wanted[n])) is { } same) { leftOld.Remove(same); leftNew.Remove(n); }
            // 2. the same words, when they are unique on both sides
            foreach (var n in leftNew.ToList())
            {
                var words = RequirementText.WordKey(wanted[n]);
                if (words.Length == 0 || leftNew.Count(x => RequirementText.WordKey(wanted[x]) == words) != 1) continue;
                if (leftOld.Where(o => RequirementText.WordKey(o.Text) == words).ToList() is not [var old]) continue;
                updates.Add((old, wanted[n])); leftOld.Remove(old); leftNew.Remove(n);
            }
            // 3. edits: each other's clear best match
            var score = leftOld.ToDictionary(o => o.Id, o => leftNew.ToDictionary(n => n, n => RequirementText.Compare(o.Text, wanted[n])));
            bool Clear(double best, IEnumerable<double> others) => others.All(x => x <= best - ClearMargin);
            foreach (var o in leftOld.ToList())
                foreach (var n in leftNew.ToList())
                {
                    var (sim, shared) = score[o.Id][n];
                    if (sim < SameRequirement || shared < MinSharedWords) continue;
                    if (!Clear(sim, leftNew.Where(x => x != n).Select(x => score[o.Id][x].Similarity))) continue;
                    if (!Clear(sim, leftOld.Where(x => x.Id != o.Id).Select(x => score[x.Id][n].Similarity))) continue;
                    updates.Add((o, wanted[n])); leftOld.Remove(o); leftNew.Remove(n);
                    break;
                }

            var changes = updates.Select(u => new BlueprintChange { Op = ChangeOp.Update, Kind = BlueprintKind.Requirement, Id = u.Old.Id, Text = u.Text, Essential = true, Status = MemoryStatus.Assumed, Files = u.Old.Files, Refs = u.Old.Refs }).ToList();
            var next = Number(NextIdLocked(BlueprintKind.Requirement, used));
            foreach (var n in leftNew)
                changes.Add(new BlueprintChange { Op = ChangeOp.Add, Kind = BlueprintKind.Requirement, Id = "R" + next++, Text = wanted[n], Essential = true, Status = MemoryStatus.Assumed });
            foreach (var o in leftOld)
                changes.Add(new BlueprintChange { Op = ChangeOp.Remove, Kind = BlueprintKind.Requirement, Id = o.Id });
            if (changes.Count == 0) return null;
            var first = !used.Any(id => id[0] == 'R');
            var reason = first ? "Requirements captured" : $"Requirements changed: {updates.Count} edited, {leftNew.Count} added, {leftOld.Count} removed";
            if (revisions.Count >= MaxRevisions) return $"The blueprint has {MaxRevisions} revisions: no more can be added.";
            var (revision, error) = Prepare(revisions.Count + 1, DateTime.UtcNow, author, reason, changes, source, active, used, null);
            if (error is not null) return error;
            Apply(revision!);
            return null;
        }
    }

    // ---- what the board shows, recorded (deterministic and idempotent: the key of an entry says what it stands for) ----

    // Turns the board's facts into entries: the plan (Proposed while it waits, Approved once the person approved it, Outdated when it is
    // rejected, replaced or the project is reset), completed tasks, blocked tasks and the final review's problems (known issues, Assumed: an
    // agent's claim), and the completion of the project. The Architect's contract (ProjectInfo.Architecture) is committed with the plan entry
    // as Proposed items, Approved with the plan ("Plan approved", by the person), and removed when the plan no longer stands ("Plan outdated"). Facts that no longer hold become Outdated; nothing is deleted. The board is the authority: observing it
    // again after a crash between the two saves records what was missed, and never twice. True when anything changed.
    public bool Observe(TaskBoard board)
    {
        lock (gate)
        {
            var changed = false;
            ProjectMemoryEntry? Latest(string key) => entries.FindLast(e => e.Key == key);
            void Add(MemoryLayer layer, MemoryStatus status, string text, string key, string? task = null, IReadOnlyList<string>? files = null)
            {
                if (Remember(layer, status, text, "app", key, task, files: files) is { } error) throw new InvalidOperationException(error);
                changed = true;
            }
            // an entry is recorded again only when none stands; one that freshness outdated waits for the task to COMPLETE again (an edit of the
            // completed task, or the removal of its worktree, does not verify it again)
            bool Due(string key, TaskItem t) => Latest(key) is not { } last || last.Status == MemoryStatus.Outdated && (last.OutdatedBecause is null || t.CompletedAt > last.UpdatedAt);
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
                    Add(MemoryLayer.Architecture, MemoryStatus.Proposed, planText, "plan");
                    plan = Latest("plan")!;
                    // the contract the plan was rendered from (validated by the director against these requirements; a file changed by hand that no
                    // longer fits is left out: the plan entry holds the whole plan anyway)
                    if (p.Architecture is { } json && p.ArchitectId is { } architect)
                    {
                        var ids = active.Values.Where(i => i.Kind == BlueprintKind.Requirement).Select(i => i.Id).ToHashSet();
                        if (Contracts.ParseArchitect(json, ids).Value is { } contract)
                        {
                            // the plan entry is recorded; items the blueprint refuses are reported (the director's MemoryProblem), never dropped in silence
                            if (CommitArchitecture(contract, $"{architect}/architect") is { } refused)
                                throw new InvalidOperationException("the Architect's components could not be recorded in the blueprint: " + refused);
                            changed = true;
                        }
                    }
                }
                var automatic = p.PlanApprovedBy?.StartsWith("automatically", StringComparison.Ordinal) == true;   // Autonomous mode: the app approved it, and says so
                if (executing && plan.Status == MemoryStatus.Proposed) Mark(plan, MemoryStatus.Approved, automatic ? "app" : "user");
                if (executing && active.Values.Where(i => i.Kind != BlueprintKind.Requirement && i.Status == MemoryStatus.Proposed).OrderBy(i => i.Kind).ThenBy(i => Number(i.Id)).ToList() is { Count: > 0 } proposed)
                {
                    if (Commit(automatic ? "app" : "user", automatic ? AutoApprovedReason : ApprovedReason, [.. proposed.Select(i => new BlueprintChange { Op = ChangeOp.Update, Kind = i.Kind, Id = i.Id, Text = i.Text, Essential = i.Essential, Status = MemoryStatus.Approved, Files = i.Files, Refs = i.Refs })]) is { } error)
                        throw new InvalidOperationException(error);
                    changed = true;
                }
            }
            else
            {
                if (plan is not null && plan.Status != MemoryStatus.Outdated && (restarted || p.PlanFeedback is not null && plan.Status == MemoryStatus.Proposed))
                    Mark(plan, MemoryStatus.Outdated, "user");   // sent back, or the project was reset (and maybe started again)
                // no plan stands: neither do the Architect's items
                if (active.Values.Where(i => i.Kind != BlueprintKind.Requirement).OrderBy(i => i.Kind).ThenBy(i => Number(i.Id)).ToList() is { Count: > 0 } stale)
                {
                    if (Commit("app", OutdatedReason, [.. stale.Select(i => new BlueprintChange { Op = ChangeOp.Remove, Kind = i.Kind, Id = i.Id })]) is { } error)
                        throw new InvalidOperationException(error);
                    changed = true;
                }
            }

            // a task is known by its identity (its id AND when it was created): a number used again - a board made again, a lost write - is
            // another task, so the entries of the earlier one become Outdated instead of standing for the new one
            foreach (var (state, prefix) in new[] { (TaskState.Completed, "done:"), (TaskState.Blocked, "blocked:") })
            {
                var holding = board.Tasks.Where(t => t.State == state).ToList();
                foreach (var t in holding)
                    if (Due(prefix + TaskKey(t), t))
                    {
                        // a completion is Verified only with the Reviewer's approval; completed by hand, or with its review left to the final
                        // review, it is Assumed and says so
                        var (status, text) = state != TaskState.Completed ? (MemoryStatus.Verified, $"{t.Id} is Blocked: {t.Note ?? "no reason given."}")
                            : t.ReviewApproved ? (MemoryStatus.Verified, $"{t.Id} completed (approved by the Reviewer{(t.BrowserNote is null ? "" : "; " + t.BrowserNote)}): {t.Title}")
                            : t.BrowserWaived ? (MemoryStatus.Assumed, $"{t.Id} completed (browser verification was waived by the person: not verified in a browser): {t.Title}")
                            : t.ReviewDeferred ? (MemoryStatus.Assumed, $"{t.Id} completed (its review is left to the final review): {t.Title}")
                            : (MemoryStatus.Assumed, $"{t.Id} completed (no Reviewer approval recorded): {t.Title}");
                        // a completion names the files of the Developer's validated report (those inside the project); a Verified one keeps their hashes
                        var files = state == TaskState.Completed && t.Report is { } rep ? rep.FilesChanged.Where(f => FilesProblem([f]) is null).Distinct().Take(MaxFiles).ToList() : [];
                        Add(state == TaskState.Completed ? MemoryLayer.Task : MemoryLayer.Knowledge, status, text, prefix + TaskKey(t), t.Id, files);
                        // (not in worktree mode: the work is in the integration worktree, not in the Project Workspace that freshness reads)
                        if (status == MemoryStatus.Verified && !board.UseWorktrees && Workspace is { } ws && HashesOf(ws, files) is { Count: > 0 } hashes) entries[^1].Hashes = hashes;
                    }
                var current = holding.Select(t => prefix + TaskKey(t)).ToHashSet();
                foreach (var e in entries.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal) && e.Status != MemoryStatus.Outdated && !current.Contains(e.Key)).ToList())
                    Mark(e, MemoryStatus.Outdated, "app");
            }

            // a completed task's open issues and limitations, from its Developer's VALIDATED report (TaskItem.Report): Assumed knowledge (its claim)
            var issueKeys = new HashSet<string>();
            foreach (var t in board.Tasks.Where(t => t.State == TaskState.Completed && t.Report is not null))
            {
                var n = 0;
                foreach (var (kind, line) in t.Report!.OpenIssues.Select(x => ("open issue", x)).Concat(t.Report.Limitations.Select(x => ("limitation", x))).Where(x => !string.IsNullOrWhiteSpace(x.Item2)).Take(MaxIssuesPerTask))
                {
                    var key = $"issue:{TaskKey(t)}:{++n}";
                    issueKeys.Add(key);
                    if (Due(key, t)) Add(MemoryLayer.Knowledge, MemoryStatus.Assumed, $"{t.Id} {kind} (reported by its Developer): {line.Trim()}", key, t.Id);
                }
            }
            foreach (var e in entries.Where(e => e.Key.StartsWith("issue:", StringComparison.Ordinal) && e.Status != MemoryStatus.Outdated && !issueKeys.Contains(e.Key)).ToList())
                Mark(e, MemoryStatus.Outdated, "app");

            if (p.Status == ProjectStatus.NeedsAttention && !string.IsNullOrWhiteSpace(p.FinalFeedback))
            {
                var key = "final:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.FinalFeedback)))[..12].ToLowerInvariant();
                if (Latest(key) is null) Add(MemoryLayer.Knowledge, MemoryStatus.Assumed, "Final review found problems: " + p.FinalFeedback, key);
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

    public const int MaxIssuesPerTask = 10;
    public const long MaxHashedBytes = 5 * 1024 * 1024;
    private const string Unreadable = "?";

    // The latest completion entry of a task (done:<task identity>), or null.
    public ProjectMemoryEntry? CompletionOf(TaskItem t) { lock (gate) return entries.FindLast(e => e.Key == "done:" + TaskKey(t)); }

    // Freshness: every entry that is not Outdated and holds hashes is checked against the files in the workspace; one whose file changed or
    // went becomes Outdated, saying which. A file that cannot be read now is left as it is. Returns how many entries became Outdated.
    public int Refresh()
    {
        if (Workspace is not { } ws) return 0;
        lock (gate)
        {
            var count = 0;
            foreach (var e in entries.Where(e => e.Status != MemoryStatus.Outdated && e.Hashes is { Count: > 0 }))
            {
                var changed = e.Hashes!.Where(kv => HashOf(ws, kv.Key) is var now && now != Unreadable && now != kv.Value).Select(kv => kv.Key).ToList();
                if (changed.Count == 0) continue;
                var why = "files changed since it was verified: " + string.Join(", ", changed);
                (e.Status, e.StatusBy, e.UpdatedAt, e.OutdatedBecause) = (MemoryStatus.Outdated, "app", DateTime.UtcNow, why.Length > 300 ? why[..299] + "…" : why);
                count++;
            }
            return count;
        }
    }

    // Files changed outside the app (found by the checkpoints' comparison): every entry that is not Outdated and names one of them becomes Outdated, saying why.
    // This also covers entries without file hashes. Only the app calls it (A2). Returns how many entries became Outdated.
    public int MarkOutdatedForFiles(IEnumerable<string> files, string reason)
    {
        var changed = files.Select(CheckpointPolicy.Listed).Where(f => f is not null).Select(f => f!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (changed.Count == 0) return 0;
        lock (gate)
        {
            var count = 0;
            foreach (var e in entries.Where(e => e.Status != MemoryStatus.Outdated && (e.Files.Any(f => CheckpointPolicy.Listed(f) is { } l && changed.Contains(l)) || e.Hashes is { } h && h.Keys.Any(k => changed.Contains(k)))))
            {
                (e.Status, e.StatusBy, e.UpdatedAt, e.OutdatedBecause) = (MemoryStatus.Outdated, "app", DateTime.UtcNow, reason.Length > 300 ? reason[..299] + "…" : reason);
                count++;
            }
            return count;
        }
    }

    private static Dictionary<string, string> HashesOf(string workspace, IEnumerable<string> files) =>
        files.Select(f => (File: f, Hash: HashOf(workspace, f))).Where(x => x.Hash is not null && x.Hash != Unreadable).ToDictionary(x => x.File, x => x.Hash!);

    // A file's hash, or null when it is not there (or not a plain file inside the workspace: a path that leaves it, or a link on the way);
    // Unreadable when it cannot be read now. A file over MaxHashedBytes is known by its size and time.
    private static string? HashOf(string workspace, string file)
    {
        try
        {
            var root = Path.GetFullPath(workspace).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, file));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            var info = new FileInfo(full);
            if (!info.Exists) return null;
            for (FileSystemInfo? x = info; x is not null && x.FullName.Length >= root.Length; x = x is FileInfo f ? f.Directory : ((DirectoryInfo)x).Parent)
                if (x.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            if (info.Length > MaxHashedBytes) return $"size:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
            using var stream = File.OpenRead(full);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return Unreadable; }
    }

    [GeneratedRegex(@"^([0-9a-f]{64}|size:\d{1,19}:\d{1,19})$")] private static partial Regex HashValue();

    // A task's identity in the entry keys: its id and its creation time.
    private static string TaskKey(TaskItem t) => $"{t.Id}@{t.CreatedAt.Ticks}";

    // The text as an entry stores it (redacted and trimmed; never cut), to compare with what is stored.
    private static string StoredText(string text) => Redaction.Redact(text).Trim();

    // Only what the app derives from the board can be Verified, and only the plan can be Approved (see the top of this file).
    private static readonly string[] DerivedKeys = ["done:", "blocked:", "completed:"];
    private static bool Derived(string? source, string? key) =>
        source == "app" && key is not null && DerivedKeys.Any(k => key.StartsWith(k, StringComparison.Ordinal));
    private static bool Approvable(string? source, string? key) => source == "app" && key == "plan";
    private static string? StatusProblem(MemoryStatus status, string? source, string? key) =>
        status == MemoryStatus.Verified && !Derived(source, key) ? "Only a fact the app derives from the board can be Verified."
        : status == MemoryStatus.Approved && !Approvable(source, key) ? "Only the plan can be Approved (by the person's approval)."
        : null;

    // ---- the memory: entries are added and change status; nothing is deleted ----

    public string? Remember(MemoryLayer layer, MemoryStatus status, string text, string source, string key, string? taskId = null,
                            IReadOnlyList<string>? refs = null, IReadOnlyList<string>? files = null)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            var tooLong = $"An entry's text is longer than {MaxEntryText} characters (it is never cut).";
            if ((text ?? "").Length > MaxEntryText) return tooLong;   // (before the redaction, which is slow on huge texts)
            var clean = StoredText(text ?? "");
            if (clean.Length > MaxEntryText) return tooLong;
            if (StatusProblem(status, source, key) is { } wrong) return wrong;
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
            if (StatusProblem(status, entry.Source, entry.Key) is { } wrong) return wrong;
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
        if (string.IsNullOrWhiteSpace(e.Text) || e.Text.Length > MaxEntryText) return "An entry needs a text of at most " + MaxEntryText + " characters.";
        if (e.TaskId is not null && !TaskId().IsMatch(e.TaskId)) return $"Unknown task '{e.TaskId}'.";
        if (e.Refs is null || e.Refs.Count > MaxRefs || e.Refs.Any(r => r is null || !(TaskId().IsMatch(r) || usedIds.Contains(r)))) return "An entry refers to an unknown ID.";
        if (e.Hashes is { } hashes && (hashes.Count > MaxFiles || FilesProblem([.. hashes.Keys]) is not null || hashes.Values.Any(v => v is null || !HashValue().IsMatch(v)))) return "An entry holds invalid file hashes.";
        if (e.OutdatedBecause is { } why && (why.Length > 300 || why.Any(char.IsControl))) return "An entry's outdated reason is invalid.";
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
        var corrections = new List<string>();
        var stored = file.Revisions ?? [];
        if (stored.Count > MaxRevisions) throw Bad($"more than {MaxRevisions} revisions.");
        for (var i = 0; i < stored.Count; i++)
        {
            var r = stored[i] ?? throw Bad($"revision {i + 1} is empty.");
            if (r.Number != i + 1) throw Bad($"revision {i + 1} is numbered {r.Number}: the history is not in order.");
            var (revision, error) = Prepare(r.Number, r.At, r.Author, r.Reason, r.Changes, r.SourceText, memory.active, memory.used, corrections);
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
            var entry = e;
            if (Redaction.Redact(e.Text) is var redacted && redacted != e.Text)
            {
                entry = new ProjectMemoryEntry { Id = e.Id, Layer = e.Layer, Status = e.Status, Text = redacted, Source = e.Source, TaskId = e.TaskId, Refs = e.Refs, Files = e.Files,
                                                 Key = e.Key, CreatedAt = e.CreatedAt, UpdatedAt = e.UpdatedAt, StatusBy = e.StatusBy, Hashes = e.Hashes, OutdatedBecause = e.OutdatedBecause };
                corrections.Add($"{e.Id} held text that looks like a credential: it is redacted.");
            }
            // Phase 1.1 recorded the approved plan and the final review's findings as Verified: they are Approved and Assumed (no correction)
            if (entry.Status == MemoryStatus.Verified && entry.Source == "app" && entry.Key == "plan") entry.Status = MemoryStatus.Approved;
            else if (entry.Status == MemoryStatus.Verified && entry.Source == "app" && entry.Key.StartsWith("final:", StringComparison.Ordinal)) entry.Status = MemoryStatus.Assumed;
            if (entry.Status == MemoryStatus.Approved && !Approvable(entry.Source, entry.Key))
            {
                (entry.Status, entry.StatusBy, entry.UpdatedAt) = (MemoryStatus.Assumed, "app", DateTime.UtcNow);
                corrections.Add($"{e.Id} was Approved in the file, but only the plan can be: it is read as Assumed.");
            }
            if (entry.Status == MemoryStatus.Verified && !Derived(entry.Source, entry.Key))
            {
                (entry.Status, entry.StatusBy, entry.UpdatedAt) = (MemoryStatus.Assumed, "app", DateTime.UtcNow);
                corrections.Add($"{e.Id} was Verified in the file, but it is not a fact the app derives from the board: it is read as Assumed.");
            }
            memory.entries.Add(entry);
        }
        if (file.NextEntry <= highest || file.NextEntry < 1) throw Bad("the entry counter is behind its entries.");
        memory.nextEntry = file.NextEntry;
        memory.LoadCorrections = corrections;
        return memory;
    }
}
