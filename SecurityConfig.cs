using System.Text.Json;

// The security configuration of ONE agent run, enforced and verified.
//   Enforced: these runtime `-c` overrides are given to `codex exec` (session flags: the highest configuration layer, above the
//   user, project and system files; the shared configuration is never written):
//     approval_policy=never      no approval escalation
//     sandbox_mode=<mode>        read-only or workspace-write (together with --sandbox)
//     features.hooks=false       hooks (project-local or user-level) never run
//     sandbox_workspace_write.*  workspace-write only: no extra writable roots, no network, no temp folders
//   Verified: before the agent runs, the SAME overrides are given to `codex app-server`, started in the folder the run will use, and
//   `config/read` (the official way to read the effective configuration, with its layers) must show exactly that. A project
//   configuration is never trusted by this app: a project layer Codex has NOT loaded (untrusted) is ignored, and one it has loaded
//   may not set anything we cannot verify. If anything cannot be verified, the agent does not run.
public static class SecurityConfig
{
    public static string Overrides(SandboxMode mode)
    {
        var overrides = $"-c approval_policy=never -c sandbox_mode={ProjectWorkspace.FlagOf(mode)} -c features.hooks=false";
        if (mode == SandboxMode.WorkspaceWrite)
            overrides += " -c sandbox_workspace_write.writable_roots=[] -c sandbox_workspace_write.network_access=false" +
                         " -c sandbox_workspace_write.exclude_tmpdir_env_var=true -c sandbox_workspace_write.exclude_slash_tmp=true";
        return overrides;
    }

    // Settings a LOADED project configuration may not contain: they could change what the sandbox, approvals or environment allow
    // in ways the overrides above do not pin down. (The settings we do pin down are simply verified in the effective configuration.)
    private static readonly string[] ForbiddenInProject =
        ["permissions", "default_permissions", "profile", "profiles", "shell_environment_policy", "windows", "projects"];

    // overrides = every `-c` argument codex exec will get (MCP isolation + Overrides(mode)); expectedMcp = the servers that stay enabled.
    // Returns the model, reasoning effort and speed of the effective configuration (what the run will use), as far as Codex reports them.
    public static async Task<ModelInfo> VerifyAsync(string overrides, string cwd, SandboxMode mode, IReadOnlyDictionary<string, (List<string> Allowed, List<string> Denied)> expectedMcp, CancellationToken ct = default,
        string? model = null, string? effort = null)
    {
        try
        {
            var request = $$"""{"cwd":{{JsonSerializer.Serialize(cwd)}},"includeLayers":true}""";
            var result = await CodexAppServer.RequestAsync("config/read", request, "read its effective configuration", overrides, cwd, ct);
            Check(result, mode, expectedMcp, model, effort);
            var config = result.GetProperty("config"); // (checked to exist above)
            return new ModelInfo(Text(config, "model"), Text(config, "model_reasoning_effort"), Text(config, "service_tier"));
        }
        catch (InvalidOperationException ex) when (!ex.Message.StartsWith("Security configuration cannot be verified"))
        {
            throw new InvalidOperationException($"Security configuration cannot be verified: {ex.Message}");
        }
    }

    private static InvalidOperationException Fail(string why) => new($"Security configuration cannot be verified: {why}");

    internal static void Check(JsonElement result, SandboxMode mode, IReadOnlyDictionary<string, (List<string> Allowed, List<string> Denied)> expectedMcp,
                               string? selectedModel = null, string? selectedEffort = null)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("config", out var config) || config.ValueKind != JsonValueKind.Object)
            throw Fail("Codex returned no configuration.");

        // 1. the values we pin down, as Codex resolves them (a project or user file cannot win over the session flags)
        if (Text(config, "approval_policy") != "never") throw Fail($"approvals are not disabled (approval_policy is '{Text(config, "approval_policy") ?? "unknown"}').");
        if (Text(config, "sandbox_mode") != ProjectWorkspace.FlagOf(mode)) throw Fail($"the sandbox mode is not '{ProjectWorkspace.FlagOf(mode)}' (it is '{Text(config, "sandbox_mode") ?? "unknown"}').");
        // a model / reasoning effort the agent selected must be what Codex will really use: never a silent fallback to another one
        if (selectedModel is not null && Text(config, "model") != selectedModel) throw Fail($"the model is not '{selectedModel}' (it is '{Text(config, "model") ?? "unknown"}').");
        if (selectedEffort is not null && Text(config, "model_reasoning_effort") != selectedEffort) throw Fail($"the reasoning effort is not '{selectedEffort}' (it is '{Text(config, "model_reasoning_effort") ?? "unknown"}').");
        if (!config.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Object ||
            !features.TryGetProperty("hooks", out var hooks) || hooks.ValueKind != JsonValueKind.False)
            throw Fail("hooks are not disabled.");
        if (mode == SandboxMode.WorkspaceWrite)
        {
            if (!config.TryGetProperty("sandbox_workspace_write", out var w) || w.ValueKind != JsonValueKind.Object
                || !w.TryGetProperty("writable_roots", out var roots) || roots.ValueKind != JsonValueKind.Array || roots.GetArrayLength() != 0
                || !Is(w, "network_access", JsonValueKind.False) || !Is(w, "exclude_tmpdir_env_var", JsonValueKind.True) || !Is(w, "exclude_slash_tmp", JsonValueKind.True))
                throw Fail("the workspace-write limits (no extra writable folders, no network, no temp folders) are not in effect.");
        }

        // 2. project layers: Codex tells whether it loaded them (disabledReason is set for an untrusted project: it is ignored)
        if (!result.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
            throw Fail("Codex did not report the configuration layers.");
        foreach (var layer in layers.EnumerateArray())
        {
            if (layer.ValueKind != JsonValueKind.Object || !layer.TryGetProperty("name", out var name) || Text(name, "type") != "project") continue;
            var loaded = !(layer.TryGetProperty("disabledReason", out var reason) && reason.ValueKind == JsonValueKind.String);
            if (!loaded || !layer.TryGetProperty("config", out var layerConfig) || layerConfig.ValueKind != JsonValueKind.Object) continue;
            foreach (var key in ForbiddenInProject)
                if (layerConfig.TryGetProperty(key, out _))
                    throw Fail($"the project configuration '{Text(name, "dotCodexFolder") ?? "?"}' sets '{key}', which could weaken the sandbox or approval restrictions.");
        }

        // 3. MCP: whatever the configuration (user or loaded project) defines, only the permitted servers/tools are enabled
        if (config.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>();
            foreach (var server in servers.EnumerateObject())
            {
                var enabled = !(server.Value.ValueKind == JsonValueKind.Object && Is(server.Value, "enabled", JsonValueKind.False));
                if (!enabled) continue;
                if (!expectedMcp.TryGetValue(server.Name, out var expected))
                    throw Fail($"MCP server '{server.Name}' would still be enabled for this agent.");
                seen.Add(server.Name);
                var allowed = Names(server.Value, "enabled_tools");
                var denied = Names(server.Value, "disabled_tools") ?? [];
                if (allowed is null || !allowed.SetEquals(expected.Allowed) || !denied.SetEquals(expected.Denied))
                    throw Fail($"the tool permissions of MCP server '{server.Name}' are not in effect.");
            }
            var absent = expectedMcp.Keys.FirstOrDefault(n => !seen.Contains(n));
            if (absent is not null) throw Fail($"the permitted MCP server '{absent}' is not enabled in the effective configuration.");
        }
        else if (expectedMcp.Count > 0) throw Fail("Codex reported no MCP servers although this agent is permitted some.");
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Is(JsonElement e, string name, JsonValueKind kind) => e.TryGetProperty(name, out var v) && v.ValueKind == kind;

    private static HashSet<string>? Names(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet() : null;
}
