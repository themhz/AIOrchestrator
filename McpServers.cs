using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

// One MCP server configured in Codex, as reported by `codex mcp list`.
public record McpServer(string Name, string Transport, string Status, bool Enabled);

// What an agent may use of one MCP server: the tools it allows (an allowlist) and the tools it was shown and denied.
public record McpPermission(IReadOnlyList<string> Allowed, IReadOnlyList<string> Denied);

// Manages the MCP servers of the Codex CLI through its official commands:
//   codex mcp list --json | codex mcp add <name> --url <url> | codex mcp remove <name>
// These only read/write the Codex configuration. They never start a server, call a tool or make an AI request.
// NOTE: add and remove change the SHARED Codex configuration (all Codex sessions on this machine).
public static class McpServers
{
    // codex is an npm .cmd shim on Windows, so it runs through cmd.exe. cmd.exe interprets & | < > ^ % and quotes, so
    // values from the user are only ever passed after passing these strict whitelists (no shell metacharacters,
    // no spaces, nothing that could be read as an option).
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z");
    private static readonly Regex UrlPattern = new(@"\Ahttps?://[A-Za-z0-9._~:/?#@+,;=-]{1,2000}\z");

    public static string? ValidateName(string name) =>
        name.Length == 0 ? "Enter a name."
        : NamePattern.IsMatch(name) ? null
        : "Use only letters, digits, '-' and '_' (max 64 characters, starting with a letter or digit).";

    public static string? ValidateUrl(string url) =>
        url.Length == 0 ? "Enter the HTTP URL."
        : UrlPattern.IsMatch(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? null
        : "Enter an http:// or https:// URL without spaces or special characters (& % \" < > | ^ are not supported).";

    // Tool names end up on a cmd.exe command line (inside a TOML list), so only plain names are accepted.
    private static readonly Regex ToolNamePattern = new(@"\A[A-Za-z0-9_.-]{1,128}\z");
    public static bool IsSafeToolName(string name) => ToolNamePattern.IsMatch(name);

    // Returns the `-c ...` runtime overrides for ONE codex run (they are never written to the shared configuration):
    //   - every enabled server without a permitted tool is disabled (enabled=false);
    //   - every server with permitted tools gets enabled_tools=[allowed] (an allowlist: tools not listed, including
    //     tools the server adds later, are unavailable) and disabled_tools=[denied].
    // The tool filters of the shared configuration are never loosened: a tool it disables or does not allow is dropped.
    // Before returning, it asks Codex how it resolves the configuration with these overrides (`mcp list` / `mcp get`)
    // and throws unless they are really in effect: if the permissions cannot be enforced, the agent must not run.
    // workspace = the folder `codex exec` will run in (null: the folder this app runs in, which codex exec inherits): every
    // codex command here runs THERE, so it resolves the configuration the way the agent's run will. Project-level servers
    // (.codex/config.toml of that folder or its repository, see ProjectMcpConfig) are never trusted: they are found by reading
    // the files and always disabled, and an agent can never be permitted to use one.
    // Returns the overrides and the servers (with their allowed / denied tools) that stay enabled, for SecurityConfig to verify again.
    public static async Task<(string Args, Dictionary<string, (List<string> Allowed, List<string> Denied)> Expected)> IsolateAsync(IReadOnlyDictionary<string, McpPermission> permissions, string? workspace = null, CancellationToken ct = default)
    {
        var cwd = workspace ?? Directory.GetCurrentDirectory();
        var configured = await ListAsync("", cwd, ct);
        var project = ProjectMcpConfig.Servers(cwd); // project-level servers (name -> transport kind), never trusted

        // Deny by default: a server is only permitted with at least one allowed tool.
        var permitted = permissions.Where(p => p.Value.Allowed.Count > 0).ToDictionary(p => p.Key, p => p.Value);
        var missing = permitted.Keys.Where(a => !configured.Any(s => s.Name == a && s.Enabled)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"MCP server '{missing[0]}' is selected for this agent but is not configured and enabled in Codex.");
        // A project configuration could redefine a permitted server (another command or URL under the same name): never run that.
        var shadowed = permitted.Keys.FirstOrDefault(project.ContainsKey);
        if (shadowed is not null)
            throw new InvalidOperationException($"MCP server '{shadowed}' is also defined by the project configuration of the workspace, which is never trusted automatically: it cannot be permitted for this agent.");

        var overrides = new List<string>();
        var expected = new Dictionary<string, (List<string> Allowed, List<string> Denied)>(); // servers that stay enabled
        // Every enabled server of the configuration, and every server a project configuration defines (even a disabled
        // user-level one, which a project could switch on): those the agent is not permitted to use get disabled.
        var universe = configured.Where(s => s.Enabled)
            .Concat(project.Keys.Select(name => configured.FirstOrDefault(s => s.Name == name) ?? new McpServer(name, project[name], "project", true)))
            .DistinctBy(s => s.Name).ToList();
        foreach (var server in universe)
        {
            // The names/values below end up on a cmd.exe command line: only known-safe values are accepted.
            if (ValidateName(server.Name) is not null)
                throw new InvalidOperationException($"MCP isolation cannot be enforced: server '{server.Name}' has a name that cannot be handled safely.");

            if (permitted.TryGetValue(server.Name, out var permission))
            {
                var (configEnabled, configDisabled) = await GetToolFiltersAsync(server.Name, "", cwd, ct);
                foreach (var tool in permission.Allowed.Concat(permission.Denied).Concat(configDisabled))
                    if (!IsSafeToolName(tool))
                        throw new InvalidOperationException($"MCP permissions cannot be enforced: tool '{tool}' of server '{server.Name}' has a name that cannot be handled safely.");

                var allowed = permission.Allowed.Where(t => (configEnabled is null || configEnabled.Contains(t)) && !configDisabled.Contains(t)).Distinct().Order().ToList();
                if (allowed.Count > 0)
                {
                    var denied = permission.Denied.Concat(configDisabled).Except(allowed).Distinct().Order().ToList();
                    overrides.Add($"-c mcp_servers.{server.Name}.enabled_tools=[{Quote(allowed)}] -c mcp_servers.{server.Name}.disabled_tools=[{Quote(denied)}]");
                    expected[server.Name] = (allowed, denied);
                    continue;
                }
                // nothing left that the agent wants and the shared configuration allows: disable the server
            }

            // A server that is only defined by a plugin has no transport in the user config, so the override must
            // also supply a (dummy) transport. It is harmless: the server is disabled and is never started.
            overrides.Add(server.Transport switch
            {
                "stdio" => $"-c mcp_servers.{server.Name}.enabled=false -c mcp_servers.{server.Name}.command=x",
                "streamable_http" => $"-c mcp_servers.{server.Name}.enabled=false -c mcp_servers.{server.Name}.url=http://localhost",
                _ => throw new InvalidOperationException($"MCP isolation cannot be enforced: server '{server.Name}' uses an unsupported transport '{server.Transport}'."),
            });
        }
        if (overrides.Count == 0) return ("", expected); // nothing enabled at all
        var args = string.Join(' ', overrides);

        // Verify with the very same overrides that `codex exec` will get.
        try
        {
            var effective = await ListAsync(args, cwd, ct);
            var leaked = effective.Where(s => s.Enabled && !expected.ContainsKey(s.Name)).Select(s => s.Name).ToList();
            if (leaked.Count > 0)
                throw new InvalidOperationException($"MCP isolation cannot be enforced: server '{leaked[0]}' would still be enabled for this agent.");
            // Every project-level server must show up disabled: otherwise the override did not take hold and it cannot be verified.
            var unverified = project.Keys.FirstOrDefault(n => !effective.Any(s => s.Name == n && !s.Enabled));
            if (unverified is not null)
                throw new InvalidOperationException($"MCP isolation cannot be verified: the project-level server '{unverified}' is not shown as disabled with the overrides.");
            foreach (var (name, (allowed, denied)) in expected)
            {
                if (!effective.Any(s => s.Name == name && s.Enabled))
                    throw new InvalidOperationException($"MCP isolation failed: permitted server '{name}' is not available with the overrides.");
                var (effEnabled, effDisabled) = await GetToolFiltersAsync(name, args, cwd, ct);
                if (effEnabled is null || !effEnabled.SetEquals(allowed) || !effDisabled.SetEquals(denied))
                    throw new InvalidOperationException($"MCP tool permissions cannot be enforced: Codex does not apply the tool filters of server '{name}'.");
            }
        }
        catch (InvalidOperationException ex) when (!ex.Message.StartsWith("MCP "))
        {
            throw new InvalidOperationException($"MCP isolation cannot be enforced (Codex rejected the overrides): {ex.Message}");
        }
        return (args, expected);
    }

    private static string Quote(IEnumerable<string> names) => string.Join(",", names.Select(n => $"'{n}'")); // TOML literal strings: no double quotes on the command line

    // The tool filters Codex applies to a server (`codex mcp get --json`): enabled_tools (null = no allowlist) and disabled_tools.
    private static async Task<(HashSet<string>? Enabled, HashSet<string> Disabled)> GetToolFiltersAsync(string name, string overrides = "", string? cwd = null, CancellationToken ct = default)
    {
        var output = await RunAsync(($"mcp get {name} --json " + overrides).TrimEnd(), cwd, ct);
        var start = output.IndexOf('{');
        try
        {
            using var document = JsonDocument.Parse(start < 0 ? output : output[start..]);
            HashSet<string>? Set(string key) =>
                document.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet() : null;
            return (Set("enabled_tools"), Set("disabled_tools") ?? []);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Could not read the output of 'codex mcp get': {ex.Message}");
        }
    }

    // 'overrides' = optional `-c key=value` arguments built by IsolateAsync (validated values only).
    public static async Task<IReadOnlyList<McpServer>> ListAsync(string overrides = "", string? cwd = null, CancellationToken ct = default)
    {
        // `--json` gives structured output (the plain table is not meant to be parsed).
        var output = await RunAsync(("mcp list --json " + overrides).TrimEnd(), cwd, ct);

        // Only name, transport type and status are read; other fields (such as environment values) are ignored.
        var start = output.IndexOf('[');
        if (start < 0) return [];
        try
        {
            using var document = JsonDocument.Parse(output[start..]);
            return document.RootElement.EnumerateArray().Select(Read).ToList();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Could not read the output of 'codex mcp list': {ex.Message}");
        }
    }

    // Adds a streamable-HTTP server to the shared Codex configuration.
    public static async Task AddAsync(string name, string url)
    {
        var error = ValidateName(name) ?? ValidateUrl(url);
        if (error is not null) throw new ArgumentException(error);
        await RunAsync($"mcp add {name} --url {url}");
    }

    // Removes a server from the shared Codex configuration.
    public static async Task RemoveAsync(string name)
    {
        if (ValidateName(name) is { } error) throw new ArgumentException($"'{name}' cannot be removed from here: {error}");
        await RunAsync($"mcp remove {name}");
    }

    // Runs `codex <args>` (args are built only from validated values) and returns stdout; throws if it fails.
    // cwd = the folder to run it in (null: this app's folder): project-level configuration is resolved from there.
    internal static async Task<string> RunAsync(string args, string? cwd = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var command = string.Join(' ', args.Split(' ').Take(2)); // e.g. "mcp add" (error messages never echo the values)
        var psi = new ProcessStartInfo("cmd.exe", "/c codex " + args)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        CodexProcess.UseUtf8(psi); // names and messages in the output are UTF-8
        if (cwd is not null) psi.WorkingDirectory = cwd;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.StandardInput.Close();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); // Stop cancels it too
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            CodexProcess.KillTree(p); // the tree started here only
            if (ct.IsCancellationRequested) throw;
            throw new InvalidOperationException($"'codex {command}' did not finish within 30 seconds.");
        }

        var output = await stdout;
        if (p.ExitCode != 0)
        {
            var text = output + await stderr;
            throw new InvalidOperationException(text.Contains("is not recognized", StringComparison.OrdinalIgnoreCase)
                ? "Codex CLI not found. Install it with: npm i -g @openai/codex"
                : $"codex {command} failed (exit {p.ExitCode}):\n{text.Trim()}");
        }
        return output;
    }

    private static McpServer Read(JsonElement server)
    {
        string? Text(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var transport = server.TryGetProperty("transport", out var t) ? Text(t, "type") : null;
        var status = server.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? enabled.GetBoolean() ? "enabled" : "disabled"
            : "unknown";
        if (Text(server, "disabled_reason") is { Length: > 0 } reason) status += $" ({reason})";
        return new McpServer(Text(server, "name") ?? "(unnamed)", transport ?? "unknown", status,
            !(server.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.False)); // unknown counts as enabled (fail-safe)
    }
}
