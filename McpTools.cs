using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

// A tool advertised by an MCP server: name, description and the JSON Schema of its input.
public record McpTool(string Name, string Description, string InputSchema);

// Discovers the tools of a configured MCP server with the MCP `tools/list` request.
// (The Codex CLI has no command that lists a server's tools, so this speaks the protocol itself.)
//   initialize -> notifications/initialized -> tools/list      (never `tools/call`: no tool is ever executed)
// stdio servers are started the way Codex starts them (configured command, args, env, cwd) and stopped again;
// streamable-HTTP servers are contacted at their configured URL. Credentials configured for the server (env values,
// bearer-token environment variable, static headers) are only used to talk to that server: they are never
// returned, displayed or logged, and are redacted from any error text. OAuth logins stored by `codex mcp login`
// are not readable from here, so servers that need them cannot be queried.
public static class McpTools
{
    private const string ProtocolVersion = "2025-03-26";
    private const int MaxPages = 20, MaxTools = 500;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    // What is needed to reach one server. Holds secrets: internal to this class, never shown.
    private sealed record Server(string Type, string? Command, string[] Args, Dictionary<string, string> Env, string[] EnvVars,
                                 string? Cwd, string? Url, string? BearerEnvVar, Dictionary<string, string> Headers);

    public static async Task<IReadOnlyList<McpTool>> ListAsync(string serverName)
    {
        var server = await FindAsync(serverName);
        var secrets = Secrets(server);
        using var cts = new CancellationTokenSource(Timeout);
        try
        {
            return server.Type switch
            {
                "stdio" => await ListStdioAsync(server, secrets, cts.Token),
                "streamable_http" => await ListHttpAsync(server, secrets, cts.Token),
                _ => throw new InvalidOperationException($"Transport '{server.Type}' is not supported for tool discovery."),
            };
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"The server did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(Redact($"Could not query the server: {ex.Message}", secrets));
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(Redact(ex.Message, secrets));
        }
    }

    // ---- configuration -------------------------------------------------------------------------------------------

    private static async Task<Server> FindAsync(string name)
    {
        var output = await McpServers.RunAsync("mcp list --json");
        var start = output.IndexOf('[');
        if (start < 0) throw new InvalidOperationException($"MCP server '{name}' is not configured.");
        using var document = JsonDocument.Parse(output[start..]);
        foreach (var s in document.RootElement.EnumerateArray())
        {
            if (Str(s, "name") != name) continue;
            if (s.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
                throw new InvalidOperationException($"MCP server '{name}' is disabled.");
            var t = s.GetProperty("transport");
            return new Server(
                Str(t, "type") ?? "unknown", Str(t, "command"),
                Strings(t, "args"), Map(t, "env"), Strings(t, "env_vars"), Str(t, "cwd"),
                Str(t, "url"), Str(t, "bearer_token_env_var"), Map(t, "http_headers"));
        }
        throw new InvalidOperationException($"MCP server '{name}' is not configured.");
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];

    private static Dictionary<string, string> Map(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object
            ? v.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!) : [];

    // Every secret value that could appear in an error message, so that it can be masked (short values such as "1" or
    // "true" are settings, not secrets, and masking them would only garble messages).
    private static List<string> Secrets(Server s)
    {
        var values = s.Env.Values.Concat(s.Headers.Values)
            .Concat(s.EnvVars.Select(Environment.GetEnvironmentVariable).OfType<string>());
        if (s.BearerEnvVar is not null && Environment.GetEnvironmentVariable(s.BearerEnvVar) is { } token) values = values.Append(token);
        return values.Where(v => v.Length >= 8).Distinct().OrderByDescending(v => v.Length).ToList();
    }

    private static string Redact(string text, List<string> secrets)
    {
        foreach (var secret in secrets) text = text.Replace(secret, "***");
        return text;
    }

    // ---- stdio ---------------------------------------------------------------------------------------------------

    // Like Codex, give the server a small default environment plus the variables configured for it, instead of the
    // whole environment of this app (which could hold unrelated credentials such as API keys).
    private static readonly string[] DefaultEnv =
    [
        "PATH", "PATHEXT", "SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC", "TEMP", "TMP", "USERPROFILE", "HOME", "HOMEDRIVE",
        "HOMEPATH", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "PROGRAMFILES", "PROGRAMFILES(X86)", "USERNAME", "USERDOMAIN",
        "COMPUTERNAME", "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "LANG",
    ];

    private static async Task<IReadOnlyList<McpTool>> ListStdioAsync(Server s, List<string> secrets, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidOperationException("The server has no command configured.");
        var psi = new ProcessStartInfo(ResolveCommand(s.Command))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false, // no shell: the command and arguments are passed as they are configured
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in s.Args) psi.ArgumentList.Add(a);
        if (s.Cwd is { Length: > 0 } cwd && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        psi.Environment.Clear();
        foreach (var name in DefaultEnv.Concat(s.EnvVars))
            if (Environment.GetEnvironmentVariable(name) is { } value) psi.Environment[name] = value;
        foreach (var (name, value) in s.Env) psi.Environment[name] = value;

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("The server could not be started.");
        var stderr = new StringBuilder();
        _ = Task.Run(async () =>
        {
            var buffer = new char[512];
            int n;
            while ((n = await p.StandardError.ReadAsync(buffer)) > 0)
                if (stderr.Length < 1500) stderr.Append(buffer, 0, n);
        }, CancellationToken.None);

        try
        {
            var nextId = 0;
            async Task<JsonElement> Request(string method, object? parameters)
            {
                var id = ++nextId;
                await p.StandardInput.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }) + "\n");
                await p.StandardInput.FlushAsync(ct);
                for (var i = 0; i < 1000; i++) // skip notifications / unrelated messages
                {
                    var line = await p.StandardOutput.ReadLineAsync(ct)
                        ?? throw new InvalidOperationException($"The server closed the connection.{Tail(stderr, secrets)}");
                    if (!TryParse(line, out var message) || !IsResponseTo(message, id)) continue;
                    return Unwrap(message);
                }
                throw new InvalidOperationException("The server sent too many unrelated messages.");
            }

            var init = await Request("initialize", new { protocolVersion = ProtocolVersion, capabilities = new { }, clientInfo = new { name = "AIOrchestrator", version = "1.0" } });
            _ = init;
            await p.StandardInput.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "notifications/initialized" }) + "\n");
            await p.StandardInput.FlushAsync(ct);

            return await CollectToolsAsync(cursor => Request("tools/list", cursor is null ? (object)new { } : new { cursor }));
        }
        finally
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    private static string Tail(StringBuilder stderr, List<string> secrets) =>
        stderr.Length == 0 ? "" : $" Server output: {Redact(stderr.ToString().Trim(), secrets)}";

    // `codex` servers are often npm shims (`npx` -> npx.cmd): without a shell, find the real file through PATH/PATHEXT.
    private static string ResolveCommand(string command)
    {
        if (Path.IsPathRooted(command) || command.Contains('/') || command.Contains('\\')) return command;
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var candidate in new[] { "" }.Concat(extensions))
            {
                var path = Path.Combine(dir, command + candidate);
                if (File.Exists(path)) return path;
            }
        return command;
    }

    // ---- streamable HTTP -----------------------------------------------------------------------------------------

    private static async Task<IReadOnlyList<McpTool>> ListHttpAsync(Server s, List<string> secrets, CancellationToken ct)
    {
        if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("The server has no valid http(s) URL configured.");

        // No automatic redirects: they could carry the credentials to another host.
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        string? session = null, version = null;

        // Credentials, session and protocol version go on every request to the configured server (and only to it).
        HttpRequestMessage Prepare(HttpMethod method)
        {
            var request = new HttpRequestMessage(method, url);
            foreach (var (name, value) in s.Headers) request.Headers.TryAddWithoutValidation(name, value);
            if (s.BearerEnvVar is not null && Environment.GetEnvironmentVariable(s.BearerEnvVar) is { Length: > 0 } token)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (session is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            if (version is not null) request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", version);
            return request;
        }

        async Task<JsonElement?> Post(object body, int? id)
        {
            using var request = Prepare(HttpMethod.Post);
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) session = ids.First();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? $"The server refused access (HTTP {(int)response.StatusCode}). It needs authentication that is not available here: only a bearer token from the configured environment variable can be reused, not OAuth logins stored by Codex."
                    : $"The server answered HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
            if (id is null) return null; // a notification: nothing to read

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                // Server-sent events: the response is in a `data:` event; stop reading once it has arrived.
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var data = new StringBuilder();
                for (var line = await reader.ReadLineAsync(ct); line is not null; line = await reader.ReadLineAsync(ct))
                {
                    if (line.StartsWith("data:")) data.Append(line[5..].TrimStart());
                    else if (line.Length == 0 && data.Length > 0)
                    {
                        if (TryParse(data.ToString(), out var message) && IsResponseTo(message, id.Value)) return Unwrap(message);
                        data.Clear();
                    }
                }
                throw new InvalidOperationException("The server ended the stream without answering.");
            }
            using var all = new StreamReader(stream, Encoding.UTF8);
            if (!TryParse(await all.ReadToEndAsync(ct), out var json) || !IsResponseTo(json, id.Value))
                throw new InvalidOperationException("The server sent an unexpected response.");
            return Unwrap(json);
        }

        var nextId = 0;
        var init = await Post(new { jsonrpc = "2.0", id = ++nextId, method = "initialize", @params = new { protocolVersion = ProtocolVersion, capabilities = new { }, clientInfo = new { name = "AIOrchestrator", version = "1.0" } } }, nextId);
        version = init is { } r && Str(r, "protocolVersion") is { } v ? v : ProtocolVersion;
        await Post(new { jsonrpc = "2.0", method = "notifications/initialized" }, null);
        try
        {
            return await CollectToolsAsync(async cursor =>
            {
                var id = ++nextId;
                return (await Post(new { jsonrpc = "2.0", id, method = "tools/list", @params = cursor is null ? (object)new { } : new { cursor } }, id))!.Value;
            });
        }
        finally
        {
            if (session is not null) // end the session politely; failures do not matter
                try { using var request = Prepare(HttpMethod.Delete); using var _ = await http.SendAsync(request, ct); } catch { }
        }
    }

    // ---- protocol helpers ----------------------------------------------------------------------------------------

    private static bool TryParse(string text, out JsonElement element)
    {
        try { element = JsonDocument.Parse(text).RootElement.Clone(); return element.ValueKind == JsonValueKind.Object; }
        catch (JsonException) { element = default; return false; }
    }

    private static bool IsResponseTo(JsonElement message, int id) =>
        message.TryGetProperty("id", out var mid) && mid.ValueKind == JsonValueKind.Number && mid.GetInt32() == id
        && (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _));

    // The `result` of a response; a JSON-RPC error becomes an exception with the server's message.
    private static JsonElement Unwrap(JsonElement message)
    {
        if (message.TryGetProperty("error", out var error))
            throw new InvalidOperationException($"The server returned an error: {Str(error, "message") ?? "unknown error"}");
        return message.GetProperty("result");
    }

    // Follows `nextCursor` pagination (bounded) and converts the tools. 'request' sends tools/list for a cursor.
    private static async Task<IReadOnlyList<McpTool>> CollectToolsAsync(Func<string?, Task<JsonElement>> request)
    {
        var tools = new List<McpTool>();
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var result = await request(cursor);
            if (result.TryGetProperty("tools", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var tool in list.EnumerateArray())
                {
                    var schema = tool.TryGetProperty("inputSchema", out var s) ? JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }) : "{}";
                    tools.Add(new McpTool(Str(tool, "name") ?? "(unnamed)", Str(tool, "description") ?? "", schema));
                    if (tools.Count >= MaxTools) return tools;
                }
            cursor = Str(result, "nextCursor");
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return tools;
    }
}
