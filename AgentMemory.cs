using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Persistent memory of ONE agent: a SharedMemory (same limits and validation) saved as a local JSON file per agent:
//   <folder>\<workflow name>\<agent id>.json
// The workflow name and the stable agent id (agent-N) form the key, so an agent's memory is never visible to another
// agent or another workflow. Only entries are stored (key/value): no credentials (they are redacted), no database.
public static class AgentMemoryStore
{
    // AIORCHESTRATOR_AGENTMEMORY overrides the folder (used by the tests).
    public static string Directory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_AGENTMEMORY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "agent-memory"));

    private const long MaxFileBytes = 1_000_000;
    private static readonly Regex AgentIdPattern = new(@"\Aagent-[0-9]{1,6}\z");
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class MemoryFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, string>? Entries { get; set; }
    }

    private static string FolderOf(string workflow)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(Directory, workflow));
        if (Path.GetDirectoryName(folder) != Directory) throw new ArgumentException("Invalid workflow name."); // never leave the folder
        return folder;
    }

    private static string PathOf(string workflow, string agentId)
    {
        if (!AgentIdPattern.IsMatch(agentId)) throw new ArgumentException("Invalid agent id.");
        return Path.Combine(FolderOf(workflow), agentId + ".json");
    }

    // The saved memory of the agent (empty when there is none). A damaged or invalid file throws InvalidDataException.
    public static SharedMemory Load(string workflow, string agentId)
    {
        var path = PathOf(workflow, agentId);
        if (!File.Exists(path)) return new SharedMemory();
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
            var file = JsonSerializer.Deserialize<MemoryFile>(File.ReadAllText(path, Encoding.UTF8), ReadOptions) ?? throw new InvalidDataException("the file is empty.");
            if (file.Version != 1) throw new InvalidDataException($"unsupported version {file.Version}.");
            var entries = file.Entries ?? [];
            if (entries.Any(kv => kv.Value is null)) throw new InvalidDataException("an entry has no value.");
            return new SharedMemory(entries); // the same key / value / size validation as every other memory
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"The saved memory of {agentId} in '{workflow}' is damaged ({ex.Message.TrimEnd('.')}). Clear it to start again.");
        }
    }

    // Saves the whole memory atomically (a failed save never leaves half a file). Credential-like text is redacted.
    public static void Save(string workflow, string agentId, SharedMemory memory)
    {
        var path = PathOf(workflow, agentId);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = memory.Snapshot().ToDictionary(e => e.Key, e => ExecutionStore.Clean(e.Value) ?? "");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new MemoryFile { Entries = entries }, WriteOptions), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    public static void Clear(string workflow, string agentId) => File.Delete(PathOf(workflow, agentId));

    // All the agent memories of a workflow (when the workflow is deleted or replaced by another one).
    public static void DeleteWorkflow(string workflow)
    {
        var folder = FolderOf(workflow);
        if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, recursive: true);
    }

    // Keeps only the memories of the given agents: the saved workflow is the truth about which agents exist, so an old
    // memory can never be picked up by a new agent that later gets the same id.
    public static void Prune(string workflow, IEnumerable<string> agentIds)
    {
        var folder = FolderOf(workflow);
        if (!System.IO.Directory.Exists(folder)) return;
        var keep = agentIds.ToHashSet();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            if (!keep.Contains(Path.GetFileNameWithoutExtension(file.Name)) || file.Extension != ".json") file.Delete();
    }
}

// The agent memories used by ONE workflow run: each agent's memory is loaded once (the same instance is used by every
// iteration of the agent) and saved after every update. Different agents never share an instance.
public sealed class AgentMemories(string workflow)
{
    private readonly object gate = new();
    private readonly Dictionary<string, SharedMemory> loaded = new();

    public SharedMemory Get(string agentId)
    {
        lock (gate)
        {
            if (!loaded.TryGetValue(agentId, out var memory)) loaded[agentId] = memory = AgentMemoryStore.Load(workflow, agentId);
            return memory;
        }
    }

    public void Save(string agentId) => AgentMemoryStore.Save(workflow, agentId, Get(agentId));
}
