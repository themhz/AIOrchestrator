// Agent contracts (Part 2, Phase 2): in a project, every answer of the Architect, the Project Manager, the Developer and the Reviewer is
// ONE JSON object of a fixed, versioned shape (v1), validated here - deterministically, in C# - before anything uses it. A malformed or
// self-contradicting answer never reaches the next agent.
//
//  - The schemas are strict (every property required, nothing else allowed) and are given to Codex with --output-schema (SchemaFiles.cs).
//    Without that enforcement the prompt carries the compact template (Instructions) and the validation here is exactly as strict.
//  - Length limits are in the schema (maxLength, maxItems), are told in the prompt, and are checked here. Nothing is ever cut: a text that is too
//    long is a mismatch, and when it is the only one, just that field is recovered (FieldRecovery.cs).
//  - Every text is redacted with the app's credential rules; IDs must exist (R, C in the blueprint; AC, T on the task); paths must be
//    relative and stay inside the project.
//  - A review is checked against the task: an approval must report every acceptance criterion met and every required test passed, list
//    no problem, and not be contradicted by what the app OBSERVED (a matching command that failed in the round). What an agent reports is
//    never evidence: only an exit code Codex reported is.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

public enum ContractKind { Architect, Plan, Developer, Review, FinalReview, Impact, Fields }

public sealed record ArchitectContract(string Summary, IReadOnlyList<ArchComponent> Components, IReadOnlyList<ArchInterface> Interfaces, IReadOnlyList<ArchDataItem> DataModel,
    IReadOnlyList<ArchDecision> Decisions, IReadOnlyList<ArchConstraint> Constraints, ArchCommands Commands, IReadOnlyList<string> Risks, IReadOnlyList<string> Order);
public sealed record ArchComponent(string Name, string Responsibility, IReadOnlyList<string> Requirements, IReadOnlyList<string> Files);
public sealed record ArchInterface(string Name, IReadOnlyList<string> Between, string Description);
public sealed record ArchDataItem(string Name, string Description);
public sealed record ArchDecision(string Decision, string Reason, IReadOnlyList<string> Requirements);
public sealed record ArchConstraint(string Constraint, string Kind);
public sealed record ArchCommands(string Build, string Test, string Run);

public sealed record DeveloperReport(string Status, string Summary, IReadOnlyList<string> FilesChanged, IReadOnlyList<CommandRun> Commands, IReadOnlyList<string> Decisions,
    IReadOnlyList<string> Limitations, IReadOnlyList<string> OpenIssues, string NotesForNext)
{
    // Why the work cannot go on, by kind (empty in reports written before the field existed): "implementation" stops the task;
    // "orchestrator-verification" is only what the Orchestrator runs after the Developer, which never stops it.
    public IReadOnlyList<DevBlocker> Blockers { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OnlyAwaitsVerification => Blockers.Count > 0 && Blockers.All(b => b.Kind == DevBlocker.Verification);
}
public sealed record DevBlocker(string Kind, string Detail)
{
    public const string Implementation = "implementation", Verification = "orchestrator-verification";
}
public sealed record CommandRun(string Command, string Outcome, string Note);

public sealed record ReviewReport(bool Approved, IReadOnlyList<CriterionResult> Criteria, IReadOnlyList<TestResult> Tests, IReadOnlyList<ReviewProblem> Problems, string Feedback);
public sealed record CriterionResult(string Id, bool Met, string Details);
public sealed record TestResult(string Id, string Result, string Details);
public sealed record ReviewProblem(string Criterion, string File, string Problem);

public sealed record FinalReport(bool Approved, IReadOnlyList<RequirementProblem> Problems, string Feedback)
{
    public IReadOnlyList<IssueAssessment> Resolved { get; init; } = [];     // open issues of the registry the reviewer found fixed, with what shows it
}
public sealed record IssueAssessment(string Issue, string Evidence, IReadOnlyList<string> Files);
public sealed record RequirementProblem(string Requirement, string Problem)
{
    // What the finding is (Autonomous Repair). An answer without these reads cautiously: a high application defect, with nothing saying it violates nothing.
    public const string Defect = "defect", Unverified = "unverified", Infrastructure = "infrastructure", Decision = "decision", Architecture = "architecture";
    public static readonly string[] Categories = [Defect, Unverified, Infrastructure, Decision, Architecture];
    public static readonly string[] Severities = ["high", "critical", "medium", "low"];
    public static readonly string[] Violations = ["requirement", "criterion", "security", "data", "none"];
    public string Title { get; init; } = "";
    public string Severity { get; init; } = "high";
    public string Category { get; init; } = Defect;
    public IReadOnlyList<string> Files { get; init; } = [];
    public string Issue { get; init; } = "";          // the registry's id when it is a known issue
    public string Pattern { get; init; } = "";        // the kind of mistake, to look for it elsewhere
    public string Violates { get; init; } = "";       // what it breaks; "" = not stated
}

// A required test of a task (T1, T2, ...): the text the Project Manager gave (a command such as "npm test", or a check).
public sealed class TaskCheck
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
}

// A command Codex REPORTED running (a command_execution event) and its exit code: observed by the app, never claimed by an agent.
public sealed class CommandEvidence
{
    public string Command { get; set; } = "";   // redacted and cut like every activity text
    public int ExitCode { get; set; }
    public string Role { get; set; } = "";      // implement | review
    public int Round { get; set; }              // the task's round (Rounds) when it ran
    public DateTime At { get; set; }
}

public static partial class Contracts
{
    public const int MaxAnswerChars = 200_000;
    public const int MaxName = 300, MaxItem = 1000, MaxLong = 4000, MaxList = 50, MaxTaskList = 10, MaxId = 20;

    // ---- the shapes: one tree per contract, used for the schema, the template and the validation ----------------------------------------

    private abstract record Node;
    private sealed record Str(int Max, params string[] Enum) : Node;
    private sealed record Bool : Node;
    private sealed record Arr(Node Item, int Max) : Node;
    private sealed record Obj(params (string Name, Node Node)[] Props) : Node;
    private sealed record Opt(Node Inner) : Node;   // asked for by the schema, but an answer (or a stored report) without it is still accepted

    private static readonly Node Name = new Str(MaxName), Item = new Str(MaxItem), Long = new Str(MaxLong), Id = new Str(MaxId);
    private static Arr Ids(int max = MaxList) => new(Id, max);
    private static Arr Paths(int max) => new(Name, max);
    private static readonly string[] Outcomes = ["passed", "failed", "not-run"];

    private static readonly Dictionary<ContractKind, Obj> Shapes = new()
    {
        [ContractKind.Architect] = new Obj(
            ("summary", Long),
            ("components", new Arr(new Obj(("name", Name), ("responsibility", new Str(3000)), ("requirements", Ids()), ("files", Paths(MaxList))), MaxList)),
            ("interfaces", new Arr(new Obj(("name", Name), ("between", new Arr(Name, MaxTaskList)), ("description", new Str(3000))), MaxList)),
            ("dataModel", new Arr(new Obj(("name", Name), ("description", new Str(3000))), MaxList)),
            ("decisions", new Arr(new Obj(("decision", new Str(2000)), ("reason", new Str(1500)), ("requirements", Ids())), MaxList)),
            ("constraints", new Arr(new Obj(("constraint", new Str(3000)), ("kind", new Str(20, "security", "technical", "convention"))), MaxList)),
            ("commands", new Obj(("build", Name), ("test", Name), ("run", Name))),
            ("risks", new Arr(Item, MaxList)),
            ("order", new Arr(Item, MaxList))),
        [ContractKind.Plan] = new Obj(
            ("tasks", new Arr(new Obj(
                ("key", new Str(64)), ("title", Name), ("description", new Str(TaskBoard.MaxDescription)),
                ("priority", new Str(20, "Low", "Medium", "High", "Critical")), ("complexity", new Str(20, "simple", "normal", "complex")),
                ("acceptanceCriteria", new Arr(new Str(TaskBoard.MaxCriterion), TaskBoard.MaxCriteria)), ("dependsOn", new Arr(new Str(64), TaskBoard.MaxDependencies)),
                ("agent", new Str(32)), ("requirements", Ids()), ("components", Ids()), ("files", Paths(MaxTaskList)), ("tests", new Arr(Name, MaxTaskList)),
                ("risk", new Str(20, "low", "medium", "high")), ("deliverables", new Arr(Name, MaxTaskList))), ProjectManager.MaxPlanTasks)),
            ("deferred", new Arr(new Obj(("requirement", Id), ("reason", Name)), MaxList))),
        [ContractKind.Developer] = new Obj(
            ("status", new Str(20, "done", "blocked")),
            ("summary", Long),
            ("filesChanged", Paths(MaxList)),
            ("commands", new Arr(new Obj(("command", Name), ("outcome", new Str(20, Outcomes)), ("note", Item)), MaxList)),
            ("decisions", new Arr(Item, MaxList)),
            ("limitations", new Arr(Item, MaxList)),
            ("openIssues", new Arr(Item, MaxList)),
            ("notesForNext", Long),
            ("blockers", new Opt(new Arr(new Obj(("kind", new Str(30, DevBlocker.Implementation, DevBlocker.Verification)), ("detail", Item)), MaxTaskList)))),
        [ContractKind.Review] = new Obj(
            ("approved", new Bool()),
            ("criteria", new Arr(new Obj(("id", Id), ("met", new Bool()), ("details", Item)), TaskBoard.MaxCriteria)),
            ("tests", new Arr(new Obj(("id", Id), ("result", new Str(20, Outcomes)), ("details", Item)), MaxTaskList)),
            ("problems", new Arr(new Obj(("criterion", Id), ("file", Name), ("problem", Item)), MaxList)),
            ("feedback", Long)),
        [ContractKind.FinalReview] = new Obj(
            ("approved", new Bool()),
            ("problems", new Arr(new Obj(("requirement", Id), ("problem", Item),
                ("title", new Opt(Name)), ("severity", new Opt(new Str(20, RequirementProblem.Severities))), ("category", new Opt(new Str(20, RequirementProblem.Categories))),
                ("violates", new Opt(new Str(20, RequirementProblem.Violations))), ("files", new Opt(new Arr(Name, MaxTaskList))), ("issue", new Opt(Id)), ("pattern", new Opt(Item))), MaxList)),
            ("resolved", new Opt(new Arr(new Obj(("issue", Id), ("evidence", Item), ("files", new Arr(Name, MaxTaskList))), MaxList))),
            ("feedback", Long)),
        [ContractKind.Impact] = new Obj(
            ("features", Ids(ChangeAnalysis.MaxCriteria)),
            ("newWork", new Bool()),
            ("reason", Item),
            ("criteria", new Arr(new Str(TaskBoard.MaxCriterion), ChangeAnalysis.MaxCriteria))),
        // the rewritten texts of the fields that were over their limit (FieldRecovery)
        [ContractKind.Fields] = new Obj(("fields", new Arr(new Obj(("path", Name), ("text", new Str(TaskBoard.MaxDescription))), MaxList))),
    };

    // ---- the schema (for --output-schema) and the instructions in the prompt ---------------------------------------------------------------

    public static string Schema(ContractKind kind) => ToSchema(Shapes[kind]).ToJsonString();

    // The Reviewer's schema for ONE task: the ids it may write are the task's own (criteria[].id and problems[].criterion are criterion ids - the latter or "" -
    // and tests[].id are test ids), so a test id cannot be filed as a criterion. A list without ids keeps the plain string (an empty enum is not a valid schema).
    // The app's validation is the same either way; this only keeps the Reviewer from writing what would be refused.
    public static string ReviewSchema(IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds)
    {
        var schema = ToSchema(Shapes[ContractKind.Review]);
        void Limit(string array, string field, IEnumerable<string> allowed)
        {
            var list = allowed.ToList();
            if (list.Count == 0) return;
            schema["properties"]![array]!["items"]!["properties"]![field] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. list.Select(i => (JsonNode)i)]) };
        }
        Limit("criteria", "id", criterionIds);
        Limit("tests", "id", testIds);
        Limit("problems", "criterion", criterionIds.Count == 0 ? [] : ["", .. criterionIds]);
        return schema.ToJsonString();
    }

    private static JsonObject ToSchema(Node node) => node switch
    {
        Str { Enum.Length: > 0 } s => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. s.Enum.Select(e => (JsonNode)e)]) },
        Str s => new JsonObject { ["type"] = "string", ["maxLength"] = s.Max },
        Bool => new JsonObject { ["type"] = "boolean" },
        Arr a => new JsonObject { ["type"] = "array", ["items"] = ToSchema(a.Item), ["maxItems"] = a.Max },
        Obj o => new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(o.Props.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)ToSchema(p.Node)))),
            ["required"] = new JsonArray([.. o.Props.Select(p => (JsonNode)p.Name)]),
            ["additionalProperties"] = false,
        },
        Opt o => ToSchema(o.Inner),
        _ => throw new InvalidOperationException(),
    };

    // enforced (Codex was given the schema): one line naming the fields. Otherwise the compact template: every field and its allowed values.
    public static string Instructions(ContractKind kind, bool enforced)
    {
        var shape = Shapes[kind];
        var rules = Limits(shape) + (kind == ContractKind.FinalReview ? " resolved lists only issues of the issue registry, one entry per issue id (IS1, ...), never tasks or acceptance criteria; [] when no issue is open." : "");
        if (enforced)
            return $"Answer with ONE JSON object with the fields {string.Join(", ", shape.Props.Select(p => p.Name))} (the output schema gives the exact shape)."
                   + (kind == ContractKind.Review ? " Criteria are AC ids, tests are T ids; problems[].criterion is an AC id or \"\"." : "") + rules;
        return "Answer with ONE JSON object of exactly this shape and nothing else (every field is required; use \"\" or [] for none; a|b means one of these values):\n"
               + Template(shape) + "\n" + rules.TrimStart();
    }

    // Every length limit of a contract, from the same shape the answer is checked against.
    private static string Limits(Obj shape)
    {
        var list = new List<string>();
        void Walk(Node node, string path)
        {
            switch (node)
            {
                case Str { Enum.Length: 0 } s: list.Add($"{path} {s.Max}"); break;
                case Arr a: if (!path.Contains("[]")) list.Add($"{path} {a.Max} items"); Walk(a.Item, path + "[]"); break;   // (the schema holds the nested counts)
                case Obj o: foreach (var (name, child) in o.Props) Walk(child, At(path, name)); break;
                case Opt opt: Walk(opt.Inner, path); break;
            }
        }
        Walk(shape, "");
        return " Length limits (characters unless said; a longer text is refused): " + string.Join(", ", list) + ".";
    }

    // The texts over their limit, when that is ALL that is wrong with the answer's shape; otherwise null.
    public static IReadOnlyList<FieldOverflow>? Overflows(ContractKind kind, string answer)
    {
        if (answer.Length > MaxAnswerChars) return null;
        var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer.AsMemory(start, end - start + 1), new JsonDocumentOptions { MaxDepth = 16 });
            var errors = new List<string>();
            var over = new List<FieldOverflow>();
            Validate(doc.RootElement, Shapes[kind], "", errors, over);
            return over.Count > 0 && over.Count == errors.Count ? over : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Template(Node node) => node switch
    {
        Str { Enum.Length: > 0 } s => '"' + string.Join("|", s.Enum) + '"',
        Str => "\"…\"",
        Bool => "true|false",
        Arr a => "[" + Template(a.Item) + "]",
        Obj o => "{" + string.Join(",", o.Props.Select(p => $"\"{p.Name}\":{Template(p.Node)}")) + "}",
        Opt o => Template(o.Inner),
        _ => "",
    };

    // ---- validation: the JSON object (first { to last }), then the shape and limits, with every error named by its path ----------------------

    // null = the answer has this contract's shape and limits (the caller then reads it). Otherwise the errors (at most 10, then a count).
    public static string? CheckShape(ContractKind kind, string answer)
    {
        if (!Read(kind, answer, out var doc, out var error)) return error;
        doc!.Dispose();
        return null;
    }

    // A Developer report as the board stores it (redacted, re-serialised): the same shape and limits, without the cap on an answer's size,
    // which a re-serialised text may pass (non-ASCII characters are written as \uXXXX).
    public static string? CheckStored(DeveloperReport report)
    {
        if (!Read(ContractKind.Developer, ToJson(report), out var doc, out var error, capped: false)) return error;
        doc!.Dispose();
        return null;
    }

    private static bool Read(ContractKind kind, string answer, out JsonDocument? doc, out string? error, bool capped = true)
    {
        doc = null;
        error = null;
        if (capped && answer.Length > MaxAnswerChars) { error = $"the answer is longer than {MaxAnswerChars:N0} characters."; return false; }
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start) { error = "the answer contains no JSON object."; return false; }
        try { doc = JsonDocument.Parse(answer.AsMemory(start, end - start + 1), new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException ex) { error = $"the answer is not valid JSON ({ex.Message})."; return false; }
        var errors = new List<string>();
        Validate(doc.RootElement, Shapes[kind], "", errors);
        if (errors.Count == 0) return true;
        error = Join(errors);
        doc.Dispose();
        doc = null;
        return false;
    }

    private static string Join(List<string> errors) => string.Join("; ", errors.Take(10)) + (errors.Count > 10 ? $"; and {errors.Count - 10} more" : "");

    private static string At(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static void Validate(JsonElement e, Node node, string path, List<string> errors, List<FieldOverflow>? over = null)
    {
        var where = path.Length == 0 ? "the answer" : path;
        switch (node)
        {
            case Str s:
                if (e.ValueKind != JsonValueKind.String) { errors.Add($"{where}: must be a text."); return; }
                var text = e.GetString()!;
                // the limit holds for the text as it is stored: redacted (a credential becomes [redacted], which can be longer)
                if (s.Enum.Length > 0) { if (!s.Enum.Contains(text)) errors.Add($"{where}: must be one of {string.Join(", ", s.Enum)}, not '{Short(text)}'."); return; }
                var stored = Redaction.Redact(text).Trim();
                if (text.Length > s.Max) errors.Add($"{where}: longer than {s.Max} characters (it is never cut: shorten it).");
                else if (stored.Length > s.Max) errors.Add($"{where}: longer than {s.Max} characters once the credentials in it are redacted (it is never cut: shorten it).");
                else return;
                over?.Add(new FieldOverflow(path, s.Max, stored));
                return;
            case Bool:
                if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) errors.Add($"{where}: must be true or false.");
                return;
            case Arr a:
                if (e.ValueKind != JsonValueKind.Array) { errors.Add($"{where}: must be a list."); return; }
                if (e.GetArrayLength() > a.Max) { errors.Add($"{where}: more than {a.Max} items."); return; }
                var i = 0;
                foreach (var item in e.EnumerateArray()) Validate(item, a.Item, $"{path}[{i++}]", errors, over);
                return;
            case Obj o:
                if (e.ValueKind != JsonValueKind.Object) { errors.Add($"{where}: must be an object."); return; }
                foreach (var p in e.EnumerateObject())
                    if (!o.Props.Any(x => x.Name == p.Name)) errors.Add($"{At(path, p.Name)}: is not a field of this answer.");
                foreach (var (name, child) in o.Props)
                {
                    if (e.TryGetProperty(name, out var value)) Validate(value, child, At(path, name), errors, over);
                    else if (child is not Opt) errors.Add($"{At(path, name)}: missing.");
                }
                return;
            case Opt opt:
                Validate(e, opt.Inner, path, errors, over);
                return;
        }
    }

    private static string Short(string text) => text.Length <= 40 ? text : text[..40] + "…";

    // Reading a validated element: texts are redacted and trimmed.
    private static string S(JsonElement o, string name) => Redaction.Redact(o.GetProperty(name).GetString()!).Trim();
    private static List<string> L(JsonElement o, string name) => [.. o.GetProperty(name).EnumerateArray().Select(x => Redaction.Redact(x.GetString()!).Trim())];
    private static IEnumerable<JsonElement> Each(JsonElement o, string name) => o.GetProperty(name).EnumerateArray();
    private static bool B(JsonElement o, string name) => o.GetProperty(name).GetBoolean();

    // A file of the project: relative, inside it (the same rule as the project memory's).
    public static string? PathProblem(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || file.Length > 260 || file.Any(char.IsControl)) return "is not a valid file path.";
        if (Path.IsPathRooted(file) || file.Contains(':') || file.Split('/', '\\').Any(s => s == "..")) return "must be a path inside the project (relative, without '..').";
        return null;
    }

    private static void Paths(IReadOnlyList<string> files, string path, List<string> errors)
    {
        for (var i = 0; i < files.Count; i++) if (PathProblem(files[i]) is { } p) errors.Add($"{path}[{i}]: '{Short(files[i])}' {p}");
    }

    private static void Refs(IReadOnlyList<string> ids, IReadOnlySet<string> known, string path, string what, List<string> errors)
    {
        for (var i = 0; i < ids.Count; i++) if (!known.Contains(ids[i])) errors.Add($"{path}[{i}]: unknown {what} {Short(ids[i])}.");
    }

    private static void NotEmpty(string text, string path, List<string> errors) { if (text.Length == 0) errors.Add($"{path}: empty."); }

    // ---- the Architect ---------------------------------------------------------------------------------------------------------------------

    public static (ArchitectContract? Value, string? Error) ParseArchitect(string answer, IReadOnlySet<string> requirementIds)
    {
        if (!Read(ContractKind.Architect, answer, out var doc, out var error)) return (null, error);
        using (doc)
        {
            var r = doc!.RootElement;
            var errors = new List<string>();
            var components = Each(r, "components").Select(c => new ArchComponent(S(c, "name"), S(c, "responsibility"), L(c, "requirements"), L(c, "files"))).ToList();
            var interfaces = Each(r, "interfaces").Select(c => new ArchInterface(S(c, "name"), L(c, "between"), S(c, "description"))).ToList();
            var data = Each(r, "dataModel").Select(c => new ArchDataItem(S(c, "name"), S(c, "description"))).ToList();
            var decisions = Each(r, "decisions").Select(c => new ArchDecision(S(c, "decision"), S(c, "reason"), L(c, "requirements"))).ToList();
            var constraints = Each(r, "constraints").Select(c => new ArchConstraint(S(c, "constraint"), S(c, "kind"))).ToList();
            var commands = r.GetProperty("commands");
            for (var i = 0; i < components.Count; i++)
            {
                NotEmpty(components[i].Name, $"components[{i}].name", errors);
                Refs(components[i].Requirements, requirementIds, $"components[{i}].requirements", "requirement", errors);
                Paths(components[i].Files, $"components[{i}].files", errors);
            }
            for (var i = 0; i < interfaces.Count; i++) NotEmpty(interfaces[i].Name, $"interfaces[{i}].name", errors);
            for (var i = 0; i < data.Count; i++) NotEmpty(data[i].Name, $"dataModel[{i}].name", errors);
            for (var i = 0; i < decisions.Count; i++)
            {
                NotEmpty(decisions[i].Decision, $"decisions[{i}].decision", errors);
                Refs(decisions[i].Requirements, requirementIds, $"decisions[{i}].requirements", "requirement", errors);
            }
            for (var i = 0; i < constraints.Count; i++) NotEmpty(constraints[i].Constraint, $"constraints[{i}].constraint", errors);
            if (errors.Count > 0) return (null, Join(errors));
            return (new ArchitectContract(S(r, "summary"), components, interfaces, data, decisions, constraints,
                new ArchCommands(S(commands, "build"), S(commands, "test"), S(commands, "run")), L(r, "risks"), L(r, "order")), null);
        }
    }

    // ---- the Developer ---------------------------------------------------------------------------------------------------------------------

    public static (DeveloperReport? Value, string? Error) ParseDeveloper(string answer)
    {
        if (!Read(ContractKind.Developer, answer, out var doc, out var error)) return (null, error);
        using (doc)
        {
            var r = doc!.RootElement;
            var errors = new List<string>();
            var report = new DeveloperReport(S(r, "status"), S(r, "summary"), L(r, "filesChanged"),
                [.. Each(r, "commands").Select(c => new CommandRun(S(c, "command"), S(c, "outcome"), S(c, "note")))],
                L(r, "decisions"), L(r, "limitations"), L(r, "openIssues"), S(r, "notesForNext"))
            {
                Blockers = r.TryGetProperty("blockers", out _) ? [.. Each(r, "blockers").Select(b => new DevBlocker(S(b, "kind"), S(b, "detail")))] : [],
            };
            NotEmpty(report.Summary, "summary", errors);
            Paths(report.FilesChanged, "filesChanged", errors);
            for (var i = 0; i < report.Commands.Count; i++) NotEmpty(report.Commands[i].Command, $"commands[{i}].command", errors);
            return errors.Count > 0 ? (null, Join(errors)) : (report, null);
        }
    }

    // What a reformatted report states that the previous answer did not (a file, or a command it says passed or failed), unless the app
    // observed that command: a correction may change the FORM, never add facts. An observed command's outcome is the app's: a report that
    // says otherwise is unsupported. (observed = the commands of the runs before the correction: ContractStep.)
    public static IReadOnlyList<string> Unsupported(DeveloperReport r, string previousAnswer, IReadOnlyList<CommandEvidence> observed)
    {
        var previous = Plain(previousAnswer);
        var list = new List<string>();
        foreach (var f in r.FilesChanged) if (!previous.Contains(Plain(f))) list.Add($"the file {f} is not in your previous answer");
        foreach (var c in r.Commands.Where(c => c.Outcome is "passed" or "failed"))
        {
            if (LatestFor(new TaskCheck { Text = c.Command }, observed) is { } seen)
            {
                if ((seen.ExitCode == 0) != (c.Outcome == "passed"))
                    list.Add($"the command {c.Command} is reported {c.Outcome}, but it was observed {(seen.ExitCode == 0 ? "passing" : $"failing (exit {seen.ExitCode})")}");
            }
            else if (!previous.Contains(Plain(c.Command)))
                list.Add($"the command {c.Command} is neither in your previous answer nor among the observed commands");
        }
        return list;
    }

    private static string Plain(string text) => Spaces().Replace(text.Replace('\\', '/').ToLowerInvariant(), " ").Trim();

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    // ---- the Reviewer ----------------------------------------------------------------------------------------------------------------------

    // The shape, the limits and the IDs (each known, none twice). The meaning (is the approval consistent?) is Contradictions.
    public static (ReviewReport? Value, string? Error) ReadReview(string answer, IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds)
    {
        if (!Read(ContractKind.Review, answer, out var doc, out var error)) return (null, error);
        using (doc)
        {
            var r = doc!.RootElement;
            var errors = new List<string>();
            var report = new ReviewReport(B(r, "approved"),
                [.. Each(r, "criteria").Select(c => new CriterionResult(S(c, "id"), B(c, "met"), S(c, "details")))],
                [.. Each(r, "tests").Select(c => new TestResult(S(c, "id"), S(c, "result"), S(c, "details")))],
                [.. Each(r, "problems").Select(c => new ReviewProblem(S(c, "criterion"), S(c, "file"), S(c, "problem")))],
                S(r, "feedback"));
            report = NormalizeReview(report, criterionIds, testIds);
            void Known(IEnumerable<string> ids, IReadOnlyList<string> allowed, string path, string what)
            {
                var seen = new HashSet<string>();
                var i = 0;
                foreach (var id in ids)
                {
                    if (!allowed.Contains(id)) errors.Add($"{path}[{i}].id: unknown {what} {Short(id)} (this task has {(allowed.Count == 0 ? "none" : string.Join(", ", allowed))}){Confusion(id, what == "criterion" ? testIds : criterionIds, what == "criterion" ? "test" : "criterion")}.");
                    else if (!seen.Add(id)) errors.Add($"{path}[{i}].id: {id} is reported twice.");
                    i++;
                }
            }
            Known(report.Criteria.Select(c => c.Id), criterionIds, "criteria", "criterion");
            Known(report.Tests.Select(t => t.Id), testIds, "tests", "test");
            for (var i = 0; i < report.Problems.Count; i++)
            {
                var p = report.Problems[i];
                if (p.Criterion.Length > 0 && !criterionIds.Contains(p.Criterion)) errors.Add($"problems[{i}].criterion: unknown criterion {Short(p.Criterion)} (this task has {(criterionIds.Count == 0 ? "none" : string.Join(", ", criterionIds))}; \"\" for a general problem){Confusion(p.Criterion, testIds, "test")}.");
                if (p.File.Length > 0 && PathProblem(p.File) is { } bad) errors.Add($"problems[{i}].file: {bad}");
                NotEmpty(p.Problem, $"problems[{i}].problem", errors);
            }
            return errors.Count > 0 ? (null, Join(errors)) : (report, null);
        }
    }

    // "T1" where a criterion id belongs (or the other way round) is named, so the correction run knows what it got wrong.
    private static string Confusion(string id, IReadOnlyList<string> other, string otherKind) =>
        other.Contains(Canonical(id, other) ?? "") ? $": {Canonical(id, other)} is a {otherKind} id, not a {(otherKind == "test" ? "criterion" : "test")} id" : "";

    // The id as the task writes it when the text differs only in FORM (case, spaces, brackets, quotes, backticks), or null. An id is never guessed: "AC 1"/"[ac1]" are AC1, "AC9" is nobody's.
    private static string? Canonical(string id, IReadOnlyList<string> allowed)
    {
        if (allowed.Contains(id)) return id;
        var form = id.Trim().Trim('[', ']', '(', ')', '`', '"', '\'', '*', ' ', ':', '.').Replace(" ", "");
        var hits = allowed.Where(a => string.Equals(a, form, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    // The safe, deterministic part of a correction: only the FORM of an id changes, never a conclusion. approved, met, result and every problem stay as the Reviewer wrote them.
    //  - an id written in another form (" ac1 ", "[AC2]", "t1") is the task's id;
    //  - a problem filed under a TEST id (T1) is a problem of the task as a whole: its criterion becomes "" and the problem text names the test ("[T1] ..."), so nothing is lost.
    // Anything else (an id that is nobody's, a test where a criterion is reported) is left for the validation, which refuses it.
    private static ReviewReport NormalizeReview(ReviewReport r, IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds)
    {
        ReviewProblem Problem(ReviewProblem p)
        {
            if (p.Criterion.Length == 0) return p;
            if (Canonical(p.Criterion, criterionIds) is { } criterion) return p with { Criterion = criterion };
            if (Canonical(p.Criterion, testIds) is { } test) return p with { Criterion = "", Problem = p.Problem.StartsWith($"[{test}]", StringComparison.Ordinal) ? p.Problem : $"[{test}] {p.Problem}" };
            return p;
        }
        return r with
        {
            Criteria = [.. r.Criteria.Select(c => c with { Id = Canonical(c.Id, criterionIds) ?? c.Id })],
            Tests = [.. r.Tests.Select(t => t with { Id = Canonical(t.Id, testIds) ?? t.Id })],
            Problems = [.. r.Problems.Select(Problem)],
        };
    }

    // Why an assessment does not hold together (empty = it does). An approval must report every criterion met and every required test passed,
    // list no problem, and no required test may have been OBSERVED failing last in the round. A rejection must say what to fix.
    public static IReadOnlyList<string> Contradictions(ReviewReport r, IReadOnlyList<string> criterionIds, IReadOnlyList<TaskCheck> tests, IReadOnlyList<CommandEvidence> observed)
    {
        var list = new List<string>();
        if (r.Approved)
        {
            foreach (var id in criterionIds)
                if (!r.Criteria.Any(c => c.Id == id && c.Met)) list.Add($"{id} is not reported met");
            foreach (var t in tests)
            {
                if (r.Tests.FirstOrDefault(x => x.Id == t.Id)?.Result != "passed") list.Add($"{t.Id} ({t.Text}) is not reported passed");
                else if (LatestFor(t, observed) is { ExitCode: not 0 } failed) list.Add($"{t.Id} ({t.Text}) was observed failing (exit {failed.ExitCode}): {failed.Command}");
            }
            if (r.Problems.Count > 0) list.Add("an approval lists problems");
        }
        else if (r.Problems.Count == 0 && r.Feedback.Length == 0) list.Add("a rejection must say what to fix (feedback or problems)");
        return list;
    }

    public static (ReviewReport? Value, string? Error) ParseReview(string answer, IReadOnlyList<string> criterionIds, IReadOnlyList<TaskCheck> tests, IReadOnlyList<CommandEvidence> observed)
    {
        var (report, error) = ReadReview(answer, criterionIds, [.. tests.Select(t => t.Id)]);
        if (report is null) return (null, error);
        var contradictions = Contradictions(report, criterionIds, tests, observed);
        return contradictions.Count == 0 ? (report, null) : (null, "the assessment contradicts itself: " + string.Join("; ", contradictions) + ".");
    }

    // A required test matches an observed command that RUNS it, so that the command's exit code is the test's (case and whitespace aside):
    // the test starts a command - the line itself, after && or ;, or after a shell's -c / -lc / -Command / /c - and ends at a word boundary
    // (more arguments may follow), and nothing after it can replace its exit code (no |, || or ;). "echo npm test", "npm test || true",
    // "npm test | tee log" and "npm test:unit" do not run "npm test".
    public static bool MatchesTest(string test, string command)
    {
        var t = Spaces().Replace(test.ToLowerInvariant(), " ").Trim();
        if (t.Length == 0) return false;
        var c = Spaces().Replace(command.ToLowerInvariant(), " ");
        foreach (Match m in Regex.Matches(c, $@"(?:^\s*|(?:&&|;)\s*|(?:^|\s)(?:-c|-lc|-command|/c)\s+[""']?\s*){Regex.Escape(t)}(?=$|[\s""'])"))
        {
            var rest = c[(m.Index + m.Length)..];
            if (!rest.Contains('|') && !rest.Contains(';')) return true;
        }
        return false;
    }

    // The latest observed command that runs this test (by time; the later one on a tie), or null.
    public static CommandEvidence? LatestFor(TaskCheck test, IEnumerable<CommandEvidence> observed) =>
        observed.Select((c, i) => (c, i)).Where(x => MatchesTest(test.Text, x.c.Command)).OrderBy(x => x.c.At).ThenBy(x => x.i).Select(x => x.c).LastOrDefault();

    // ---- the final review ------------------------------------------------------------------------------------------------------------------

    // issueIds: the ids of the issue registry the reviewer was shown (null: no registry, the "issue" field is not checked).
    public static (FinalReport? Value, string? Error) ParseFinal(string answer, IReadOnlySet<string> requirementIds, IReadOnlySet<string>? issueIds = null)
    {
        if (!Read(ContractKind.FinalReview, answer, out var doc, out var error)) return (null, error);
        using (doc)
        {
            var r = doc!.RootElement;
            var errors = new List<string>();
            static string Optional(JsonElement o, string name, string otherwise = "") => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Redaction.Redact(v.GetString()!).Trim() : otherwise;
            var report = new FinalReport(B(r, "approved"), [.. Each(r, "problems").Select(p => new RequirementProblem(S(p, "requirement"), S(p, "problem"))
            {
                Title = Optional(p, "title"), Severity = Optional(p, "severity", "high"), Category = Optional(p, "category", RequirementProblem.Defect), Violates = Optional(p, "violates"),
                Issue = Optional(p, "issue"), Pattern = Optional(p, "pattern"),
                Files = p.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array ? [.. files.EnumerateArray().Select(f => Redaction.Redact(f.GetString() ?? "").Trim()).Where(f => f.Length > 0)] : [],
            })], S(r, "feedback"))
            {
                Resolved = r.TryGetProperty("resolved", out var resolved) && resolved.ValueKind == JsonValueKind.Array
                    ? [.. resolved.EnumerateArray().Select(a => new IssueAssessment(S(a, "issue"), S(a, "evidence"), L(a, "files")))] : [],
            };
            for (var i = 0; i < report.Problems.Count; i++)
            {
                var p = report.Problems[i];
                if (p.Requirement.Length > 0 && !requirementIds.Contains(p.Requirement)) errors.Add($"problems[{i}].requirement: unknown requirement {Short(p.Requirement)} (\"\" for a general problem).");
                NotEmpty(p.Problem, $"problems[{i}].problem", errors);
                if (issueIds is not null && p.Issue.Length > 0 && !issueIds.Contains(p.Issue)) errors.Add($"problems[{i}].issue: unknown issue {Short(p.Issue)} (\"\" for a new problem).");
            }
            if (report.Approved && report.Problems.Count > 0) errors.Add("the assessment contradicts itself: an approval lists problems.");
            if (!report.Approved && report.Problems.Count == 0 && report.Feedback.Length == 0) errors.Add("the assessment contradicts itself: a rejection must say what to fix (feedback or problems).");
            return errors.Count > 0 ? (null, Join(errors)) : (report, null);
        }
    }

    // What a change request concerns (ChangeResolver): only ids the analyst was given.
    public static (ImpactAnswer? Value, string? Error) ParseImpact(string answer, IReadOnlySet<string> allowed)
    {
        if (!Read(ContractKind.Impact, answer, out var doc, out var error)) return (null, error);
        using (doc)
        {
            var r = doc!.RootElement;
            var features = L(r, "features");
            var unknown = features.Where(f => !allowed.Contains(f)).ToList();
            return unknown.Count > 0 ? (null, "features: unknown id " + string.Join(", ", unknown.Select(Short)) + " (use only the ids of the list).")
                : (new ImpactAnswer([.. features.Distinct()], B(r, "newWork"), S(r, "reason"), L(r, "criteria")), null);
        }
    }

    // A validated contract as the board stores it (ProjectInfo.Architecture, TaskItem.Report): the contract's own JSON, read back with its parser.
    private static readonly JsonSerializerOptions ContractJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string ToJson(ArchitectContract c) => JsonSerializer.Serialize(c, ContractJson);
    public static string ToJson(DeveloperReport r) => JsonSerializer.Serialize(r, ContractJson);

    // ---- renderings: what the board shows and later prompts quote (deterministic: the same contract, the same text) ------------------------

    public static string Render(ArchitectContract c)
    {
        var sb = new StringBuilder(c.Summary.Length > 0 ? c.Summary + "\n" : "");
        void Section(string title, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count == 0) return;
            sb.Append('\n').Append(title).Append(":\n");
            foreach (var line in list) sb.Append("- ").Append(line).Append('\n');
        }
        static string Of(IReadOnlyList<string> ids, string label) => ids.Count == 0 ? "" : $" ({label}: {string.Join(", ", ids)})";
        Section("Components", c.Components.Select(x => $"{x.Name}: {x.Responsibility}{Of(x.Requirements, "requirements")}{Of(x.Files, "files")}"));
        Section("Interfaces", c.Interfaces.Select(x => $"{x.Name}{(x.Between.Count > 0 ? " (" + string.Join(" ↔ ", x.Between) + ")" : "")}: {x.Description}"));
        Section("Data model", c.DataModel.Select(x => $"{x.Name}: {x.Description}"));
        Section("Decisions", c.Decisions.Select(x => $"{x.Decision}{(x.Reason.Length > 0 ? " — " + x.Reason : "")}{Of(x.Requirements, "requirements")}"));
        Section("Constraints", c.Constraints.Select(x => $"[{x.Kind}] {x.Constraint}"));
        var commands = new[] { ("build", c.Commands.Build), ("test", c.Commands.Test), ("run", c.Commands.Run) }.Where(x => x.Item2.Length > 0).ToList();
        if (commands.Count > 0) sb.Append("\nCommands: ").Append(string.Join("; ", commands.Select(x => $"{x.Item1} `{x.Item2}`"))).Append('\n');
        Section("Order of the work", c.Order);
        Section("Risks", c.Risks);
        return sb.ToString().Trim();
    }

    public static string Render(DeveloperReport r)
    {
        var sb = new StringBuilder(r.Summary).Append('\n');
        if (r.Status == "blocked") sb.Append("Status: blocked\n");
        if (r.FilesChanged.Count > 0) sb.Append("Files changed: ").Append(string.Join(", ", r.FilesChanged)).Append('\n');
        if (r.Commands.Count > 0) sb.Append("Commands (as reported): ").Append(string.Join("; ", r.Commands.Select(c => $"{c.Command} → {c.Outcome}{(c.Note.Length > 0 ? " (" + c.Note + ")" : "")}"))).Append('\n');
        void List(string title, IReadOnlyList<string> items)
        {
            if (items.Count == 0) return;
            sb.Append(title).Append(":\n");
            foreach (var i in items) sb.Append("- ").Append(i).Append('\n');
        }
        List("Decisions", r.Decisions);
        List("Limitations", r.Limitations);
        List("Open issues", r.OpenIssues);
        List("Blockers", [.. r.Blockers.Select(b => $"[{b.Kind}] {b.Detail}")]);
        if (r.NotesForNext.Length > 0) sb.Append("Notes for the next task: ").Append(r.NotesForNext).Append('\n');
        return sb.ToString().Trim();
    }

    public static string Render(FinalReport r)
    {
        var sb = new StringBuilder();
        foreach (var p in r.Problems) sb.Append("- ").Append(p.Requirement.Length > 0 ? p.Requirement : "(general)").Append(p.Category == RequirementProblem.Defect ? "" : $" [{p.Category}]").Append(": ").Append(p.Problem).Append('\n');
        if (r.Feedback.Length > 0) sb.Append(sb.Length > 0 ? "\n" : "").Append(r.Feedback);
        return sb.ToString().Trim();
    }
}
