// Where the project memory is kept: ONE JSON file per project (= per Task Board), next to the board and never in the workspace, so no agent can
// change it:  <tasks folder>\<workflow>\project\<board key>.json
// The "project" subfolder keeps it out of the board files (TaskStore lists only the *.json files of the workflow folder itself), and
// deleting a workflow's boards deletes it too. Writes are atomic (a failed save never leaves half a file; a leftover .tmp is ignored and
// replaced by the next save). A damaged file is refused and NEVER overwritten: the person fixes or deletes it.
using System.Text;

public class ProjectMemoryStore(string root)
{
    public const long MaxFileBytes = 16_000_000;

    public static ProjectMemoryStore Default { get; } = new(TaskStore.Directory);

    private readonly string root = Path.GetFullPath(root);
    private readonly object gate = new();

    public string PathOf(string workflow, string? workspace)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(root, workflow));
        if (Path.GetDirectoryName(folder) != root) throw new ArgumentException("Invalid workflow name.");   // never leave the folder
        return Path.Combine(folder, "project", TaskStore.KeyOf(workspace) + ".json");
    }

    // The project's memory (an empty one when there is none yet). A damaged or oversized file throws InvalidDataException; it is left as it is.
    public ProjectMemory Load(string workflow, string? workspace)
    {
        lock (gate)
        {
            var path = PathOf(workflow, workspace);
            if (!File.Exists(path)) return new ProjectMemory(workflow, workspace);
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
                return ProjectMemory.Parse(File.ReadAllText(path, Encoding.UTF8), workflow, workspace);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"The project memory of '{workflow}' is damaged ({ex.Message.TrimEnd('.')}). Fix or delete {path}.");
            }
        }
    }

    // Saves the whole memory atomically. Virtual: the tests simulate a crash between the board's save and this one.
    public virtual void Save(ProjectMemory memory)
    {
        lock (gate)
        {
            var path = PathOf(memory.Workflow, memory.Workspace);
            var json = memory.ToJson();
            if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new InvalidOperationException($"The project memory of '{memory.Workflow}' would be larger than {MaxFileBytes:N0} bytes: it was not saved.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, json);
        }
    }
}
