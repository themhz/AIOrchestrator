using System.Text.Json;

namespace AIOrchestrator.Components.Pages;

// Retry of failed agents. After an execution FAILED (not after Stop), the state of that execution is kept in memory: what completed, which
// agents failed, what was waiting. Retry runs only the failed agents (inside the same loop iteration) and continues the pending work, with
// the same outputs, memory, sessions and usage; completed agents never run again. It is thrown away when the workflow is edited, when a
// new run starts, or when another workflow is loaded. It is only ever started by the user (never automatically).
public partial class Home
{
    private sealed class RetryContext
    {
        public required RetryState State { get; init; }
        public required ExecutionRecorder Recorder { get; init; }
        public required SharedMemory Memory { get; init; }
        public required AgentSessions Sessions { get; init; }
        public AgentMemories? AgentMemories { get; init; }
        public required string Requirements { get; init; }
        public string? WfName { get; init; }
        public required string Fingerprint { get; init; }
        public long WallMs { get; init; }
    }

    // retryCtx: shared with every page that shows the run (see Home.LiveRun.cs)

    // Retry is offered while the kept state still matches the workflow and the requirements it was made for.
    private bool RetryMatches =>
        retryCtx is { } c && c.Requirements == requirements && c.WfName == wfName && c.Fingerprint == DesignFingerprint();

    private bool RetryAvailable => !running && RetryMatches && retryCtx!.State.FailedAgents.Count > 0;

    // Continue Loop is offered when the loop of the last execution ran out of iterations without approval (and the workflow is unchanged).
    // How many iterations one click adds is not part of the design: it is only ever taken from this field, validated again before the run.
    private int continueExtra = WorkflowExecutor.DefaultIterations;
    private bool ContinueAvailable => !running && RetryMatches && retryCtx!.State.LoopExhausted;
    private int ContinueRoom => Math.Min(WorkflowExecutor.IterationLimit, WorkflowExecutor.TotalIterationLimit - (retryCtx?.State.LoopIteration ?? 0));
    private bool ContinueValid => ContinueAvailable && continueExtra >= 1 && continueExtra <= ContinueRoom;

    private string RetryNames => retryCtx is null ? "" : string.Join(", ", nodes.Where(n => retryCtx.State.FailedAgents.Contains(n.Id)).Select(n => n.Agent.Name));

    private void InvalidateRetry() => retryCtx = null;

    // Everything that makes the workflow what it is (not where its nodes are on the canvas): any change invalidates a retry.
    private string DesignFingerprint() => JsonSerializer.Serialize(new
    {
        Agents = nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new
        {
            n.Id, n.Agent.Name, n.Agent.Instructions, n.Agent.ReadsMemory, n.Agent.WritesMemory, n.Agent.HasMemory, n.Agent.Sandbox, n.Agent.ReuseSession, n.Agent.Model, n.Agent.ReasoningEffort,
            Mcp = n.Agent.McpPermissions.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new { k.Key, Allowed = k.Value.Allowed.Order(), Denied = k.Value.Denied.Order() }),
        }),
        Ifs = ifNodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new { n.Id, n.Field, n.Operator, n.Value }),
        Loop = loopSlot is null ? (int?)null : loopIterations,
        Connections = connections.OrderBy(c => c.From, StringComparer.Ordinal).ThenBy(c => c.To, StringComparer.Ordinal).ThenBy(c => c.Port, StringComparer.Ordinal).Select(c => new { c.From, c.To, c.Port }),
        Workspace = workspace,
        Memory = initialMemory.Snapshot().Select(e => new { e.Key, e.Value }),
    });
}
