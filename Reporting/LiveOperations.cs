// What the Orchestrator itself is doing now - a recovery, a verification (build and test commands, browser checks), an automatic repair - so the person can
// see it. Only events of the app and what its commands printed: no agent is asked and no percentage is estimated. Held in memory: the latest operation of
// each project folder, also after it ended. (The verification evidence is stored where it always was; none of it is here.)
//   - Output is cleaned and redacted BEFORE it is kept, and only the end of it is kept.
//   - One operation runs per project folder: a second recovery or verification of it is not started.
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

public enum StepStatus { Pending, Running, Passed, Failed, Skipped }
public enum OperationKind { Recovery, Verification, Repair, BrowserCheck }
public enum OperationOutcome { Running, Done, Failed, Stopped }

public sealed record StageRow(string Id, string Name, StepStatus Status, string? Detail, DateTime? StartedAt, DateTime? EndedAt);

public sealed record CommandRow(string Stage, string Command, DateTime StartedAt, DateTime? EndedAt, DateTime? LastOutputAt, TimeSpan? Limit, int? Exit, string? Error)
{
    public bool Running => EndedAt is null;
    public bool Failed => !Running && (Error is not null || Exit is not (null or 0));
    public TimeSpan Elapsed(DateTime now) => (EndedAt ?? now) - StartedAt;
    public TimeSpan Silent(DateTime now) => now - (LastOutputAt ?? StartedAt);
    // Nothing printed for a while. That alone is not a failure (a command may work without printing): only its time limit stops it.
    public bool Quiet(DateTime now) => Running && Silent(now) >= LiveOperations.QuietAfter;
}

public sealed record LogRow(DateTime At, string Source, string Text);   // Source: out | err (a command's streams) | app (the Orchestrator's own note)

public sealed record OperationView(string Id, OperationKind Kind, string Title, DateTime StartedAt, DateTime? EndedAt, OperationOutcome Outcome, string? Message,
    IReadOnlyList<StageRow> Stages, IReadOnlyList<CommandRow> Commands, IReadOnlyList<LogRow> Log, int Dropped)
{
    public bool Running => Outcome == OperationOutcome.Running;
    public int Finished => Stages.Count(s => s.Status is StepStatus.Passed or StepStatus.Failed or StepStatus.Skipped);
    public CommandRow? Current => Commands.LastOrDefault(c => c.Running);

    public static string Duration(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(0, (int)t.TotalSeconds)} s" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{(int)t.TotalHours} h {t.Minutes:00} min";
    public static string Clock(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    // Everything as one text, for "Copy logs" (what is in it is already redacted).
    public string Report()
    {
        var now = DateTime.UtcNow;
        var sb = new StringBuilder();
        sb.Append($"{Title}: {Outcome} (started {StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}, {Duration((EndedAt ?? now) - StartedAt)}{(Running ? ", as of " + Clock(now) : "")})\n");
        if (Message is not null) sb.Append(Message).Append('\n');
        sb.Append($"\nStages ({Finished} of {Stages.Count} finished):\n");
        foreach (var s in Stages)
            sb.Append($"  [{s.Status}] {s.Name}{(s.StartedAt is { } at ? $" ({Clock(at)}, {Duration((s.EndedAt ?? now) - at)})" : "")}{(s.Detail is null ? "" : ": " + s.Detail)}\n");
        if (Commands.Count > 0) sb.Append("\nCommands:\n");
        foreach (var c in Commands)
            sb.Append($"  {Clock(c.StartedAt)} {c.Command}: {(c.Running ? "running" : c.Exit is { } exit ? "exit " + exit : c.Failed ? "did not finish" : "passed")}, {Duration(c.Elapsed(now))}"
                + $"{(c.Limit is { } limit ? $", time limit {limit.TotalSeconds:0} s" : "")}{(c.Error is null ? "" : ", " + c.Error)}\n");
        sb.Append($"\nOutput ({Log.Count} lines{(Dropped > 0 ? $"; {Dropped} earlier lines were not kept" : "")}):\n");
        foreach (var l in Log) sb.Append($"{Clock(l.At)} {l.Source,-3} {l.Text}\n");
        return sb.ToString();
    }
}

public sealed class LiveCommand
{
    private readonly LiveOperation operation;
    internal readonly int Index;
    internal bool InKey;          // inside a private key printed over several lines
    internal LiveCommand(LiveOperation operation, int index) { this.operation = operation; Index = index; }
    public bool HasOutput => operation.HasOutput(this);
    public void Output(string line, bool error) => operation.Output(this, line, error);
    public void Done(int? exit, string? error = null) => operation.Done(this, exit, error);
}

public sealed partial class LiveOperation
{
    public const int MaxLines = 1000, MaxLine = 1000, MaxCommands = 80;

    private readonly object gate = new();
    private readonly List<StageRow> stages;
    private readonly List<CommandRow> commands = [];
    private readonly Queue<LogRow> log = new();
    private int dropped, removed;            // log lines and old commands not kept
    private OperationOutcome outcome = OperationOutcome.Running;
    private DateTime? endedAt;
    private string? message;
    private long version;

    public string Id { get; } = Guid.NewGuid().ToString("N")[..10];
    public OperationKind Kind { get; }
    public string Title { get; }
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public long Version { get { lock (gate) return version; } }
    public bool Running { get { lock (gate) return outcome == OperationOutcome.Running; } }

    internal LiveOperation(OperationKind kind, string title, IEnumerable<(string Id, string Name)> steps)
    {
        (Kind, Title) = (kind, title);
        stages = [.. steps.Select(s => new StageRow(s.Id, s.Name, StepStatus.Pending, null, null, null))];
    }

    // A stage that is not part of this operation is ignored. Pending clears it (it is about to be done again); otherwise a detail stays until another is given.
    public void Stage(string id, StepStatus status, string? detail = null)
    {
        lock (gate)
        {
            var i = stages.FindIndex(s => s.Id == id);
            if (i < 0 || outcome != OperationOutcome.Running) return;
            var now = DateTime.UtcNow;
            var old = stages[i];
            stages[i] = status == StepStatus.Pending ? old with { Status = status, Detail = Short(detail), StartedAt = null, EndedAt = null }
                : old with
                {
                    Status = status, Detail = detail is null ? old.Detail : Short(detail),
                    StartedAt = status == StepStatus.Skipped ? null : old.Status == StepStatus.Running ? old.StartedAt : now,
                    EndedAt = status is StepStatus.Running or StepStatus.Skipped ? null : now,
                };
            version++;
        }
    }

    public LiveCommand Command(string stage, string command, TimeSpan? limit)
    {
        lock (gate)
        {
            commands.Add(new CommandRow(stage, Clean(command), DateTime.UtcNow, null, null, limit, null, null));
            while (commands.Count > MaxCommands) { commands.RemoveAt(0); removed++; }
            version++;
            var started = new LiveCommand(this, removed + commands.Count - 1);
            Add("app", "> " + commands[^1].Command);
            return started;
        }
    }

    public void Note(string text) { lock (gate) { Add("app", Clean(text)); version++; } }

    // Nothing is left Running or Pending: what never ran is Skipped, never Passed.
    public void Finish(OperationOutcome result, string? why)
    {
        lock (gate)
        {
            if (outcome != OperationOutcome.Running || result == OperationOutcome.Running) return;
            var now = DateTime.UtcNow;
            for (var i = 0; i < commands.Count; i++)
                if (commands[i].Running) commands[i] = commands[i] with { EndedAt = now, Error = result == OperationOutcome.Stopped ? "stopped" : "it did not finish" };
            for (var i = 0; i < stages.Count; i++)
                if (stages[i].Status == StepStatus.Running) stages[i] = stages[i] with { Status = result == OperationOutcome.Failed ? StepStatus.Failed : StepStatus.Skipped, EndedAt = now };
                else if (stages[i].Status == StepStatus.Pending) stages[i] = stages[i] with { Status = StepStatus.Skipped };
            (outcome, endedAt, message) = (result, now, why is null ? null : Cut(Redaction.Redact(why), 2000));
            version++;
        }
    }

    public OperationView View()
    {
        lock (gate) return new(Id, Kind, Title, StartedAt, endedAt, outcome, message, [.. stages], [.. commands], [.. log], dropped);
    }

    internal bool HasOutput(LiveCommand command)
    {
        lock (gate) return command.Index - removed is var i && i >= 0 && commands[i].LastOutputAt is not null;
    }

    internal void Output(LiveCommand command, string line, bool error)
    {
        lock (gate)
        {
            var i = command.Index - removed;
            if (line is null || i < 0 || !commands[i].Running) return;
            commands[i] = commands[i] with { LastOutputAt = DateTime.UtcNow };
            version++;
            var key = line.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
            if (command.InKey) { if (key && line.Contains("-----END", StringComparison.Ordinal)) command.InKey = false; return; }
            if (key && line.Contains("-----BEGIN", StringComparison.Ordinal)) command.InKey = !line.Contains("-----END", StringComparison.Ordinal);
            Add(error ? "err" : "out", Clean(line));
        }
    }

    internal void Done(LiveCommand command, int? exit, string? error)
    {
        lock (gate)
        {
            var i = command.Index - removed;
            if (i < 0 || !commands[i].Running) return;
            commands[i] = commands[i] with { EndedAt = DateTime.UtcNow, Exit = exit, Error = error is null ? null : Cut(Redaction.Redact(error), 600) };
            version++;
        }
    }

    private void Add(string source, string text)
    {
        log.Enqueue(new LogRow(DateTime.UtcNow, source, text));
        while (log.Count > MaxLines) { log.Dequeue(); dropped++; }
    }

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-_])")]
    private static partial Regex Terminal();      // colours and cursor codes

    private static string Clean(string line)
    {
        if (line.Length > 20_000) line = line[..20_000];
        line = Terminal().Replace(line, "");
        if (line.Any(c => char.IsControl(c) && c != '\t')) line = string.Concat(line.Where(c => !char.IsControl(c) || c == '\t'));
        return Cut(Redaction.Redact(line), MaxLine);
    }

    private static string? Short(string? detail) => detail is null ? null : Cut(Redaction.Redact(detail.ReplaceLineEndings(" ")), 600);
    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}

public static class LiveOperations
{
    public static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(60);
    private static readonly ConcurrentDictionary<string, LiveOperation> Latests = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    private static string Key(string folder) => ProjectWorkspace.Normalize(folder).TrimEnd('\\', '/');

    // null when one is already running for this folder.
    public static LiveOperation? TryBegin(string folder, OperationKind kind, string title, params (string Id, string Name)[] stages)
    {
        lock (Gate)
        {
            var key = Key(folder);
            if (Latests.TryGetValue(key, out var current) && current.Running) return null;
            return Latests[key] = new LiveOperation(kind, title, stages);
        }
    }

    public static LiveOperation? Find(string? folder) => !string.IsNullOrWhiteSpace(folder) && Latests.TryGetValue(Key(folder), out var found) ? found : null;
    public static OperationView? Latest(string? folder) => Find(folder)?.View();
    public static bool IsRecovering(string? folder) => Find(folder) is { Kind: OperationKind.Recovery, Running: true };
}
