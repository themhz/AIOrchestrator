// The person's changes to the blueprint's requirements and to the memory (Part 2, Phase 5). Only the app commits them (A2), each as a revision by "user" whose
// reason starts with PersonReason; the blueprint stays the replay of its revisions. A requirement the person added or edited is PINNED: capturing the
// Requirements text again (SyncRequirements) neither removes it nor reads the line it replaced as a new requirement, so a person's change is never undone by
// a re-capture. Completed work is never touched; only its memory entry can become Outdated (a task that built a requirement that changed).
public sealed partial class ProjectMemory
{
    public const string PersonReason = "Person: ";

    // The ids the person pinned and the (normalised) texts they replaced or withdrew, replayed from the revisions.
    private (HashSet<string> Pinned, HashSet<string> Retired) PersonState()
    {
        var pinned = new HashSet<string>(); var retired = new HashSet<string>(); var text = new Dictionary<string, string>();
        lock (gate)
            foreach (var r in revisions)
            {
                var person = r.Reason.StartsWith(PersonReason, StringComparison.Ordinal);
                foreach (var c in r.Changes.Where(c => c.Kind == BlueprintKind.Requirement))
                {
                    if (c.Op == ChangeOp.Remove)
                    {
                        if (person && text.TryGetValue(c.Id, out var gone)) retired.Add(RequirementText.Normalize(gone));
                        text.Remove(c.Id); pinned.Remove(c.Id);
                        continue;
                    }
                    if (person)
                    {
                        pinned.Add(c.Id);
                        if (text.TryGetValue(c.Id, out var old) && RequirementText.Normalize(old) != RequirementText.Normalize(c.Text ?? "")) retired.Add(RequirementText.Normalize(old));
                    }
                    text[c.Id] = c.Text ?? "";
                }
            }
        return (pinned, retired);
    }

    // op: add (id = null) | modify | withdraw. basedOn: the number of the revision the person was looking at: a newer blueprint refuses the change.
    public (string? Error, string? Id) ChangeRequirement(string op, string? id, string? text, int? basedOn)
    {
        lock (gate)
        {
            if (basedOn is { } seen && seen != revisions.Count) return ($"The blueprint changed since you looked at it (revision {seen}, now {revisions.Count}): look again and ask again.", null);
            var clean = Redaction.Redact(text ?? "").Trim();
            if (op != "withdraw" && (clean.Length == 0 || clean.Length > MaxRequirementText)) return ($"A requirement needs a text of at most {MaxRequirementText} characters.", null);
            if (op == "add")
            {
                var newId = NextIdLocked(BlueprintKind.Requirement, used);
                var error = Commit("user", PersonReason + "requirement added", [new BlueprintChange { Op = ChangeOp.Add, Kind = BlueprintKind.Requirement, Id = newId, Text = clean, Essential = true, Status = MemoryStatus.Assumed }]);
                return (error, error is null ? newId : null);
            }
            if (id is null || active.GetValueOrDefault(id) is not { Kind: BlueprintKind.Requirement } item) return ($"There is no requirement {id}.", null);
            var change = op == "withdraw" ? new BlueprintChange { Op = ChangeOp.Remove, Kind = BlueprintKind.Requirement, Id = id }
                       : op == "modify" ? new BlueprintChange { Op = ChangeOp.Update, Kind = BlueprintKind.Requirement, Id = id, Text = clean, Essential = true, Status = MemoryStatus.Assumed, Files = item.Files, Refs = item.Refs }
                       : null;
            if (change is null) return ("Unknown change of a requirement.", null);
            var problem = Commit("user", PersonReason + (op == "withdraw" ? "requirement withdrawn" : "requirement changed"), [change]);
            return (problem, problem is null ? id : null);
        }
    }

    // A touched task is Verified again (by the app, never by a person or an agent) after the corrective work passed the Reviewer and its own required tests (ChangeFlow.Finish).
    // The files' hashes are taken again, so that freshness compares with the files as they are now. False when the task has no Reviewer-approved completion entry.
    public bool ReverifyTask(TaskItem t, string reason, bool hashFiles)
    {
        lock (gate)
        {
            if (!t.ReviewApproved || CompletionOf(t) is not { } e || e.Status is MemoryStatus.Assumed or MemoryStatus.Proposed or MemoryStatus.Approved) return false;
            if (e.Status == MemoryStatus.Verified) return true;
            if (SetStatus(e.Id, MemoryStatus.Verified, "app") is not null) return false;
            e.OutdatedBecause = null;
            if (hashFiles && Workspace is { } ws && HashesOf(ws, e.Files) is { Count: > 0 } hashes) e.Hashes = hashes;
            return true;
        }
    }

    // After a cancelled change: the completion entry it had made Outdated is Verified again - only when it still holds (the Reviewer's approval, the same files byte for byte).
    public bool RestoreAfterCancel(TaskItem t, IReadOnlySet<string> cancelled)
    {
        lock (gate)
        {
            if (!t.ReviewApproved || Workspace is not { } ws || CompletionOf(t) is not { Status: MemoryStatus.Outdated, Hashes.Count: > 0 } e) return false;
            if (!cancelled.Any(id => e.OutdatedBecause?.StartsWith($"Change {id} (", StringComparison.Ordinal) == true)) return false;
            if (e.Hashes!.Any(kv => HashOf(ws, kv.Key) != kv.Value) || SetStatus(e.Id, MemoryStatus.Verified, "app") is not null) return false;
            e.OutdatedBecause = null;
            return true;
        }
    }

    // Do these requirements read now as they did at <at>? (A rewrite since then means that what was verified then is not verified now.)
    public bool RequirementsReadAsAt(IEnumerable<string> ids, DateTime at)
    {
        lock (gate)
        {
            string? Text(string id, DateTime until) => revisions.Where(r => r.At <= until).SelectMany(r => r.Changes).LastOrDefault(c => c.Id == id) is { Op: not ChangeOp.Remove } last ? last.Text : null;
            return ids.All(id => Text(id, at) == Text(id, DateTime.MaxValue));
        }
    }

    // The completion entries of these tasks become Outdated (the requirement they built was changed after their verification). Returns how many did.
    public int MarkTasksOutdated(IEnumerable<TaskItem> tasks, string reason)
    {
        lock (gate)
        {
            var count = 0;
            foreach (var t in tasks)
                if (CompletionOf(t) is { } e && e.Status != MemoryStatus.Outdated)
                {
                    (e.Status, e.StatusBy, e.UpdatedAt, e.OutdatedBecause) = (MemoryStatus.Outdated, "app", DateTime.UtcNow, reason.Length > 300 ? reason[..299] + "…" : reason);
                    count++;
                }
            return count;
        }
    }
}
