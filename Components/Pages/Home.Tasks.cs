using System.Text.Json;

namespace AIOrchestrator.Components.Pages;

// Task Board: the planned work of the saved workflow in its Project Workspace (see TaskBoard.cs). Tasks are created, edited,
// assigned and deleted by hand; nothing here assigns or runs a task automatically, and nothing is written to the workspace.
// Changes are saved at once, outside the workflow file and outside the workspace.
public partial class Home
{
    private bool taskOpen;
    // board (the board of wfName + workspace; null when the workflow is not saved or the file is damaged) and taskNotice: shared with the run (Home.LiveRun.cs)
    private string? taskError;             // a problem with the stored board (shown instead of the board)
    private bool taskFormOpen;
    private string? tfId;                  // the task being edited (null = a new one)
    private string tfTitle = "", tfDescription = "", tfCriteria = "", tfAgent = "";
    private TaskPriority tfPriority = TaskPriority.Medium;
    private TaskState tfState = TaskState.Pending;
    private TaskComplexity tfComplexity = TaskComplexity.Normal;
    private HashSet<string> tfDeps = [];
    private string? tfError;
    private string? taskConfirmDelete;     // "Delete" waits for a second click

    private void OpenTasks()
    {
        (taskOpen, formOpen, mcpOpen, histOpen, limOpen, wsOpen, wfDialog) = (true, false, false, false, false, false, WfDialog.None);
        (taskNotice, taskConfirmDelete) = (null, null);
        CloseTaskForm();
        LoadBoard();
        // after a restart: the board's execution (its budget and what it used, the manual planning included) is shown again at once
        if (!running && taskCtx is null && TryRestoreExecution() is { } restored) UseBudget(restored.Recorder);
        taskGit = null;
        _ = RefreshGitInfoAsync();
    }

    private void CloseTasks() => (taskOpen, taskFormOpen, taskNotice, taskConfirmDelete, tfError) = (false, false, null, null, null);

    private void LoadBoard()
    {
        // while a run works on the board (also one started on another page) the live board is the truth, never a copy read from disk -
        // but only the board of THIS workflow and workspace (a canvas Run has no board of its own: then the board is read as usual)
        if (AdoptIfLive() || running && board is { } live && BoardOfThisDesign(live)) return;
        (board, taskError) = (null, null);
        if (wfName is null) return;
        try
        {
            board = TaskStore.Load(wfName, workspace);
        }
        catch (Exception ex)
        {
            taskError = ex.Message; // a damaged file is never overwritten: the user fixes or removes it
        }
    }

    private bool BoardOfThisDesign(TaskBoard b) =>
        b.Workflow == wfName && string.Equals(b.Workspace is null ? null : ProjectWorkspace.Normalize(b.Workspace), workspace is null ? null : ProjectWorkspace.Normalize(workspace), StringComparison.OrdinalIgnoreCase);

    // The Project Workspace stored in the saved workflow file (the board is found again only through it).
    private string? SavedWorkspace()
    {
        if (savedSnapshot is null) return null;
        try { return JsonSerializer.Deserialize<WorkflowFile>(savedSnapshot, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Workspace; }
        catch (JsonException) { return null; }
    }

    private bool WorkspaceNotSaved => !string.Equals(SavedWorkspace(), workspace, StringComparison.OrdinalIgnoreCase);

    private HashSet<string> AgentIds => nodes.Select(n => n.Id).ToHashSet();

    private string AgentName(string id) => nodes.FirstOrDefault(n => n.Id == id) is { } node ? node.Agent.Name : id + " (removed)";

    // Runs one change on the board and saves the board; when saving fails the board is read again from disk.
    private bool ApplyBoardChange(Func<string?> change, Func<string> notice, bool toForm = false)
    {
        if (board is null || running) return false; // the board is not edited by hand while the Project Manager or the tasks run
        var error = change();
        if (error is null)
        {
            try
            {
                TaskStore.Save(board);
                (taskNotice, tfError) = (notice(), null);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Could not save: {ex.Message}";
                LoadBoard();
            }
        }
        if (toForm) tfError = error; else taskNotice = error;
        return false;
    }

    // ---- the form ------------------------------------------------------------------------------------------------------

    private void NewTask()
    {
        if (board is null || running) return;
        (tfId, tfTitle, tfDescription, tfCriteria, tfAgent, tfPriority, tfState, tfDeps, tfError, taskNotice, taskConfirmDelete) =
            (null, "", "", "", "", TaskPriority.Medium, TaskState.Pending, [], null, null, null);
        tfComplexity = TaskComplexity.Normal;
        taskFormOpen = true;
    }

    private void EditTask(TaskItem t)
    {
        if (running) return;
        (tfId, tfTitle, tfDescription, tfCriteria, tfAgent, tfPriority, tfState, tfDeps, tfError, taskNotice, taskConfirmDelete) =
            (t.Id, t.Title, t.Description, string.Join("\n", t.AcceptanceCriteria), t.AssignedAgentId ?? "", t.Priority, t.State, [.. t.Dependencies], null, null, null);
        tfComplexity = t.Complexity;
        taskFormOpen = true;
    }

    private void CloseTaskForm() => (taskFormOpen, tfError) = (false, null);

    private void ToggleDependency(string id, bool on)
    {
        if (on) tfDeps.Add(id); else tfDeps.Remove(id);
    }

    private void SaveTask()
    {
        if (board is null) return;
        var criteria = tfCriteria.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var input = new TaskInput(tfTitle, tfDescription, tfPriority, criteria, [.. tfDeps.Order(StringComparer.Ordinal)], tfAgent.Length == 0 ? null : tfAgent, tfState, tfComplexity);
        var ok = tfId is null
            ? ApplyBoardChange(() => board.Add(input, AgentIds, out _), () => "Task created.", toForm: true)
            : ApplyBoardChange(() => board.Update(tfId, input, AgentIds), () => $"Saved {tfId}.", toForm: true);
        if (ok) CloseTaskForm();
    }

    // ---- the board -----------------------------------------------------------------------------------------------------

    private void MoveTask(string id, string? state)
    {
        if (Enum.TryParse<TaskState>(state, out var parsed) && Enum.IsDefined(parsed))
            ApplyBoardChange(() => board!.SetState(id, parsed), () => $"{id} is now {TaskBoard.StateLabel(parsed)}.");
    }

    private void DeleteTask(string id)
    {
        if (running) return;
        if (taskConfirmDelete != id)
        {
            taskConfirmDelete = id;
            return;
        }
        taskConfirmDelete = null;
        var unlinked = 0;
        ApplyBoardChange(() => board!.Delete(id, out unlinked), () => $"Deleted {id}" + (unlinked > 0 ? $" (removed from the dependencies of {unlinked} task(s))." : "."));
    }

    // Dependencies of the task that are not completed yet (informational only: nothing is blocked automatically).
    private static List<string> Waiting(TaskBoard b, TaskItem t) =>
        t.State == TaskState.Completed ? [] : t.Dependencies.Where(d => b.Get(d) is { State: not TaskState.Completed }).ToList();

    // ---- the saved workflow decides which agents exist -----------------------------------------------------------------

    // Like the agent memory: when a workflow replaces another one's file, that workflow's boards go too; and tasks assigned
    // to agents that are not in the saved workflow any more become unassigned. Never fails the save / load.
    private void SyncTasks(string workflow, WorkflowFile file, bool replaced)
    {
        try
        {
            if (replaced) TaskStore.DeleteWorkflow(workflow);
            TaskStore.UnassignMissingAgents(workflow, file.Nodes.Where(n => n.Type == "agent").Select(n => n.Id));
            if (taskOpen) LoadBoard();
        }
        catch (Exception ex)
        {
            Report($"Could not update the task boards: {ex.Message}", error: true);
        }
    }
}
