using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// One workflow execution as saved in the history: a local JSON file per run, separate from the workflow definitions.
// It holds the requirements, what each agent was given and answered, timing, loop iterations, IF decisions and the
// METADATA of MCP tool calls (server, tool, status, duration). Never credentials, tool arguments or tool results.
public sealed class ExecutionRecord
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Workflow { get; set; } = "";
    public string Requirements { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
    public string Status { get; set; } = "Completed"; // Completed | Failed | Cancelled (stopped by the user) | Running (saved while it runs; "Interrupted" when the application stopped meanwhile)
    public string? Error { get; set; }
    public List<StepRecord> Steps { get; set; } = [];
    public TokenUsage? Usage { get; set; }        // tokens of all agents as reported by Codex (null: none reported). Duration = EndedAt - StartedAt.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int RetryCount { get; set; } // how many times the user retried failed agents of this execution
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ContinueCount { get; set; } // how many times the user continued the loop of this execution after it ran out of iterations
    public TokenUsage? RetryUsage { get; set; }   // tokens spent by the retry attempts (they are part of Usage too)
    public long? DurationMs { get; set; }         // time the execution was really running (the waiting between a failure and a retry is not counted)
    public TotalCost? Cost { get; set; }          // ESTIMATED cost of the runs that could be priced (never an actual charge); null: none could be priced
    public BudgetRecord? Budget { get; set; }     // the usage budget of the execution and what it used (absent: no budget was ever set)
    public List<StepRecord>? Running { get; set; }   // while it runs (Status "Running"): the agent runs that have started and not ended - after a crash they are "Interrupted"
    public string? CountsFor { get; set; }        // the execution whose budget the runs of THIS record count for (the Project Manager's manual planning counts for the task execution of its board)

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public string ToJson() => JsonSerializer.Serialize(this, WriteOptions);

    public static ExecutionRecord Parse(string json)
    {
        try
        {
            var record = JsonSerializer.Deserialize<ExecutionRecord>(json, ReadOptions) ?? throw new InvalidDataException("The file is empty.");
            if (record.Version != 1) throw new InvalidDataException($"Unsupported history version {record.Version}.");
            if (ExecutionStore.ValidateId(record.Id) is not null) throw new InvalidDataException("The execution has an invalid id.");
            record.Steps = (record.Steps ?? []).Where(s => s is not null).ToList();
            record.Running = record.Running?.Where(s => s is not null).Take(100).ToList();
            foreach (var step in record.Running ?? []) step.Tools ??= [];
            if (record.CountsFor is not null && ExecutionStore.ValidateId(record.CountsFor) is not null) record.CountsFor = null;
            foreach (var step in record.Steps)
            {
                step.Tools ??= [];
                // a file is untrusted input: damaged activity entries are dropped, and no more than the usual number is read
                step.Activity = step.Activity?.Where(a => a is not null).Take(ActivityLog.MaxEvents).ToList();
            }
            return record;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The file is not valid JSON: {ex.Message}");
        }
    }
}

// One step of an execution, in the order it finished: an agent run, an IF decision or a Loop iteration.
public sealed class StepRecord
{
    public string Type { get; set; } = "agent"; // agent | if | loop
    public string NodeId { get; set; } = "";
    public string Name { get; set; } = "";
    public int? Iteration { get; set; }          // loop iteration this step ran in (null outside loops)
    public DateTime StartedAt { get; set; }
    public long DurationMs { get; set; }
    public string Status { get; set; } = "Completed"; // Completed | Failed | Cancelled
    public string? Input { get; set; }           // agent: the prompt it was given (requirements + earlier outputs)
    public string? Output { get; set; }          // agent: its final response; loop: "Iteration n/max"
    public string? Decision { get; set; }        // if: "field operator value → True/False"
    public string? Error { get; set; }
    public List<ToolRecord> Tools { get; set; } = [];
    public TokenUsage? Usage { get; set; }       // agent: tokens reported by Codex for this run (null: none reported)
    public RunCost? Cost { get; set; }           // agent: model / effort / speed of the run and its ESTIMATED cost (see CodexPricing)
    public List<ActivityRecord>? Activity { get; set; } // agent: what Codex reported during the run (messages, commands, file changes, tool calls...): observed events only, redacted, at most ActivityLog.MaxEvents (absent in older records)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ActivityDropped { get; set; } // how many of the OLDEST events were not kept because there were more than that
    public int? Attempt { get; set; }            // agent: 2, 3... for a retry of this node (absent: the first attempt)
    public string? SessionId { get; set; }       // agent: the Codex session id reported for this run
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Resumed { get; set; } // agent: this run resumed that session (an earlier iteration's)
    // Task Board runs (see TaskRunner.cs): which task this step worked on and in which role. Absent for the steps of an ordinary workflow run.
    public string? TaskId { get; set; }          // task-N
    public string? TaskPhase { get; set; }       // plan (the Project Manager) | implement | review
    public int? TaskRound { get; set; }          // implement: how many times the reviewer had sent the task back before this run (0 = the first attempt)
}

// Tokens and time of agent steps added together: one agent over all its loop iterations, or the whole workflow.
// Reported = at least one step carried usage from Codex. Nothing is estimated.
// Cost: the sum of the runs that could be priced (Priced) and how many could not (Unpriced, with the first reason); Models = the distinct
// "model, effort, speed" of the runs.
public sealed record UsageSummary(TokenUsage Tokens, long DurationMs, bool Reported, double Credits = 0, double Usd = 0, int Priced = 0, int Unpriced = 0,
                                  string? Reason = null, IReadOnlyList<string>? Models = null)
{
    public static UsageSummary Of(IEnumerable<StepRecord> steps)
    {
        var agents = steps.Where(s => s.Type == "agent").ToList();
        var priced = agents.Where(s => s.Cost?.Credits is not null).ToList();
        return new(agents.Aggregate(TokenUsage.Zero, (sum, s) => sum + (s.Usage ?? TokenUsage.Zero)), agents.Sum(s => s.DurationMs), agents.Any(s => s.Usage is not null),
            priced.Sum(s => s.Cost!.Credits!.Value), priced.Sum(s => s.Cost!.Usd ?? 0), priced.Count, agents.Count - priced.Count,
            agents.Where(s => s.Cost?.Credits is null).Select(s => s.Cost?.Unavailable ?? "no price information").FirstOrDefault(),
            agents.Select(s => s.Cost?.Describe() ?? "Not available").Distinct().ToList());
    }
}

// MCP tool call metadata only (see ToolActivity).
public sealed class ToolRecord
{
    public string Server { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public long? DurationMs { get; set; }
}

// Collects the steps while a workflow runs (branches run concurrently, so every call is thread-safe).
public sealed class ExecutionRecorder
{
    private readonly object gate = new();
    private readonly List<StepRecord> steps = [];
    private readonly List<StepRecord> running = [];  // agent runs that have started and not ended (saved too: after a crash they become "Interrupted")
    private readonly string workflow, requirements;
    private readonly DateTime startedAt;
    private readonly string id;                // one execution = one record: a retry, a continuation or a restart updates the same one
    private DateTime attemptStart = DateTime.UtcNow;
    private long runningMs, closedMs;         // time spent running in earlier attempts / up to the last Finish
    private bool inRun;                       // between a Begin... and Finish: only then is the record saved as "Running" (a run of the tasks calls BeginAnotherRun first)
    public int RetryCount { get; private set; }
    public int ContinueCount { get; private set; }
    public string Id => id;

    // Called with the record as it is now (status "Running") after every change: the execution is on disk while it runs, so that a restart of the
    // application finds its steps, usage, budget and the runs that were interrupted. Exceptions of the callback are ignored (history never stops a run).
    public Action<ExecutionRecord>? AutoSave { get; set; }

    public ExecutionRecorder(string workflow, string requirements)
    {
        (this.workflow, this.requirements, startedAt) = (workflow, requirements, DateTime.UtcNow);
        id = ExecutionStore.NewId(startedAt);
    }

    // ---- Usage Budget (see UsageBudget.cs) ----
    // Steps that count for the budget of this execution without being listed in its record: the Project Manager's planning, which has a record of its own.
    private readonly List<StepRecord> budgetExtra = [];
    private bool budgetNoted;
    private double? budgetInitial, budgetCurrent;
    private int budgetChanges, budgetPauses;
    private string? budgetReason;

    public double? BudgetCredits { get { lock (gate) return budgetCurrent; } }

    // The runs of another record that count for this execution's budget (the manual planning). They are NOT saved in this record: after a restart they are
    // found again through that record's CountsFor, so they can never be counted twice.
    public void AddBudgetOnly(StepRecord step) { lock (gate) budgetExtra.Add(step); }

    // This record's runs count for the budget of another execution (see CountsFor).
    public string? CountsFor { get; set; }

    // Every step that counts for the budget (a copy).
    public List<StepRecord> BudgetSteps() { lock (gate) return [.. steps, .. budgetExtra]; }

    // The budget now in force (null = none). Called when a run starts and whenever the user changes it: the first value is the initial one.
    public void NoteBudget(double? credits)
    {
        lock (gate)
        {
            if (!budgetNoted) (budgetNoted, budgetInitial, budgetCurrent) = (true, credits, credits);
            else if (budgetCurrent != credits) (budgetCurrent, budgetChanges) = (credits, budgetChanges + 1);
        }
        Checkpoint();
    }

    // The execution paused itself because of the budget.
    public void NoteBudgetPause(string reason) { lock (gate) (budgetPauses, budgetReason) = (budgetPauses + 1, reason); Checkpoint(); }

    private BudgetRecord BudgetOf()   // (called with the lock held)
    {
        var snap = UsageBudget.Compute(budgetCurrent, [.. steps, .. budgetExtra]);
        return new BudgetRecord { Credits = budgetCurrent, InitialCredits = budgetInitial, Changes = budgetChanges, ConsumedCredits = snap.Consumed, Usd = snap.Usd,
            State = snap.State.ToString(), Paused = budgetPauses, LastReason = ExecutionStore.Clean(budgetReason) };
    }

    // The user retries failed agents of this execution: more steps (attempt 2, 3...) are added to the same record.
    public void BeginRetry()
    {
        lock (gate)
        {
            RetryCount++;
            (runningMs, attemptStart, inRun) = (closedMs, DateTime.UtcNow, true);
        }
    }

    // The user runs the tasks of the Task Board again in the same execution (after a stop, a failure, a fix or a restart): more steps are added to the same record.
    public void BeginAnotherRun()
    {
        lock (gate) (runningMs, attemptStart, inRun) = (closedMs, DateTime.UtcNow, true);
    }

    // The user continues the loop of this execution after it ran out of iterations: more steps are added to the same record.
    public void BeginContinue()
    {
        lock (gate)
        {
            ContinueCount++;
            (runningMs, attemptStart, inRun) = (closedMs, DateTime.UtcNow, true);
        }
    }

    // The steps so far (a copy).
    public List<StepRecord> Snapshot() { lock (gate) return [.. steps]; }

    // An agent run has started: it is on disk as "running" until its step is added (call the returned action right before that). After a crash it is restored
    // as an "Interrupted" run whose usage is unknown.
    public Action MarkRunning(StepRecord started)
    {
        started.Status = "Running";
        started.Input = ExecutionStore.Clean(started.Input);
        lock (gate) running.Add(started);
        Checkpoint();
        return () => { lock (gate) running.Remove(started); };
    }

    public void Add(StepRecord step)
    {
        step.Input = ExecutionStore.Clean(step.Input);
        step.Output = ExecutionStore.Clean(step.Output);
        step.Decision = ExecutionStore.Clean(step.Decision);
        step.Error = ExecutionStore.Clean(step.Error);
        if (step.Activity is not null) // cleaned again here: nothing reaches the history that the redaction would have caught
            foreach (var a in step.Activity.Where(a => a is not null))
                (a.Text, a.Detail) = (ActivityText.Clean(a.Text) , a.Detail is null ? null : ActivityText.Clean(a.Detail, ActivityText.MaxDetail));
        lock (gate) steps.Add(step);
        Checkpoint();
    }

    // Saves the record as it is now, while the execution runs (AutoSave). force: also between runs (after a restore).
    public void Checkpoint(bool force = false)
    {
        if (AutoSave is not { } save) return;
        ExecutionRecord record;
        lock (gate)
        {
            if (!inRun && !force) return;   // a finished execution is saved by Finish, never turned back into "Running"
            record = Build(null, false, inProgress: true);
        }
        try { save(record); } catch { /* the history never stops a run */ }
    }

    // The finished record. It is Failed when a step failed or the run itself threw (error).
    public ExecutionRecord Finish(string? error = null, bool cancelled = false)
    {
        lock (gate)
        {
            inRun = false;
            return Build(error, cancelled, inProgress: false);
        }
    }

    private ExecutionRecord Build(string? error, bool cancelled, bool inProgress)   // (called with the lock held)
    {
        // A failed step is settled when a LATER attempt of the same node (and iteration) completed. Only unsettled failures count.
        // The "maximum iterations reached" failure of the Loop is settled when the user continued the loop (a later Loop step exists).
        static int Att(StepRecord s) => s.Attempt ?? 1;
        var open = steps.Where((s, i) => s.Status == "Failed" &&
            !steps.Any(t => t.NodeId == s.NodeId && t.Iteration == s.Iteration && Att(t) > Att(s) && t.Status == "Completed") &&
            !(s.TaskId is not null && steps.Skip(i + 1).Any(t => t.TaskId == s.TaskId && t.TaskPhase == s.TaskPhase && t.Status == "Completed")) && // a task step is settled by a later completed step of the same task and role
            !(s.Type == "loop" && steps.Skip(i + 1).Any(t => t.Type == "loop"))).ToList();
        var failure = open.LastOrDefault()?.Error;
        var now = DateTime.UtcNow;
        var duration = runningMs + (long)(now - attemptStart).TotalMilliseconds;
        if (!inProgress) closedMs = duration;
        return new ExecutionRecord
        {
            Id = id,
            Workflow = workflow,
            Requirements = ExecutionStore.Clean(requirements) ?? "",
            StartedAt = startedAt,
            EndedAt = now,
            DurationMs = duration,
            RetryCount = RetryCount,
            ContinueCount = ContinueCount,
            RetryUsage = RetryCount > 0 && UsageSummary.Of(steps.Where(s => s.Attempt > 1)) is { Reported: true } retryUsage ? retryUsage.Tokens : null,
            Status = inProgress ? "Running" : error is not null || open.Count > 0 ? "Failed" : cancelled ? "Cancelled" : "Completed",
            Error = inProgress ? null : ExecutionStore.Clean(error ?? failure ?? (cancelled ? "Cancelled by user." : null)),
            Steps = [.. steps],
            Running = inProgress && running.Count > 0 ? [.. running] : null,
            CountsFor = CountsFor,
            Usage = UsageSummary.Of(steps) is { Reported: true } usage ? usage.Tokens : null,
            Cost = UsageSummary.Of(steps) is { Priced: > 0 } cost ? new TotalCost(cost.Credits, cost.Usd, cost.Priced, cost.Unpriced, CodexPricing.Note) : null,
            Budget = budgetInitial is null && budgetCurrent is null ? null : BudgetOf(),
        };
    }

    // The execution of a saved record, to go on with after the application was restarted: the same id (the same history record), its steps, usage, budget
    // (the limit and what it counted), counters and running time. Agent runs that were running when the application stopped become "Interrupted" steps:
    // their usage is unknown (never counted as zero). They are returned so that the caller can account for them once.
    public static (ExecutionRecorder Recorder, IReadOnlyList<StepRecord> Interrupted) Restore(ExecutionRecord r)
    {
        var rec = new ExecutionRecorder(r.Workflow, r.Requirements, r.StartedAt, r.Id);
        var interrupted = (r.Running ?? []).Where(s => s is not null).Select(s =>
        {
            s.Status = "Interrupted";
            s.Error = "The application was closed while this agent was running: what it did and used is unknown.";
            s.DurationMs = Math.Max(0, (long)(r.EndedAt - s.StartedAt).TotalMilliseconds);
            s.Usage = null; s.Cost = new RunCost(s.Cost?.Model, s.Cost?.Effort, s.Cost?.Speed, null, null, "the run was interrupted: its usage is unknown");
            return s;
        }).ToList();
        lock (rec.gate)
        {
            rec.steps.AddRange(r.Steps);
            rec.steps.AddRange(interrupted);
            (rec.RetryCount, rec.ContinueCount) = (r.RetryCount, r.ContinueCount);
            rec.closedMs = rec.runningMs = Math.Max(0, r.DurationMs ?? 0);
            (rec.attemptStart, rec.inRun) = (DateTime.UtcNow, false);
            if (r.Budget is { } b)
            {
                (rec.budgetNoted, rec.budgetInitial, rec.budgetCurrent, rec.budgetChanges, rec.budgetPauses, rec.budgetReason) = (true, b.InitialCredits, b.Credits, b.Changes, b.Paused, b.LastReason);
            }
        }
        return (rec, interrupted);
    }

    // An execution that has an id already (a board points to it) but no record yet: only the manual planning has counted for it so far.
    public static ExecutionRecorder Planned(string workflow, string requirements, string id) => new(workflow, requirements, DateTime.UtcNow, id);

    // The records whose runs count for the budget of execution <id>, newest first (the manual planning of its board).
    public static List<ExecutionRecord> CountingFor(string id) => ExecutionStore.RecordsCountingFor(id);

    private ExecutionRecorder(string workflow, string requirements, DateTime startedAt, string id) =>
        (this.workflow, this.requirements, this.startedAt, this.id) = (workflow, requirements, startedAt, id);
}

public record ExecutionInfo(string Id, string Workflow, string Requirements, DateTime StartedAt, DateTime EndedAt, string Status, long? DurationMs = null);

// The execution history: *.json files in one local folder (no database).
public static partial class ExecutionStore
{
    // Folder of the history. AIORCHESTRATOR_HISTORY overrides it (used by the tests).
    public static string Directory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_HISTORY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "history"));

    private const long MaxFileBytes = 20_000_000;
    private const int MaxText = 200_000;   // longer texts are cut (a response is normally far smaller)
    public const int ListLimit = 100;      // newest executions shown

    private static readonly Regex IdPattern = new(@"\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}\z");

    public static string NewId(DateTime utc) =>
        $"{utc:yyyyMMdd'T'HHmmss'Z'}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}";

    public static string? ValidateId(string? id) => id is not null && IdPattern.IsMatch(id) ? null : "Invalid execution id.";

    // Credentials must never reach the history: the values of the API-key variables and anything shaped like a key or
    // bearer token are replaced, and very long texts are cut.
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        foreach (var name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY" })
            if (Environment.GetEnvironmentVariable(name) is { Length: >= 8 } secret) text = text.Replace(secret, "[redacted]");
        text = Secrets().Replace(text, "[redacted]");
        return text.Length <= MaxText ? text : text[..MaxText] + "\n… (cut: too long to store)";
    }

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_\-]{16,}|\b[Bb]earer\s+[A-Za-z0-9._~+/=\-]{16,}")]
    private static partial Regex Secrets();

    private static string PathOf(string id)
    {
        if (ValidateId(id) is { } error) throw new ArgumentException(error);
        var path = Path.GetFullPath(Path.Combine(Directory, id + ".json"));
        if (Path.GetDirectoryName(path) != Directory) throw new ArgumentException("Invalid execution id."); // never leave the folder
        return path;
    }

    private static readonly object saveGate = new();

    public static void Save(ExecutionRecord record)
    {
        lock (saveGate) SaveLocked(record);   // an execution is saved while it runs, possibly from several agents' threads
    }

    private static void SaveLocked(ExecutionRecord record)
    {
        var path = PathOf(record.Id);
        System.IO.Directory.CreateDirectory(Directory);
        AtomicFile.WriteAllText(path, record.ToJson()); // replaced in one step: a failed save never leaves half a file
    }

    // The agent runs of the records that count for the budget of execution <id> (the manual planning of its board). Unreadable files are skipped.
    public static List<ExecutionRecord> RecordsCountingFor(string id)
    {
        if (ValidateId(id) is not null || !System.IO.Directory.Exists(Directory)) return [];
        var marker = $"\"countsFor\": \"{id}\"";
        var records = new List<ExecutionRecord>();
        foreach (var file in new DirectoryInfo(Directory).EnumerateFiles("*.json").Where(f => f.Length <= MaxFileBytes))
        {
            try
            {
                var text = File.ReadAllText(file.FullName, Encoding.UTF8);
                if (!text.Contains(marker)) continue;
                var record = ExecutionRecord.Parse(text);
                if (record.CountsFor == id) records.Add(record);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }
        return records;
    }

    // The newest executions first (ids start with the start time). Unreadable files are skipped.
    public static IReadOnlyList<ExecutionInfo> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<ExecutionInfo>();
        foreach (var file in new DirectoryInfo(Directory).EnumerateFiles("*.json")
                     .Where(f => ValidateId(Path.GetFileNameWithoutExtension(f.Name)) is null)
                     .OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(ListLimit))
        {
            try
            {
                var r = Load(Path.GetFileNameWithoutExtension(file.Name));
                list.Add(new ExecutionInfo(r.Id, r.Workflow, r.Requirements, r.StartedAt, r.EndedAt, r.Status, r.DurationMs));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
            }
        }
        return list;
    }

    public static ExecutionRecord Load(string id)
    {
        var path = PathOf(id);
        if (!File.Exists(path)) throw new FileNotFoundException($"Execution '{id}' does not exist.");
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("The history file is too large.");
        var record = ExecutionRecord.Parse(File.ReadAllText(path, Encoding.UTF8));
        if (record.Id != id) throw new InvalidDataException("The file does not match its execution id.");
        return record;
    }
}
