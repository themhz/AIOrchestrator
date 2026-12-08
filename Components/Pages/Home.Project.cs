using Microsoft.AspNetCore.Components;

namespace AIOrchestrator.Components.Pages;

// The autonomous development team (see ProjectDirector.cs): choose an Architect, Developers and a Reviewer, press Start Project, and follow the phases. It runs on the
// Task Board's execution (RunExecutionAsync): the same pause / budget / stop controls, history record, sessions and usage as the manual runs. When it is Completed the
// work waits on the integration branch for an explicit human approval before anything is merged into the user's own branch. Nothing is ever pushed.
public partial class Home
{
    private bool projOpen;
    private string pjArchitect = "", pjReviewer = "";
    private HashSet<string> pjDevs = [];
    private bool projConfirmApprove, projConfirmReset, busyHere;   // (projNotice / projNoticeIsError: shared with the run, see Home.LiveRun.cs)
    private GitInfo? projGit;
    private MergePreview? projPreview;      // what the approval would merge: the exact commit, the files (sensitive ones flagged) and the diff
    private string? projPreviewError;
    private bool projAckSensitive;          // the person confirmed having read the security-sensitive changes
    private bool projRejecting;             // the person is writing why the plan goes back to the Architect
    private string projRejectText = "";

    private ProjectInfo? Proj => board?.Project;
    private ProjectMemory? projMemory;                 // the project memory, as last read (read-only here: only the project's run writes it)
    private string? projMemoryError;                   // why it cannot be read (a damaged file: the project cannot run until it is fixed or deleted)

    private void OpenProject()
    {
        (projOpen, taskOpen, formOpen, mcpOpen, histOpen, limOpen, wsOpen, wfDialog) = (true, false, false, false, false, false, false, WfDialog.None);
        (projNotice, projNoticeIsError, projConfirmApprove, projConfirmReset, projPreview, projPreviewError, projGit) = (null, false, false, false, null, null, null);
        LoadBoard();
        if (board is not null) (pjArchitect, pjReviewer, pjDevs) = (board.Project.ArchitectId ?? "", board.ReviewerAgentId ?? "", [.. board.Project.DeveloperIds]);
        projExcludesText = board is null ? "" : string.Join('\n', board.Project.CheckpointExcludes);
        (projRestoreId, projRestoreTyped, projRestoreOutcome) = ("", "", null);
        LoadProjectMemory(); LoadEvidence();
        // a project that was interrupted by a restart: its execution (usage, costs, budget) is shown again at once
        if (!running && taskCtx is null && TryRestoreExecution() is { } restored) UseBudget(restored.Recorder);
        _ = RefreshProjectGitAsync();
        _ = LoadPreviewAsync();
    }

    private void CloseProject() => (projOpen, projConfirmApprove, projConfirmReset, projRejecting) = (false, false, false, false);

    private async Task RefreshProjectGitAsync()
    {
        if (workspace is null) { projGit = null; return; }
        var folder = workspace;
        try { var info = await GitCli.InspectAsync(folder); if (folder == workspace) projGit = info; }
        catch (Exception ex) { projGit = new GitInfo(false, false, null, null, 0, ex.Message); }
        await InvokeAsync(StateHasChanged);
    }

    private async Task LoadPreviewAsync()
    {
        if (board is not { Project: { Status: ProjectStatus.Completed, IntegratedCommit: null } } || board.EffectiveMode != ProjectMode.Parallel || workspace is null || wfName is null) { (projPreview, projPreviewError) = (null, null); return; }
        try
        {
            var preview = await NewDirector().PreviewAsync(CancellationToken.None);
            if (preview.Commit != projPreview?.Commit) projAckSensitive = false;   // a new commit needs a new look
            (projPreviewError, projPreview) = (preview.Error, preview.Error is null ? preview : null);
        }
        catch (Exception ex) { (projPreviewError, projPreview) = (ex.Message, null); }
        await InvokeAsync(StateHasChanged);
    }

    // busy here (a restore, an integration), or a recovery of this project folder running on the server, whichever page started it
    private bool projBusy { get => busyHere || LiveOperations.IsRecovering(workspace); set => busyHere = value; }

    private ProjectDirector NewDirector(TaskBoard? on = null) => new(on ?? board!, nodes.ToDictionary(n => n.Id, n => n.Agent), requirements, workspace!, wfName!, TaskStore.Save, memoryStore: ProjectMemoryStore.Default, checkpointStore: CheckpointStore.Default);

    // The panel shows long memory texts shortened (the memory itself keeps them whole; an entry can show all of it).
    private const int MemoryExcerptChars = 400;
    private static string MemoryExcerpt(string text) => text.Length <= MemoryExcerptChars ? text : text[..MemoryExcerptChars].TrimEnd() + " …";

    // Shows the memory as stored, then the board as it is now (for the view only, never saved). Called when the panel opens, when a page
    // takes over a running project, after every save of the memory during a run, and after the run.
    // ---- checkpoints, restore and test evidence (Phase 4: CheckpointService.cs, TestEvidence.cs) ----

    private IReadOnlyList<Checkpoint> projCheckpoints = [];
    private string? projCheckpointError;
    private IReadOnlyList<(EvidenceRecord Record, bool Valid, string? Why)> projEvidence = [];
    private IReadOnlyList<(BrowserRecord Record, bool Holds, string? Why)> projBrowser = [];   // Browser Testing evidence (BrowserEvidence.cs)
    private string projRestoreId = "", projRestoreTyped = "", projExcludesText = "";
    private RestoreOutcome? projRestoreOutcome;

    private static string CheckpointKindText(CheckpointKind kind) => kind switch
    {
        CheckpointKind.Shadow => "shadow repository", CheckpointKind.Snapshot => "file snapshot", CheckpointKind.Integration => "integration commit", _ => "before a restore",
    };

    private void LoadCheckpoints()
    {
        if (board is null || wfName is null) { (projCheckpoints, projCheckpointError) = ([], null); return; }
        try { (projCheckpoints, projCheckpointError) = (CheckpointStore.Default.List(wfName, board.Workspace), null); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { (projCheckpoints, projCheckpointError) = ([], ex.Message); }
    }

    // The evidence is checked against the files now (it hashes them): when the project is opened and after a run or a restore, not at every save
    private CodeState? projCode;       // what the stored verification results say about the code as it is now

    private void LoadEvidence()
    {
        projCode = null;
        if (board is null || wfName is null || workspace is null) { (projEvidence, projBrowser) = ([], []); return; }
        try { projEvidence = new TestEvidence(CheckpointStore.Default.EvidencePath(wfName, board.Workspace), workspace, board.Project.CheckpointExcludes).Status(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { projEvidence = []; }
        try { projBrowser = BrowserEvidenceNow()?.Status() ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { projBrowser = []; }
        // while the files are changing, nothing is claimed about them
        var unknown = new CodeState(null, [.. board.Project.VerifyCommands.Select(c => new CommandCheck(c.Command, c.Kind, null, null, ""))]);
        if (running || board.Project.Status == ProjectStatus.Running) { projCode = unknown; return; }
        try { projCode = CodeState.Of(board, new VerificationStore(CheckpointStore.Default.VerificationPath(wfName, board.Workspace)), workspace); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { projCode = unknown; }
    }

    private bool ProjectSettingsLocked => running || projBusy || board is null || board.Project.Status == ProjectStatus.Running;   // (busy: a restore, a recovery, an integration)

    private static int? ParseCount(string? text) => string.IsNullOrWhiteSpace(text) ? null : int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1;

    private void SetCheckpointKeep(ChangeEventArgs e)
    {
        if (ProjectSettingsLocked) return;
        if (board!.SetCheckpointKeep(ParseCount(e.Value?.ToString())) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"Checkpoints kept: {board.CheckpointKeepEffective}.", false);
    }

    private void SetStallRounds(ChangeEventArgs e)
    {
        if (ProjectSettingsLocked) return;
        if (board!.SetStallRounds(ParseCount(e.Value?.ToString())) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = (board.StallRoundsEffective == 0 ? "No-progress detection is off." : $"A task is blocked after {board.StallRoundsEffective} identical failures in a row with no progress.", false);
    }

    private void SaveExcludes()
    {
        if (ProjectSettingsLocked) return;
        if (board!.SetCheckpointExcludes(projExcludesText.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        projExcludesText = string.Join('\n', board.Project.CheckpointExcludes);
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"{board.Project.CheckpointExcludes.Count} extra pattern(s) are never captured (besides the defaults).", false);
    }

    private void DismissExternalNotice()
    {
        if (board is null) return;
        board.Project.ExternalNotice = null;
        TrySaveBoard();
    }

    private void RequestRestore(string id) => (projRestoreId, projRestoreTyped, projRestoreOutcome) = (id, "", null);
    private void CancelRestore() => (projRestoreId, projRestoreTyped, projRestoreOutcome) = ("", "", null);

    // Restore (or, with the id of a "before a restore" checkpoint, undo): confirmed by the typed id, and by a second click when files changed outside the app.
    private async Task RestoreAsync(bool confirmExternal)
    {
        if (running || projBusy || board is null || wfName is null || workspace is null || projRestoreId.Length == 0) return;
        var key = RunKey;
        if (!BeginRestore(key)) { projRestoreOutcome = RestoreOutcome.Refuse("An agent run of this workflow is in progress (it may be shown in another window): a restore never runs while one is active. Stop it first."); return; }
        projBusy = true;
        try { projRestoreOutcome = await NewDirector().RestoreCheckpointAsync(projRestoreId, projRestoreTyped, confirmExternal, CancellationToken.None); }
        catch (Exception ex) { projRestoreOutcome = RestoreOutcome.Refuse("The restore failed: " + ex.Message); }
        finally { projBusy = false; EndRestore(key); }
        if (projRestoreOutcome is { Ok: true }) (projRestoreId, projRestoreTyped) = ("", "");
        LoadProjectMemory(); LoadEvidence();
        await InvokeAsync(StateHasChanged);
    }

    private async Task UndoAsync()
    {
        if (projRestoreOutcome is not { Ok: true, UndoId: { } undo }) return;
        (projRestoreId, projRestoreTyped) = (undo, undo);
        await RestoreAsync(true);   // (typing its id was the person's click on Undo; the second confirmation holds for what was seen: the state to return to is the one just saved)
    }

    private void LoadProjectMemory()
    {
        LoadCheckpoints();
        if (board is null || wfName is null) { (projMemory, projMemoryError) = (null, null); return; }
        try { (projMemory, projMemoryError) = (ProjectMemoryStore.Default.Load(wfName, board.Workspace), null); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { (projMemory, projMemoryError) = (null, ex.Message); return; }
        try { projMemory.Observe(board); }   // for the view only (not saved): the board as it is now, also after edits made outside a project run
        catch (InvalidOperationException) { }   // a full memory: what is stored is shown as it is
    }

    // ---- the team -----------------------------------------------------------------------------------------------------------------------

    private bool TeamEditable => !running && board is { Project.Status: ProjectStatus.Idle };

    private void SetArchitect(ChangeEventArgs e) { pjArchitect = e.Value?.ToString() ?? ""; SaveTeam(); }
    private void SetProjectReviewer(ChangeEventArgs e) { pjReviewer = e.Value?.ToString() ?? ""; SaveTeam(); }
    private void ToggleDeveloper(string id, bool on) { if (on) pjDevs.Add(id); else pjDevs.Remove(id); SaveTeam(); }

    // The team is saved with the board as soon as it is complete and valid (three different roles); until then the hint says what is missing.
    private void SaveTeam()
    {
        if (!TeamEditable || board is null) return;
        var error = board.SetTeam(pjArchitect.Length == 0 ? null : pjArchitect, pjDevs, pjReviewer.Length == 0 ? null : pjReviewer, AgentIds);
        (projNotice, projNoticeIsError) = (error, false);
        if (error is not null) return;
        try { TaskStore.Save(board); projNotice = null; }
        catch (Exception ex) { (projNotice, projNoticeIsError) = ($"Could not save the team: {ex.Message}", true); LoadBoard(); }
    }

    // Developers that cannot change files: they would "complete" tasks without writing anything.
    private IEnumerable<string> ReadOnlyDevelopers => nodes.Where(n => pjDevs.Contains(n.Id) && n.Agent.Sandbox == SandboxMode.ReadOnly).Select(n => n.Agent.Name);

    // ---- the mode: Waterfall (one task at a time, in the folder) or Parallel (Git worktrees) ----

    private void SetMode(ChangeEventArgs e)
    {
        if (running || board is null || !Enum.TryParse<ProjectMode>(e.Value?.ToString(), out var mode) || board.SetMode(mode) is not null) return;
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = (null, false);
        _ = RefreshProjectGitAsync();
    }

    private static string ModeText(ProjectMode m) => m == ProjectMode.Waterfall ? "Waterfall – one task at a time, in the folder" : "Parallel – Git worktrees";

    // ---- the execution profile (token economy, see ExecutionProfiles.cs) ----

    private void SetProfile(ChangeEventArgs e)
    {
        if (running || board is null || board.Project.Status == ProjectStatus.Running || !Enum.TryParse<ExecutionProfile>(e.Value?.ToString(), out var profile) || !Enum.IsDefined(profile)) return;
        board.SetProfile(profile);
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"Profile: {profile}. {ProfileText(profile)}", false);
    }

    // the context budget (estimated tokens; empty = the profile's own): see ContextBuilder.cs
    private void SetContextTokens(ChangeEventArgs e)
    {
        if (running || board is null || board.Project.Status == ProjectStatus.Running) return;
        var text = e.Value?.ToString()?.Trim();
        int? tokens = string.IsNullOrEmpty(text) ? null : int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (board.SetContextTokens(tokens) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard())
            (projNotice, projNoticeIsError) = (tokens is { } t ? $"Context budget: {t:N0} estimated tokens." : $"Context budget: the {board.Project.Profile} profile's own ({ContextBudget.For(board.Project.Profile).Tokens:N0} estimated tokens).", false);
    }

    // the most the budget may grow to for one task (empty: it does not grow)
    private void SetContextCeiling(ChangeEventArgs e)
    {
        if (running || board is null || board.Project.Status == ProjectStatus.Running) return;
        var text = e.Value?.ToString()?.Trim();
        int? tokens = string.IsNullOrEmpty(text) ? null : int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (board.SetContextCeiling(tokens) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = (tokens is { } t ? $"The context budget may grow up to {t:N0} estimated tokens for a task that needs it." : "The context budget does not grow.", false);
    }

    private static string ProfileText(ExecutionProfile p) => p switch
    {
        ExecutionProfile.Economy => "Least tokens: low reasoning effort for simple work, short prompts and reports; simple tasks are checked by the final review instead of a review of their own.",
        ExecutionProfile.Quality => "Most thorough: high reasoning effort, the fullest prompts; every task is reviewed.",
        _ => "Effort matched to the task: low for simple, higher for complex work and corrections; focused prompts; every task is reviewed.",
    };

    // The profile can only choose reasoning efforts for agents that have a model set (an effort is always given together with a model).
    private bool TeamHasModels => nodes.Where(n => n.Id == pjArchitect || n.Id == pjReviewer || pjDevs.Contains(n.Id)).Any(n => n.Agent.Model is not null);

    private static string Credits2(double c) => CodexPricing.FormatCredits(c);
    private static string Usd2(double c) => CodexPricing.FormatUsd(c / CodexPricing.CreditsPerUsd);
    private static string PhaseLabel(string phase) => phase switch
    {
        "architect" => "Architect", "plan" => "Project Manager", "implement" => "Implementation", "review" => "Task reviews", "final-review" => "Final review", _ => phase,
    };

    // ---- start / continue / reset -------------------------------------------------------------------------------------------------

    // Why the project cannot be started or continued now, or null; and where that is put right.
    private string? ProjectBlocker() => Blocker()?.Text;

    private (string Text, NavTarget? Go)? Blocker()
    {
        if (running) return ("Another run is in progress.", null);
        if (board is null) return wfName is null ? ("Save the workflow first: a project belongs to a saved workflow.", new NavTarget(NavPlace.SaveWorkflow)) : ("The task board is not available.", null);
        if (LiveOperations.IsRecovering(workspace)) return ("A recovery of this project is running: wait until it ends.", null);
        if (string.IsNullOrWhiteSpace(requirements)) return ("Enter the Requirements first (they are the project).", new NavTarget(NavPlace.Requirements));
        var parallel = board.EffectiveMode == ProjectMode.Parallel;
        var folder = new NavTarget(NavPlace.Workspace);
        if (workspace is null) return (parallel ? "A project needs a Project Workspace that is a Git repository." : "A project needs a Project Workspace.", folder);
        if (WorkspaceBlocker() is { } workspaceProblem) return (workspaceProblem, folder);
        if (parallel && projGit is { Problem: { } gitProblem }) return (gitProblem, folder);
        if (parallel && projGit is { IsRepo: true, Branch: null }) return ("The workspace is on a detached HEAD: check out a branch first.", folder);
        if (projMemoryError is not null) return (projMemoryError, null);
        if (board.Project.Status == ProjectStatus.AwaitingApproval) return board.Project.Phase == ProjectPhase.PlanApproval
            ? ("The plan waits for your approval below.", new NavTarget(NavPlace.PlanApproval))
            : ("A task waits for your acceptance below.", new NavTarget(NavPlace.Acceptance, board.AwaitingAcceptance.FirstOrDefault()?.Id));
        if (board.Project.Status == ProjectStatus.Completed) return (board.Project.IntegratedCommit is null ? "The project is completed: approve its integration below, or reset it." : "The project is completed and integrated: reset it to start another.", new NavTarget(NavPlace.ProjectPanel));
        return NewDirector().Validate() is { } team ? (team, new NavTarget(NavPlace.Team)) : null;
    }

    private async Task StartProjectAsync()
    {
        if (ProjectBlocker() is not null || board!.Project.Status != ProjectStatus.Idle) return;
        if (board.EffectiveMode == ProjectMode.Waterfall)
        {
            // no Git at all: the work is written into the folder itself, one task at a time
            if (board.BeginProject() is { } notStarted) { (projNotice, projNoticeIsError) = (notStarted, true); return; }
            if (!TrySaveBoard()) return;
            await RunProjectAsync();
            return;
        }
        var info = await GitCli.InspectAsync(workspace!);
        if (info.Problem is not null || info.Branch is null) { (projNotice, projNoticeIsError) = (info.Problem ?? "The workspace is on a detached HEAD: check out a branch first.", true); return; }
        if (board.BeginProject(info.Branch, info.Head!) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (!TrySaveBoard()) return;
        await RunProjectAsync();
    }

    private async Task ContinueProjectAsync()
    {
        if (ProjectBlocker() is not null || board!.ResumeProject() is not null) return;
        if (!TrySaveBoard()) return;
        await RunProjectAsync();
    }

    private bool TrySaveBoard()
    {
        try { TaskStore.Save(board!); return true; }
        catch (Exception ex) { (projNotice, projNoticeIsError) = ($"Could not save: {ex.Message}", true); LoadBoard(); return false; }
    }

    private async Task RunProjectAsync()
    {
        (projNotice, projConfirmApprove, projConfirmReset) = (null, false, false);
        await RunExecutionAsync("Project…", async (ctx, cb, pause, ct) =>
        {
            board!.Project.ExecutionId = ctx.Recorder.Id;   // so that a restart of the application goes on with THIS execution and history record
            TaskStore.Save(board);
            ProjectResult result;
            var director = NewDirector();
            var shown = rs;   // every page that shows this run sees the memory as it grows
            director.MemorySaved = () => { foreach (var page in shown.Viewers()) _ = page.InvokeAsync(() => { page.LoadProjectMemory(); page.StateHasChanged(); }); };
            try { result = await director.RunAsync(cb, ctx.Recorder, ctx.Sessions, pause, ct); }
            catch (Exception ex) when (board is { Project.Status: ProjectStatus.Running })
            {
                (board.Project.Status, board.Project.Message) = (ProjectStatus.Failed, ex.Message); // never left "Running" when nothing runs
                TaskStore.Save(board);
                RaiseProjectAlert(ProjectStatus.Failed, ex.Message);
                throw;
            }
            RaiseProjectAlert(board?.Project.Status ?? result.Status, board?.Project.Message ?? result.Message);   // what the Director left on the board (it may have ended Completed -> NeedsAttention)
            var report = new List<string> { $"Project {result.Status}." + (result.Message is null ? "" : " " + result.Message) };
            if (director.MemoryProblem is { } memoryProblem) report.Add(memoryProblem);   // the work went on; the memory catches up at the next save or run
            return new ExecutionOutcome(report, result.Status is ProjectStatus.Failed or ProjectStatus.NeedsAttention ? result.Message : null);
        });
        if (board is { } ended && ended.QueuedInterventions.Count > 0) await ApplyRequestsNow();   // requests that arrived where no boundary came (e.g. during the final review)
        foreach (var page in rs.Viewers())   // on every page that shows the run (also one opened after it started)
        {
            _ = page.InvokeAsync(() => { page.LoadProjectMemory(); page.LoadEvidence(); page.StateHasChanged(); });
            _ = page.LoadPreviewAsync();
        }
    }


    // ---- Phase 5: approval mode, requests, acceptance of tasks, authorizations and the Project Chat (Approval.cs, Interventions.cs, ProjectChat.cs) ----

    private string projReqKind = "Feedback", projReqTarget = "", projReqOp = "add", projReqText = "", projReqPriority = "High", projSendBackText = "", projChatInput = "", projChatPending = "";
    private bool projAsking;
    private string? projSteerNotice;
    private string projChgHints = "", projChgReqId = "", projChgReqText = "";   // a bug report / change request in the making (Phase 6)
    private bool projChgFinal;
    private readonly Dictionary<string, string> projChangeHints = [];            // per change: the hints for "Analyse again"
    private string? projCancelChange;                                            // the change whose cancellation is shown for confirmation
    // The chat of a project is kept (last 200 messages, redacted) in ChatStore.cs: it survives a reload of the page and a restart of the app. It is shown, never sent to an agent.
    private static readonly Dictionary<string, List<ChatMessage>> chats = [];   // per workflow and workspace: the loaded copy
    private string? projChatProblem;

    private List<ChatMessage> ChatSnapshot()
    {
        lock (chats)
        {
            if (!chats.TryGetValue(RunKey, out var l))
            {
                var (saved, problem) = wfName is null ? ([], null) : ChatStore.Default.Load(wfName, board?.Workspace ?? workspace);
                chats[RunKey] = l = [.. saved];
                projChatProblem = problem;
            }
            return [.. l];
        }
    }
    private void AddChat(string who, string text, string? source)
    {
        _ = ChatSnapshot();   // (loads the saved history first)
        lock (chats)
        {
            var l = chats[RunKey];
            l.Add(ChatStore.Clean(who, text, source, DateTime.Now));
            if (l.Count > ChatStore.MaxMessages) l.RemoveRange(0, l.Count - ChatStore.MaxMessages);
            if (wfName is not null && ChatStore.Default.Append(wfName, board?.Workspace ?? workspace, who, text, source) is { } problem) projChatProblem = problem;
        }
    }

    private bool ProjectActive => running || board is { Project.Status: ProjectStatus.Running };

    // The mode can be switched at any time; every gate reads it when it is reached. While a run is under way only memory changes (the run saves the board itself).
    private void SetApproval(ChangeEventArgs e)
    {
        if (board is null || !Enum.TryParse<ApprovalMode>(e.Value?.ToString(), out var mode)) return;
        if (board.SetApproval(mode) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (!ProjectActive) TrySaveBoard();
        projSteerNotice = ProjectActive ? $"Approval mode: {mode}. It counts from the next gate (the current step goes on as it is)." : $"Approval mode: {mode}.";
    }

    private int BlueprintRevision => projMemory?.Revisions.Count ?? 0;

    private void SetReqKind(ChangeEventArgs e) { projReqKind = e.Value?.ToString() ?? "Feedback"; projReqTarget = ""; projReqOp = projReqKind == "Memory" ? "note" : "add"; (projChgHints, projChgReqId, projChgReqText, projChgFinal) = ("", "", "", false); }
    private void SetChgReq(ChangeEventArgs e) { projChgReqId = e.Value?.ToString() ?? ""; projChgReqText = projChgReqId.Length > 0 ? (projMemory?.Blueprint.FirstOrDefault(i => i.Id == projChgReqId)?.Text ?? "") : ""; }
    private void SetChgFinal(ChangeEventArgs e) => projChgFinal = e.Value is true;
    private void SetChangeHints(string id, ChangeEventArgs e) => projChangeHints[id] = e.Value?.ToString() ?? "";
    private void SetReqTarget(ChangeEventArgs e) => projReqTarget = e.Value?.ToString() ?? "";
    private void SetReqPriority(ChangeEventArgs e) => projReqPriority = e.Value?.ToString() ?? "High";
    private void SetReqOp(ChangeEventArgs e) { projReqOp = e.Value?.ToString() ?? "add"; projReqTarget = ""; }
    private void ChatKey(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e) { if (e.Key == "Enter") SendChat(); }

    private bool ReqReady => board is not null && Enum.TryParse<InterventionKind>(projReqKind, out var k) && k switch
    {
        InterventionKind.Feedback => projReqTarget.Length > 0 && !string.IsNullOrWhiteSpace(projReqText),
        InterventionKind.Priority => projReqTarget.Length > 0,
        InterventionKind.Bug => !string.IsNullOrWhiteSpace(projReqText),
        InterventionKind.Change => !string.IsNullOrWhiteSpace(projReqText) && (projChgReqId.Length == 0 || !string.IsNullOrWhiteSpace(projChgReqText)),
        InterventionKind.Requirement => projReqOp == "add" ? !string.IsNullOrWhiteSpace(projReqText) : projReqTarget.Length > 0 && (projReqOp == "withdraw" || !string.IsNullOrWhiteSpace(projReqText)),
        InterventionKind.Memory => projReqOp == "outdate" ? projReqTarget.Length > 0 : !string.IsNullOrWhiteSpace(projReqText),
        _ => !string.IsNullOrWhiteSpace(projReqText),
    };

    private async Task SendRequest()
    {
        if (board is null || !Enum.TryParse<InterventionKind>(projReqKind, out var kind)) return;
        if (kind is InterventionKind.Bug or InterventionKind.Change)
        {
            var (report, reportError) = board.QueueChange(kind, projReqText, projChgHints, kind == InterventionKind.Change ? projChgReqId : null, kind == InterventionKind.Change ? projChgReqText : null, projChgFinal, BlueprintRevision);
            if (reportError is not null) { projSteerNotice = reportError; return; }
            (projReqText, projChgHints, projChgReqId, projChgReqText, projChgFinal) = ("", "", "", "", false);
            if (ProjectActive) { projSteerNotice = $"{report!.Id} is queued: it is analysed between agent runs, at the earliest safe boundary (nothing that runs is interrupted)."; return; }
            await ApplyRequestsNow();
            return;
        }
        string? target = null, op = null; var text = projReqText;
        switch (kind)
        {
            case InterventionKind.Feedback: target = projReqTarget; break;
            case InterventionKind.Priority: target = projReqTarget; op = projReqPriority; text = ""; break;
            case InterventionKind.Requirement: op = projReqOp; target = op == "add" ? null : projReqTarget; if (op == "withdraw") text = ""; break;
            case InterventionKind.Memory: op = projReqOp is "note" or "outdate" ? projReqOp : "note"; target = op == "outdate" ? projReqTarget : null; if (op == "outdate") text = ""; break;
        }
        var (request, error) = board.QueueIntervention(kind, target, op, text, kind == InterventionKind.Requirement ? BlueprintRevision : null);
        if (error is not null) { projSteerNotice = error; return; }
        projReqText = "";
        if (ProjectActive) { projSteerNotice = $"{request!.Id} is queued: it is applied between agent runs, at the earliest safe boundary."; return; }
        await ApplyRequestsNow();
    }

    // No agent runs: the queued requests are applied at once.
    private async Task ApplyRequestsNow()
    {
        if (board is null || wfName is null || workspace is null || ProjectActive) return;
        try
        {
            var result = NewDirector().ApplyRequests();
            TrySaveBoard();
            LoadProjectMemory();
            if (result.Applied > 0) projSteerNotice = board.Project.Interventions.LastOrDefault() is { } last ? $"{last.Id} {last.Status}: {last.Result}" : null;
            else if (board.QueuedInterventions.Count > 0) projSteerNotice = "Queued: an architecture change waits until no task is under way.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { projSteerNotice = "The request could not be applied: " + ex.Message; }
        await ContinueAfterChangeAsync();   // (Autonomous: an approved corrective plan goes on by itself)
    }

    // ---- Phase 6: bug reports and change requests (Changes.cs): approve, dismiss, analyse again, decide what is at risk ----

    // A change is being fixed and the project only waits for Continue (it was reopened, or stopped for the approval): it goes on, in every mode (the approval was given).
    private async Task ContinueAfterChangeAsync()
    {
        if (board is not { Project.Status: ProjectStatus.Stopped } || !board.Project.Changes.Any(c => c.Status == ChangeStatus.Fixing) || board.ResumeBlocker is not null || ProjectBlocker() is not null) return;
        await ContinueProjectAsync();
    }

    private async Task ApproveChangeAsync(string id)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().ApproveChange(id);
        LoadProjectMemory(); LoadEvidence();
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (!TrySaveBoard()) return;
        projNotice = null;
        await ContinueAfterChangeAsync();
    }

    private async Task AcceptChangeAsync(string id)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().AcceptChange(id);
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (board.Project.Status is ProjectStatus.NeedsAttention && board.ResumeBlocker is null && ProjectBlocker() is null) await ContinueProjectAsync();   // (it asked for this decision: the project can be Completed now)
    }

    private void DismissChange(string id)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().DismissChange(id);
        if (error is not null) (projNotice, projNoticeIsError) = (error, true);
        LoadProjectMemory();
    }

    // Cancels an approved change. Nothing is started afterwards: the person presses Continue when ready.
    private void CancelChange(string id)
    {
        if (ProjectActive || board is null) return;
        projCancelChange = null;
        var error = NewDirector().CancelChange(id);
        (projNotice, projNoticeIsError) = error is not null ? (error, true) : (ChangeFlow.Find(board, id)?.Note, false);
        LoadProjectMemory(); LoadEvidence();
    }

    private async Task ReanalyseChangeAsync(string id)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().ReanalyseChange(id, projChangeHints.GetValueOrDefault(id));
        LoadProjectMemory(); LoadEvidence();
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        projChangeHints.Remove(id);
        await ContinueAfterChangeAsync();
    }

    private async Task SetAtRiskAsync(string id, string taskId, bool recheck)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().SetAtRisk(id, taskId, recheck);
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (board.Project.Status is ProjectStatus.NeedsAttention && board.ResumeBlocker is null && ProjectBlocker() is null) await ContinueProjectAsync();   // (it asked for this decision: now it can go on)
    }

    private async Task AcceptTaskAsync(string id)
    {
        if (ProjectActive || board is null) return;
        var error = await NewDirector().AcceptTaskAsync(id, CancellationToken.None);
        LoadProjectMemory(); LoadEvidence();
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (!TrySaveBoard()) return;
        if (board.ResumeBlocker is null && board.Project.Status == ProjectStatus.Stopped && ProjectBlocker() is null) await ContinueProjectAsync();   // (nothing else waits: the project goes on)
    }

    private async Task SendBackTaskAsync(string id)
    {
        if (ProjectActive || board is null) return;
        var error = NewDirector().SendBackTask(id, projSendBackText);
        LoadProjectMemory();
        if (error is not null) { (projNotice, projNoticeIsError) = (error, true); return; }
        projSendBackText = "";
        if (!TrySaveBoard()) return;
        if (board.ResumeBlocker is null && board.Project.Status == ProjectStatus.Stopped && ProjectBlocker() is null) await ContinueProjectAsync();
    }

    private void AuthorizeAction(string taskId, ExternalAction action, string evidence)
    {
        if (board is null || ProjectActive) return;
        if (board.Authorize(taskId, action, evidence) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"Authorized for {taskId}: {ExternalActions.Name(action)}. Continue to go on.", false);
    }

    // The Reviewer's answer could not be read: only the review runs again (the task is In Review as it was); Continue then goes on.
    private void ReviewAgain(string taskId)
    {
        if (board is null || ProjectActive) return;
        if (board.ReviewAgain(taskId) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"{taskId} goes back to the Reviewer; the Developer is not run again. Continue to go on.", false);
    }

    // The Developer reported blocked with nothing known to be wrong: the person sends the work to verification; Continue then runs the browser check and the review.
    private void VerifyAsItIs(string taskId)
    {
        if (board is null || ProjectActive) return;
        if (board.VerifyWithoutDeveloper(taskId) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ($"{taskId} goes to verification and review; the Developer is not run again. Continue to go on.", false);
    }

    private IReadOnlyList<string> LiveLines() => [.. nodes.Where(n => n.Status == NodeStatus.Running).Select(n => $"{n.Agent.Name} is running ({taskPhase})")];

    private ProjectSnapshot Snapshot() => ProjectSnapshot.Build(board!, projMemory, projCheckpoints, running ? LiveLines() : []);

    private void SendChat()
    {
        var q = projChatInput.Trim();
        if (q.Length == 0 || board is null) return;
        projChatInput = "";
        AddChat("You", q, null);
        var (answer, source) = ProjectChat.Answer(q, Snapshot());
        if (answer is null) { projChatPending = q; AddChat("Project", "I can't answer that from the stored data, and nothing was sent to an AI. " + ProjectChat.Help, "no AI call"); }
        else { projChatPending = ""; AddChat("Project", answer, source); }
    }

    // "Ask with AI": one read-only run with only the lines of the stored data that concern the question. It changes nothing and does not start a project run.
    private async Task AskAiAsync()
    {
        var q = projChatInput.Trim().Length > 0 ? projChatInput.Trim() : projChatPending;
        if (q.Length == 0 || board is null || projAsking) return;
        if (BudgetGate() is { } budget) { AddChat("Project", "The usage budget does not allow a new agent run now: " + budget, null); return; }
        if (projChatInput.Trim().Length > 0) AddChat("You", q, null);
        projChatInput = ""; projChatPending = "";
        projAsking = true;
        await InvokeAsync(StateHasChanged);
        try
        {
            var snapshot = Snapshot();
            var (answer, error) = await NewDirector().AskAsync(q, ProjectChat.ContextFor(q, snapshot), CancellationToken.None);
            AddChat("Project (AI)", answer ?? error ?? "No answer.", answer is null ? null : "one read-only run, only the data that concerns the question");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { AddChat("Project", "The question could not be asked: " + ex.Message, null); }
        finally { projAsking = false; }
    }

    // ---- the plan approval: nothing reaches the backlog before the person approves the plan ----

    private bool PlanDecisionReady => !running && board is { Project.Status: ProjectStatus.AwaitingApproval, Project.Phase: ProjectPhase.PlanApproval } && workspace is not null && WorkspaceBlocker() is null;

    private async Task ApprovePlanAsync()
    {
        if (!PlanDecisionReady || board!.ApprovePlan() is { } error) return;
        projRejecting = false;
        if (!TrySaveBoard()) return;
        await RunProjectAsync();
    }

    private void StartReject() => (projRejecting, projRejectText) = (true, "");

    private async Task RejectPlanAsync()
    {
        if (!PlanDecisionReady || string.IsNullOrWhiteSpace(projRejectText)) return;
        if (board!.RejectPlan(projRejectText) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        (projRejecting, projRejectText) = (false, "");
        if (!TrySaveBoard()) return;
        if (board.Project.Status == ProjectStatus.Running) await RunProjectAsync();   // the Architect plans again with the feedback
    }

    private static string StatusLabel(ProjectStatus s) => s switch
    {
        ProjectStatus.NeedsAttention => "Needs attention",
        ProjectStatus.AwaitingApproval => "Awaiting your approval",
        _ => s.ToString(),
    };

    private void RequestReset() => projConfirmReset = true;

    private void ResetProject()
    {
        if (running || board is null || board.Project.Status == ProjectStatus.Running) return;
        board.ResetProject();
        taskCtx = null;                 // a new project is a new execution (history record, usage, budget)
        (projPreview, projPreviewError, projConfirmReset, projConfirmApprove) = (null, null, false, false);
        if (TrySaveBoard()) (projNotice, projNoticeIsError) = ("The project was reset: the team and the tasks stay on the board; the integration branch and worktrees are not touched.", false);
    }

    // ---- the approval ---------------------------------------------------------------------------------------------------------------

    private void RequestApprove() => projConfirmApprove = true;
    private bool ApproveReady => projPreview is { Commit: not null } pv && (pv.Sensitive.Count == 0 || projAckSensitive);
    private void CancelApprove() => projConfirmApprove = false;

    // The only thing in the app that writes to the user's own branch, and only from this explicit confirmation. Never pushes.
    private async Task ApproveIntegrationAsync()
    {
        if (running || projBusy || board is not { Project: { Status: ProjectStatus.Completed, IntegratedCommit: null } } || !projConfirmApprove || !ApproveReady) return;
        projBusy = true;
        projNotice = null;
        try
        {
            var target = board.Project.TargetBranch;
            var result = await NewDirector().ApproveAsync(projPreview!.Commit!, CancellationToken.None);   // exactly the reviewed commit
            if (result.Ok)
            {
                (projNotice, projNoticeIsError) = ($"Integrated into {target} (merge commit {Short(result.Commit)}). Nothing was pushed.", false);
                if (taskCtx is { } ctx)
                {
                    ctx.Recorder.BeginAnotherRun(); // the time spent waiting for the approval is not part of the execution
                    ctx.Recorder.Add(new StepRecord { Type = "integration", NodeId = "git", Name = "Approved integration", StartedAt = DateTime.UtcNow, TaskPhase = "approve", Decision = $"merged into {target} ({Short(result.Commit)}) after the user's approval" });
                    SaveHistory(ctx.Recorder, null);
                }
            }
            else
            {
                projNoticeIsError = true;
                projNotice = result.Conflicts.Count > 0 ? $"Merge conflict in {string.Join(", ", result.Conflicts.Take(6))}: it was aborted and nothing was changed. Resolve it yourself (the work is on {board.IntegrationBranch}) or change your branch, then approve again." : result.Error;
            }
        }
        catch (Exception ex)
        {
            (projNotice, projNoticeIsError) = ($"Could not integrate: {ex.Message}", true);
        }
        finally
        {
            (projBusy, projConfirmApprove) = (false, false);
            if (board?.Project.IntegratedCommit is not null) (projPreview, projPreviewError) = (null, null);
            else _ = LoadPreviewAsync();   // not merged: the preview is read again (the branch may have moved)
        }
    }

    // ---- what the panel shows -----------------------------------------------------------------------------------------------------

    private static readonly (ProjectPhase Phase, string Label)[] ProjectPhases =
        [(ProjectPhase.Architect, "Architect"), (ProjectPhase.Planning, "Project Manager"), (ProjectPhase.PlanApproval, "Plan approval"), (ProjectPhase.Execution, "Tasks"), (ProjectPhase.FinalReview, "Final review")];

    // done | current | stopped | failed | attention | pending (for the phase tracker)
    private string PhaseState(ProjectPhase phase)
    {
        var p = Proj;
        if (p is null || p.Status == ProjectStatus.Idle) return "pending";
        if (p.Status == ProjectStatus.Completed || p.Phase == ProjectPhase.Done || p.Phase > phase) return "done";
        if (p.Phase < phase) return "pending";
        return p.Status switch { ProjectStatus.Running or ProjectStatus.AwaitingApproval => "current", ProjectStatus.Stopped => "stopped", ProjectStatus.Failed => "failed", _ => "attention" };
    }

    private string ApprovalState => Proj switch
    {
        { Status: ProjectStatus.Completed, IntegratedCommit: not null } => "done",
        { Status: ProjectStatus.Completed } => "current",
        _ => "pending",
    };

    private (int Done, int Total) TaskProgress => board is null ? (0, 0) : (board.Tasks.Count(t => t.State == TaskState.Completed), board.Count);
}
