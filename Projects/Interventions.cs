// Applies the person's queued requests (Part 2, Phase 5): at the earliest safe boundary - between agent runs inside a run, and at once when no agent runs.
// Plain C#: it validates and commits (A2); nothing here asks an agent. Every request ends Applied or Refused, with what came of it.
using System.Text.Json;

public sealed record AppliedRequests(int Applied, string? Stop, bool MemoryChanged);

public static class InterventionApplier
{
    public static AppliedRequests Apply(TaskBoard board, ProjectMemory? memory, TestEvidence? evidence = null)
    {
        int applied = 0; string? stop = null; var memoryChanged = false;
        foreach (var i in board.QueuedInterventions)
        {
            string? error = null, done = null;
            switch (i.Kind)
            {
                case InterventionKind.Feedback:
                    error = board.AddPersonFeedback(i.Target ?? "", i.Text);
                    done = $"Added to {i.Target}: it reaches the task's next prompt (an agent that is working on it now is not interrupted).";
                    break;
                case InterventionKind.Priority:
                    if (!Enum.TryParse<TaskPriority>(i.Op, true, out var priority)) { error = "Unknown priority."; break; }
                    error = board.SetPriority(i.Target ?? "", priority);
                    done = $"{i.Target} now has priority {priority}.";
                    break;
                case InterventionKind.Requirement:
                    if (memory is null) { error = "The project memory is not available, so the blueprint cannot be changed."; break; }
                    (error, done) = ChangeRequirement(board, memory, i);
                    memoryChanged |= error is null;
                    break;
                case InterventionKind.Memory:
                    if (memory is null) { error = "The project memory is not available."; break; }
                    if (i.Op == "outdate") error = memory.SetStatus(i.Target ?? "", MemoryStatus.Outdated, "user");
                    else error = memory.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, i.Text, "user", "note:" + i.Id);
                    done = i.Op == "outdate" ? $"{i.Target} is marked Outdated (nothing is deleted)." : "Your note is in the project memory (Assumed: it is yours, not verified by the app).";
                    memoryChanged |= error is null;
                    break;
                case InterventionKind.Bug:
                case InterventionKind.Change:
                {
                    // like an architecture change: only between tasks (a task that is being worked on or reviewed finishes first; the request stays queued, in order)
                    if (board.Tasks.Any(t => t.State == TaskState.InProgress || t.State == TaskState.InReview && !t.AwaitingAcceptance)) continue;
                    var (change, problem) = ChangeFlow.Analyse(board, memory, evidence, i);
                    error = problem;
                    if (change is null) break;
                    done = $"{change.Id}: {change.Note}";
                    memoryChanged = true;   // (an Autonomous approval changes the memory)
                    if (change.Status == ChangeStatus.Planned) stop = $"{change.Id} waits for your approval: the project stopped at a safe point. Approve or dismiss it in Project, then Continue.";
                    break;
                }
                case InterventionKind.Architecture:
                    // only between tasks: a task that is being worked on or reviewed finishes first (the request stays queued, in order)
                    if (board.Tasks.Any(t => t.State == TaskState.InProgress || t.State == TaskState.InReview && !t.AwaitingAcceptance)) continue;
                    error = board.RequestArchitectureChange(i.Text);
                    if (error is null)
                    {
                        done = "An architecture change was requested: the Architect plans it against the approved architecture, and you approve the result. Completed work stays as it is. Continue to go on.";
                        stop = "An architecture change was requested: the project stopped at a safe point. Continue plans it.";
                    }
                    break;
            }
            board.FinishIntervention(i.Id, error is null ? InterventionStatus.Applied : InterventionStatus.Refused, error ?? done ?? "Done.");
            applied++;
            if (stop is not null) break;   // (the rest waits: the plan is going to change)
        }
        return new AppliedRequests(applied, stop, memoryChanged);
    }

    private static (string? Error, string? Done) ChangeRequirement(TaskBoard board, ProjectMemory memory, Intervention i)
    {
        var (error, id) = memory.ChangeRequirement(i.Op ?? "", i.Target, i.Text, i.BasedOnRevision);
        if (error is not null) return (error, null);
        var revision = memory.Revisions.Count;
        if (i.Op == "add") return (null, $"{id} was added to the blueprint (revision {revision}). No task builds it yet: ask for an architecture change, or add a task on the Task Board.");
        // work that was already done is kept; the memory of what built the requirement is marked Outdated, and the tasks that still have to be done are told
        var touched = board.Tasks.Where(t => t.Requirements.Contains(id!)).ToList();
        var completed = touched.Where(t => t.State == TaskState.Completed).ToList();
        var outdated = memory.MarkTasksOutdated(completed, $"requirement {id} was {(i.Op == "withdraw" ? "withdrawn" : "changed")} by you after it was verified");
        if (i.Op == "modify") foreach (var open in touched.Where(t => t.State != TaskState.Completed)) board.AddPersonFeedback(open.Id, $"Requirement {id} was changed by the person: {Short(i.Text)}");
        return (null, $"{id} {(i.Op == "withdraw" ? "withdrawn" : "changed")} (revision {revision}). Completed work is kept{(outdated > 0 ? $"; {outdated} completed task(s) that built it ({string.Join(", ", completed.Select(t => t.Id))}) are marked Outdated in the memory" : "")}{(i.Op == "modify" ? "; the open tasks that build it were told" : "")}.");
    }

    private static string Short(string text) => text.Length <= 300 ? text : text[..299] + "…";
}

// What an architecture change would change: the components, interfaces, data items, decisions and constraints that are new, gone or different.
public static class ArchitectureDiff
{
    private static readonly (string Array, string Label)[] Parts = [("components", "Component"), ("interfaces", "Interface"), ("dataModel", "Data"), ("decisions", "Decision"), ("constraints", "Constraint")];

    public static IReadOnlyList<string> Compute(string? oldJson, string? newJson)
    {
        var lines = new List<string>();
        try
        {
            using var a = JsonDocument.Parse(string.IsNullOrWhiteSpace(oldJson) ? "{}" : oldJson);
            using var b = JsonDocument.Parse(string.IsNullOrWhiteSpace(newJson) ? "{}" : newJson);
            foreach (var (array, label) in Parts)
            {
                var before = Items(a.RootElement, array); var after = Items(b.RootElement, array);
                foreach (var (key, raw) in after) if (!before.ContainsKey(key)) lines.Add($"+ {label}: {key}");
                foreach (var (key, raw) in before) if (!after.ContainsKey(key)) lines.Add($"- {label}: {key}");
                foreach (var (key, raw) in after) if (before.TryGetValue(key, out var was) && was != raw) lines.Add($"~ {label}: {key} (changed)");
            }
        }
        catch (JsonException) { lines.Add("(the architecture could not be compared)"); }
        return lines;
    }

    private static Dictionary<string, string> Items(JsonElement root, string array)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.EnumerateObject())
        {
            if (!string.Equals(p.Name, array, StringComparison.OrdinalIgnoreCase) || p.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in p.Value.EnumerateArray())
            {
                string key = item.ValueKind == JsonValueKind.Object
                    ? item.EnumerateObject().Where(x => x.Name.ToLowerInvariant() is "name" or "decision" or "constraint").Select(x => x.Value.ToString()).FirstOrDefault() ?? item.GetRawText()
                    : item.ToString();
                key = key.Length > 120 ? key[..119] + "…" : key;
                map[key] = item.GetRawText();
            }
        }
        return map;
    }
}
