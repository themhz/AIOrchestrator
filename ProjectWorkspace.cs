using System.Text.RegularExpressions;

// How an agent may touch the file system. Both map 1:1 to the official Codex sandbox modes (`codex exec --sandbox`):
//   ReadOnly       "read-only"       (default) nothing can be written
//   WorkspaceWrite "workspace-write" files can be created and changed inside the Project Workspace and nowhere else
// "danger-full-access" and the approval-bypass flags of Codex are deliberately not supported.
public enum SandboxMode { ReadOnly, WorkspaceWrite }

// The Project Workspace of a workflow: ONE local folder. Every agent runs inside it (`codex exec --cd`), and agents set to
// Workspace-write may change files only there. A path is accepted only if it is a plain local folder that cannot give an
// agent more than the project: no drive roots, no network/device paths, no links, nothing that contains or lies inside
// the Windows folders, the Codex configuration/login folder (credentials), this app's own data or program folders.
public static class ProjectWorkspace
{
    public const int MaxLength = 240;
    private const string Shape = "Use a full local folder path with a drive letter, such as C:\\Projects\\MyApp (letters, digits, spaces and - _ . ( ) [ ] + # @ ~ , only).";

    // These characters are all that ends up on the cmd.exe command line (no quotes, %, !, ^, &, |, <, >, ;).
    private static readonly Regex Allowed = new(@"\A[\p{L}\p{N} _\-.:\\()\[\]+#@~,]+\z");
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    public static string FlagOf(SandboxMode mode) => mode == SandboxMode.WorkspaceWrite ? "workspace-write" : "read-only";

    // The name used in workflow files: null (= read-only) or "workspace-write".
    public static bool TryParse(string? name, out SandboxMode mode)
    {
        (mode, var ok) = name switch
        {
            null or "read-only" => (SandboxMode.ReadOnly, true),
            "workspace-write" => (SandboxMode.WorkspaceWrite, true),
            _ => (SandboxMode.ReadOnly, false),
        };
        return ok;
    }

    // The canonical form of a (valid) path: no trailing backslash.
    public static string Normalize(string path) => Path.GetFullPath(path.Trim()).TrimEnd('\\', '/');

    // Folders an agent must never be given (the workspace may not be one of them, contain one, or lie inside one).
    private static readonly Lazy<(string Name, string Path)[]> Protected = new(() =>
    {
        var list = new List<(string, string)>();
        void Add(string name, string? path) { if (!string.IsNullOrWhiteSpace(path)) list.Add((name, Path.GetFullPath(path).TrimEnd('\\', '/'))); }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("the Codex configuration and login folder", Path.Combine(profile, ".codex"));
        Add("the Codex configuration and login folder", Environment.GetEnvironmentVariable("CODEX_HOME"));
        Add("the Windows system folders", Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add("the Windows system folders", Environment.GetFolderPath(Environment.SpecialFolder.System));
        Add("the Program Files folders", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add("the Program Files folders", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add("the Windows system folders", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add("this app's own data", WorkflowStore.Directory);
        Add("this app's own data", ExecutionStore.Directory);
        Add("this app's own data", AgentMemoryStore.Directory);
        Add("this app's own data", TaskStore.Directory); // the task boards stay outside every workspace an agent can write to
        Add("this app's own program folder", AppContext.BaseDirectory);
        return [.. list];
    });

    private static bool Under(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);

    // The rules that need no file access (used when a workflow file is read and on every plan): null = acceptable.
    public static string? Check(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Enter the path of a folder.";
        path = path.Trim();
        if (path.Length > MaxLength) return $"The path is longer than {MaxLength} characters.";
        if (!Allowed.IsMatch(path) || path.AsSpan(Math.Min(2, path.Length)).Contains(':')) return Shape;
        if (path.StartsWith(@"\\") || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return Shape;

        var segments = path[3..].TrimEnd('\\').Split('\\');
        if (path.Length == 3 || segments.Length == 0 || (segments.Length == 1 && segments[0].Length == 0)) return "A drive root cannot be a workspace: choose a folder inside it.";
        foreach (var segment in segments)
        {
            if (segment.Length == 0) return "The path has an empty folder name (two backslashes in a row).";
            if (segment is "." or "..") return "'.' and '..' are not allowed in the path.";
            if (segment.EndsWith(' ') || segment.EndsWith('.')) return "Folder names cannot end with a space or a dot.";
            if (Reserved.Contains(segment.Split('.')[0])) return $"'{segment}' is a reserved Windows name.";
        }

        var full = Normalize(path);
        foreach (var (name, protectedPath) in Protected.Value)
            if (Under(full, protectedPath) || Under(protectedPath, full))
                return $"This folder cannot be a workspace: it is, contains or lies inside {name}.";
        return null;
    }

    // Check + the folder must exist and neither it nor any parent may be a link (a junction could lead anywhere).
    public static string? Validate(string? path)
    {
        if (Check(path) is { } error) return error;
        var full = Normalize(path!);
        if (!Directory.Exists(full)) return "The folder does not exist.";
        for (var d = new DirectoryInfo(full); d is not null; d = d.Parent)
            if (d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return "Folders that are links (junctions or symbolic links), or inside one, are not allowed.";
        return null;
    }
}
