using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// The Task Board: the planned work of one workflow in one Project Workspace. Tasks are only created, edited, assigned and
// deleted by the user here: nothing assigns or runs a task automatically yet, and no agent reads them.
//
// Storage: plain local JSON in the application's own data folder (never inside the Project Workspace, which agents can
// write to), one file per saved workflow AND workspace:
//   <folder>\<workflow name>\<ws-hash | no-workspace>.json
// so the board of one workflow never shows up in another workflow, and changing the workspace of a workflow gives another board.

public enum TaskState { Pending, InProgress, InReview, Completed, Blocked }
public enum TaskPriority { Low, Medium, High, Critical }

public sealed class TaskItem
{
    public string Id { get; set; } = "";                          // task-N: stable, never reused after a deletion
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public List<string> AcceptanceCriteria { get; set; } = [];
    public List<string> Dependencies { get; set; } = [];           // ids of the tasks this one depends on
    public string? AssignedAgentId { get; set; }                   // agent-N of the workflow, or none
    public TaskState State { get; set; } = TaskState.Pending;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// What the user types in the task form.
public sealed record TaskInput(string Title, string Description, TaskPriority Priority, IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<string> Dependencies, string? AgentId, TaskState State);

public sealed class TaskBoard
{
    public const int MaxTasks = 500, MaxTitle = 120, MaxDescription = 5_000, MaxCriteria = 20, MaxCriterion = 500, MaxDependencies = 50;

    private static readonly Regex TaskIdPattern = new(@"\Atask-[1-9][0-9]{0,5}\z"), AgentIdPattern = new(@"\Aagent-[0-9]{1,6}\z");

    public string Workflow { get; }
    public string? Workspace { get; }       // the canonical workspace path this board belongs to (null = the workflow has none)
    public int NextNumber { get; private set; } = 1;
    private readonly List<TaskItem> tasks = [];

    public TaskBoard(string workflow, string? workspace) => (Workflow, Workspace) = (workflow, workspace);

    public IReadOnlyList<TaskItem> Tasks => tasks;
    public int Count => tasks.Count;
    public TaskItem? Get(string id) => tasks.Find(t => t.Id == id);

    public static string StateLabel(TaskState s) => s switch
    {
        TaskState.InProgress => "In Progress",
        TaskState.InReview => "In Review",
        _ => s.ToString(),
    };

    // ---- validation --------------------------------------------------------------------------------------------------

    // Text typed by the user: trimmed, credential-like text redacted (the file is plain text), blank criteria dropped.
    public static TaskInput Sanitize(TaskInput i) => i with
    {
        Title = ExecutionStore.Clean(i.Title.Trim()) ?? "",
        Description = ExecutionStore.Clean(i.Description.Trim()) ?? "",
        AcceptanceCriteria = [.. i.AcceptanceCriteria.Select(c => ExecutionStore.Clean(c.Trim()) ?? "").Where(c => c.Length > 0)],
        Dependencies = [.. i.Dependencies.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct()],
        AgentId = string.IsNullOrWhiteSpace(i.AgentId) ? null : i.AgentId.Trim(),
    };

    // The rules that need no board: null = acceptable.
    public static string? ValidateShape(TaskInput i)
    {
        if (i.Title.Length == 0) return "Enter a title.";
        if (i.Title.Length > MaxTitle) return $"The title is longer than {MaxTitle} characters.";
        if (i.Title.Any(char.IsControl)) return "The title cannot contain control characters or line breaks.";
        if (i.Description.Length > MaxDescription) return $"The description is longer than {MaxDescription:N0} characters.";
        if (i.AcceptanceCriteria.Count > MaxCriteria) return $"At most {MaxCriteria} acceptance criteria (one per line).";
        if (i.AcceptanceCriteria.Any(c => c.Length > MaxCriterion)) return $"An acceptance criterion is longer than {MaxCriterion} characters.";
        if (!Enum.IsDefined(i.Priority)) return "Unknown priority.";
        if (!Enum.IsDefined(i.State)) return "Unknown status.";
        if (i.Dependencies.Count > MaxDependencies) return $"At most {MaxDependencies} dependencies.";
        if (i.Dependencies.Any(d => !TaskIdPattern.IsMatch(d))) return "A dependency is not a valid task id.";
        if (i.AgentId is not null && !AgentIdPattern.IsMatch(i.AgentId)) return "Invalid agent id.";
        return null;
    }

    // The chain that makes <id> depend on itself if it got <deps> as dependencies ("task-1 → task-2 → task-1"), or null.
    public string? FindCycle(string id, IEnumerable<string> deps)
    {
        foreach (var dep in deps)
        {
            if (dep == id) return $"{id} cannot depend on itself.";
            var path = PathTo(dep, id, []);
            if (path is not null) return $"Circular dependency: {id} → {string.Join(" → ", path)}.";
        }
        return null;
    }

    // A dependency path from <from> to <target> through the existing dependencies, or null.
    private List<string>? PathTo(string from, string target, HashSet<string> seen)
    {
        if (from == target) return [from];
        if (!seen.Add(from) || Get(from) is not { } task) return null;
        foreach (var next in task.Dependencies)
            if (PathTo(next, target, seen) is { } rest) { rest.Insert(0, from); return rest; }
        return null;
    }

    private string? CheckAgainstBoard(string? selfId, TaskInput i, IReadOnlySet<string>? knownAgents)
    {
        if (ValidateShape(i) is { } shape) return shape;
        foreach (var dep in i.Dependencies)
            if (Get(dep) is null) return $"{dep} does not exist on this board.";
        if (selfId is not null && FindCycle(selfId, i.Dependencies) is { } cycle) return cycle;
        if (i.AgentId is not null && knownAgents is not null && !knownAgents.Contains(i.AgentId)) return $"{i.AgentId} is not an agent of this workflow.";
        return null;
    }

    // ---- changes (each one validates first and changes nothing when it returns an error) -----------------------------

    public string? Add(TaskInput input, IReadOnlySet<string>? knownAgents, out TaskItem? created)
    {
        created = null;
        if (tasks.Count >= MaxTasks) return $"A board holds at most {MaxTasks} tasks.";
        input = Sanitize(input);
        if (CheckAgainstBoard(null, input, knownAgents) is { } error) return error; // a new task has no dependents yet: no cycle is possible
        var now = DateTime.UtcNow;
        created = new TaskItem { Id = "task-" + NextNumber++, CreatedAt = now, UpdatedAt = now };
        Apply(created, input);
        tasks.Add(created);
        return null;
    }

    public string? Update(string id, TaskInput input, IReadOnlySet<string>? knownAgents)
    {
        if (Get(id) is not { } task) return $"{id} does not exist.";
        input = Sanitize(input);
        if (CheckAgainstBoard(id, input, knownAgents) is { } error) return error;
        Apply(task, input);
        task.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    public string? SetState(string id, TaskState state)
    {
        if (Get(id) is not { } task) return $"{id} does not exist.";
        if (!Enum.IsDefined(state)) return "Unknown status.";
        if (task.State != state) (task.State, task.UpdatedAt) = (state, DateTime.UtcNow);
        return null;
    }

    // Deletes a task; the other tasks stop depending on it (<unlinked> = how many did).
    public string? Delete(string id, out int unlinked)
    {
        unlinked = 0;
        if (Get(id) is not { } task) return $"{id} does not exist.";
        tasks.Remove(task);
        foreach (var other in tasks)
            if (other.Dependencies.Remove(id)) { unlinked++; other.UpdatedAt = DateTime.UtcNow; }
        return null;
    }

    // Tasks assigned to an agent that is not in the (saved) workflow any more become unassigned. Returns how many.
    public int UnassignMissingAgents(IEnumerable<string> existingAgents)
    {
        var keep = existingAgents.ToHashSet();
        var changed = 0;
        foreach (var t in tasks.Where(t => t.AssignedAgentId is not null && !keep.Contains(t.AssignedAgentId)))
            (t.AssignedAgentId, t.UpdatedAt, changed) = (null, DateTime.UtcNow, changed + 1);
        return changed;
    }

    private static void Apply(TaskItem t, TaskInput i) =>
        (t.Title, t.Description, t.Priority, t.AcceptanceCriteria, t.Dependencies, t.AssignedAgentId, t.State) =
        (i.Title, i.Description, i.Priority, [.. i.AcceptanceCriteria], [.. i.Dependencies], i.AgentId, i.State);

    // ---- file ----------------------------------------------------------------------------------------------------------

    private sealed class BoardFile
    {
        public int Version { get; set; } = 1;
        public string? Workflow { get; set; }
        public string? Workspace { get; set; }
        public int NextNumber { get; set; } = 1;
        public List<TaskItem>? Tasks { get; set; }
    }

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson() => JsonSerializer.Serialize(new BoardFile { Workflow = Workflow, Workspace = Workspace, NextNumber = NextNumber, Tasks = tasks }, WriteOptions);

    // Reads and VALIDATES a stored board (untrusted input): it must belong to this workflow + workspace, and every task and
    // dependency must be valid, without circles. Throws InvalidDataException with a readable reason.
    public static TaskBoard Parse(string json, string workflow, string? workspace)
    {
        BoardFile file;
        try
        {
            file = JsonSerializer.Deserialize<BoardFile>(json, ReadOptions) ?? throw new InvalidDataException("the file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the file is not valid JSON ({ex.Message}).");
        }
        static InvalidDataException Bad(string m) => new(m);
        if (file.Version != 1) throw Bad($"unsupported version {file.Version}.");
        if (file.Workflow != workflow || !string.Equals(file.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
            throw Bad("it belongs to another workflow or workspace.");
        var list = file.Tasks ?? [];
        if (list.Count > MaxTasks) throw Bad($"more than {MaxTasks} tasks.");

        var ids = new HashSet<string>();
        var highest = 0;
        foreach (var t in list)
        {
            if (t is null || t.Id is null || !TaskIdPattern.IsMatch(t.Id) || !ids.Add(t.Id)) throw Bad("task ids must be valid and unique.");
            highest = Math.Max(highest, int.Parse(t.Id[5..]));
            t.Description ??= "";
            t.AcceptanceCriteria ??= [];
            t.Dependencies ??= [];
            if (t.Title is null || t.AcceptanceCriteria.Any(c => c is null) || t.Dependencies.Any(d => d is null)) throw Bad($"{t.Id} is incomplete.");
            var shape = ValidateShape(new TaskInput(t.Title, t.Description, t.Priority, t.AcceptanceCriteria, t.Dependencies, t.AssignedAgentId, t.State));
            if (shape is not null) throw Bad($"{t.Id}: {shape}");
            if (t.Dependencies.Distinct().Count() != t.Dependencies.Count) throw Bad($"{t.Id} lists a dependency twice.");
        }
        if (file.NextNumber < 1 || file.NextNumber > 999_999 || file.NextNumber <= highest) throw Bad("the next task number is invalid.");

        var board = new TaskBoard(workflow, workspace) { NextNumber = file.NextNumber };
        board.tasks.AddRange(list);
        foreach (var t in list)
        {
            foreach (var dep in t.Dependencies)
                if (!ids.Contains(dep)) throw Bad($"{t.Id} depends on {dep}, which does not exist.");
            if (board.FindCycle(t.Id, t.Dependencies) is { } cycle) throw Bad(cycle);
        }
        return board;
    }
}

// The stored task boards: JSON files in a folder that belongs to the app (outside every Project Workspace).
public static class TaskStore
{
    // AIORCHESTRATOR_TASKS overrides the folder (used by the tests).
    public static string Directory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_TASKS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "tasks"));

    private const long MaxFileBytes = 2_000_000;
    private static readonly object gate = new();

    private static string FolderOf(string workflow)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(Directory, workflow));
        if (Path.GetDirectoryName(folder) != Directory) throw new ArgumentException("Invalid workflow name."); // never leave the folder
        return folder;
    }

    // One board per workspace: the file name is a hash of the canonical path (case-insensitive, like Windows), so no path
    // text is ever used as a file name.
    public static string KeyOf(string? workspace) =>
        workspace is null ? "no-workspace"
        : "ws-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace.ToLowerInvariant())))[..16].ToLowerInvariant();

    private static string PathOf(string workflow, string? workspace) => Path.Combine(FolderOf(workflow), KeyOf(workspace) + ".json");

    // The saved board (an empty one when there is none). A damaged file throws InvalidDataException; it is never overwritten here.
    public static TaskBoard Load(string workflow, string? workspace)
    {
        lock (gate)
        {
            var path = PathOf(workflow, workspace);
            if (!File.Exists(path)) return new TaskBoard(workflow, workspace);
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
                return TaskBoard.Parse(File.ReadAllText(path, Encoding.UTF8), workflow, workspace);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"The task board of '{workflow}' is damaged ({ex.Message.TrimEnd('.')}). Fix or delete its file in {Directory}.");
            }
        }
    }

    // Saves the whole board atomically (a failed save never leaves half a file).
    public static void Save(TaskBoard board)
    {
        lock (gate)
        {
            var path = PathOf(board.Workflow, board.Workspace);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, board.ToJson(), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
    }

    // All the boards of a workflow (when the workflow is deleted or replaced by another one).
    public static void DeleteWorkflow(string workflow)
    {
        lock (gate)
        {
            var folder = FolderOf(workflow);
            if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    // Every board of the workflow: tasks assigned to an agent that no longer exists become unassigned. A damaged board is left alone.
    public static void UnassignMissingAgents(string workflow, IEnumerable<string> existingAgents)
    {
        lock (gate)
        {
            var folder = FolderOf(workflow);
            if (!System.IO.Directory.Exists(folder)) return;
            var agents = existingAgents.ToHashSet();
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
            {
                try
                {
                    if (file.Length > MaxFileBytes) continue;
                    var json = File.ReadAllText(file.FullName, Encoding.UTF8);
                    using var doc = JsonDocument.Parse(json);
                    var workspace = doc.RootElement.TryGetProperty("workspace", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                    var board = TaskBoard.Parse(json, workflow, workspace);
                    if (board.UnassignMissingAgents(agents) > 0) Save(board);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { }
            }
        }
    }

    // The number of tasks stored for a workflow (for the delete confirmation).
    public static int CountTasks(string workflow)
    {
        var folder = FolderOf(workflow);
        if (!System.IO.Directory.Exists(folder)) return 0;
        var total = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
        {
            try
            {
                if (file.Length > MaxFileBytes) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("tasks", out var t) && t.ValueKind == JsonValueKind.Array) total += t.GetArrayLength();
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return total;
    }
}
