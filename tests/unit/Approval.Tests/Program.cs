// Tests of Phase 5 that need no agents: the approval gates, external-action detection, the board's storage of modes, interventions and authorizations, the
// intervention queue and its application (feedback, priority, requirements, notes), the architecture diff, and the Project Chat's deterministic answers.
// Run: dotnet run --project tests/unit/Approval.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-approval-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
string Fresh(string name) { var d = Path.Combine(temp, name); Directory.CreateDirectory(d); return d; }
TaskBoard NewBoard(out string folder) { folder = Fresh("ws" + Guid.NewGuid().ToString("N")[..6]); return new TaskBoard("wf", folder); }
TaskInput In(string title, params string[] criteria) => new(title, "d", TaskPriority.Medium, criteria.Length == 0 ? ["works"] : criteria, [], null, TaskState.Pending);

Console.WriteLine("1. the gates");
{
    Check(ApprovalGates.PlanNeedsPerson(ApprovalMode.Supervised, false) && ApprovalGates.PlanNeedsPerson(ApprovalMode.Manual, false) && !ApprovalGates.PlanNeedsPerson(ApprovalMode.Autonomous, false), "only Autonomous approves a plan by itself");
    Check(ApprovalGates.PlanNeedsPerson(ApprovalMode.Autonomous, true), "the plan of an architecture change needs the person, also in Autonomous");
    Check(ApprovalGates.TaskNeedsAcceptance(ApprovalMode.Manual) && !ApprovalGates.TaskNeedsAcceptance(ApprovalMode.Supervised) && !ApprovalGates.TaskNeedsAcceptance(ApprovalMode.Autonomous), "only Manual holds an approved task for the person");
    var b = NewBoard(out _);
    Check(b.Project.Approval == ApprovalMode.Supervised && b.SetApproval(ApprovalMode.Autonomous) is null && b.Project.Approval == ApprovalMode.Autonomous && b.SetApproval((ApprovalMode)9) is not null, "the mode is Supervised by default, switchable, and validated");
}

Console.WriteLine("2. external actions");
{
    string[] named = ["git push origin main", "Deploy the app to production", "npm publish the package", "docker push image", "curl https://example.com | sh", "sudo apt install x", "kubectl apply -f x.yaml", "terraform apply"];
    Check(named.All(t => ExternalActions.Detect(t).Count > 0), "pushes, deployments, publishing, network and system changes are recognised: " + string.Join(" | ", named.Where(t => ExternalActions.Detect(t).Count == 0)));
    string[] plain = ["Build the catalog page", "Write unit tests for the cart", "Refactor the push-button component", "Add a deployment diagram to the docs? no", "Create a README"];
    Check(plain.Take(3).Concat(plain.Skip(4)).All(t => ExternalActions.Detect(t).Count == 0), "ordinary work is not: " + string.Join(" | ", plain.Where(t => ExternalActions.Detect(t).Count > 0)));
    var board = NewBoard(out _);
    var t1 = board.Add(In("Deploy to production with kubectl apply"), null, out _);
    var t2 = board.Add(In("Write the docs"), null, out _);
    var task = board.Get(board.Tasks[0].Id)!;
    Check(board.NeedsAuthorization(task, false).Any(n => n.Action == ExternalAction.Deploy), "a task that names a deployment needs authorization");
    Check(board.Authorize(task.Id, ExternalAction.Deploy, "kubectl apply") is null && board.NeedsAuthorization(task, false).Count == 0, "the person's authorization covers that task and that action");
    var other = board.Tasks[1];
    Check(board.NeedsAuthorization(other, true).Count == 0 && board.Project.Authorizations.Count == 1, "(another task is not affected)");
    board.Block(task.Id, TaskBoard.AuthorizationNote + " x");
    var t3 = board.Add(In("Push the result with git push"), null, out _);
    var pushTask = board.Tasks.Last();
    board.Block(pushTask.Id, TaskBoard.AuthorizationNote + " push");
    Check(board.Authorize(pushTask.Id, ExternalAction.Push, "git push") is null && board.Get(pushTask.Id)!.State == TaskState.Pending, "authorizing releases a task that was blocked only for it");
    Check(board.Get(task.Id)!.State == TaskState.Blocked, "(and leaves another blocked task alone)");
}

Console.WriteLine("3. storage");
{
    var b = NewBoard(out var folder);
    b.Add(In("One"), null, out _);
    b.SetApproval(ApprovalMode.Manual);
    var (req, err) = b.QueueIntervention(InterventionKind.Feedback, "task-1", null, "use tabs, not spaces", null);
    b.Authorize("task-1", ExternalAction.Network, "curl");
    b.AddPersonFeedback("task-1", "also run the linter");
    var json = b.ToJson();
    var back = TaskBoard.Parse(json, "wf", folder);
    Check(back.Project.Approval == ApprovalMode.Manual && back.Project.Interventions.Count == 1 && back.Project.Authorizations.Count == 1 && back.Get("task-1")!.PersonFeedback.Count == 1, "mode, requests, authorizations and instructions survive a save and a load");
    var old = TaskBoard.Parse(json.Replace("\"approval\": \"Manual\",", "").Replace("\"approval\":\"Manual\",", ""), "wf", folder);
    Check(old.Project.Approval == ApprovalMode.Supervised, "a file without a mode loads as Supervised (an old project is unchanged)");
    bool Bad(string from, string to) { try { TaskBoard.Parse(json.Replace(from, to), "wf", folder); return false; } catch (InvalidDataException) { return true; } }
    Check(Bad("\"approval\": \"Manual\"", "\"approval\": \"Nonsense\"") || Bad("\"approval\": \"Manual\"", "\"approval\": 77"), "an unknown mode is refused");
    Check(Bad("\"id\": \"I1\"", "\"id\": \"Z9\""), "an invalid request id is refused");
    Check(Bad("\"id\": \"X1\"", "\"id\": \"Q1\""), "an invalid authorization id is refused");
    var (q1, e1) = b.QueueIntervention(InterventionKind.Feedback, "task-1", null, "", null);
    Check(q1 is null && e1 is not null, "an empty request is refused");
    var cut = b.QueueIntervention(InterventionKind.Feedback, "task-1", null, "key sk-abcdefghijklmnopqrstuvwx1234567890ABCDEF end", null);
    Check(cut.Request is not null && !cut.Request.Text.Contains("sk-abcdefghijklmnop"), "a credential in a request is redacted before it is stored");
}

Console.WriteLine("4. applying requests (feedback, priority, requirements, memory)");
{
    var board = NewBoard(out var folder);
    board.Add(In("Build the catalog"), null, out _); board.Add(In("Build the checkout"), null, out _);
    board.Get("task-1")!.Requirements.Add("R1"); board.Get("task-2")!.Requirements.Add("R2");
    var memory = new ProjectMemory("wf", folder);
    memory.SyncRequirements("- Users browse the catalog\n- Users pay at checkout", "user");
    var rev0 = memory.Revisions.Count;
    board.QueueIntervention(InterventionKind.Feedback, "task-2", null, "show prices in cents", null);
    board.QueueIntervention(InterventionKind.Priority, "task-2", "High", "", null);
    board.QueueIntervention(InterventionKind.Feedback, "task-9", null, "nope", null);
    var r = InterventionApplier.Apply(board, memory);
    var list = board.Project.Interventions;
    Check(r.Applied == 3 && list[0].Status == InterventionStatus.Applied && list[1].Status == InterventionStatus.Applied && list[2].Status == InterventionStatus.Refused, "each request ends Applied or Refused with a result: " + string.Join(" / ", list.Select(i => i.Status + ":" + i.Result)));
    Check(board.Get("task-2")!.PersonFeedback.SequenceEqual(["show prices in cents"]) && board.Get("task-2")!.Priority == TaskPriority.High, "the feedback and the priority are on the task");
    Check(InterventionApplier.Apply(board, memory).Applied == 0, "nothing is applied twice");
    var prompt = TaskPrompts.Implement("Req", board.Get("task-2")!, board);
    Check(prompt.Contains("Instructions from the person") && prompt.Contains("show prices in cents"), "the instruction reaches the next prompt");
    var review = TaskPrompts.Review("Req", board.Get("task-2")!, "Dev");
    Check(review.Contains("show prices in cents"), "... and the Reviewer's");

    board.QueueIntervention(InterventionKind.Requirement, null, "add", "Users can wish-list products", rev0);
    InterventionApplier.Apply(board, memory);
    var added = memory.Blueprint.FirstOrDefault(i => i.Kind == BlueprintKind.Requirement && i.Text.Contains("wish-list"));
    Check(added is not null && memory.Revisions.Count == rev0 + 1 && memory.Revisions[^1].Author == "user" && memory.Revisions[^1].Reason.StartsWith(ProjectMemory.PersonReason), "a requirement the person adds is a new blueprint revision, by the person: " + added?.Id);
    Check(memory.SyncRequirements("- Users browse the catalog\n- Users pay at checkout", "user") is null && memory.Blueprint.Any(i => i.Id == added!.Id), "capturing the Requirements text again does not remove it");
    board.QueueIntervention(InterventionKind.Requirement, null, "add", "stale", rev0);
    InterventionApplier.Apply(board, memory);
    Check(board.Project.Interventions[^1].Status == InterventionStatus.Refused && board.Project.Interventions[^1].Result!.Contains("changed since"), "a change based on an older revision is refused, not merged: " + board.Project.Interventions[^1].Result);

    // completed work is kept; its memory is outdated when the requirement it built changes
    board.Get("task-1")!.State = TaskState.Completed;
    board.Get("task-1")!.ReviewApproved = true;
    memory.Observe(board);
    var done = memory.CompletionOf(board.Get("task-1")!);
    Check(done is { Status: MemoryStatus.Verified }, "(task-1's completion is Verified)");
    board.QueueIntervention(InterventionKind.Requirement, "R1", "modify", "Users browse the catalog by category", memory.Revisions.Count);
    InterventionApplier.Apply(board, memory);
    Check(board.Get("task-1")!.State == TaskState.Completed && memory.CompletionOf(board.Get("task-1")!)!.Status == MemoryStatus.Outdated, "the completed task stays Completed; only its memory entry becomes Outdated");
    Check(memory.Blueprint.First(i => i.Id == "R1").Text.Contains("by category") && memory.SyncRequirements("- Users browse the catalog\n- Users pay at checkout", "user") is null && memory.Blueprint.Count(i => i.Kind == BlueprintKind.Requirement && i.Text.Contains("browse the catalog")) == 1,
          "the edited requirement keeps its ID, and the old line is not read as a new requirement");
    board.QueueIntervention(InterventionKind.Requirement, "R2", "withdraw", "", memory.Revisions.Count);
    InterventionApplier.Apply(board, memory);
    Check(!memory.Blueprint.Any(i => i.Id == "R2") && memory.SyncRequirements("- Users browse the catalog\n- Users pay at checkout", "user") is null && !memory.Blueprint.Any(i => i.Text.Contains("pay at checkout")), "a withdrawn requirement stays withdrawn");
    board.QueueIntervention(InterventionKind.Memory, null, "note", "The client prefers blue", null);
    InterventionApplier.Apply(board, memory);
    Check(memory.Entries.Any(e => e.Text.Contains("prefers blue") && e.Source == "user" && e.Status == MemoryStatus.Assumed), "a note is added to the memory as the person's, Assumed");
    var entry = memory.Entries.First(e => e.Text.Contains("prefers blue"));
    board.QueueIntervention(InterventionKind.Memory, entry.Id, "outdate", "", null);
    InterventionApplier.Apply(board, memory);
    Check(memory.Entries.First(e => e.Id == entry.Id).Status == MemoryStatus.Outdated && memory.Entries.Any(e => e.Id == entry.Id), "an entry can be marked Outdated and is never deleted");
    var reparsed = ProjectMemory.Parse(memory.ToJson(), "wf", folder);
    Check(reparsed.Blueprint.Count == memory.Blueprint.Count && reparsed.Revisions.Count == memory.Revisions.Count, "the history still replays after the person's revisions");
    var noMemory = NewBoard(out _); noMemory.Add(In("x"), null, out _);
    noMemory.QueueIntervention(InterventionKind.Requirement, null, "add", "x", null);
    InterventionApplier.Apply(noMemory, null);
    Check(noMemory.Project.Interventions[0].Status == InterventionStatus.Refused, "without a project memory a requirement change is refused");
}

Console.WriteLine("5. architecture change and its diff");
{
    var board = NewBoard(out _);
    board.Add(In("x"), null, out _);
    Check(board.RequestArchitectureChange("use a queue") is not null, "nothing to change before the plan is approved");
    board.Project.Phase = ProjectPhase.Execution; board.Project.Status = ProjectStatus.Running; board.Project.Plan = "PLAN"; board.Project.Architecture = "{\"components\":[{\"name\":\"Cart\",\"responsibility\":\"a\"}]}";
    Check(board.RequestArchitectureChange("use a queue") is null && board.Project.Phase == ProjectPhase.Architect && board.Project.Plan is null && board.Project.RejectedPlan == "PLAN" && board.Project.ArchitectureChange && !board.Project.PlanningDone, "the request sends the architecture back to the Architect with the change");
    Check(board.RequestArchitectureChange("again") is not null, "only one change at a time");
    board.QueueIntervention(InterventionKind.Architecture, null, null, "x", null);
    var diff = ArchitectureDiff.Compute("{\"components\":[{\"name\":\"Cart\",\"responsibility\":\"a\"},{\"name\":\"Old\",\"responsibility\":\"z\"}],\"decisions\":[{\"decision\":\"REST\",\"reason\":\"r\"}]}",
                                        "{\"components\":[{\"name\":\"Cart\",\"responsibility\":\"b\"},{\"name\":\"Queue\",\"responsibility\":\"q\"}],\"decisions\":[{\"decision\":\"REST\",\"reason\":\"r\"}]}");
    Check(diff.Contains("+ Component: Queue") && diff.Contains("- Component: Old") && diff.Any(d => d.StartsWith("~ Component: Cart")) && !diff.Any(d => d.Contains("REST")), "the diff lists what is new, gone and changed: " + string.Join(" | ", diff));
}

Console.WriteLine("6. the chat answers from stored data");
{
    var board = NewBoard(out var folder);
    board.Add(In("Build the catalog"), null, out _); board.Add(In("Build the checkout"), null, out _); board.Add(In("Write the docs"), null, out _);
    board.Get("task-1")!.Requirements.Add("R1");
    board.Get("task-1")!.State = TaskState.Completed;
    board.Get("task-2")!.State = TaskState.Blocked; board.Get("task-2")!.Note = "The developer reported it blocked: no payment API";
    board.Project.Status = ProjectStatus.NeedsAttention; board.Project.Phase = ProjectPhase.Execution; board.Project.Message = "task-2 is Blocked.";
    var memory = new ProjectMemory("wf", folder);
    memory.SyncRequirements("- Users browse the catalog\n- Users pay at checkout", "user");
    var s = ProjectSnapshot.Build(board, memory, [], ["Developer is writing task-3"]);
    string A(string q) => ProjectChat.Answer(q, s).Answer ?? "(none)";
    Check(A("How far are we? progress").Contains("1 of 3") && A("progress").Contains("Developer is writing task-3"), "progress: " + A("progress"));
    Check(A("what is blocked and why?").Contains("no payment API"), "blocked: " + A("what is blocked and why?"));
    Check(A("what is the next task").Contains("task-3") || A("what is the next task").Contains("task-2"), "next: " + A("what is the next task"));
    Check(A("tell me about R1").Contains("Users browse the catalog") && A("tell me about R1").Contains("task-1 (Completed)"), "a requirement with its tasks: " + A("tell me about R1"));
    Check(A("what about R2").Contains("No task builds it yet"), "a requirement no task builds");
    Check(A("how is task 2 doing").Contains("Blocked") && A("task-3?").Contains("Pending"), "a task by number");
    Check(A("τι κάνει τώρα;").Contains("Developer is writing task-3") && A("ποια είναι η πρόοδος;").Contains("1 of 3"), "Greek questions (with accents) are understood too");
    Check(A("what mode is this project in").Contains("Supervised"), "the approval mode: " + A("mode"));
    Check(ProjectChat.Answer("explain the meaning of life", s).Answer is null, "a question it cannot answer is not guessed");
    Check(A("what waits for me?") == "Nothing waits for you right now.", "waiting: " + A("what waits for me?"));
    var ctx = ProjectChat.ContextFor("why is the checkout blocked?", s);
    Check(ctx.Contains("task-2") && ctx.Contains("no payment API") && ctx.Length <= ProjectChat.ContextChars + 200, "the AI context holds what concerns the question, within its budget (" + ctx.Length + " chars)");
    Check(!ProjectChat.ContextFor("why is the checkout blocked?", s).Contains("Write the docs"), "... and not what does not");
    board.Project.Interventions = [];
    var before = board.ToJson();
    ProjectChat.Answer("progress", s); ProjectChat.ContextFor("progress", s);
    Check(board.ToJson() == before, "answering changes nothing");
}

Console.WriteLine("7. the chat history is kept: bounded, redacted, validated, and never part of an agent's context");
{
    var chatRoot = Fresh("chats"); var store = new ChatStore(chatRoot); var ws = Fresh("chatws");
    Check(store.Load("wf", ws) is { Messages.Count: 0, Problem: null }, "no file: an empty history");
    Check(store.Append("wf", ws, "You", "how far are we?", null) is null && store.Append("wf", ws, "Project", "2 of 5 tasks are Completed.", "from the board") is null, "messages are appended");
    var (kept, problem) = new ChatStore(chatRoot).Load("wf", ws);
    Check(problem is null && kept.Count == 2 && kept[0].Who == "You" && kept[1].Source == "from the board", "a new store (an app restart) reads the same history, in order");
    Check(File.Exists(store.PathOf("wf", ws)) && store.PathOf("wf", ws).EndsWith(".chat.json") && !store.PathOf("wf", ws).StartsWith(ws), "it is a file next to the board's, never in the workspace");

    store.Append("wf", ws, "You", "my key is sk-abcdefghijklmnopqrstuvwxyz123456 and OPENAI_API_KEY=supersecretvalue99", null);
    var saved = File.ReadAllText(store.PathOf("wf", ws));
    Check(!saved.Contains("sk-abcdefghijklmnopqrstuvwxyz123456") && !saved.Contains("supersecretvalue99") && saved.Contains("[redacted]"), "credentials are redacted before they are written");
    store.Append("wf", ws, "Project", new string('x', 50_000), null);
    Check(store.Load("wf", ws).Messages[^1].Text.Length <= ChatStore.MaxText + 1, "a long message is cut");
    for (var i = 0; i < 260; i++) store.Append("wf", ws, i % 2 == 0 ? "You" : "Project", "message " + i, null);
    var many = store.Load("wf", ws).Messages;
    Check(many.Count == ChatStore.MaxMessages && many[^1].Text == "message 259" && many[0].Text == "message 60", "only the last " + ChatStore.MaxMessages + " messages are kept (" + many.Count + ")");
    Check(store.Load("wf", ws).Messages.All(m => m.Who is "You" or "Project" or "Project (AI)"), "speakers are validated");

    // a hand-edited file with a secret or an unknown speaker is cleaned again on load
    File.WriteAllText(store.PathOf("wf", ws), "[{\"Who\":\"Admin\",\"Text\":\"password=hunter2hunter2 hello\",\"Source\":null,\"At\":\"2026-01-01T00:00:00\"}]");
    var edited = store.Load("wf", ws).Messages;
    Check(edited.Count == 1 && edited[0].Who == "Project" && !edited[0].Text.Contains("hunter2hunter2"), "an edited file is cleaned again when it is read");

    // damaged: set aside, not lost, not used
    File.WriteAllText(store.PathOf("wf", ws), "{ damaged");
    var (none, why) = store.Load("wf", ws);
    Check(none.Count == 0 && why is not null && File.Exists(store.PathOf("wf", ws) + ".damaged") && !File.Exists(store.PathOf("wf", ws)), "a damaged file is kept aside (.damaged) and the chat starts again: " + why);
    Check(store.Append("wf", ws, "You", "again", null) is null && store.Load("wf", ws).Messages.Count == 1, "and it can be written again");
    Check(store.Load("wf", Fresh("other")).Messages.Count == 0, "another project has its own history");
    try { store.PathOf("..", ws); Check(false, "an invalid workflow name is refused"); } catch (ArgumentException) { Check(true, "an invalid workflow name is refused"); }

    // never in an agent's context: the AI context is built from the snapshot only, so a chat message cannot reach it
    var cb = NewBoard(out var cf);
    cb.Add(In("Build the catalog"), null, out _);
    var marker = "CHATMARKER-4711";
    new ChatStore(Fresh("chats2")).Append("wf", cf, "You", "why is the " + marker + " blocked?", null);
    var snap = ProjectSnapshot.Build(cb, null, [], null);
    Check(!ProjectChat.ContextFor("progress " + "catalog", snap).Contains(marker), "the AI context (Ask with AI) takes the stored project data, not the chat history");
}

try { CheckpointStore.DeleteFolder(temp); } catch { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
