using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// A workflow saved as a local JSON file: nodes (ids, types, positions, settings), connections and the Requirements text.
// It never contains credentials, execution outputs or statuses: only what the user designed and asked for.
public sealed class WorkflowFile
{
    public int Version { get; set; } = 1;
    public List<WorkflowNode> Nodes { get; set; } = [];
    public List<WorkflowConnection> Connections { get; set; } = [];
    public string? Workspace { get; set; }                  // the Project Workspace folder (absent = none)
    public const int MaxRequirements = 50_000;
    public string? Requirements { get; set; }               // the Requirements text (any text: multiline, Unicode). Absent in files saved before it was stored: loading such a file clears the Requirements editor
    public Dictionary<string, string>? Memory { get; set; } // the initial shared memory (each run gets its own copy); absent when empty
    public double? BudgetCredits { get; set; }              // the optional usage budget of one execution, in credits (absent = none): see UsageBudget.cs

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly Regex AgentId = new(@"\Aagent-[0-9]{1,6}\z"), IfId = new(@"\Aif-[0-9]{1,6}\z");

    public const int MaxWaypoints = 20, MaxCoordinate = 100_000;   // limits of one connector's custom path

    public string ToJson() => JsonSerializer.Serialize(this, WriteOptions);

    // Reads and VALIDATES a file (it is untrusted input): throws InvalidDataException with a readable reason.
    public static WorkflowFile Parse(string json)
    {
        WorkflowFile file;
        try
        {
            file = JsonSerializer.Deserialize<WorkflowFile>(json, ReadOptions) ?? throw new InvalidDataException("The file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The file is not valid JSON: {ex.Message}");
        }
        file.Validate();
        return file;
    }

    private void Validate()
    {
        static InvalidDataException Bad(string message) => new(message);
        if (Version != 1) throw Bad($"Unsupported workflow version {Version}.");
        if (Nodes.Count > 200 || Connections.Count > 1000) throw Bad("The workflow is too large.");

        var ids = new HashSet<string>();
        var loops = 0;
        foreach (var n in Nodes)
        {
            if (n is null || n.Id is null || n.Id.Length > 64 || !ids.Add(n.Id)) throw Bad("Node ids must be present and unique.");
            if (Math.Abs(n.X) > 100_000 || Math.Abs(n.Y) > 100_000 || n.Slot is < 0 or > 10_000) throw Bad($"Node '{n.Id}' has an invalid position.");
            if (n.Orientation is < 0 or > 3) throw Bad($"Node '{n.Id}' has an invalid orientation.");
            switch (n.Type)
            {
                case "requirements" when n.Id == WorkflowExecutor.RequirementsId:
                    break;
                case "agent" when AgentId.IsMatch(n.Id):
                    if (string.IsNullOrWhiteSpace(n.Name) || n.Name.Length > 100) throw Bad($"Agent '{n.Id}' needs a name of up to 100 characters.");
                    if (CodexModels.ValidateSelection(n.Model, n.ReasoningEffort) is { } selection) throw Bad($"Agent '{n.Id}': {selection}");
                    if (!ProjectWorkspace.TryParse(n.Sandbox, out _)) throw Bad($"Agent '{n.Id}': unknown sandbox mode '{n.Sandbox}'.");
                    if (string.IsNullOrWhiteSpace(n.Instructions) || n.Instructions.Length > 20_000) throw Bad($"Agent '{n.Id}' needs instructions of up to 20000 characters.");
                    foreach (var (server, permission) in n.Mcp ?? new Dictionary<string, WorkflowPermission>())
                    {
                        // These names are later placed on a command line: only the safe forms are accepted.
                        if (McpServers.ValidateName(server) is not null) throw Bad($"Agent '{n.Id}': invalid MCP server name '{server}'.");
                        if (permission is null) throw Bad($"Agent '{n.Id}': invalid MCP permission for '{server}'.");
                        permission.Allowed ??= [];
                        permission.Denied ??= [];
                        foreach (var tool in permission.Allowed.Concat(permission.Denied))
                            if (!McpServers.IsSafeToolName(tool)) throw Bad($"Agent '{n.Id}': invalid MCP tool name '{tool}'.");
                    }
                    break;
                case "if" when IfId.IsMatch(n.Id):
                    if ((n.Field ?? "").Length > 200 || (n.Value ?? "").Length > 200 || (n.Operator ?? "").Length > 20) throw Bad($"IF node '{n.Id}' has a setting that is too long.");
                    break;
                case "loop" when n.Id == WorkflowExecutor.LoopId:
                    loops++;
                    break;
                default:
                    throw Bad($"Node '{n.Id}' has an unknown type '{n.Type}'.");
            }
        }
        if (loops > 1) throw Bad("Only one Loop node is supported.");

        // The workspace is untrusted input too: only a path that passes the (file-free) rules is accepted; existence is checked when it is used.
        if (Requirements is { Length: > MaxRequirements }) throw Bad($"The Requirements are longer than {MaxRequirements:N0} characters.");
        if (Workspace is not null && ProjectWorkspace.Check(Workspace) is { } workspaceError) throw Bad($"Project Workspace: {workspaceError}");
        if (Workspace is not null && Workspace != ProjectWorkspace.Normalize(Workspace)) throw Bad("Project Workspace: the path is not in its canonical form.");

        if (UsageBudget.Validate(BudgetCredits) is { } budgetError) throw Bad($"Budget: {budgetError}");

        if (Memory is { } memory)
        {
            if (memory.Count > SharedMemory.MaxEntries) throw Bad($"The shared memory has more than {SharedMemory.MaxEntries} entries.");
            foreach (var (key, value) in memory)
            {
                if (SharedMemory.ValidateKey(key) is { } keyError) throw Bad($"Shared memory: invalid key: {keyError}");
                if (SharedMemory.ValidateValue(value) is { } valueError) throw Bad($"Shared memory key '{key}': {valueError}");
            }
        }

        var seen = new HashSet<(string, string, string?)>();
        foreach (var c in Connections)
        {
            if (c is null || c.From is null || c.To is null) throw Bad("A connection is incomplete.");
            if (!ids.Contains(c.From) || !ids.Contains(c.To) || c.To == WorkflowExecutor.RequirementsId || c.From == c.To)
                throw Bad($"Connection {c.From} → {c.To} does not connect two existing nodes.");
            var fromIf = c.From.StartsWith("if-");
            if (fromIf != (c.Port is "true" or "false") || (!fromIf && c.Port is not null)) throw Bad($"Connection {c.From} → {c.To} has an invalid port.");
            if (!seen.Add((c.From, c.To, c.Port))) throw Bad($"Connection {c.From} → {c.To} appears twice.");
            if (c.Waypoints is { } waypoints && (waypoints.Count > MaxWaypoints || waypoints.Any(p => p is null || Math.Abs(p.X) > MaxCoordinate || Math.Abs(p.Y) > MaxCoordinate)))
                throw Bad($"Connection {c.From} → {c.To} has an invalid path (at most {MaxWaypoints} waypoints inside the canvas).");
        }
    }
}

public sealed class WorkflowNode
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = ""; // requirements | agent | if | loop
    public int X { get; set; }
    public int Y { get; set; }
    public int Slot { get; set; } // grid slot used to place the next new nodes
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Orientation { get; set; } // agent only: side of the input port (0 left, 1 top, 2 right, 3 bottom); the output is opposite. Absent = 0

    // agent
    public string? Name { get; set; }
    public string? Instructions { get; set; }
    public Dictionary<string, WorkflowPermission>? Mcp { get; set; } // MCP server -> permitted / denied tools
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ReadsMemory { get; set; }  // shared memory goes into its prompt
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool WritesMemory { get; set; } // may write memory via JSON output
    public string? Model { get; set; }                       // absent = Default (Codex's own configuration)
    public string? ReasoningEffort { get; set; }             // absent = Default; only together with a model
    public string? Sandbox { get; set; }                     // absent = "read-only"; or "workspace-write" (only inside the Project Workspace)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ReuseSession { get; set; } // reuse its Codex session across loop iterations of one execution
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AgentMemory { get; set; }   // "Enable Agent Memory": individual persistent memory (the memory itself is never saved here)

    // IF/ELSE
    public string? Field { get; set; }
    public string? Operator { get; set; }
    public string? Value { get; set; }

    // loop
    public int? MaxIterations { get; set; }
}

public sealed class WorkflowPermission
{
    public List<string> Allowed { get; set; } = [];
    public List<string> Denied { get; set; } = [];
}

public sealed class WorkflowConnection
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? Port { get; set; } // "true" / "false" for connections leaving an IF node
    public List<WorkflowPoint>? Waypoints { get; set; } // the custom path of the connector (canvas coordinates); absent = the automatic path
}

public sealed class WorkflowPoint
{
    public int X { get; set; }
    public int Y { get; set; }
}

public record WorkflowInfo(string Name, DateTime Modified);

// The saved workflows: *.json files in one local folder (no database).
public static class WorkflowStore
{
    // Folder of the saved workflows. AIORCHESTRATOR_WORKFLOWS overrides it (used by the tests).
    public static string Directory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_WORKFLOWS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "workflows"));

    private const long MaxFileBytes = 1_000_000;
    // Letters, digits, space, '-', '_' and '.' (not as the first or last character): no path separators, no Windows tricks.
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9](?:[A-Za-z0-9 _.-]{0,62}[A-Za-z0-9_-])?\z");
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    public static string? ValidateName(string name) =>
        name.Length == 0 ? "Enter a name."
        : !NamePattern.IsMatch(name) || Reserved.Contains(name.Split('.')[0].Trim()) ? "Use 1-64 letters, digits, spaces, '-', '_' or '.' (starting and ending with a letter, digit, '-' or '_'; not a reserved name)."
        : null;

    private static string PathOf(string name)
    {
        if (ValidateName(name) is { } error) throw new ArgumentException(error);
        var path = Path.GetFullPath(Path.Combine(Directory, name + ".json"));
        if (Path.GetDirectoryName(path) != Directory) throw new ArgumentException("Invalid workflow name."); // never leave the folder
        return path;
    }

    public static bool Exists(string name) => File.Exists(PathOf(name));

    public static IReadOnlyList<WorkflowInfo> List() =>
        !System.IO.Directory.Exists(Directory) ? [] :
        new DirectoryInfo(Directory).EnumerateFiles("*.json")
            .Where(f => ValidateName(Path.GetFileNameWithoutExtension(f.Name)) is null)
            .Select(f => new WorkflowInfo(Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTime))
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static void Save(string name, WorkflowFile file)
    {
        var path = PathOf(name);
        System.IO.Directory.CreateDirectory(Directory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, file.ToJson(), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true); // replaced in one step: a failed save never leaves half a file
    }

    public static WorkflowFile Load(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) throw new FileNotFoundException($"Workflow '{name}' does not exist.");
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("The workflow file is too large.");
        return WorkflowFile.Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    public static void Delete(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) throw new FileNotFoundException($"Workflow '{name}' does not exist.");
        File.Delete(path);
    }
}
