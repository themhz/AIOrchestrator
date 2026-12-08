using System.Text.RegularExpressions;

// MCP servers defined by PROJECT-level Codex configuration: `.codex/config.toml` in the directory codex runs in or in a
// parent up to the repository root (the first folder with a .git). Codex loads such a file only for trusted projects, and
// `codex mcp list` does not report these servers, so they are found by reading the files. This is read-only, and trust is
// never granted here: a project server is only ever DISABLED for an agent (see McpServers.IsolateAsync). A file that
// cannot be read safely is an error, so the agent does not run.
public static class ProjectMcpConfig
{
    private const long MaxFileBytes = 1_000_000;

    private const string NameToken = @"(?:""(?<n>[^""]+)""|'(?<n>[^']+)'|(?<n>[A-Za-z0-9_-]+))";
    private static readonly Regex TableHeader = new(@"^\s*\[\s*mcp_servers\s*\.\s*" + NameToken + @"\s*(?:\..*)?\]\s*$");
    private static readonly Regex ServersTable = new(@"^\s*\[\s*mcp_servers\s*\]\s*$");
    private static readonly Regex AnyHeader = new(@"^\s*\[");
    private static readonly Regex DottedKey = new(@"^\s*mcp_servers\s*\.\s*" + NameToken + @"\s*\.\s*(?<k>[A-Za-z_]+)\s*=");
    private static readonly Regex InlineEntry = new(@"^\s*" + NameToken + @"\s*=\s*\{(?<body>.*)\}\s*$");
    private static readonly Regex KeyLine = new(@"^\s*(?<k>url|command)\s*=");

    // Server name -> "stdio" or "streamable_http" (as far as the file says) for every project-level server found for a
    // codex that runs in startDir.
    public static IReadOnlyDictionary<string, string> Servers(string startDir)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in ConfigDirectories(startDir))
        {
            var file = Path.Combine(dir, ".codex", "config.toml");
            if (!File.Exists(file)) continue;
            try
            {
                if (new FileInfo(file).Length > MaxFileBytes) throw new InvalidDataException("the file is too large");
                Parse(File.ReadAllText(file), found);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"MCP isolation cannot be verified: the project configuration '{file}' cannot be read safely ({ex.Message.TrimEnd('.')}).");
            }
        }
        foreach (var name in found.Keys)
            if (McpServers.ValidateName(name) is not null)
                throw new InvalidOperationException($"MCP isolation cannot be verified: the project configuration defines a server whose name cannot be handled safely.");
        return found;
    }

    // The directories whose .codex/config.toml Codex would consider: from startDir up to the repository root; without a
    // repository root only startDir itself.
    private static List<string> ConfigDirectories(string startDir)
    {
        var chain = new List<string>();
        for (var d = new DirectoryInfo(Path.GetFullPath(startDir)); d is not null; d = d.Parent)
        {
            chain.Add(d.FullName);
            if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return chain;
        }
        return [Path.GetFullPath(startDir)];
    }

    // Reads the server names of one file. Anything that mentions mcp_servers in a form that is not understood throws.
    private static void Parse(string text, Dictionary<string, string> found)
    {
        string? table = null; // name of the [mcp_servers.NAME] table we are in, "*" for [mcp_servers], else null
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] == '#') continue;

            if (TableHeader.Match(line) is { Success: true } header)
            {
                table = header.Groups["n"].Value;
                found.TryAdd(table, "stdio");
            }
            else if (ServersTable.IsMatch(line)) table = "*";
            else if (AnyHeader.IsMatch(line))
            {
                if (Regex.IsMatch(line, @"mcp_servers")) throw new InvalidDataException("an MCP table form that is not supported");
                table = null;
            }
            else if (DottedKey.Match(line) is { Success: true } dotted)
            {
                var name = dotted.Groups["n"].Value;
                var kind = dotted.Groups["k"].Value == "url" ? "streamable_http" : "stdio";
                if (!found.TryAdd(name, kind) && kind == "streamable_http") found[name] = kind;
            }
            else if (table == "*" && InlineEntry.Match(line) is { Success: true } inline)
            {
                var kind = Regex.IsMatch(inline.Groups["body"].Value, @"\burl\s*=") ? "streamable_http" : "stdio";
                found[inline.Groups["n"].Value] = kind;
            }
            else if (table is not null && table != "*" && KeyLine.Match(line) is { Success: true } key)
            {
                if (key.Groups["k"].Value == "url") found[table] = "streamable_http";
            }
            else if (Regex.IsMatch(line, @"mcp_servers"))
            {
                throw new InvalidDataException("MCP servers written in a form that is not supported");
            }
            else if (table == "*")
            {
                throw new InvalidDataException("an entry of [mcp_servers] that is not understood");
            }
        }
    }
}
