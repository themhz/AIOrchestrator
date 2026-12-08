// Tests of the Context Builder (ContextBuilder.cs): the budget in estimated tokens and characters, the deterministic fitting (Essential never
// shortened, Keep shrinks to its ID line, Optional may go), the refusal when the essentials do not fit, and the selection per role from the
// approved blueprint, the memory and the board. No agents, no network; the freshness tests use a temporary folder.
// Run: dotnet run --project tests/unit/ContextBuilder.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

Console.WriteLine("1. the budget and the fitting");
{
    Check(ContextBuilder.EstimateTokens("abcd") == 1 && ContextBuilder.EstimateTokens("abcde") == 2 && ContextBuilder.EstimateTokens("αβγδ") == 2 && ContextBuilder.EstimateTokens("") == 0,
          "estimated tokens = UTF-8 bytes / 4, rounded up (Greek counts double)");
    Check(ContextBudget.For(ExecutionProfile.Economy) == new ContextBudget(1_500, 6_000) && ContextBudget.For(ExecutionProfile.Balanced) == new ContextBudget(3_000, 12_000)
          && ContextBudget.For(ExecutionProfile.Quality) == new ContextBudget(6_000, 24_000) && ContextBudget.For(ExecutionProfile.Economy, 2_000) == new ContextBudget(2_000, 8_000),
          "the profile's budget, or the project's own (characters = 4 x tokens)");

    ContextItem It(string id, string section, int priority, ContextKeep keep = ContextKeep.Optional, int body = 100, string? label = null) =>
        new(id, section, "title " + id, new string('b', body), keep, priority, label);
    var items = new[] { It("R1", "Requirements", 0, ContextKeep.Essential), It("D1", "Decisions", 2), It("D2", "Decisions", 1), It("C1", "Components", 4, ContextKeep.Keep) };
    var roomy = ContextBuilder.Fit(items, new ContextBudget(10_000, 40_000));
    Check(roomy.Refusal is null && roomy.Text.Contains("[R1] title R1") && roomy.Text.Split(new string('b', 100)).Length - 1 == 4 && roomy.Ids.SequenceEqual(["R1", "D1", "D2", "C1"]),
          "under budget: every item whole, its ID listed: " + string.Join(",", roomy.Ids));
    Check(roomy.Tokens == ContextBuilder.EstimateTokens(roomy.Text) && roomy.Chars == roomy.Text.Length, "the sizes are the text's");
    Check(roomy.Text.IndexOf("Requirements:") < roomy.Text.IndexOf("Decisions:") && roomy.Text.IndexOf("Decisions:") < roomy.Text.IndexOf("Components:"), "sections in a fixed order");

    var full = ContextBuilder.Fit(items, new ContextBudget(10_000, 40_000)).Chars;
    var tight = ContextBuilder.Fit(items, new ContextBudget(10_000, full - 50));
    Check(tight.Refusal is null && tight.Chars <= full - 50 && tight.Text.Contains("[D2] title D2") && !tight.Text.Contains("[D2] title D2\n  b") && tight.Text.Contains("[D1] title D1\n  b"),
          "over budget: the lowest priority shrinks to its ID line first:\n" + tight.Text);
    var tighter = ContextBuilder.Fit(items, new ContextBudget(10_000, 190));
    Check(tighter.Refusal is null && tighter.Chars <= 190 && tighter.Text.Contains("[R1] title R1\n  " + new string('b', 100)) && tighter.Text.Contains("[C1] title C1") && !tighter.Text.Contains("[D2]"),
          "then Optional items go, Keep stays as its ID line, Essential stays whole:\n" + tighter.Text);
    var fixedText = new string('f', 200);
    var withFixed = ContextBuilder.Fit(items, new ContextBudget(10_000, full + 100), fixedText);
    Check(withFixed.Chars + fixedText.Length <= full + 100 && withFixed.Chars < full, "the fixed part of the prompt counts against the budget");

    var refused = ContextBuilder.Fit([It("R1", "Requirements", 0, ContextKeep.Essential, 2_000), It("K1", "Constraints", 0, ContextKeep.Essential, 50)], new ContextBudget(300, 1_200));
    Check(refused.Refusal is { } why && why.Contains("R1") && why.Contains("estimated tokens") && why.Contains("300") && why.Contains("1,200") && refused.Text == "",
          "essentials that do not fit: refused, naming the largest one and both budgets: " + refused.Refusal);
    var tokensBind = ContextBuilder.Fit([It("R1", "Requirements", 0, ContextKeep.Essential, 0) with { Body = new string('α', 600) }], new ContextBudget(200, 10_000));
    Check(tokensBind.Refusal is not null, "the token budget binds on its own (600 Greek letters = 300 tokens > 200)");

    Check(ContextBuilder.Fit(items, new ContextBudget(10_000, full - 50)).Text == tight.Text, "deterministic: the same input gives the same text");
    Check(tight.Text.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("  ")).All(l => l.StartsWith('[') || l.EndsWith(':')), "every line is a section header, an [ID] line or its indented body");
    Check(ContextBuilder.Fit([It("E4", "Knowledge", 0, label: "Assumed")], new ContextBudget(10_000, 40_000)).Text.Contains("[E4] title E4 (Assumed)"), "a label stays on the ID line");
}

Console.WriteLine("2. the selection per role: the approved blueprint, the dependencies' reports, the relevant knowledge");
{
    var agents = new HashSet<string> { "agent-1", "agent-2", "agent-3" };
    var arch = new ArchitectContract("A shop.", [new ArchComponent("Login", "signs users in", ["R1"], ["src/login.ts"]), new ArchComponent("Payments", "charges cards", ["R2"], ["src/pay.ts"])],
        [new ArchInterface("PayApi", ["Payments", "Bank"], "REST"), new ArchInterface("AuthApi", ["Login"], "OAuth")], [new ArchDataItem("User", "id")],
        [new ArchDecision("Use JWT", "stateless", ["R1"]), new ArchDecision("Stripe for cards", "cards", ["R2"]), new ArchDecision("TypeScript everywhere", "one language", [])],
        [new ArchConstraint("No secrets in the client", "security"), new ArchConstraint("ESLint on every file", "convention")], new ArchCommands("", "npm test", ""), [], []);
    (TaskBoard Board, ProjectMemory Memory) Project(bool approved = true)
    {
        var b = new TaskBoard("wf", null);
        b.SetTeam("agent-1", ["agent-2"], "agent-3", agents);
        TaskItem Add(string title, string[] reqs, string[] comps, string[] deps)
        {
            b.Add(new TaskInput(title, "", TaskPriority.Medium, ["it works"], deps, "agent-2", TaskState.Pending), agents, out var t);
            (t!.Requirements, t.Components) = ([.. reqs], [.. comps]);
            return t;
        }
        var login = Add("Login", ["R1"], ["C1"], []);
        var session = Add("Session", ["R1"], ["C1"], [login.Id]);
        Add("Pay", ["R2"], ["C2"], [session.Id]);
        var other = Add("Logout", ["R3"], [], []);
        DeveloperReport Report(string what) => new("done", what + " summary", ["src/" + what + ".ts"], [], [], [], [], what + " notes for next");
        foreach (var t in new[] { login, session, other }) (t.State, t.Result, t.Report, t.ReviewApproved) = (TaskState.Completed, "RAW-OUTPUT of " + t.Title, Report(t.Title), true);
        var m = new ProjectMemory("wf", null);
        m.SyncRequirements("- Users log in\n- Users pay\n- Users log out", "user");
        (b.Project.Status, b.Project.Phase, b.Project.ArchitectId, b.Project.Architecture, b.Project.Plan) =
            (approved ? ProjectStatus.Running : ProjectStatus.AwaitingApproval, approved ? ProjectPhase.Execution : ProjectPhase.PlanApproval, "agent-1", Contracts.ToJson(arch), Contracts.Render(arch));
        m.Observe(b);
        return (b, m);
    }
    string Show(IReadOnlyList<ContextItem>? items) => items is null ? "(null)" : ContextBuilder.Fit(items, new ContextBudget(50_000, 200_000)).Text;

    var (board, memory) = Project();
    var pay = board.Get("task-3")!;
    var dev = ContextBuilder.Select("implement", pay, board, memory)!;
    var text = Show(dev);
    string[] Ids(IEnumerable<ContextItem> xs) => [.. xs.Select(x => x.Id)];
    Check(dev.Any(x => x is { Id: "R2", Keep: ContextKeep.Essential } && x.Title == "Users pay") && !Ids(dev).Contains("R1") && !Ids(dev).Contains("R3"), "the task's requirements by ID, essential; no other requirement:\n" + text);
    Check(dev.Count(x => x.Section == "Constraints" && x.Keep == ContextKeep.Essential) == 2, "every approved constraint is global (the Architect's constraints name no requirement): essential, the security one too");
    Check(Ids(dev).Contains("D2") && Ids(dev).Contains("D3") && !Ids(dev).Contains("D1"), "the decisions that refer to its requirements, and the project-wide ones");
    Check(dev.Any(x => x is { Id: "C2", Keep: ContextKeep.Keep, Title: "Payments" }) && !Ids(dev).Contains("C1") && Ids(dev).Contains("I1") && !Ids(dev).Contains("I2"), "its components (kept), and the interfaces that name them");
    Check(dev.Any(x => x.Id == "task-2" && x.Keep == ContextKeep.Keep && x.Body.Contains("Session summary") && x.Body.Contains("Session notes for next") && x.Body.Contains("src/Session.ts") && x.Label == "reported by its Developer; approved by the Reviewer"),
          "a dependency's report: summary, files and notes, labelled as reported:\n" + text);
    Check(dev.Any(x => x.Id == "task-1" && x.Keep == ContextKeep.Keep && x.Label!.StartsWith("indirect dependency")), "an indirect dependency is kept too, and says it is indirect");
    Check(!text.Contains("RAW-OUTPUT") && !Ids(dev).Contains("task-4") && !text.Contains("Logout"), "never a raw result, never a task it does not depend on");

    var session = board.Get("task-2")!;
    (session.Report, session.ReviewApproved) = (null, false);
    Check(ContextBuilder.Select("implement", pay, board, memory)!.Single(x => x.Id == "task-2") is { Body: "", Label: "no report; not reviewed" }, "a dependency completed by hand: its title only, and what it lacks");

    memory.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "Card refunds fail on weekends", "app", "note1", refs: ["R2"]);
    memory.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "Old note about payments", "app", "note2", refs: ["R2"]);
    memory.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "Login is slow", "app", "note3", refs: ["R1"]);
    memory.SetStatus(memory.Entries.Single(e => e.Key == "note2").Id, MemoryStatus.Outdated, "app");
    var known = ContextBuilder.Select("implement", pay, board, memory)!.Where(x => x.Section == "Knowledge").ToList();
    Check(known.Count == 1 && known[0] is { Label: "Assumed", Keep: ContextKeep.Optional } && known[0].Title.Contains("Card refunds"), "relevant knowledge with its status; Outdated and unrelated entries are left out");

    var rev = ContextBuilder.Select("review", pay, board, memory)!;
    Check(!rev.Any(x => x.Section == "Dependencies") && rev.Any(x => x.Id == "R2") && rev.Any(x => x.Id == "C2"), "the Reviewer gets no dependency reports");

    var (pb, pm) = Project(approved: false);
    var proposed = ContextBuilder.Select("implement", pb.Get("task-3")!, pb, pm)!;
    Check(proposed.All(x => x.Section is "Requirements" or "Dependencies"), "items the person has not approved are not used (the approved blueprint is the source)");
    pay.Requirements = ["R2", "R9"];
    Check(ContextBuilder.Select("implement", pay, board, memory) is null, "a task naming a requirement the blueprint no longer holds (reworded since): no context (today's prompt), never a context without it");
    pay.Requirements = [];
    Check(ContextBuilder.Select("implement", pay, board, memory) is null, "a task without requirement IDs: no context (today's prompt)");
}

Console.WriteLine("3. a dependency whose files changed since its review says so");
{
    var ws = Path.Combine(Path.GetTempPath(), "aio-ctx-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(Path.Combine(ws, "src"));
        File.WriteAllText(Path.Combine(ws, "src", "login.ts"), "v1");
        var agents = new HashSet<string> { "agent-1", "agent-2", "agent-3" };
        var b = new TaskBoard("wf", null);
        b.SetTeam("agent-1", ["agent-2"], "agent-3", agents);
        b.Add(new TaskInput("Login", "", TaskPriority.Medium, ["ok"], [], "agent-2", TaskState.Pending), agents, out var login);
        b.Add(new TaskInput("Session", "", TaskPriority.Medium, ["ok"], [login!.Id], "agent-2", TaskState.Pending), agents, out var session);
        (login.State, login.ReviewApproved, login.Report) = (TaskState.Completed, true, new DeveloperReport("done", "login done", ["src/login.ts"], [], [], [], [], ""));
        session!.Requirements = ["R1"];
        var m = new ProjectMemory("wf", ws);
        m.SyncRequirements("- Users log in", "user");
        m.Observe(b);
        string Label() => ContextBuilder.Select("implement", session, b, m)!.Single(x => x.Id == login.Id).Label!;
        Check(Label() == "reported by its Developer; approved by the Reviewer", "fresh: approved");
        File.WriteAllText(Path.Combine(ws, "src", "login.ts"), "v2");
        m.Refresh();
        Check(Label() == "reported by its Developer; its files changed since its review", "after its file changed: never shown as approved: " + Label());
    }
    finally { try { Directory.Delete(ws, true); } catch (IOException) { } }
}

Console.WriteLine("4. the adaptive budget: it grows to what the task needs, up to the approved maximum");
{
    Check(ContextBudget.Expand(new ContextBudget(3_000, 12_000), 3_400, 12_000) == new ContextBudget(3_740, 14_960), "needs 3,400 with 3,000 and a maximum of 12,000: 3,400 plus a tenth");
    Check(ContextBudget.Expand(new ContextBudget(3_000, 12_000), 11_500, 12_000) == new ContextBudget(12_000, 48_000), "never past the maximum");
    Check(ContextBudget.Expand(new ContextBudget(3_000, 12_000), 13_000, 12_000) is null && ContextBudget.Expand(new ContextBudget(3_000, 12_000), 3_400, null) is null, "more than the maximum, or no maximum: it does not grow");

    var board = new TaskBoard("wf", null);
    board.Add(new TaskInput("Cart", "d", TaskPriority.Medium, ["works"], [], null, TaskState.Pending), new HashSet<string>(), out var task);
    task!.Requirements = ["R1"];
    ProjectMemory Memory(int size) { var m = new ProjectMemory("wf", null); m.SyncRequirements("- The cart " + string.Concat(Enumerable.Repeat("keeps every item ", size / 17)), "user"); return m; }
    var budget = new ContextBudget(500, 2_000);
    int? used = null;
    string? Prompt(int size, int? ceiling)
    {
        used = null;
        try { return TaskPrompts.Implement("", task, board, contract: true, context: new PromptContext(Memory(size), budget, ceiling, t => used = t)); }
        catch (ContextRefusedException e) { return "REFUSED " + e.Message; }
    }
    Check(Prompt(200, 12_000)!.Contains("keeps every item") && used is null, "within the budget nothing grows");
    var grown = Prompt(3_000, 12_000)!;
    Check(!grown.StartsWith("REFUSED") && used is > 500 and <= 12_000 && grown.Contains(Memory(3_000).Blueprint[0].Text), $"essentials over the budget run with a larger one, whole, and it is recorded ({used})");
    Check(Prompt(3_000, null)!.StartsWith("REFUSED") && used is null, "without a maximum it is refused as before");
    var tooMuch = Prompt(60_000 / 2, 4_000)!;
    Check(tooMuch.StartsWith("REFUSED") && tooMuch.Contains("4,000") && used is null, "past the maximum it is refused, naming it: " + tooMuch);
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
