using System.Text.Json;

public enum ToolStatus { Running, Completed, Failed }

// One MCP tool call made by an agent. Deliberately holds nothing but names, status and timing: the tool's arguments
// and results (which may contain sensitive data) are never read from the events, so they cannot be displayed or logged.
public record ToolActivity(string Id, string Server, string Tool, ToolStatus Status, DateTime StartedAt, TimeSpan? Duration);

// Tokens reported by Codex for a run: the "usage" of its turn.completed events, exactly as reported (never estimated).
public sealed record TokenUsage(long InputTokens, long CachedInputTokens, long OutputTokens)
{
    public static readonly TokenUsage Zero = new(0, 0, 0);
    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.InputTokens + b.InputTokens, a.CachedInputTokens + b.CachedInputTokens, a.OutputTokens + b.OutputTokens);
}

// Reads the JSON Lines printed by `codex exec --json`, one line at a time, while codex is still running:
//   {"type":"item.started"|"item.updated"|"item.completed","item":{"id":..,"type":"mcp_tool_call","server":..,"tool":..,"status":..}}
//   {"type":"item.completed","item":{"type":"agent_message","text":"<final response>"}}
//   {"type":"turn.completed","usage":{"input_tokens":..,"cached_input_tokens":..,"output_tokens":..}}
//   {"type":"thread.started","thread_id":"<session id>"}
//   {"type":"error","message":..}  {"type":"turn.failed","error":{"message":..}}
// Unknown events and lines that are not JSON are ignored.
public sealed class ExecEvents(Action<ToolActivity>? onTool, Action<TokenUsage>? onUsage = null)
{
    private readonly Dictionary<string, DateTime> started = [];

    // The text of the last agent_message: the agent's final response.
    public string? FinalMessage { get; private set; }

    // The session (thread) id Codex reports for this run, when it is a valid UUID (anything else is ignored).
    public string? ThreadId { get; private set; }

    // The tokens of all the turns of this run, or null when Codex reported none.
    public TokenUsage? Usage { get; private set; }

    // Messages of `error` / `turn.failed` events (never tool data).
    public List<string> Errors { get; } = [];

    public void OnLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            switch (Str(root, "type"))
            {
                case "item.started" or "item.updated" or "item.completed" when root.TryGetProperty("item", out var item):
                    OnItem(item, completed: Str(root, "type") == "item.completed");
                    break;
                case "turn.completed" when root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object:
                    var turn = new TokenUsage(Count(usage, "input_tokens"), Count(usage, "cached_input_tokens"), Count(usage, "output_tokens"));
                    Usage = (Usage ?? TokenUsage.Zero) + turn;
                    onUsage?.Invoke(turn); // reported as it arrives (a run may have several turns)
                    break;
                case "thread.started" when ThreadId is null && CodexSession.IsValidId(Str(root, "thread_id")):
                    ThreadId = Str(root, "thread_id");
                    break;
                case "error":
                    if (Str(root, "message") is { } message) Errors.Add(message);
                    break;
                case "turn.failed":
                    if (root.TryGetProperty("error", out var error) && Str(error, "message") is { } failure) Errors.Add(failure);
                    break;
            }
        }
        catch (JsonException)
        {
            // not a JSON line (for example a log line): ignore
        }
    }

    private void OnItem(JsonElement item, bool completed)
    {
        switch (Str(item, "type"))
        {
            case "agent_message" when completed && Str(item, "text") is { } text:
                FinalMessage = text;
                break;

            case "mcp_tool_call" when onTool is not null:
                var id = Str(item, "id") ?? $"call-{started.Count + 1}";
                var now = DateTime.UtcNow;
                var begin = started.TryGetValue(id, out var t) ? t : started[id] = now;
                var failed = Str(item, "status") == "failed" || (item.TryGetProperty("error", out var e) && e.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));
                var status = failed ? ToolStatus.Failed : completed || Str(item, "status") == "completed" ? ToolStatus.Completed : ToolStatus.Running;
                onTool(new ToolActivity(id, Short(Str(item, "server")), Short(Str(item, "tool") ?? Str(item, "tool_name")), status, begin,
                    status == ToolStatus.Running ? null : now - begin));
                break;
        }
    }

    // A token count: a non-negative whole number (anything else counts as 0).
    private static long Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n > 0 ? n : 0;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Short(string? name) => name is null ? "?" : name.Length <= 80 ? name : name[..80] + "…";
}
