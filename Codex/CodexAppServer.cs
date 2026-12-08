using System.Diagnostics;
using System.Text.Json;

// One read-only request to the OFFICIAL Codex interface `codex app-server` (JSON-RPC over stdio): start it, say hello, ask,
// stop it. Used for the subscription limits (CodexLimits) and for reading the effective configuration (SecurityConfig).
// No model request is made, no configuration is changed, and an API key is never passed on.
public static class CodexAppServer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    // extraArgs = validated `-c key=value` overrides (given to the app server like to codex exec); cwd = the folder to run in
    // (project configuration is resolved from there); what = what we wanted, for the error message ("report the usage limits").
    public static async Task<JsonElement> RequestAsync(string method, string? paramsJson, string what, string extraArgs = "", string? cwd = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo("cmd.exe", ("/c codex app-server " + extraArgs).TrimEnd())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        CodexProcess.UseUtf8(psi); // the request (it can contain a folder name with any letters) and the answer are UTF-8, no BOM
        if (cwd is not null) psi.WorkingDirectory = cwd;
        psi.Environment.Remove("OPENAI_API_KEY"); // ChatGPT login only, like every other Codex call here
        psi.Environment.Remove("CODEX_API_KEY");

        using var p = Process.Start(psi)!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); // Stop cancels it too (the finally below kills the app server)
        cts.CancelAfter(Timeout);
        var stderr = p.StandardError.ReadToEndAsync(); // drained so the process can never block on it
        try
        {
            await p.StandardInput.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"AIOrchestrator","version":"1"}}}""".AsMemory(), cts.Token);
            await p.StandardInput.FlushAsync(cts.Token);
            await ResponseAsync(p, 1, what, cts.Token);
            await p.StandardInput.WriteLineAsync("""{"method":"initialized"}""".AsMemory(), cts.Token);
            var request = paramsJson is null ? $$"""{"id":2,"method":"{{method}}"}""" : $$"""{"id":2,"method":"{{method}}","params":{{paramsJson}}}""";
            await p.StandardInput.WriteLineAsync(request.AsMemory(), cts.Token);
            await p.StandardInput.FlushAsync(cts.Token);
            return await ResponseAsync(p, 2, what, cts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // stopped by the user: not a timeout
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("Codex did not answer in time.");
        }
        catch (IOException)
        {
            // The app server ended before answering (not installed, too old, or it failed): say what it printed.
            var reason = (await Task.WhenAny(stderr, Task.Delay(1000)) == stderr ? stderr.Result : "").Trim();
            throw new InvalidOperationException(reason.Contains("is not recognized", StringComparison.OrdinalIgnoreCase)
                ? "Codex CLI not found. Install it with: npm i -g @openai/codex"
                : $"The Codex app server is not available.{(reason.Length > 0 ? " " + Short(reason) : "")}");
        }
        finally
        {
            CodexProcess.KillTree(p); // the tree started here only
        }
    }

    // Reads lines until the response with this id (other lines: notifications, logs: ignored). An error response throws.
    private static async Task<JsonElement> ResponseAsync(Process p, int id, string what, CancellationToken ct)
    {
        while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            JsonDocument document;
            try { document = JsonDocument.Parse(line); } catch (JsonException) { continue; }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var rid) || rid.ValueKind != JsonValueKind.Number || rid.GetInt32() != id) continue;
                if (root.TryGetProperty("error", out var error))
                {
                    var message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                    throw new InvalidOperationException($"Codex cannot {what}: {Short(message ?? "unknown error")}");
                }
                return root.TryGetProperty("result", out var result) ? result.Clone() : default;
            }
        }
        throw new IOException("The app server closed the connection.");
    }

    private static string Short(string text) => text.Length <= 160 ? text : text[..160] + "…";
}
