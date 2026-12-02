using System.Text.RegularExpressions;

// A Codex session (thread) of one Agent, as reported by Codex in its JSONL events (`thread.started`).
// It remembers the sandbox mode, workspace, model and reasoning effort it was started with: it is only ever resumed with exactly those.
public sealed record CodexSession(string Id, SandboxMode Sandbox, string? Workspace, string? Model = null, string? Effort = null)
{
    // Session ids are UUIDs. Only that form is ever put on a command line (nothing else can be injected through an id).
    private static readonly Regex Uuid = new(@"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z");
    public static bool IsValidId(string? id) => id is not null && Uuid.IsMatch(id);
}

// The sessions of ONE workflow execution: one per Agent that has "Reuse session during workflow execution" on. A new
// execution starts with none (sessions are never shared between agents, workflows or runs).
public sealed class AgentSessions
{
    private readonly object gate = new();
    private readonly Dictionary<string, CodexSession> sessions = new(StringComparer.Ordinal);

    public CodexSession? Get(string agentId) { lock (gate) return sessions.GetValueOrDefault(agentId); }

    public void Set(string agentId, CodexSession session) { lock (gate) sessions[agentId] = session; }
}
