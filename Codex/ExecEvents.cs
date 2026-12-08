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
// onActivity (optional) receives every event that was OBSERVED, as an ActivityEvent (see AgentActivity.cs): messages, commands,
// file changes, tool calls, plan updates. The text of reasoning, the output of commands and the arguments / results of tool calls are
// never read, and everything that is read is cleaned (credentials redacted, texts cut) before it leaves this class.
public sealed class ExecEvents(Action<ToolActivity>? onTool, Action<TokenUsage>? onUsage = null, Action<ActivityEvent>? onActivity = null)
{
    private readonly Dictionary<string, DateTime> started = [];
    private readonly Dictionary<string, DateTime> begun = [];   // when an activity item was first observed (its id)
    private int turns, serial;
    private string? lastError;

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
                case "turn.started":
                    turns++;
                    Emit($"turn-{turns}", ActivityKind.Turn, $"Turn {turns} started", ActivityStatus.Info);
                    break;
                case "turn.completed":
                    TokenUsage? reported = null;
                    if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    {
                        var turn = new TokenUsage(Count(usage, "input_tokens"), Count(usage, "cached_input_tokens"), Count(usage, "output_tokens"));
                        Usage = (Usage ?? TokenUsage.Zero) + turn;
                        onUsage?.Invoke(turn); // reported as it arrives (a run may have several turns)
                        reported = turn;
                    }
                    Emit($"turn-{Math.Max(turns, 1)}", ActivityKind.Turn, $"Turn {Math.Max(turns, 1)} completed", ActivityStatus.Completed,
                        reported is { } r ? $"input {r.InputTokens:N0} · cached {r.CachedInputTokens:N0} · output {r.OutputTokens:N0}" : null);
                    break;
                case "thread.started" when ThreadId is null && CodexSession.IsValidId(Str(root, "thread_id")):
                    var thread = Str(root, "thread_id")!; // a valid UUID (checked above)
                    ThreadId = thread;
                    Emit("session", ActivityKind.Session, "Session " + thread[..8], ActivityStatus.Info);
                    break;
                case "error":
                    if (Str(root, "message") is { } message) { Errors.Add(message); EmitError(message); }
                    break;
                case "turn.failed":
                    if (root.TryGetProperty("error", out var error) && Str(error, "message") is { } failure) { Errors.Add(failure); EmitError(failure); }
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
        var type = Str(item, "type");
        var itemId = Str(item, "id") ?? $"item-{++serial}";
        var itemStatus = Str(item, "status");
        // started / in progress -> Running; completed or failed as Codex reports it
        var progress = itemStatus == "failed" ? ActivityStatus.Failed : completed || itemStatus == "completed" ? ActivityStatus.Completed : ActivityStatus.Running;
        switch (type)
        {
            case "agent_message":
                if (completed && Str(item, "text") is { } text)
                {
                    FinalMessage = text;
                    Emit(itemId, ActivityKind.Message, ActivityText.Clean(text), ActivityStatus.Completed);
                }
                break;

            case "reasoning": // the text of the reasoning is never read: only the fact that the agent was reasoning
                Emit(itemId, ActivityKind.Reasoning, "Reasoning", progress);
                break;

            case "command_execution": // the command line, and how it ended; its OUTPUT is never read
                var exit = item.TryGetProperty("exit_code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out var n) ? n : (long?)null;
                var commandStatus = completed && exit is not null and not 0 ? ActivityStatus.Failed : progress;
                Emit(itemId, ActivityKind.Command, ActivityText.Clean(Str(item, "command")) is { Length: > 0 } command ? command : "(command not reported)",
                    commandStatus, exit is not null and not 0 ? $"exit code {exit}" : null, exit is long reported ? (int)Math.Clamp(reported, int.MinValue, int.MaxValue) : null);
                break;

            case "file_change": // the paths and kinds of the changes Codex reports (add / update / delete); never file contents
                Emit(itemId, ActivityKind.FileChange, Files(item), progress);
                break;

            case "web_search":
                Emit(itemId, ActivityKind.Search, ActivityText.Clean(Str(item, "query")) is { Length: > 0 } query ? query : "(query not reported)", progress);
                break;

            case "todo_list": // the agent's own plan: how many of its steps are done
                Emit(itemId, ActivityKind.Plan, Plan(item, out var steps), ActivityStatus.Info, steps);
                break;

            case "error":
                if (Str(item, "message") is { } itemError) EmitError(itemError);
                break;

            case "mcp_tool_call":
                var id = Str(item, "id") ?? $"call-{started.Count + 1}";
                var now = DateTime.UtcNow;
                var begin = started.TryGetValue(id, out var t) ? t : started[id] = now;
                var failed = Str(item, "status") == "failed" || (item.TryGetProperty("error", out var e) && e.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));
                var status = failed ? ToolStatus.Failed : completed || Str(item, "status") == "completed" ? ToolStatus.Completed : ToolStatus.Running;
                var server = Short(Str(item, "server"));
                var tool = Short(Str(item, "tool") ?? Str(item, "tool_name"));
                onTool?.Invoke(new ToolActivity(id, server, tool, status, begin, status == ToolStatus.Running ? null : now - begin));
                // names and status only, like the Activity panel: the arguments and the result of the call are never read
                Emit(itemId, ActivityKind.Tool, ActivityText.Clean($"{server}.{tool}"),
                    status == ToolStatus.Failed ? ActivityStatus.Failed : status == ToolStatus.Completed ? ActivityStatus.Completed : ActivityStatus.Running);
                break;

            case { Length: > 0 }: // an item of a kind this app does not know: only the fact that it happened
                Emit(itemId, ActivityKind.Other, ActivityText.Clean(type, 60), progress);
                break;
        }
    }

    // One observed event, to the listener. The time it was first seen is kept, so an update (started -> completed) shows how long it took.
    private void Emit(string id, ActivityKind kind, string text, ActivityStatus status, string? detail = null, int? exitCode = null)
    {
        if (onActivity is null) return;
        var now = DateTime.UtcNow;
        var at = begun.TryGetValue(id, out var first) ? first : begun[id] = now;
        onActivity(new ActivityEvent(id, kind, text, status, at, status is ActivityStatus.Info or ActivityStatus.Running ? null : now,
            detail is null ? null : ActivityText.Clean(detail, ActivityText.MaxDetail), exitCode));
    }

    // The same error is often reported twice (an error event and the failed turn): shown once.
    private void EmitError(string message)
    {
        var text = ActivityText.Clean(message);
        if (text == lastError) return;
        lastError = text;
        Emit($"error-{++serial}", ActivityKind.Error, text, ActivityStatus.Failed);
    }

    // "update src/a.cs · add b.txt (+2 more)"
    private static string Files(JsonElement item)
    {
        var parts = new List<string>();
        var total = 0;
        if (item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
            foreach (var change in changes.EnumerateArray())
            {
                total++;
                if (parts.Count < 4 && ActivityText.Clean(Str(change, "path"), 120) is { Length: > 0 } path)
                    parts.Add((Str(change, "kind") is { } kind ? ActivityText.Clean(kind, 12) + " " : "") + path);
            }
        if (parts.Count == 0) return total == 0 ? "(files not reported)" : $"{total} file(s)";
        return string.Join(" · ", parts) + (total > parts.Count ? $" (+{total - parts.Count} more)" : "");
    }

    // "Plan: 2 of 4 steps done" and the first steps as the detail
    private static string Plan(JsonElement item, out string? steps)
    {
        steps = null;
        if (!item.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return "Plan updated";
        int total = 0, done = 0;
        var names = new List<string>();
        foreach (var step in items.EnumerateArray())
        {
            total++;
            var isDone = step.TryGetProperty("completed", out var c) && c.ValueKind == JsonValueKind.True;
            if (isDone) done++;
            if (names.Count < 5 && ActivityText.Clean(Str(step, "text"), 60) is { Length: > 0 } name) names.Add((isDone ? "✓ " : "· ") + name);
        }
        steps = names.Count == 0 ? null : string.Join("  ", names);
        return $"Plan: {done} of {total} steps done";
    }

    // A token count: a non-negative whole number (anything else counts as 0).
    private static long Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n > 0 ? n : 0;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Short(string? name) => name is null ? "?" : name.Length <= 80 ? name : name[..80] + "…";
}
