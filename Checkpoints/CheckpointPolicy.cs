// What a checkpoint never captures (Part 2, Phase 4, amendment A6): secrets, credentials, personal data and temporary files, dependency folders
// and build output. The same rules decide what a shadow repository tracks, what a file snapshot copies and what a restore may touch, so an
// excluded file is never stored, never restored over and never deleted by a restore.
//
// The defaults cannot be removed; the person can only ADD patterns (ProjectInfo.CheckpointExcludes). Patterns are simple globs (* and ?),
// matched case-insensitively against each folder or file name of a relative path; a pattern with a / is matched against the whole path.
// A pattern can never un-ignore (no leading !), start a comment (#), be absolute or contain "..": it is also written into Git's exclude file.
using System.Text.RegularExpressions;

public static class CheckpointPolicy
{
    public const int MaxUserPatterns = 100, MaxPatternLength = 200;

    // File-name patterns
    public static readonly IReadOnlyList<string> DefaultFiles =
    [
        ".env", ".env.*", "*.pem", "*.key", "*.pfx", "*.p12", "*.crt", "*.cer", "*.keystore", "*.jks", "*.kdbx",
        "id_rsa*", "id_ed25519*", "id_ecdsa*", "id_dsa*", ".npmrc", ".pypirc", ".netrc", ".git-credentials",
        "credentials*", "secrets*", "*.secret", "appsettings.*.local.json",
        "*.tmp", "*.temp", "*.log", "*.swp",
    ];

    // Folder names (matched at any depth). `.git` is always here: no checkpoint reads or writes a repository's own Git data.
    public static readonly IReadOnlyList<string> DefaultFolders =
    [
        ".git", "node_modules", "bin", "obj", "dist", "build", "out", "target", ".venv", "venv", "__pycache__", ".next", ".cache", ".vs", ".idea",
        ".aws", ".ssh", ".gnupg", "temp", "tmp", ".tmp", ".aio-tmp",
    ];

    private static readonly Dictionary<string, Regex> Compiled = new(StringComparer.Ordinal);

    // A relative path with / separators, or null when it is empty, absolute, drive-qualified, a UNC path, a stream, or leaves the folder (..).
    public static string? SafeRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1000 || path.Any(char.IsControl)) return null;
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || p.Contains(':') ) return null;
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(s => s is "." or ".." || s.TrimEnd().Length != s.Length || s.EndsWith('.'))) return null;
        return string.Join('/', parts);
    }

    // A path as a plan or a report lists it ("./src/a.cs", "src\a.cs", ".env"): only a leading ./ is dropped, never the dot of a dotfile. Null when it is not safe.
    public static string? Listed(string? path)
    {
        var p = (path ?? "").Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return SafeRelative(p);
    }

    // Where the app may keep checkpoint data of a workspace: <home>\<name><suffix> directly inside the app's own folder, never inside the workspace
    // (and the workspace never inside it), never through a link. Returns why not, or null. Used for the shadow repository and the snapshots.
    public static string? PlaceProblem(string workspace, string folder, string home, string suffix)
    {
        var ws = Path.GetFullPath(workspace).TrimEnd('\\', '/');
        var place = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var homeFull = Path.GetFullPath(home).TrimEnd('\\', '/');
        if (!place.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(place), homeFull, StringComparison.OrdinalIgnoreCase))
            return $"{place} is not a {suffix} folder directly inside {homeFull}: refused.";
        if (place.StartsWith(ws + "\\", StringComparison.OrdinalIgnoreCase) || ws.StartsWith(place + "\\", StringComparison.OrdinalIgnoreCase))
            return "The checkpoint folder and the workspace may not contain each other.";
        foreach (var path in new[] { homeFull, place })
            if (Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return $"{path} is a link: refused.";
        return null;
    }

    // Why a user pattern is refused, or null.
    public static string? ValidatePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "A pattern is empty.";
        if (pattern.Length > MaxPatternLength) return $"A pattern is longer than {MaxPatternLength} characters.";
        if (pattern.Any(char.IsControl) || pattern != pattern.Trim()) return "A pattern has control characters or spaces at its ends.";
        if (pattern[0] is '!' or '#' or '/' or '\\') return $"The pattern \"{pattern}\" may not start with ! # or a slash (it can only exclude more, never include).";
        if (pattern.Contains(':') || pattern.Contains('\\') || pattern.Split('/').Any(s => s == "..")) return $"The pattern \"{pattern}\" must be a relative glob with / separators.";
        return null;
    }

    public static string? ValidateUser(IEnumerable<string>? patterns)
    {
        var list = patterns?.ToList() ?? [];
        if (list.Count > MaxUserPatterns) return $"At most {MaxUserPatterns} exclude patterns are allowed.";
        foreach (var p in list) if (ValidatePattern(p) is { } why) return why;
        return null;
    }

    // True when the relative path is never captured. A path that is not safe is excluded too (it is never captured, whatever it is).
    public static bool IsExcluded(string? relativePath, IReadOnlyList<string>? user = null)
    {
        if (SafeRelative(relativePath) is not { } rel) return true;
        var parts = rel.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var name = parts[i];
            if (DefaultFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;   // (a file named like a folder is excluded as well: simple and safe)
            if (DefaultFiles.Any(g => Glob(g).IsMatch(name))) return true;
        }
        if (user is not null)
            foreach (var g in user)
            {
                if (g.Contains('/')) { if (Glob(g.TrimEnd('/')).IsMatch(rel) || parts.Select((_, i) => string.Join('/', parts.Take(i + 1))).Any(prefix => Glob(g.TrimEnd('/')).IsMatch(prefix))) return true; }
                else if (parts.Any(name => Glob(g.TrimEnd('/')).IsMatch(name))) return true;
            }
        return false;
    }

    // The lines of a Git exclude file with the same rules (defaults first, then the person's patterns; never a negation).
    public static string GitExclude(IReadOnlyList<string>? user)
    {
        var lines = new List<string> { "# written by AI Orchestrator: what a checkpoint never captures" };
        lines.AddRange(DefaultFolders.Select(f => f + "/"));
        lines.AddRange(DefaultFolders);   // (a file of the same name)
        lines.AddRange(DefaultFiles);
        if (user is not null) lines.AddRange(user.Where(p => ValidatePattern(p) is null));
        return string.Join('\n', lines) + "\n";
    }

    internal static Regex Glob(string pattern)
    {
        lock (Compiled)
        {
            if (Compiled.TryGetValue(pattern, out var re)) return re;
            var rx = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return Compiled[pattern] = new Regex(rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
    }
}
