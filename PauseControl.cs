// Pause / Resume of ONE workflow execution.
//   Pause  : agents that are already running finish normally; nothing new starts (no agent, no IF, no loop iteration, no branch that was
//            waiting for a free slot). The state is Pausing while agents are still running and Paused when none is.
//   Resume : whatever was waiting starts as if nothing had happened: completed agents are never repeated, and outputs, memory, sessions
//            and usage are simply still there (the execution itself never stopped, it only waited).
// Stop (a CancellationToken) also works while paused: everything that waits here is released by it.
// Gate (optional, the Usage Budget): asked before anything new starts. When it names a reason (the budget is reached, or the cost of a run is
// not known while a budget is on) the control pauses ITSELF, exactly like Pause: running agents finish, nothing new starts. Resume is refused
// while the gate still names a reason (raise or turn off the budget first); after that nothing completed is repeated.
public enum PauseState { Running, Pausing, Paused }

public sealed class PauseControl
{
    private readonly object gate = new();
    private bool requested;
    private int active;                       // agents that are running right now
    private TaskCompletionSource? resumed;    // completed by Resume

    // Raised (outside the lock, possibly on another thread) whenever the state changes.
    public event Action<PauseState>? Changed;

    public Func<string?>? Gate { get; set; }
    // Raised once when the Gate paused a running execution, with the reason.
    public event Action<string>? AutoPaused;
    // Why the execution is paused by the Gate (null: it is running, or paused by the user).
    public string? Reason { get { lock (gate) return reason; } }
    private string? reason;

    // Pauses itself when the Gate says nothing new may start.
    private void EnforceGate()
    {
        if (Gate?.Invoke() is not { } why) return;
        PauseState state; bool first;
        lock (gate)
        {
            reason = why;
            first = !requested;
            if (!requested)
            {
                requested = true;
                resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            state = Current();
        }
        if (first) { AutoPaused?.Invoke(why); Changed?.Invoke(state); }
    }

    public PauseState State { get { lock (gate) return Current(); } }

    private PauseState Current() => !requested ? PauseState.Running : active > 0 ? PauseState.Pausing : PauseState.Paused;

    public void Pause()
    {
        PauseState state;
        lock (gate)
        {
            if (requested) return;
            requested = true;
            reason = null; // a pause by the user
            resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            state = Current();
        }
        Changed?.Invoke(state);
    }

    public void Resume()
    {
        var still = Gate?.Invoke();
        TaskCompletionSource? waiting;
        lock (gate)
        {
            if (!requested) return;
            if (still is not null) { reason = still; return; } // the budget still forbids anything new
            (requested, waiting, resumed, reason) = (false, resumed, null, null);
        }
        waiting?.TrySetResult();
        Changed?.Invoke(PauseState.Running);
    }

    // Returns when no pause is requested (immediately if there is none). Released by Resume, or by cancellation (Stop).
    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            EnforceGate();
            Task? wait;
            lock (gate) wait = requested ? resumed!.Task : null;
            if (wait is null) return;
            await wait.WaitAsync(ct);
        }
    }

    // Waits while paused, then counts one running agent (the check and the count are one step: an agent can never start after a pause
    // was requested). Dispose the result when the agent has finished.
    public async Task<IDisposable> BeginAsync(CancellationToken ct)
    {
        while (true)
        {
            EnforceGate();
            Task wait;
            lock (gate)
            {
                if (!requested)
                {
                    active++;
                    return new Running(this);
                }
                wait = resumed!.Task;
            }
            await wait.WaitAsync(ct);
        }
    }

    private void End()
    {
        var paused = false;
        lock (gate)
        {
            active--;
            paused = requested && active == 0;
        }
        if (paused) Changed?.Invoke(PauseState.Paused);
    }

    private sealed class Running(PauseControl owner) : IDisposable
    {
        private int done;
        public void Dispose() { if (Interlocked.Exchange(ref done, 1) == 0) owner.End(); }
    }
}
