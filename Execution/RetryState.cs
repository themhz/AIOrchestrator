// What a workflow execution looks like when it stopped because agents FAILED, kept in memory so the user can press Retry:
// what completed (outputs travel in the payloads, memory and sessions live in the objects of the run), which agents failed, and which nodes
// were ready but held back because of the failure. Retry re-runs ONLY the failed agents and then continues the pending work.
// It exists only for failures: a stopped (cancelled) execution has none, and it is thrown away when the workflow is edited or run again.
public sealed class RetryState(string requirements)
{
    public string Requirements { get; } = requirements;            // a retry works on the requirements the execution started with
    public int Retries { get; internal set; }                      // how many times the user pressed Retry on this execution
    public int Continues { get; internal set; }                    // how many times the user pressed Continue Loop on this execution

    // The loop ran out of iterations without approval: Continue Loop can add more (from the last Reviewer feedback). Not a failure of an agent.
    public bool LoopExhausted => Seq is { Exhausted: true };
    public int LoopIteration => Seq?.Iteration ?? 0;               // iterations done so far (all of them stay counted when the loop continues)

    internal GraphData? Graph { get; set; }                        // a workflow without a Loop
    internal SeqData? Seq { get; set; }                            // a workflow with a Loop

    // The agents a Retry will run again.
    public IReadOnlyCollection<string> FailedAgents =>
        Graph is { } g ? g.FailedAgents.ToList() : Seq is { Failed: true, Cur: { } cur } ? [cur] : [];

    private readonly object gate = new();
    private readonly Dictionary<string, int> attempts = [];

    // Attempt number of the next run of a node in an iteration (1 = the first attempt).
    internal int NextAttempt(string nodeId, int? iteration)
    {
        lock (gate)
        {
            var key = nodeId + "#" + (iteration ?? 0);
            return attempts[key] = attempts.GetValueOrDefault(key) + 1;
        }
    }
}

// What travels along a connection: the output of an agent (an IF node passes its input on unchanged).
internal sealed record Payload(string Agent, string Text);

// The dataflow of a workflow without a Loop: which connections are resolved, what they carry, who failed, who is waiting.
internal sealed class GraphData(Dictionary<string, int> unresolved)
{
    public Dictionary<string, int> Unresolved { get; } = unresolved;                 // incoming connections not resolved yet, per node
    public Dictionary<Connection, bool> Active { get; } = [];                        // delivered an output (true) / on a branch not taken (false)
    public Dictionary<Connection, Payload?> Payloads { get; } = [];
    public HashSet<string> FailedAgents { get; } = [];                               // agents whose last attempt failed (Retry runs them again)
    public HashSet<string> Held { get; } = [];                                       // ready to start, but held back because something failed
}

// The sequential walk of a workflow with a Loop: where it is, so a failed agent can be run again inside the same iteration.
internal sealed class SeqData
{
    public string? Cur { get; set; }              // the node being run (the failed agent)
    public bool Failed { get; set; }
    public string Output { get; set; } = "";      // the output of the previous agent
    public string? PreviousName { get; set; }
    public int Iteration { get; set; }
    public bool Decided { get; set; }
    public int Max { get; set; }                  // the loop's current maximum (0 = the design's: Continue Loop raises it for this execution only)
    public bool Exhausted { get; set; }           // stopped at the Loop with no iterations left and no approval (Cur = the Loop): Continue Loop goes on from here
}
