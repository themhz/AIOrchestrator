// Pause / Resume of ONE workflow execution.
//   Pause  : agents that are already running finish normally; nothing new starts (no agent, no IF, no loop iteration, no branch that was
//            waiting for a free slot). The state is Pausing while agents are still running and Paused when none is.
//   Resume : whatever was waiting starts as if nothing had happened: completed agents are never repeated, and outputs, memory, sessions
//            and usage are simply still there (the execution itself never stopped, it only waited).
// Stop (a CancellationToken) also works while paused: everything that waits here is released by it.
public enum PauseState { Running, Pausing, Paused }

public sealed class PauseControl
{
    private readonly object gate = new();
    private bool requested;
    private int active;                       // agents that are running right now
    private TaskCompletionSource? resumed;    // completed by Resume

    // Raised (outside the lock, possibly on another thread) whenever the state changes.
    public event Action<PauseState>? Changed;

    public PauseState State { get { lock (gate) return Current(); } }

    private PauseState Current() => !requested ? PauseState.Running : active > 0 ? PauseState.Pausing : PauseState.Paused;

    public void Pause()
    {
        PauseState state;
        lock (gate)
        {
            if (requested) return;
            requested = true;
            resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            state = Current();
        }
        Changed?.Invoke(state);
    }

    public void Resume()
    {
        TaskCompletionSource? waiting;
        lock (gate)
        {
            if (!requested) return;
            (requested, waiting, resumed) = (false, resumed, null);
        }
        waiting?.TrySetResult();
        Changed?.Invoke(PauseState.Running);
    }

    // Returns when no pause is requested (immediately if there is none). Released by Resume, or by cancellation (Stop).
    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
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
