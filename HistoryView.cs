using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// How the Execution History is SHOWN (the record on disk is never changed, and nothing here asks an agent anything): what each stored step is, whether the work was approved (which is not the same as
// "the agent's run finished"), the task's title, the project iteration, the latest Final Review with its findings, and filtering / search.
public enum StepKind { Architecture, Planning, Implementation, Correction, TaskReview, FinalReview, Integration, Agent, Condition, Loop }

// Approved / Rejected are a Reviewer's decision. Done is only "the work finished": nobody has judged it in that step.
public enum StepOutcome { Approved, Rejected, Done, Blocked, BadFormat, NoDecision, Failed, Cancelled, Interrupted }

// One problem of a review: what it is about (R2, AC1, T1, "" = general), the same in words, what is wrong, and the file when the Reviewer named one.
public sealed record HistoryFinding(string Ref, string Title, string Problem, string? File = null);

public sealed record HistoryFilter(string Agent = "", string Task = "", string Iteration = "", string Kind = "", string Outcome = "", string Search = "")
{
    public bool IsEmpty => this == new HistoryFilter();
}

public sealed record HistoryIterationGroup(int? Iteration, IReadOnlyList<HistoryEntry> Entries);
public sealed record HistoryDay(DateTime Date, IReadOnlyList<HistoryIterationGroup> Groups);

public sealed class HistoryEntry
{
    public required int Number { get; init; }              // 1-based position in the stored record (the order the steps finished)
    public required StepRecord Step { get; init; }
    public required StepKind Kind { get; init; }
    public required StepOutcome Outcome { get; init; }
    public bool Overruled { get; init; }                   // the Reviewer approved, and the app did not accept it
    public string? TaskTitle { get; init; }
    public int? Iteration { get; init; }
    public string Summary { get; init; } = "";             // plain words, shown before anything technical
    public IReadOnlyList<HistoryFinding> Findings { get; init; } = [];
    public string Feedback { get; init; } = "";
    public string ReportText => HistoryView.ReportOf(this); // what "Copy report" copies

    public DateTime StartedAt => Step.StartedAt;
    public DateTime EndedAt => Step.StartedAt > DateTime.MaxValue.AddDays(-400) ? Step.StartedAt : Step.StartedAt.AddMilliseconds(Math.Clamp(Step.DurationMs, 0, 31_000_000_000));

    public string Title => Kind switch
    {
        StepKind.Architecture => "Project architecture",
        StepKind.Planning => "Task planning",
        StepKind.FinalReview => "Whole project",
        StepKind.Implementation or StepKind.Correction or StepKind.TaskReview or StepKind.Integration => TaskTitle ?? Step.Name,
        _ => Step.Name,
    };
    public string KindLabel => LabelOf(Kind);
    public string Icon => IconOf(Kind);

    public string OutcomeLabel => Outcome switch
    {
        StepOutcome.Approved => "Approved",
        StepOutcome.Rejected => Overruled ? "Approval not accepted" : Kind == StepKind.FinalReview ? "Problems found" : "Changes requested",
        StepOutcome.Done => "Finished",
        StepOutcome.Blocked => "Blocked",
        StepOutcome.BadFormat => "Answer not accepted",
        StepOutcome.NoDecision => "No decision",
        _ => Outcome.ToString(),
    };
    public string OutcomeIcon => Outcome switch
    {
        StepOutcome.Approved => "✓", StepOutcome.Rejected or StepOutcome.Failed => "✗", StepOutcome.Done => "●",
        StepOutcome.Blocked => "⛔", StepOutcome.Cancelled => "■", StepOutcome.Interrupted => "‖", _ => "⚠",
    };
    // one colour per meaning, everywhere: green = approved, red = rejected or failed, amber = needs a look, blue = finished (not judged)
    public string Tone => Outcome switch { StepOutcome.Approved => "good", StepOutcome.Rejected or StepOutcome.Failed => "bad", StepOutcome.Done => "info", _ => "warn" };

    public static string LabelOf(StepKind kind) => kind switch { StepKind.TaskReview => "Task Review", StepKind.FinalReview => "Final Review", _ => kind.ToString() };
    public static string IconOf(StepKind kind) => kind switch
    {
        StepKind.Architecture => "📐", StepKind.Planning => "🗂", StepKind.Implementation => "🛠", StepKind.Correction => "🔧", StepKind.TaskReview => "🔍",
        StepKind.FinalReview => "🏁", StepKind.Integration => "🔀", StepKind.Condition => "❓", StepKind.Loop => "🔁", _ => "🤖",
    };
    public static string FilterLabelOf(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Rejected => "Rejected / problems found", StepOutcome.Done => "Finished (not a verdict)", StepOutcome.BadFormat => "Answer not accepted", StepOutcome.NoDecision => "No decision", _ => outcome.ToString(),
    };

    internal bool Contains(string text)
    {
        bool In(string? s) => s?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        return In(Title) || In(TaskTitle) || In(Step.TaskId) || In(Step.Name) || In(KindLabel) || In(OutcomeLabel) || In(Summary) || In(Feedback) || In(Step.Input) || In(Step.Output)
            || In(Step.Decision) || In(Step.Error) || Findings.Any(f => In(f.Ref) || In(f.Title) || In(f.Problem) || In(f.File));
    }
}

public sealed class HistoryView
{
    public IReadOnlyList<HistoryEntry> Entries { get; private init; } = [];      // newest first
    public bool IsProject { get; private init; }
    public IReadOnlyList<IterationRow> Iterations { get; private init; } = [];
    public HistoryEntry? LatestFinalReview { get; private init; }                // the newest that decided something; otherwise the newest attempt
    public bool LaterFinalAttempt { get; private init; }                         // a newer Final Review ran and did not decide
    public int StepsAfterFinalReview { get; private init; }                      // other work that ran after it: the report may be out of date

    public IEnumerable<HistoryEntry> Filter(HistoryFilter f) => Entries.Where(e =>
        (f.Agent.Length == 0 || e.Step.Name == f.Agent)
        && (f.Task.Length == 0 || e.Step.TaskId == f.Task)
        && (f.Iteration.Length == 0 || e.Iteration?.ToString() == f.Iteration)
        && (f.Kind.Length == 0 || e.Kind.ToString() == f.Kind)
        && (f.Outcome.Length == 0 || e.Outcome.ToString() == f.Outcome)
        && (f.Search.Trim().Length == 0 || e.Contains(f.Search.Trim())));

    // times as a person reads them (a record of an older version may have none)
    public static string Time(DateTime utc) => utc.Year < 2000 ? "—" : utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 1 ? $"{Math.Max(0, t.TotalMilliseconds):0} ms"
        : t.TotalSeconds < 60 ? $"{t.TotalSeconds:0.0} s"
        : t.TotalMinutes < 60 ? $"{t.Minutes} min {t.Seconds} s"
        : $"{(int)t.TotalHours} h {t.Minutes} min";
    public static string DayLabel(DateTime day, DateTime today) => day.Year < 2000 ? "Date not recorded"
        : (day.Date == today.Date ? "Today · " : day.Date == today.Date.AddDays(-1) ? "Yesterday · " : "") + day.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    // by day, and inside a day by iteration; the order is the one they finished in, reversed unless oldest first is asked for
    public static IReadOnlyList<HistoryDay> Group(IEnumerable<HistoryEntry> entries, bool oldestFirst)
    {
        var ordered = oldestFirst ? entries.OrderBy(e => e.Number) : entries.OrderByDescending(e => e.Number);
        var days = new List<(DateTime Date, List<(int? Iteration, List<HistoryEntry> Entries)> Groups)>();
        foreach (var e in ordered)
        {
            var date = e.EndedAt.ToLocalTime().Date;
            if (days.Count == 0 || days[^1].Date != date) days.Add((date, []));
            var groups = days[^1].Groups;
            if (groups.Count == 0 || groups[^1].Iteration != e.Iteration) groups.Add((e.Iteration, []));
            groups[^1].Entries.Add(e);
        }
        return [.. days.Select(d => new HistoryDay(d.Date, [.. d.Groups.Select(g => new HistoryIterationGroup(g.Iteration, g.Entries))]))];
    }

    public static HistoryView Build(ExecutionRecord record, TaskBoard? board = null)
    {
        var steps = record.Steps;
        var isProject = steps.Any(s => s.TaskPhase is not null);
        // a board is used only for the execution it ran: the task ids of another one name other work
        if (board is not null && board.Project.ExecutionId != record.Id && board.ExecutionId != record.Id && (record.CountsFor is null || board.ExecutionId != record.CountsFor)) board = null;
        var changes = board?.Project.Changes ?? [];
        var corrective = changes.SelectMany(c => c.Corrective).ToHashSet();
        var active = changes.Where(c => c.Status is ChangeStatus.Fixing or ChangeStatus.Verified or ChangeStatus.Accepted).ToList();
        // an iteration begins when its work began (not when it was reported): a Final Review before that still belongs to the earlier one
        var starts = active.Select(c => steps.Where(s => s.TaskId is { } t && (c.Corrective.Contains(t) || c.Rechecks.Contains(t))).Select(s => s.StartedAt).DefaultIfEmpty(c.ReportedAt).Min()).ToList();
        int? IterationOf(StepRecord s)
        {
            if (board is null || !isProject) return null;
            if (s.TaskId is { } t && active.FindIndex(c => c.Corrective.Contains(t) || c.Rechecks.Contains(t)) is >= 0 and var own) return own + 2;
            return starts.FindLastIndex(start => start <= s.StartedAt) + 2 is > 1 and var n ? n : 1;
        }

        var titles = Titles(steps, board);
        var entries = new List<HistoryEntry>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            var kind = KindOf(s, corrective);
            var json = Json(s.Output);
            var outcome = OutcomeOf(s, kind, json);
            var overruled = kind == StepKind.TaskReview && outcome == StepOutcome.Approved && s.TaskId is not null
                && steps.Skip(i + 1).FirstOrDefault(x => x.TaskId == s.TaskId && x.TaskPhase == "implement")?.Input?.Contains("approval was not accepted", StringComparison.OrdinalIgnoreCase) == true;
            if (overruled) outcome = StepOutcome.Rejected;
            var findings = kind is StepKind.TaskReview or StepKind.FinalReview ? Findings(s, kind, json, steps, record.Requirements) : [];
            var feedback = kind is StepKind.TaskReview or StepKind.FinalReview ? Text(json, "feedback") is { Length: > 0 } f ? f : Text(json, "notes") : "";
            var title = s.TaskId is null ? null : titles.GetValueOrDefault(s.TaskId) ?? "Task " + s.TaskId.Replace("task-", "");
            if (s.TaskId is not null && Title(s.Input, s.TaskId) is { } atThatTime) title = atThatTime;
            entries.Add(new HistoryEntry
            {
                Number = i + 1, Step = s, Kind = kind, Outcome = outcome, Overruled = overruled, TaskTitle = title is null ? null : Readable(title), Iteration = IterationOf(s),
                Summary = SummaryOf(s, kind, outcome, overruled, findings, feedback, json), Findings = findings, Feedback = feedback,
            });
        }
        entries.Reverse();

        var finals = entries.Where(e => e.Kind == StepKind.FinalReview).ToList();
        var latest = finals.FirstOrDefault(e => e.Outcome is StepOutcome.Approved or StepOutcome.Rejected) ?? finals.FirstOrDefault();
        return new HistoryView
        {
            Entries = entries, IsProject = isProject,
            Iterations = board is null || !isProject ? [] : DashboardModel.IterationRows(board.Project, changes),
            LatestFinalReview = latest,
            LaterFinalAttempt = latest is not null && finals[0] != latest,
            StepsAfterFinalReview = latest is null ? 0 : entries.Count(e => e.Number > latest.Number && e.Kind != StepKind.FinalReview),
        };
    }

    // a re-check's title repeats the id of the task it checks ("Re-check CH3: task-9 ..."): left out, the words say it
    private static string Readable(string title) => Regex.Replace(title, @"^(Re-check CH\d+: )task-\d+ ", "$1");

    private static StepKind KindOf(StepRecord s, HashSet<string> corrective) => s.TaskPhase switch
    {
        "architect" => StepKind.Architecture,
        "plan" => StepKind.Planning,
        "implement" => s.TaskRound > 0 || s.TaskId is { } t && corrective.Contains(t) ? StepKind.Correction : StepKind.Implementation,
        "review" => StepKind.TaskReview,
        "final-review" => StepKind.FinalReview,
        "integrate" or "approve" => StepKind.Integration,
        _ => s.Type switch { "if" => StepKind.Condition, "loop" => StepKind.Loop, "integration" => StepKind.Integration, _ => StepKind.Agent },
    };

    private static StepOutcome OutcomeOf(StepRecord s, StepKind kind, JsonElement? json)
    {
        if (s.Status == "Cancelled") return StepOutcome.Cancelled;
        if (s.Status == "Interrupted") return StepOutcome.Interrupted;
        // the agent answered and the answer was refused: not the same as a run that broke
        if (s.Status == "Failed") return s.TaskPhase is not null && !string.IsNullOrWhiteSpace(s.Output) ? StepOutcome.BadFormat : StepOutcome.Failed;
        if (kind is StepKind.TaskReview or StepKind.FinalReview)
        {
            var decision = (s.Decision ?? "").Replace(" (format corrected)", "");
            if (decision.EndsWith("no valid decision", StringComparison.Ordinal)) return StepOutcome.NoDecision;
            if (kind == StepKind.TaskReview && decision.EndsWith(" approved", StringComparison.Ordinal) || decision == "final review: approved") return StepOutcome.Approved;
            if (kind == StepKind.TaskReview && decision.EndsWith(" sent back", StringComparison.Ordinal) || kind == StepKind.FinalReview && decision.StartsWith("final review:", StringComparison.Ordinal)) return StepOutcome.Rejected;
            return json is { } j && j.TryGetProperty("approved", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? a.GetBoolean() ? StepOutcome.Approved : StepOutcome.Rejected : StepOutcome.NoDecision;
        }
        if (kind is StepKind.Implementation or StepKind.Correction && Text(json, "status") == "blocked") return StepOutcome.Blocked;
        return StepOutcome.Done;
    }

    private static string SummaryOf(StepRecord s, StepKind kind, StepOutcome outcome, bool overruled, IReadOnlyList<HistoryFinding> findings, string feedback, JsonElement? json)
    {
        var problems = findings.Count > 0 ? $"{findings.Count} problem{(findings.Count == 1 ? "" : "s")}" : feedback.Length > 0 ? Short(feedback) : "see the report";
        var reported = Text(json, "summary");
        return outcome switch
        {
            StepOutcome.Cancelled => "Stopped by the user before it finished.",
            StepOutcome.Interrupted => "The application was closed while this was running.",
            StepOutcome.Failed => "The run failed: " + Short(FirstLine(s.Error ?? "no reason was recorded")),
            StepOutcome.BadFormat => "The agent answered, but not in the required form, so the answer was not used. " + Short(FirstLine(s.Error ?? "")),
            StepOutcome.NoDecision => "The reviewer gave no readable decision.",
            StepOutcome.Blocked => "The developer could not finish: " + Short(reported.Length > 0 ? reported : "see the report"),
            StepOutcome.Approved => kind == StepKind.FinalReview ? "The whole project was reviewed and approved." : "The reviewer approved this task.",
            StepOutcome.Rejected => overruled ? "The reviewer approved, but the app did not accept the approval and sent the task back."
                : kind == StepKind.FinalReview ? $"The Final Review found {problems}." : $"The reviewer asked for changes: {problems}.",
            _ => kind switch
            {
                StepKind.Implementation or StepKind.Correction => reported.Length > 0 ? Short(reported) : "The developer finished the work.",
                StepKind.Architecture => reported.Length > 0 ? Short(reported) : "The architecture was proposed.",
                StepKind.Planning or StepKind.Integration or StepKind.Condition => Short(s.Decision ?? "Finished."),
                StepKind.Loop => Short(s.Output ?? "Finished."),
                _ => reported.Length > 0 ? Short(reported) : string.IsNullOrWhiteSpace(s.Output) ? "Finished." : Short(FirstLine(s.Output)),
            },
        };
    }

    private static List<HistoryFinding> Findings(StepRecord s, StepKind kind, JsonElement? json, List<StepRecord> steps, string requirements)
    {
        if (json is not { } root) return [];
        // the ids in words: from what this reviewer was given, then (a task) from the task's other runs, then the execution's requirements
        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        void Learn(string? text) { foreach (Match m in Marked.Matches(text ?? "")) words.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim()); }
        Learn(s.Input);
        if (s.TaskId is not null) foreach (var other in steps.Where(x => x.TaskId == s.TaskId)) Learn(other.Input);
        else Learn(requirements);
        string Words(string id) => id.Length == 0 ? "General" : words.GetValueOrDefault(id) ?? id;

        var list = new List<HistoryFinding>();
        var about = kind == StepKind.FinalReview ? "requirement" : "criterion";
        foreach (var p in Items(root, "problems"))
        {
            var id = Text(p, about);
            var problem = Text(p, "problem");
            var title = kind == StepKind.FinalReview && Text(p, "title") is { Length: > 0 } own ? own : Words(id);   // (a final review finding names itself)
            if (problem.Length > 0) list.Add(new(id, title, problem, Text(p, "file") is { Length: > 0 } file ? file : null));
        }
        if (kind == StepKind.TaskReview)
        {
            foreach (var c in Items(root, "criteria").Where(c => c.TryGetProperty("met", out var m) && m.ValueKind == JsonValueKind.False))
                if (list.All(f => f.Ref != Text(c, "id"))) list.Add(new(Text(c, "id"), Words(Text(c, "id")), Text(c, "details") is { Length: > 0 } d ? d : "Not met."));
            foreach (var t in Items(root, "tests").Where(t => Text(t, "result") == "failed"))
                list.Add(new(Text(t, "id"), Words(Text(t, "id")), Text(t, "details") is { Length: > 0 } d ? d : "The test failed."));
        }
        return list;
    }

    internal static string ReportOf(HistoryEntry e)
    {
        var sb = new StringBuilder();
        sb.Append(e.KindLabel).Append(": ").Append(e.Title).Append('\n');
        sb.Append(e.EndedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")).Append(" · ").Append(e.Step.Name).Append('\n');
        sb.Append("Result: ").Append(e.OutcomeLabel).Append("\n\n").Append(e.Summary).Append('\n');
        var n = 0;
        foreach (var f in e.Findings)
        {
            sb.Append('\n').Append(++n).Append(". ").Append(f.Ref.Length > 0 ? $"[{f.Ref}] " : "").Append(f.Title).Append("\n   ").Append(f.Problem).Append('\n');
            if (f.File is not null) sb.Append("   File: ").Append(f.File).Append('\n');
        }
        if (e.Feedback.Length > 0) sb.Append("\nFeedback:\n").Append(e.Feedback).Append('\n');
        if (e.Kind is not (StepKind.TaskReview or StepKind.FinalReview) || e.Outcome is not (StepOutcome.Approved or StepOutcome.Rejected))
        {
            var full = e.Kind is StepKind.Implementation or StepKind.Correction && e.Step.Output is { } o && Contracts.ParseDeveloper(o).Value is { } report ? Contracts.Render(report) : e.Step.Output ?? e.Step.Error;
            if (!string.IsNullOrWhiteSpace(full)) sb.Append('\n').Append(full).Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    // The task's title: as an agent was given it ("Task task-3: <title>"), else the board's (a cancelled task included).
    private static Dictionary<string, string> Titles(List<StepRecord> steps, TaskBoard? board)
    {
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in steps)
            if (s.TaskId is { } id && Title(s.Input, id) is { } t) titles[id] = t;
        foreach (var t in board?.Tasks ?? []) titles.TryAdd(t.Id, t.Title);
        foreach (var c in board?.Project.CancelledTasks ?? []) titles.TryAdd(c.Task.Id, c.Task.Title);
        return titles;
    }

    private static string? Title(string? input, string taskId)
    {
        if (input is null) return null;
        var m = Regex.Match(input, @"^Task " + Regex.Escape(taskId) + @": (.+?)\r?$", RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static readonly Regex Marked = new(@"\[(R\d+|AC\d+|T\d+)\][ \t]*([^\r\n]+)", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    // the JSON object inside an agent's answer, read leniently: an old, cut or damaged answer simply has none
    private static JsonElement? Json(string? text)
    {
        if (text is null) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)], new JsonDocumentOptions { MaxDepth = 16 });
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }
    private static string Text(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Take(200) : [];

    private static string FirstLine(string text) { var t = text.Trim(); var n = t.IndexOf('\n'); return n < 0 ? t : t[..n].TrimEnd(); }
    private static string Short(string text) { var t = text.ReplaceLineEndings(" ").Trim(); return t.Length <= 240 ? t : t[..240] + "…"; }
}
