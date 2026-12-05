// Tests of the project memory (ProjectMemory, RequirementText, ProjectMemoryStore): the blueprint is the replay of append-only revisions, memory
// entries keep their text and change only their status, requirements are captured deterministically with stable IDs, the board is observed
// idempotently, and the store is a file of its own that a damaged copy never replaces. No agents, no network.
// Run: dotnet run --project tests/unit/ProjectMemory.Tests
using System.Text.Json.Nodes;

var temp = Path.Combine(Path.GetTempPath(), "aio-memory-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(temp, "tasks"));   // before anything touches TaskStore
Directory.CreateDirectory(temp);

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
            ("a file ..\\x", m.Commit("user", "x", [new() { Op = ChangeOp.Add, Kind = Req, Id = "R3", Text = "t", Files = ["..\\x"] }])),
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

    Console.WriteLine("4. entries: text cut, status changes recorded");
    {
        var m = new ProjectMemory("wf", null);
        Check(m.Remember(MemoryLayer.Knowledge, MemoryStatus.Assumed, new string('k', 2500), "app", "k1") is null, "a long entry is remembered");
        var e = m.Entries[0];
        Check(e.Id == "E1" && e.Text.EndsWith("… (cut)") && e.Text.Length < 2100, "its text is cut to the limit");
        Check(m.SetStatus("E1", MemoryStatus.Outdated, "user") is null && m.Entries[0].Status == MemoryStatus.Outdated && m.Entries[0].StatusBy == "user", "a status change records who made it");
        Check(m.SetStatus("E9", MemoryStatus.Verified, "user") is not null, "an unknown entry is refused");
        Check(m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "someone", "k2") is not null && m.Remember(MemoryLayer.Task, MemoryStatus.Verified, " ", "app", "k2") is not null && m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "app", "") is not null,
              "a bad source, an empty text or an empty key is refused");
        Check(m.Remember(MemoryLayer.Task, MemoryStatus.Verified, "x", "app", "k3", taskId: "task-1", refs: ["R7"]) is not null, "a ref to an ID that never existed is refused");

        Console.WriteLine("5. entries are never pruned");
        var full = new ProjectMemory("wf", null);
        for (var i = 0; i < ProjectMemory.MaxEntries; i++) full.Remember(MemoryLayer.Task, i == 0 ? MemoryStatus.Outdated : MemoryStatus.Verified, "e" + i, "app", "k" + i);
        Check(full.Entries.Count == ProjectMemory.MaxEntries, $"{ProjectMemory.MaxEntries} entries");
        Check(full.Remember(MemoryLayer.Task, MemoryStatus.Verified, "one more", "app", "more") is { } why && why.Contains("full") && full.Entries.Count == ProjectMemory.MaxEntries && full.Entries[0].Id == "E1",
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
        back.Remember(MemoryLayer.Task, MemoryStatus.Verified, "next", "app", "n");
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
        Check(m.Revisions.Count == 2 && edit.Reason == "Requirements changed" && edit.Changes.Count == 1 && edit.Changes[0] is { Op: ChangeOp.Update, Id: "R3" },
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
}
finally
{
    try { Directory.Delete(temp, true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
