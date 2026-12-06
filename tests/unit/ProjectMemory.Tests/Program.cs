// Tests of the project memory (ProjectMemory, RequirementText, ProjectMemoryStore): the blueprint is the replay of append-only revisions, memory
// entries keep their text and change only their status, requirements are captured deterministically with stable IDs, the board is observed
// idempotently, and the store is a file of its own that a damaged copy never replaces. No agents, no network.
// Run: dotnet run --project tests/unit/ProjectMemory.Tests
using System.Text.Json.Nodes;

var temp = Path.Combine(Path.GetTempPath(), "aio-memory-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(temp, "tasks"));   // before anything touches TaskStore
Directory.CreateDirectory(temp);

const string NL = "\n";
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

BlueprintChange Add(BlueprintKind kind, string id, string text) => new() { Op = ChangeOp.Add, Kind = kind, Id = id, Text = text, Essential = true, Status = MemoryStatus.Assumed };
BlueprintChange Upd(BlueprintKind kind, string id, string text) => new() { Op = ChangeOp.Update, Kind = kind, Id = id, Text = text, Essential = true, Status = MemoryStatus.Assumed };
BlueprintChange Rem(BlueprintKind kind, string id) => new() { Op = ChangeOp.Remove, Kind = kind, Id = id };
const BlueprintKind Req = BlueprintKind.Requirement;

try
{
    Console.WriteLine("1. commit and replay");
    {
        var m = new ProjectMemory("wf", null);
        Check(m.Commit("user", "first", [Add(Req, "R1", "Users log in"), Add(Req, "R2", "Users log out")]) is null, "two requirements are committed");
        Check(m.Commit("app", "edit", [Upd(Req, "R1", "Users log in with email")]) is null && m.Commit("user", "drop", [Rem(Req, "R2")]) is null, "an update and a remove are committed");
        Check(m.Blueprint.Count == 1 && m.Blueprint[0].Id == "R1" && m.Blueprint[0].Text == "Users log in with email", "the blueprint is the replay: R1 with its new text");
        Check(m.Revisions.Count == 3 && m.Revisions.Select(r => r.Number).SequenceEqual([1, 2, 3]), "three numbered revisions");
        Check(m.NextId(Req) == "R3" && m.NextId(BlueprintKind.Decision) == "D1", "IDs are never reused: next is R3 (R2 was removed)");

        Console.WriteLine("2. refusals leave nothing changed");
        var refused = new (string What, string? Error)[]
        {
            ("re-adding R2", m.Commit("user", "x", [Add(Req, "R2", "again")])),
            ("an update of R9", m.Commit("user", "x", [Upd(Req, "R9", "nope")])),
            ("the prefix D1 for a requirement", m.Commit("user", "x", [Add(Req, "D1", "wrong prefix")])),
            ("an empty text", m.Commit("user", "x", [Add(Req, "R3", "  ")])),
            ("a file ..\\x", m.Commit("user", "x", [new() { Op = ChangeOp.Add, Kind = Req, Id = "R3", Text = "t", Files = ["../x"] }])),
            ("a rooted file", m.Commit("user", "x", [new() { Op = ChangeOp.Add, Kind = Req, Id = "R3", Text = "t", Files = ["C:\\x"] }])),
            ("a ref Z1", m.Commit("user", "x", [new() { Op = ChangeOp.Add, Kind = Req, Id = "R3", Text = "t", Refs = ["Z1"] }])),
            ("the author bob", m.Commit("bob", "x", [Add(Req, "R3", "t")])),
            ("no changes", m.Commit("user", "x", [])),
        };
        foreach (var (what, error) in refused) Check(error is not null, $"refused: {what} ({error})");
        Check(m.Revisions.Count == 3 && m.Blueprint.Count == 1, "still three revisions and one item");
        Check(m.Commit("agent-2/architect", "refs", [new() { Op = ChangeOp.Add, Kind = BlueprintKind.Decision, Id = "D1", Text = "Use SQLite", Refs = ["R1", "R2", "task-4"], Files = ["src/db.cs"] }]) is null,
              "an agent author, refs to a current and a removed ID and a task, and a relative file are accepted");

        Console.WriteLine("3. essential text is never cut");
        var decision = m.Commit("user", "x", [Add(BlueprintKind.Decision, "D2", new string('d', ProjectMemory.MaxItemText + 1))]);
        var requirement = m.Commit("user", "x", [Add(Req, "R3", new string('r', ProjectMemory.MaxRequirementText + 1))]);
        Check(decision is not null && decision.Contains("4000"), "a 4,001-char decision is refused: " + decision);
        Check(requirement is not null && requirement.Contains("50000"), "a 50,001-char requirement is refused: " + requirement);
        Check(m.Commit("user", "x", [Add(Req, "R3", new string('r', ProjectMemory.MaxRequirementText))]) is null && m.Blueprint.First(i => i.Id == "R3").Text.Length == ProjectMemory.MaxRequirementText,
              "a 50,000-char requirement is kept whole");
    }

    Console.WriteLine("4. entries: text never cut, status changes recorded");
    {
        var m = new ProjectMemory("wf", null);
        Check(m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, new string('k', 2500), "app", "k1") is null, "a long entry is remembered");
        var e = m.Entries[0];
        Check(e.Id == "E1" && e.Text.Length == 2500, "its text is kept whole");
        Check(m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, new string('k', ProjectMemory.MaxEntryText + 1), "app", "k9") is { } tooLong && tooLong.Contains("never cut") && m.Entries.Count == 1,
              "an entry over the limit is refused, not cut");
        Check(m.SetStatus("E1", MemoryStatus.Outdated, "user") is null && m.Entries[0].Status == MemoryStatus.Outdated && m.Entries[0].StatusBy == "user", "a status change records who made it");
        Check(m.SetStatus("E9", MemoryStatus.Verified, "user") is not null, "an unknown entry is refused");
        Check(m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "someone", "k2") is not null && m.Remember(MemoryLayer.Task, MemoryStatus.Verified, " ", "app", "k2") is not null && m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "app", "") is not null,
              "a bad source, an empty text or an empty key is refused");
        Check(m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "app", "k3", taskId: "task-1", refs: ["R7"]) is not null, "a ref to an ID that never existed is refused");

        Console.WriteLine("5. entries are never pruned");
        var full = new ProjectMemory("wf", null);
        for (var i = 0; i < ProjectMemory.MaxEntries; i++) full.Remember(MemoryLayer.Task, i == 0 ? MemoryStatus.Outdated : MemoryStatus.Assumed, "e" + i, "app", "k" + i);
        Check(full.Entries.Count == ProjectMemory.MaxEntries, $"{ProjectMemory.MaxEntries} entries");
        Check(full.Remember(MemoryLayer.Task, MemoryStatus.Assumed, "one more", "app", "more") is { } why && why.Contains("full") && full.Entries.Count == ProjectMemory.MaxEntries && full.Entries[0].Id == "E1",
              "the next one is refused and nothing is deleted");
    }

    Console.WriteLine("6. redaction");
    {
        var m = new ProjectMemory("wf", null);
        var secret = "sk-" + new string('a', 40);
        m.Commit("user", "key " + secret, [Add(Req, "R1", "Use the key " + secret + " for the API")]);
        m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "token " + secret, "app", "s");
        Check(!m.ToJson().Contains(secret), "no credential is stored (item, reason, entry)");
    }

    Console.WriteLine("7. round-trip and damaged JSON");
    {
        var m = new ProjectMemory("wf", "C:\\ws");
        m.Commit("user", "first", [Add(Req, "R1", "a"), Add(Req, "R2", "b")]);
        m.Commit("user", "second", [Rem(Req, "R2")]);
        m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "done", "app", "done:task-1", taskId: "task-1", refs: ["R1"], files: ["src/a.js"]);
        m.SetStatus("E1", MemoryStatus.Outdated, "user");
        var json = m.ToJson();
        var back = ProjectMemory.Parse(json, "wf", "C:\\ws");
        Check(back.ToJson() == json, "Parse(ToJson()) writes the same JSON");
        Check(back.NextId(Req) == "R3" && back.Blueprint.Single().Id == "R1" && back.Entries.Single().StatusBy == "user", "IDs, blueprint and entries are read back");
        back.Remember(MemoryLayer.Task, MemoryStatus.Assumed, "next", "app", "n");
        Check(back.Entries.Last().Id == "E2", "entry ids go on after a reload");

        void Damaged(string what, Action<JsonObject> spoil)
        {
            var node = JsonNode.Parse(json)!.AsObject();
            spoil(node);
            try { ProjectMemory.Parse(node.ToJsonString(), "wf", "C:\\ws"); Check(false, "refused: " + what); }
            catch (InvalidDataException ex) { Check(true, $"refused: {what} ({ex.Message})"); }
        }
        Damaged("revision 2 renumbered to 3", n => n["revisions"]![1]!["number"] = 3);
        Damaged("an update of an unknown ID", n => n["revisions"]![1]!["changes"]![0]!["op"] = "Update");
        Damaged("an entry counter below an entry", n => n["nextEntry"] = 1);
        Damaged("an entry with a bad source", n => n["entries"]![0]!["source"] = "mallory");
        try { ProjectMemory.Parse("{", "wf", null); Check(false, "malformed JSON is refused"); }
        catch (InvalidDataException) { Check(true, "malformed JSON is refused"); }
    }

    Console.WriteLine("8. split");
    {
        var parts = RequirementText.Split("Intro text\nmore\n\n- a\n* b\n1. c\n2) d\n# Title");
        Check(parts.Select(p => p.Text).SequenceEqual(["Intro text more", "a", "b", "c", "d", "Title"]), "paragraphs, bullets, numbers and headings: " + string.Join(" | ", parts.Select(p => p.Text)));
        Check(parts.Select(p => p.Line).SequenceEqual([1, 4, 5, 6, 7, 8]), "each item knows the line it starts on");
        Check(RequirementText.Split("- a\n  continued\n## Next\ntext").Select(p => p.Text).SequenceEqual(["a continued", "Next", "text"]), "a continuation line joins its bullet; a heading stands alone");
        Check(RequirementText.Split("  \n\n").Count == 0, "blank text has no items");
    }

    string Texts(ProjectMemory m) => string.Join(" | ", m.Blueprint.Select(i => i.Id + "=" + i.Text));
    const string Shop = "- Users can register\n- Users can log out of the shop\n- Admins manage products";

    Console.WriteLine("9. sync");
    {
        var m = new ProjectMemory("wf", null);
        Check(m.SyncRequirements(Shop, "user") is null && Texts(m) == "R1=Users can register | R2=Users can log out of the shop | R3=Admins manage products" && m.Revisions[0].Reason == "Requirements captured",
              "the first sync captures R1..R3: " + Texts(m));
        Check(m.Blueprint.All(i => i.Kind == BlueprintKind.Requirement && i.Status == MemoryStatus.Assumed && i.Essential), "extracted is Assumed (and essential), never Verified");
        m.SyncRequirements(Shop, "user");
        Check(m.Revisions.Count == 1, "the same text again makes no revision");
        m.SyncRequirements(Shop.Replace("- Admins manage products", "- Admins manage products and prices"), "user");
        var edit = m.Revisions.Last();
        Check(m.Revisions.Count == 2 && edit.Reason == "Requirements changed: 1 edited, 0 added, 0 removed" && edit.Changes.Count == 1 && edit.Changes[0] is { Op: ChangeOp.Update, Id: "R3" },
              "edit keeps ID: one Update of R3, no Add: " + string.Join(", ", edit.Changes.Select(c => c.Op + " " + c.Id)));

        Console.WriteLine("10. reorder, rewrite, whitespace and bullet style");
        var reordered = "- Admins manage products and prices\n- Users can log out of the shop\n- Users can register";
        m.SyncRequirements(reordered, "user");
        Check(m.Revisions.Count == 2, "reorder keeps IDs: no revision");
        m.SyncRequirements(reordered.Replace("\n", "\r\n").Replace("- ", "*   ") + "   \r\n", "user");
        Check(m.Revisions.Count == 2, "whitespace and bullet style are not changes");
        m.SyncRequirements("- Admins manage products and prices\n- Orders ship within two days\n- Users can register", "user");
        var rewrite = m.Revisions.Last();
        Check(rewrite.Changes.Count == 2 && rewrite.Changes.Any(c => c is { Op: ChangeOp.Remove, Id: "R2" }) && rewrite.Changes.Any(c => c is { Op: ChangeOp.Add, Id: "R4" }),
              "rewrite is a new ID: R2 removed, R4 added: " + string.Join(", ", rewrite.Changes.Select(c => c.Op + " " + c.Id)));
        Check(m.Revisions[0].SourceText == Shop && m.Revisions.Last().SourceText!.Contains("two days"), "original kept: revision 1 holds the first text, each revision its own");
        var dup = new ProjectMemory("wf", null);
        dup.SyncRequirements("- same\n- same", "user");
        Check(dup.Blueprint.Count == 1, "duplicate lines count once");
    }

    Console.WriteLine("11. limits and redaction");
    {
        var m = new ProjectMemory("wf", null);
        var tooLong = m.SyncRequirements("- fine\n- " + new string('x', ProjectMemory.MaxRequirementText + 1), "user");
        Check(tooLong is not null && tooLong.Contains("line 2") && m.Revisions.Count == 0, "a 50,001-char requirement is refused, naming its line; nothing is committed: " + tooLong);
        var many = string.Join("\n", Enumerable.Range(1, ProjectMemory.MaxRequirements + 1).Select(i => "- r" + i));
        Check(m.SyncRequirements(many, "user") is not null && m.Revisions.Count == 0, "2,001 requirements are refused");
        var secret = "- The API key is sk-" + new string('b', 40);
        m.SyncRequirements(secret, "user");
        Check(m.Revisions.Count == 1 && !m.ToJson().Contains("sk-" + new string('b', 40)), "a credential in a requirement is stored redacted");
        m.SyncRequirements(secret, "user");
        Check(m.Revisions.Count == 1, "redacted requirement is stable: the same text makes no new revision");
    }

    var agents = new HashSet<string> { "agent-1", "agent-2", "agent-3" };
    TaskBoard NewBoard()
    {
        var b = new TaskBoard("wf", null);
        b.SetTeam("agent-1", ["agent-2"], "agent-3", agents);
        b.Add(new TaskInput("Catalog page", "", TaskPriority.Medium, ["shows products"], [], "agent-2", TaskState.Pending), agents, out _);
        b.Add(new TaskInput("Checkout", "", TaskPriority.Medium, ["pays"], [], "agent-2", TaskState.Pending), agents, out _);
        return b;
    }
    // a task's entries are keyed by its identity (done:task-1@<created>): "done:task-1" finds the latest of task-1
    bool Is(ProjectMemoryEntry e, string key) => e.Key == key || e.Key.StartsWith(key + "@", StringComparison.Ordinal);
    ProjectMemoryEntry? ByKey(ProjectMemory m, string key) => m.Entries.LastOrDefault(e => Is(e, key));

    Console.WriteLine("12. plan lifecycle");
    {
        var (b, m) = (NewBoard(), new ProjectMemory("wf", null));
        (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, "PLAN A");
        Check(m.Observe(b) && ByKey(m, "plan") is { Layer: MemoryLayer.Architecture, Status: MemoryStatus.Proposed, Text: "PLAN A" }, "a plan waiting for approval is Proposed");
        (b.Project.Status, b.Project.Phase) = (ProjectStatus.Running, ProjectPhase.Execution);
        m.Observe(b);
        Check(ByKey(m, "plan") is { Status: MemoryStatus.Approved, StatusBy: "user" } && m.Entries.Count(e => e.Key == "plan") == 1, "once executing, the same entry is Approved by the person (approval is not verification)");
        b.Project.Plan = "PLAN B";
        m.Observe(b);
        var plans = m.Entries.Where(e => e.Key == "plan").ToList();
        Check(plans.Count == 2 && plans[0].Status == MemoryStatus.Outdated && plans[1] is { Status: MemoryStatus.Approved, Text: "PLAN B" }, "a new plan text makes the old one Outdated");

        var (b2, m2) = (NewBoard(), new ProjectMemory("wf", null));
        (b2.Project.Status, b2.Project.Phase, b2.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, "PLAN X");
        m2.Observe(b2);
        (b2.Project.Status, b2.Project.Phase, b2.Project.Plan, b2.Project.PlanFeedback) = (ProjectStatus.Running, ProjectPhase.Architect, null, "smaller");
        m2.Observe(b2);
        Check(ByKey(m2, "plan") is { Status: MemoryStatus.Outdated, StatusBy: "user" }, "a rejected plan is Outdated");

        var (b3, m3) = (NewBoard(), new ProjectMemory("wf", null));
        (b3.Project.Status, b3.Project.Phase, b3.Project.Plan) = (ProjectStatus.Running, ProjectPhase.Execution, "PLAN R");
        m3.Observe(b3);
        b3.ResetProject();
        m3.Observe(b3);
        Check(ByKey(m3, "plan") is { Status: MemoryStatus.Outdated }, "a reset project's plan is Outdated");

        // the real flow: Reset saves an Idle board that nobody observes; Start then makes it Running at the Architect with no plan
        var (b4, m4) = (NewBoard(), new ProjectMemory("wf", null));
        foreach (var t in b4.Tasks) t.State = TaskState.Completed;
        (b4.Project.Status, b4.Project.Phase, b4.Project.Plan, b4.Project.FinalFeedback) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, "PLAN S", "checkout is missing");
        m4.Observe(b4);
        b4.ResetProject();
        b4.BeginProject();
        m4.Observe(b4);
        Check(ByKey(m4, "plan") is { Status: MemoryStatus.Outdated } && m4.Entries.Single(e => e.Key.StartsWith("final:")).Status == MemoryStatus.Outdated,
              "reset then Start (never observed while Idle): the old plan and the old final-review problems are Outdated");
        (b4.Project.Phase, b4.Project.Plan) = (ProjectPhase.Planning, "PLAN S");
        m4.Observe(b4);
        Check(ByKey(m4, "plan") is { Status: MemoryStatus.Proposed, Text: "PLAN S" } && m4.Entries.Count(e => e.Key == "plan") == 2, "the same plan text in the new project is a new Proposed entry");
    }

    Console.WriteLine("13. tasks");
    {
        var (b, m) = (NewBoard(), new ProjectMemory("wf", null));
        b.Start("task-1"); b.Submit("task-1", "done"); b.Approve("task-1");
        m.Observe(b);
        Check(ByKey(m, "done:task-1") is { Layer: MemoryLayer.Task, Status: MemoryStatus.Verified, TaskId: "task-1", Text: "task-1 completed (approved by the Reviewer): Catalog page" }, "a task the Reviewer approved is a Verified task entry");
        b.SetState("task-1", TaskState.Pending);
        Check(!b.Get("task-1")!.ReviewApproved, "a task started over loses its approval");
        b.Get("task-1")!.ReviewApproved = true;
        m.Observe(b);
        Check(ByKey(m, "done:task-1") is { Status: MemoryStatus.Outdated }, "un-completed task: its entry is Outdated");
        b.Get("task-1")!.State = TaskState.Completed;
        m.Observe(b);
        Check(m.Entries.Count(e => Is(e, "done:task-1")) == 2 && ByKey(m, "done:task-1") is { Status: MemoryStatus.Verified }, "completed again: a new Verified entry (the old one stays Outdated)");
        b.Delete("task-1", out _);
        Check(m.Observe(b) && ByKey(m, "done:task-1") is { Status: MemoryStatus.Outdated }, "a deleted task's entry is Outdated");
        (b.Get("task-2")!.State, b.Get("task-2")!.Note) = (TaskState.Blocked, "sent back 3 times");
        m.Observe(b);
        Check(ByKey(m, "blocked:task-2") is { Layer: MemoryLayer.Knowledge, Status: MemoryStatus.Verified, Text: "task-2 is Blocked: sent back 3 times" }, "a Blocked task is a known issue");
        b.Get("task-2")!.State = TaskState.Pending;
        m.Observe(b);
        Check(ByKey(m, "blocked:task-2") is { Status: MemoryStatus.Outdated }, "back to Pending: the issue is Outdated");

        // no Reviewer approval: never Verified, and the text claims none
        var (hb, hm) = (NewBoard(), new ProjectMemory("wf", null));
        hb.SetState("task-1", TaskState.Completed);
        hb.Start("task-2"); hb.Submit("task-2", "done"); hb.DeferReview("task-2", integrate: false);
        hm.Observe(hb);
        Check(ByKey(hm, "done:task-1") is { Status: MemoryStatus.Assumed, Text: "task-1 completed (no Reviewer approval recorded): Catalog page" }
              && ByKey(hm, "done:task-2") is { Status: MemoryStatus.Assumed, Text: "task-2 completed (its review is left to the final review): Checkout" },
              "a task completed by hand, or with its review deferred, is Assumed: " + string.Join(" | ", hm.Entries.Select(e => e.Status + " " + e.Text)));
    }

    Console.WriteLine("14. idempotent, and the project's own facts");
    {
        var (b, m) = (NewBoard(), new ProjectMemory("wf", null));
        b.Get("task-1")!.State = TaskState.Completed;
        (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.Running, ProjectPhase.Execution, "PLAN");
        Check(m.Observe(b), "the first observe records");
        var count = m.Entries.Count;
        Check(!m.Observe(b) && m.Entries.Count == count, "the second changes nothing");
        (b.Project.Status, b.Project.FinalFeedback) = (ProjectStatus.NeedsAttention, "checkout is missing");
        m.Observe(b); m.Observe(b);
        Check(m.Entries.Count(e => e.Key.StartsWith("final:")) == 1 && m.Entries.Single(e => e.Key.StartsWith("final:")) is { Layer: MemoryLayer.Knowledge, Text: "Final review found problems: checkout is missing" },
              "a final review's problems are one known issue");
        (b.Project.Status, b.Project.Phase, b.Project.CompletedAt, b.Project.FinalFeedback) = (ProjectStatus.Completed, ProjectPhase.Done, new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), null);
        m.Observe(b); m.Observe(b);
        Check(m.Entries.Count(e => e.Layer == MemoryLayer.ProjectState && e.Text == "Project completed") == 1, "a completed project is one ProjectState entry");
    }

    Console.WriteLine("14b. redaction never changes where one requirement ends and the next begins");
    {
        var m = new ProjectMemory("wf", null);
        m.SyncRequirements("- The CLI accepts --token" + NL + "- Users log in", "user");
        Check(m.Blueprint.Count == 2 && m.Blueprint[1].Text == "Users log in", "two bullets stay two requirements: " + Texts(m));
    }

    Console.WriteLine("18. an ID is kept only when the match is reliable");
    {
        string Ops(BlueprintRevision r) => string.Join(", ", r.Changes.Select(c => c.Op + " " + c.Id));
        var m = new ProjectMemory("wf", null);
        m.SyncRequirements("- The app must support login" + NL + "- The app must support export", "user");
        m.SyncRequirements("- The app must support login" + NL + "- The app must support search", "user");
        Check(Ops(m.Revisions.Last()) == "Add R3, Remove R2", "export -> search shares only boilerplate: a new requirement, not an edit of R2: " + Ops(m.Revisions.Last()));

        var tie = new ProjectMemory("wf", null);
        tie.SyncRequirements("- Admins can export the monthly sales report as PDF" + NL + "- Admins can export the monthly sales report as CSV", "user");
        tie.SyncRequirements("- Admins can export the monthly sales report as XLSX", "user");
        Check(Ops(tie.Revisions.Last()) == "Add R3, Remove R1, Remove R2", "a line as close to R1 as to R2 is ambiguous: a new ID, never a guess: " + Ops(tie.Revisions.Last()));

        var clear = new ProjectMemory("wf", null);
        clear.SyncRequirements("- Users can create orders from the cart" + NL + "- Users can delete saved addresses", "user");
        clear.SyncRequirements("- Users can create orders from the cart page", "user");
        Check(Ops(clear.Revisions.Last()) == "Update R1, Remove R2" && clear.Revisions.Last().Reason == "Requirements changed: 1 edited, 0 added, 1 removed",
              "a clear edit keeps its ID, and the revision says what was edited: " + Ops(clear.Revisions.Last()) + " / " + clear.Revisions.Last().Reason);

        var moved = new ProjectMemory("wf", null);
        moved.SyncRequirements("- Users can register" + NL + "- Admins log in", "user");
        moved.SyncRequirements("- ADMINS LOG IN." + NL + "- Users can register", "user");
        Check(Ops(moved.Revisions.Last()) == "Update R2", "the same words moved (case and punctuation aside) keep their ID: " + Ops(moved.Revisions.Last()));
    }

    Console.WriteLine("19. a task's entries belong to that task, not to its number");
    {
        var (b, m) = (NewBoard(), new ProjectMemory("wf", null));
        (b.Get("task-1")!.State, b.Get("task-1")!.CreatedAt, b.Get("task-1")!.ReviewApproved) = (TaskState.Completed, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), true);
        m.Observe(b);
        var again = NewBoard();                                   // the board was deleted and made again: task-1 is another task
        (again.Get("task-1")!.State, again.Get("task-1")!.CreatedAt, again.Get("task-1")!.Title, again.Get("task-1")!.ReviewApproved) = (TaskState.Completed, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), "Login", true);
        m.Observe(again);
        var entries = m.Entries.Where(e => Is(e, "done:task-1")).ToList();
        Check(entries.Count == 2 && entries[0].Status == MemoryStatus.Outdated && entries[1] is { Status: MemoryStatus.Verified } && entries[1].Text.EndsWith("Login"),
              "a reused task number: the old task's entry is Outdated, the new task gets its own: " + string.Join(" | ", entries.Select(e => e.Status + " " + e.Text)));
        var legacy = new ProjectMemory("wf", null);
        legacy.Remember(MemoryLayer.Task, MemoryStatus.Verified, "task-1 completed (approved by the Reviewer): Catalog page", "app", "done:task-1", "task-1");
        legacy.Observe(b);
        Check(legacy.Entries[0].Status == MemoryStatus.Outdated && legacy.Entries.Count(e => e.Status == MemoryStatus.Verified && Is(e, "done:task-1")) == 1,
              "an entry of the previous version (no task identity) is replaced by one with it");
    }

    Console.WriteLine("20. a loaded file is validated: no unsupported Verified, no unredacted credential");
    {
        var secret = "sk-" + new string('c', 40);
        var m = new ProjectMemory("wf", null);
        m.SyncRequirements("- a", "user");
        m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "a note", "app", "note1");
        m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "task-1 completed", "app", "done:task-1@1", "task-1");
        Check(m.Remember(MemoryLayer.Knowledge, MemoryStatus.Verified, "a claim", "app", "note2") is not null && m.SetStatus("E1", MemoryStatus.Verified, "user") is not null,
              "only what the app derives from the board can be Verified (Remember and SetStatus refuse the rest)");
        Check(m.Commit("user", "x", [new() { Op = ChangeOp.Add, Kind = Req, Id = "R2", Text = "b", Status = MemoryStatus.Verified }]) is not null, "a Verified blueprint item is refused (no evidence is recorded yet)");
        var node = JsonNode.Parse(m.ToJson())!.AsObject();
        node["revisions"]![0]!["changes"]![0]!["status"] = "Verified";
        node["entries"]![0]!["status"] = "Verified";
        node["entries"]![0]!["text"] = "use " + secret;
        var back = ProjectMemory.Parse(node.ToJsonString(), "wf", null);
        Check(back.Blueprint.Single().Status == MemoryStatus.Assumed, "a requirement made Verified by hand is read as Assumed");
        Check(back.Entries[0] is { Status: MemoryStatus.Assumed, StatusBy: "app" } && back.Entries[1].Status == MemoryStatus.Verified, "a hand-made Verified note is read as Assumed; the app's own fact stays Verified");
        Check(!back.ToJson().Contains(secret), "a credential written into the file is redacted on load");
        Check(back.LoadCorrections.Count == 3, "each correction is reported: " + string.Join(" / ", back.LoadCorrections));

        Console.WriteLine("21. nothing authoritative is cut");
        var b = NewBoard();
        (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, string.Concat(Enumerable.Repeat("step ", 6_000)) + "END");
        var pm = new ProjectMemory("wf", null);
        pm.Observe(b);
        Check(ByKey(pm, "plan") is { } plan && plan.Text.Length == 30_003 && plan.Text.EndsWith("END"), "a 30,000-character plan is kept whole");
        Check(pm.Commit("user", new string('r', ProjectMemory.MaxReason + 1), [Add(Req, "R1", "x")]) is { } why && why.Contains("reason"), "an over-long reason is refused, not cut");
        pm.Commit("user", "add", [Add(Req, "R1", "x")]);
        pm.Commit("user", "drop", [Rem(Req, "R1")]);
        var removal = JsonNode.Parse(pm.ToJson())!["revisions"]![1]!["changes"]![0]!.AsObject();
        Check(!removal.ContainsKey("status") && !removal.ContainsKey("text"), "a removal is stored without a status or text: " + removal.ToJsonString());
    }

    Console.WriteLine("22. the Architect's contract becomes the blueprint: Proposed, then Approved by the person - never Verified");
    {
        ArchitectContract Arch(string name = "Cart") => new("A shop.", [new ArchComponent(name, "holds items", ["R1"], ["src/cart.ts"])], [new ArchInterface("CartApi", ["Cart", "UI"], "REST")],
            [new ArchDataItem("Item", "id, price")], [new ArchDecision("TypeScript", "typed", ["R1"])], [new ArchConstraint("No secrets in the client", "security"), new ArchConstraint("ESLint", "convention")],
            new ArchCommands("", "npm test", ""), [], []);
        BlueprintItem? Item(ProjectMemory mm, string id) => mm.Blueprint.FirstOrDefault(i => i.Id == id);
        var m = new ProjectMemory("wf", null);
        m.SyncRequirements("- Build the shop\n- Pay", "user");
        Check(m.CommitArchitecture(Arch(), "agent-1/architect") is null && m.Revisions.Last() is { Author: "agent-1/architect", Reason: ProjectMemory.ArchitectReason }, "the contract is one revision by the Architect");
        Check(Item(m, "C1") is { Text: "Cart: holds items", Status: MemoryStatus.Proposed } c1 && c1.Refs.SequenceEqual(["R1"]) && c1.Files.SequenceEqual(["src/cart.ts"])
              && Item(m, "D1") is { Status: MemoryStatus.Proposed } d1 && d1.Refs.SequenceEqual(["R1"]) && Item(m, "I1") is not null && Item(m, "M1") is not null,
              "components, decisions, interfaces and the data model are Proposed items, with their requirement refs and files");
        Check(Item(m, "K1") is { Essential: true, Status: MemoryStatus.Proposed } && Item(m, "K2") is { Essential: false }, "a security constraint is essential, a convention is not");
        Check(m.CommitArchitecture(Arch("Basket"), "agent-1/architect") is null && Item(m, "C1") is null && Item(m, "C2") is { Text: "Basket: holds items" } && Item(m, "K3") is not null && m.Blueprint.Count(i => i.Kind == Req) == 2,
              "a new contract replaces the items with new IDs (never reused); the requirements stay");
        Check(m.CheckArchitecture(Arch() with { Components = [new ArchComponent("X", new string('r', 5000), [], [])] }) is { } tooLong && tooLong.Contains("4000"), "a contract that cannot be recorded is found before it is committed: " + m.CheckArchitecture(Arch() with { Components = [new ArchComponent("X", new string('r', 5000), [], [])] }));

        // through the board: Observe commits the contract with the plan, approves it with the person, removes it with a rejection
        var (b, mm) = (NewBoard(), new ProjectMemory("wf", null));
        mm.SyncRequirements("- Build the shop\n- Pay", "user");
        (b.Project.Status, b.Project.Phase, b.Project.ArchitectId, b.Project.Architecture, b.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, "agent-1", Contracts.ToJson(Arch()), Contracts.Render(Arch()));
        mm.Observe(b);
        var revisions = mm.Revisions.Count;
        Check(mm.Revisions.Last().Reason == ProjectMemory.ArchitectReason && Item(mm, "C1") is { Status: MemoryStatus.Proposed } && ByKey(mm, "plan") is { Status: MemoryStatus.Proposed },
              "the board's contract is committed together with the plan entry (one save: a lost write is caught up, never doubled)");
        Check(!mm.Observe(b) && mm.Revisions.Count == revisions, "observing again changes nothing");
        (b.Project.Status, b.Project.Phase) = (ProjectStatus.Running, ProjectPhase.Execution);
        mm.Observe(b);
        Check(mm.Revisions.Last() is { Reason: ProjectMemory.ApprovedReason, Author: "user" } && mm.Blueprint.Where(i => i.Kind != Req).All(i => i.Status == MemoryStatus.Approved)
              && mm.Blueprint.Where(i => i.Kind == Req).All(i => i.Status == MemoryStatus.Assumed) && ByKey(mm, "plan") is { Status: MemoryStatus.Approved, StatusBy: "user" },
              "the person's approval makes the Architect's items Approved (the requirements stay Assumed)");
        Check(!mm.Observe(b) && mm.Revisions.Count == revisions + 1 && !mm.Blueprint.Any(i => i.Status == MemoryStatus.Verified), "once, and nothing is Verified");

        var (b2, m2) = (NewBoard(), new ProjectMemory("wf", null));
        m2.SyncRequirements("- Build the shop\n- Pay", "user");
        b2.Add(new TaskInput("Proposed task", "", TaskPriority.Low, ["x"], [], null, TaskState.Proposed), null, out _);
        (b2.Project.Status, b2.Project.Phase, b2.Project.ArchitectId, b2.Project.Architecture, b2.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, "agent-1", Contracts.ToJson(Arch()), Contracts.Render(Arch()));
        m2.Observe(b2);
        Check(b2.RejectPlan("smaller") is null && b2.Project.Architecture is null, "a rejected plan takes the contract off the board");
        m2.Observe(b2);
        Check(m2.Revisions.Last() is { Reason: ProjectMemory.OutdatedReason, Author: "app" } && m2.Blueprint.All(i => i.Kind == Req) && ByKey(m2, "plan") is { Status: MemoryStatus.Outdated },
              "and the memory removes its items (Plan outdated)");
        (b2.Project.Architecture, b2.Project.Plan, b2.Project.Phase, b2.Project.Status) = (Contracts.ToJson(Arch("Basket")), Contracts.Render(Arch("Basket")), ProjectPhase.PlanApproval, ProjectStatus.AwaitingApproval);
        m2.Observe(b2);
        Check(Item(m2, "C2") is { Text: "Basket: holds items", Status: MemoryStatus.Proposed } && Item(m2, "C1") is null, "the next plan's items get new IDs");

        // a contract on the board that the blueprint cannot record (a file changed by hand) is reported, never dropped in silence
        var (bw, mw) = (NewBoard(), new ProjectMemory("wf", null));
        mw.SyncRequirements("- Build the shop\n- Pay", "user");
        var wide = Arch() with { Interfaces = [new ArchInterface("CartApi", [.. Enumerable.Range(0, 5).Select(i => $"P{i}" + new string('p', 250))], new string('d', 3000))] };
        (bw.Project.Status, bw.Project.Phase, bw.Project.ArchitectId, bw.Project.Architecture, bw.Project.Plan) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval, "agent-1", Contracts.ToJson(wide), Contracts.Render(wide));
        Exception? refused = null;
        try { mw.Observe(bw); } catch (Exception ex) { refused = ex; }
        Check(refused is InvalidOperationException && refused.Message.Contains("4000") && ByKey(mw, "plan") is { Status: MemoryStatus.Proposed },
              "the Architect's items that cannot be recorded are reported (the plan entry is kept): " + refused?.Message);

        // the rules hold at runtime
        Check(m2.Commit("app", ProjectMemory.ApprovedReason, [new() { Op = ChangeOp.Update, Kind = BlueprintKind.Component, Id = "C2", Text = "Basket: holds items", Status = MemoryStatus.Approved }]) is not null
              && m2.Commit("user", "looks right", [new() { Op = ChangeOp.Update, Kind = BlueprintKind.Component, Id = "C2", Text = "Basket: holds items", Status = MemoryStatus.Approved }]) is not null
              && m2.Commit("user", ProjectMemory.ApprovedReason, [new() { Op = ChangeOp.Update, Kind = Req, Id = "R1", Text = "Build the shop", Status = MemoryStatus.Approved }]) is not null,
              "Approved only by the person's plan approval, and never for a requirement");
        Check(m2.Remember(MemoryLayer.Knowledge, MemoryStatus.Verified, "problems", "app", "final:abc") is not null && m2.Remember(MemoryLayer.Knowledge, MemoryStatus.Approved, "x", "app", "note") is not null,
              "a final review's claims are never Verified, and only the plan can be Approved");
        var (b3, m3) = (NewBoard(), new ProjectMemory("wf", null));
        (b3.Project.Status, b3.Project.Phase, b3.Project.Plan, b3.Project.FinalFeedback) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, "PLAN", "checkout is missing");
        m3.Observe(b3);
        Check(m3.Entries.Single(e => e.Key.StartsWith("final:")).Status == MemoryStatus.Assumed, "the final review's problems are recorded as Assumed (an agent's claim)");

        // loading: an Approved item stands only when the person's approval made it so; files of Phase 1.1 are migrated quietly
        var approved = ProjectMemory.Parse(mm.ToJson(), "wf", null);
        Check(approved.Blueprint.Where(i => i.Kind != Req).All(i => i.Status == MemoryStatus.Approved) && approved.LoadCorrections.Count == 0, "the person's approval survives a save and a load");
        var forged = JsonNode.Parse(mm.ToJson())!;
        forged["revisions"]![1]!["changes"]![0]!["status"] = "Approved";   // the Architect's own revision, claiming approval
        var back = ProjectMemory.Parse(forged.ToJsonString(), "wf", null);
        Check(back.Revisions[1].Changes[0].Status == MemoryStatus.Proposed && back.LoadCorrections.Any(c => c.Contains("Approved")), "an item Approved in the file by anyone but the person's approval is read as Proposed, with a correction: " + string.Join(" ", back.LoadCorrections));
        var old = JsonNode.Parse(m3.ToJson())!;
        foreach (var e in old["entries"]!.AsArray()) e!["status"] = "Verified";   // what Phase 1.1 wrote: the approved plan and the final review's problems Verified
        var migrated = ProjectMemory.Parse(old.ToJsonString(), "wf", null);
        Check(ByKey(migrated, "plan") is { Status: MemoryStatus.Approved } && migrated.Entries.Single(e => e.Key.StartsWith("final:")).Status == MemoryStatus.Assumed && migrated.LoadCorrections.Count == 0,
              "a Phase 1.1 file: its Verified plan is Approved and its Verified final-review problems are Assumed, without a correction warning");
    }

    Console.WriteLine("15. the store: save and load");
    {
        var store = new ProjectMemoryStore(Path.Combine(temp, "own"));
        var ws = Path.Combine(temp, "workspace");
        Check(store.Load("shop", ws) is { Revisions.Count: 0, Entries.Count: 0 }, "no file: an empty memory");
        var m = store.Load("shop", ws);
        m.SyncRequirements("- a\n- b", "user");
        m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, "note", "app", "n");
        store.Save(m);
        var path = store.PathOf("shop", ws);
        Check(path == Path.Combine(temp, "own", "shop", "project", TaskStore.KeyOf(ws) + ".json") && File.Exists(path), "one file per project, in the workflow's project folder: " + path);
        Check(store.Load("shop", ws).ToJson() == m.ToJson(), "it loads back as saved");
        Check(!Directory.Exists(ws) || !Directory.EnumerateFiles(ws, "*", SearchOption.AllDirectories).Any(), "nothing is written in the workspace");
        try { store.PathOf("..\\evil", ws); Check(false, "a bad workflow name is refused"); }
        catch (ArgumentException) { Check(true, "a bad workflow name is refused"); }

        Console.WriteLine("16. a damaged file is refused and never overwritten");
        File.WriteAllText(path, "{ not json");
        try { store.Load("shop", ws); Check(false, "a damaged file is refused"); }
        catch (InvalidDataException ex) { Check(ex.Message.Contains("damaged") && ex.Message.Contains(path), "a damaged file is refused, naming the file: " + ex.Message); }
        Check(File.ReadAllText(path) == "{ not json", "its bytes are unchanged");
        File.WriteAllText(path, m.ToJson());
        File.WriteAllText(path + ".tmp", "half a write");
        Check(store.Load("shop", ws).ToJson() == m.ToJson(), "a leftover .tmp of an interrupted write is ignored");
        store.Save(m);
        Check(store.Load("shop", ws).ToJson() == m.ToJson(), "and the next save goes through");
    }

    Console.WriteLine("17. the board listing ignores the store; deleting the workflow removes it");
    {
        var board = NewBoard();
        TaskStore.Save(board);
        var m = ProjectMemoryStore.Default.Load("wf", null);
        m.SyncRequirements("- a", "user");
        ProjectMemoryStore.Default.Save(m);
        var path = ProjectMemoryStore.Default.PathOf("wf", null);
        var bytes = File.ReadAllBytes(path);
        Check(TaskStore.CountTasks("wf") == 2, "CountTasks counts only the board's tasks");
        TaskStore.UnassignMissingAgents("wf", ["agent-1"]);
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "UnassignMissingAgents never touches the store");
        TaskStore.DeleteWorkflow("wf");
        Check(!File.Exists(path), "DeleteWorkflow removes the store with the board");
    }

    Console.WriteLine("23. memory updates from the Developer's validated report, and freshness by file hashes");
    {
        Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }
        var ws = Path.Combine(temp, "ws23");
        Directory.CreateDirectory(Path.Combine(ws, "src"));
        File.WriteAllText(Path.Combine(ws, "src", "a.ts"), "A");
        File.WriteAllText(Path.Combine(ws, "src", "b.ts"), "B");
        var (b, m) = (NewBoard(), new ProjectMemory("wf", ws));
        void Complete(string id, params string[] files)
        {
            b.Start(id); b.Submit(id, "done");
            b.Get(id)!.Report = new DeveloperReport("done", "did it", files, [], [], ["only EUR"], ["no refunds yet"], "");
            b.Approve(id);
        }
        Complete("task-1", "src/a.ts", "src/missing.ts");
        m.Observe(b);
        var issues = m.Entries.Where(e => e.Key.StartsWith("issue:")).ToList();
        Check(issues.Count == 2 && issues.All(e => e is { Layer: MemoryLayer.Knowledge, Status: MemoryStatus.Assumed, TaskId: "task-1" }) && issues.Any(e => e.Text == "task-1 open issue (reported by its Developer): no refunds yet")
              && issues.Any(e => e.Text == "task-1 limitation (reported by its Developer): only EUR"), "a completed task's open issues and limitations are Assumed knowledge: " + string.Join(" | ", issues.Select(e => e.Text)));
        Check(!m.Observe(b) && m.Entries.Count(e => e.Key.StartsWith("issue:")) == 2, "recorded once");
        var done = ByKey(m, "done:task-1")!;
        Check(done.Files.SequenceEqual(["src/a.ts", "src/missing.ts"]) && done.Hashes is { Count: 1 } h && h.ContainsKey("src/a.ts") && h["src/a.ts"].Length == 64,
              "the done entry names the report's files and keeps the hash of each that exists");
        Check(m.Refresh() == 0 && ByKey(m, "done:task-1") is { Status: MemoryStatus.Verified }, "nothing changed: still Verified");

        File.WriteAllText(Path.Combine(ws, "src", "a.ts"), "A changed");
        Check(m.Refresh() == 1 && ByKey(m, "done:task-1") is { Status: MemoryStatus.Outdated, OutdatedBecause: { } why } && why.Contains("src/a.ts"), "a changed file makes the entry Outdated, saying which");
        Check(m.Refresh() == 0, "refreshing again changes nothing");
        m.Observe(b);
        Check(m.Entries.Count(e => Is(e, "done:task-1")) == 1, "the task is not verified again by the next observation: only a new completion does that");
        b.Get("task-1")!.UpdatedAt = DateTime.UtcNow.AddMinutes(1);   // touched without completing again (its title edited, its worktree removed)
        m.Observe(b);
        Check(m.Entries.Count(e => Is(e, "done:task-1")) == 1 && ByKey(m, "done:task-1") is { Status: MemoryStatus.Outdated }, "an edit of the completed task does not verify it again either");

        Complete("task-2", "src/b.ts");
        m.Observe(b);
        File.Delete(Path.Combine(ws, "src", "b.ts"));
        Check(m.Refresh() == 1 && ByKey(m, "done:task-2") is { Status: MemoryStatus.Outdated, OutdatedBecause: { } gone } && gone.Contains("src/b.ts"), "a removed file too (never an exception)");

        b.SetState("task-1", TaskState.Pending);
        m.Observe(b);
        Check(m.Entries.Where(e => e.Key.StartsWith("issue:") && e.TaskId == "task-1").All(e => e.Status == MemoryStatus.Outdated), "a task started over: its issues are Outdated");
        Complete("task-1", "src/a.ts");
        m.Observe(b);
        Check(m.Entries.Count(e => Is(e, "done:task-1")) == 2 && ByKey(m, "done:task-1") is { Status: MemoryStatus.Verified }, "completed again (and approved): verified again, with the new hashes");

        var back = ProjectMemory.Parse(m.ToJson(), "wf", ws);
        Check(back.Entries.Single(e => e.Id == done.Id) is { Status: MemoryStatus.Outdated, OutdatedBecause: not null, Hashes.Count: 1 }, "the hashes and the reason survive a save and a load");
        var bad = System.Text.Json.Nodes.JsonNode.Parse(m.ToJson())!;
        bad["entries"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == done.Id)!["hashes"]!["src/a.ts"] = "not a hash";
        Check(Throws(() => ProjectMemory.Parse(bad.ToJsonString(), "wf", ws)) is InvalidDataException, "a damaged hash is refused on load");

        var (b2, m2) = (NewBoard(), new ProjectMemory("wf", ws));
        b2.Start("task-1"); b2.Submit("task-1", "done");
        b2.Get("task-1")!.Report = new DeveloperReport("done", "x", ["../outside.ts", "C:/abs.ts"], [], [], [], [], "");
        b2.Approve("task-1");
        File.WriteAllText(Path.Combine(temp, "outside.ts"), "O");
        m2.Observe(b2);
        Check(ByKey(m2, "done:task-1") is { Files.Count: 0, Hashes: null }, "a path that leaves the workspace is never recorded nor hashed");
        m2.Remember(MemoryLayer.Task, MemoryStatus.Verified, "task-9 completed", "app", "done:task-9@1", "task-9");
        Check(m2.Refresh() == 0 && ByKey(m2, "done:task-9") is { Status: MemoryStatus.Verified }, "an entry without hashes (an older file) is never outdated by freshness");
        // files changed outside the app (Phase 4): found by the checkpoints' comparison, they outdate the entries that name them - also those without hashes
        var (bx, mx) = (NewBoard(), new ProjectMemory("wf", null));
        bx.Start("task-1"); bx.Submit("task-1", "done");
        bx.Get("task-1")!.Report = new DeveloperReport("done", "x", ["src/a.ts", "./src/b.ts"], [], [], ["limit"], [], "");
        bx.Approve("task-1");
        mx.Observe(bx);
        Check(ByKey(mx, "done:task-1") is { Status: MemoryStatus.Verified, Hashes: null } && mx.MarkOutdatedForFiles(["docs/other.md", "../x"], "r") == 0, "unrelated outside changes outdate nothing");
        var outdated = mx.MarkOutdatedForFiles(["src/B.ts"], "changed outside the app since checkpoint C2");
        Check(outdated >= 1 && ByKey(mx, "done:task-1") is { Status: MemoryStatus.Outdated, StatusBy: "app", OutdatedBecause: "changed outside the app since checkpoint C2" } && mx.MarkOutdatedForFiles(["src/b.ts"], "again") == 0,
              "an outside change outdates the entry that names the file (without hashes too), once, with the reason");
        var (bp, mp) = (NewBoard(), new ProjectMemory("wf", ws));
        bp.SetIsolation(true, 2);
        bp.Start("task-1"); bp.Submit("task-1", "done");
        bp.Get("task-1")!.Report = new DeveloperReport("done", "x", ["src/a.ts"], [], [], [], [], "");
        bp.ApproveForIntegration("task-1"); bp.MarkIntegrated("task-1", null);
        mp.Observe(bp);
        Check(ByKey(mp, "done:task-1") is { Status: MemoryStatus.Verified, Hashes: null }, "Parallel (worktrees): the work is in the integration worktree, not the workspace - no hashes, never outdated by freshness");
        var (b3, m3) = (NewBoard(), new ProjectMemory("wf", ws));
        b3.SetState("task-1", TaskState.Completed);
        m3.Observe(b3);
        Check(!m3.Entries.Any(e => e.Key.StartsWith("issue:")), "a completed task without a validated report records no issue");
    }
}
finally
{
    try { Directory.Delete(temp, true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
