using Microsoft.JSInterop;

namespace AIOrchestrator.Components.Pages;

// Save / Save As / Load / New / Delete of workflows (local JSON files, see WorkflowFile.cs).
public partial class Home
{
    private sealed class JsPos
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    private sealed class JsWaypoints   // the custom path of one connection, as the page holds it
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        public string? Port { get; set; }
        public List<JsPos> Points { get; set; } = [];
    }

    private enum WfDialog { None, SaveAs, Load, Confirm }

    private WfDialog wfDialog;
    private string? wfName;                // the saved workflow on the canvas (null = untitled / not saved yet)
    private string wfInput = "";           // name typed in "Save As"
    private bool wfOverwrite;              // "Save As" found an existing file and waits for a second click
    private string? wfError;               // shown inside the open dialog
    private string? wfMessage;             // short result shown next to the buttons
    private bool wfMessageIsError;
    private IReadOnlyList<WorkflowInfo> wfList = [];
    private string wfConfirmText = "";
    private Func<Task>? wfConfirmAction;
    private string? savedSnapshot;         // the design as it was when last saved / loaded: used to detect unsaved changes
    private bool baselinePending = true;   // take that snapshot after the next render (positions are read from the page)
    private Dictionary<string, JsPos>? pendingPositions;
    private List<JsWaypoints>? pendingWaypoints;   // connector paths to set after the next render (a loaded / new workflow: none = clear)

    // ---- design <-> file ---------------------------------------------------------------------------------------

    // The design as a file. Positions are read from the page (nodes are dragged there). Only design data and the Requirements text are
    // included: no outputs, statuses or activity. The Requirements are always written, even when empty.
    private async Task<WorkflowFile> ToFileAsync()
    {
        var positions = await JS.InvokeAsync<Dictionary<string, JsPos>>("orchestratorCanvas.getPositions");
        var paths = (await JS.InvokeAsync<List<JsWaypoints>>("orchestratorCanvas.getWaypoints")).ToDictionary(w => (w.From, w.To, w.Port));
        (int X, int Y) At(string id, int x, int y) => positions.TryGetValue(id, out var p) ? (p.X, p.Y) : (x, y);

        var file = new WorkflowFile();
        var (rx, ry) = At(RequirementsId, 40, 100);
        file.Nodes.Add(new WorkflowNode { Id = RequirementsId, Type = "requirements", X = rx, Y = ry });
        foreach (var n in nodes)
        {
            var (x, y) = At(n.Id, n.X, n.Y);
            (n.X, n.Y) = (x, y);
            file.Nodes.Add(new WorkflowNode
            {
                Id = n.Id, Type = "agent", X = x, Y = y, Slot = n.Slot, Orientation = n.Orient, Name = n.Agent.Name, Instructions = n.Agent.Instructions,
                ReadsMemory = n.Agent.ReadsMemory, WritesMemory = n.Agent.WritesMemory, AgentMemory = n.Agent.HasMemory, ReuseSession = n.Agent.ReuseSession,
                Sandbox = n.Agent.Sandbox == SandboxMode.WorkspaceWrite ? ProjectWorkspace.FlagOf(n.Agent.Sandbox) : null,
                Model = n.Agent.Model, ReasoningEffort = n.Agent.ReasoningEffort,
                Mcp = n.Agent.McpPermissions.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key,
                    kv => new WorkflowPermission { Allowed = [.. kv.Value.Allowed.Order()], Denied = [.. kv.Value.Denied.Order()] }),
            });
        }
        foreach (var n in ifNodes)
        {
            var (x, y) = At(n.Id, n.X, n.Y);
            (n.X, n.Y) = (x, y);
            file.Nodes.Add(new WorkflowNode { Id = n.Id, Type = "if", X = x, Y = y, Slot = n.Slot, Field = n.Field ?? "", Operator = n.Operator, Value = n.Value ?? "" });
        }
        if (loopSlot is int slot)
        {
            var (x, y) = At(WorkflowExecutor.LoopId, loopX, loopY);
            (loopX, loopY) = (x, y);
            file.Nodes.Add(new WorkflowNode { Id = WorkflowExecutor.LoopId, Type = "loop", X = x, Y = y, Slot = slot, MaxIterations = loopIterations });
        }
        file.Connections.AddRange(connections.Select(c => new WorkflowConnection
        {
            From = c.From, To = c.To, Port = c.Port,
            Waypoints = paths.TryGetValue((c.From, c.To, c.Port), out var path) && path.Points.Count > 0 ? path.Points.Select(p => new WorkflowPoint { X = p.X, Y = p.Y }).ToList() : null,
        }));
        file.Workspace = workspace; // the Project Workspace belongs to the workflow
        file.Requirements = requirements; // and so do the Requirements: a change of the text is an unsaved change
        file.BudgetCredits = budgetCredits;   // and the optional usage budget
        // Only the initial memory is part of the design; what a run writes to its own memory is never saved here.
        if (initialMemory.Count > 0) file.Memory = initialMemory.Snapshot().ToDictionary(e => e.Key, e => e.Value);
        return file;
    }

    // Replaces the canvas with a (validated) file. Outputs, statuses and activity start empty.
    private void ApplyFile(WorkflowFile file)
    {
        ClearDesign();
        var positions = new Dictionary<string, JsPos>();
        foreach (var n in file.Nodes)
        {
            positions[n.Id] = new JsPos { X = n.X, Y = n.Y };
            switch (n.Type)
            {
                case "agent":
                    var permissions = (n.Mcp ?? []).ToDictionary(kv => kv.Key, kv => new McpPermission(kv.Value.Allowed, kv.Value.Denied));
                    nodes.Add(new AgentNode(n.Id, n.Slot, new Agent(n.Name!, n.Instructions!, permissions, n.ReadsMemory, n.WritesMemory, n.AgentMemory,
                        ProjectWorkspace.TryParse(n.Sandbox, out var sandbox) ? sandbox : SandboxMode.ReadOnly, n.ReuseSession, n.Model, n.ReasoningEffort)) { X = n.X, Y = n.Y, Orient = n.Orientation });
                    break;
                case "if":
                    ifNodes.Add(new IfNode(n.Id, n.Slot) { X = n.X, Y = n.Y, Field = n.Field ?? "", Operator = n.Operator ?? "equals", Value = n.Value ?? "" });
                    break;
                case "loop":
                    (loopSlot, loopX, loopY, loopIterations) = (n.Slot, n.X, n.Y, n.MaxIterations ?? WorkflowExecutor.DefaultIterations);
                    break;
            }
        }
        connections.AddRange(file.Connections.Select(c => new Connection(c.From, c.To, c.Port)));
        initialMemory = new SharedMemory(file.Memory);
        requirements = file.Requirements ?? ""; // a file saved before the Requirements were stored has none: the editor is cleared, never left with the previous workflow's text
        workspace = file.Workspace;
        budgetSetting = new BudgetSetting(file.BudgetCredits);
        RecheckWorkspace(); // the folder may be gone: shown, and Run stays disabled until another one is chosen
        nextId = NextNumber(nodes.Select(n => n.Id));
        nextIfId = NextNumber(ifNodes.Select(n => n.Id));
        pendingPositions = positions;
        pendingWaypoints = file.Connections.Where(c => c.Waypoints is { Count: > 0 })
            .Select(c => new JsWaypoints { From = c.From, To = c.To, Port = c.Port, Points = c.Waypoints!.Select(p => new JsPos { X = p.X, Y = p.Y }).ToList() }).ToList();
        baselinePending = true;
    }

    // "New": the same starting workflow as a new session.
    private void ResetToDefault()
    {
        ClearDesign();
        requirements = ""; // New: an empty workflow asks for nothing yet
        nodes.AddRange(DefaultNodes());
        connections.AddRange(DefaultConnections());
        (nextId, nextIfId) = (3, 1);
        pendingPositions = new Dictionary<string, JsPos> { [RequirementsId] = new JsPos { X = 40, Y = 100 } };
        foreach (var n in nodes) pendingPositions[n.Id] = new JsPos { X = n.X, Y = n.Y };
        pendingWaypoints = [];   // the default connections have the automatic paths
        baselinePending = true;
    }

    private void ClearDesign()
    {
        UnshareRunState();   // another design: this page no longer shows a run that another page shows too
        (formOpen, mcpOpen, selected, loopSlot, loopStatus, loopText, loopIterations) =
            (false, false, null, null, NodeStatus.Idle, "", WorkflowExecutor.DefaultIterations);
        nodes.Clear();
        ifNodes.Clear();
        connections.Clear();
        followedEdges.Clear();
        (initialMemory, runMemory, memError) = (new SharedMemory(), null, null);
        CloseAgentMemory();
        CloseTasks();
        if (!running) (board, taskError) = (null, null);   // another design: the previous workflow's board is never shown for it (it is read again when opened)
        (projOpen, projNotice, projGit, projPreview) = (false, null, null, null);
        taskGit = null;
        (budgetSetting, budgetSteps, budgetRecorder, budgetError, pauseReason) = (new BudgetSetting(null), null, null, null, null);
        taskCtx = null; // another workflow: its tasks have their own execution
        (taskReport, taskReportIsError) = ([], false);
        InvalidateRetry(); // another workflow: nothing to retry
        (runUsage, runWallMs) = (null, null);
        (workspace, workspaceError, wsOpen, wsPanelError) = (null, null, false, null);
    }

    private static int NextNumber(IEnumerable<string> ids) =>
        ids.Select(id => int.TryParse(id[(id.LastIndexOf('-') + 1)..], out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;

    // ---- unsaved changes -----------------------------------------------------------------------------------------

    private async Task<bool> HasUnsavedChangesAsync() =>
        savedSnapshot is null || (await ToFileAsync()).ToJson() != savedSnapshot;

    private async Task ConfirmIfUnsavedAsync(string question, Func<Task> action)
    {
        if (!await HasUnsavedChangesAsync())
        {
            await action();
            return;
        }
        (wfDialog, wfConfirmText, wfConfirmAction, wfError) = (WfDialog.Confirm, $"The workflow on the canvas has unsaved changes that will be lost. {question}", action, null);
    }

    private async Task RunWfConfirm()
    {
        var action = wfConfirmAction;
        (wfDialog, wfConfirmAction) = (WfDialog.None, null);
        if (!running && action is not null) await action();
    }

    private void CloseWorkflowDialog() => (wfDialog, wfOverwrite, wfError, wfConfirmAction) = (WfDialog.None, false, null, null);

    private void Report(string message, bool error = false) => (wfMessage, wfMessageIsError) = (message, error);

    // ---- buttons -------------------------------------------------------------------------------------------------

    private Task NewWorkflow() =>
        running ? Task.CompletedTask : ConfirmIfUnsavedAsync("Start a new workflow anyway?", () =>
        {
            ResetToDefault();
            wfName = null;
            Report("New workflow.");
            return Task.CompletedTask;
        });

    private Task SaveWorkflow()
    {
        if (running) return Task.CompletedTask;
        if (wfName is null)
        {
            OpenSaveAs();
            return Task.CompletedTask;
        }
        return SaveAsync(wfName);
    }

    private void OpenSaveAs()
    {
        if (running) return;
        (wfDialog, wfInput, wfOverwrite, wfError, wfMessage) = (WfDialog.SaveAs, wfName ?? "", false, null, null);
    }

    private async Task ConfirmSaveAs()
    {
        var name = wfInput.Trim();
        if (running || WorkflowStore.ValidateName(name) is not null) return;
        if (!wfOverwrite && name != wfName && WorkflowStore.Exists(name))
        {
            wfOverwrite = true; // ask once before replacing another workflow
            return;
        }
        await SaveAsync(name);
    }

    private async Task SaveAsync(string name)
    {
        if (running) return;
        try
        {
            if (requirements.Length > WorkflowFile.MaxRequirements)
                throw new InvalidDataException($"The Requirements are longer than {WorkflowFile.MaxRequirements:N0} characters: they cannot be saved with the workflow.");
            var file = await ToFileAsync();
            var replacing = name != wfName && WorkflowStore.Exists(name); // another workflow's file is being replaced
            WorkflowStore.Save(name, file);
            (wfName, savedSnapshot) = (name, file.ToJson());
            CloseWorkflowDialog();
            Report($"Saved '{name}'.");
            SyncAgentMemory(name, file, replacing);
            SyncTasks(name, file, replacing);
            ReloadAgentMemory();
        }
        catch (Exception ex)
        {
            if (wfDialog == WfDialog.SaveAs) wfError = ex.Message; else Report($"Could not save: {ex.Message}", error: true);
        }
    }

    private void OpenLoad()
    {
        if (running) return;
        wfMessage = null;
        try
        {
            (wfList, wfError) = (WorkflowStore.List(), null);
        }
        catch (Exception ex)
        {
            (wfList, wfError) = ([], ex.Message);
        }
        wfDialog = WfDialog.Load;
    }

    private async Task LoadWorkflow(string name)
    {
        if (running) return;
        WorkflowFile file;
        try
        {
            file = WorkflowStore.Load(name); // validated before anything on the canvas is touched
        }
        catch (Exception ex)
        {
            wfError = $"Could not load '{name}': {ex.Message}";
            return;
        }
        wfError = null;
        await ConfirmIfUnsavedAsync($"Load '{name}' anyway?", () =>
        {
            ApplyFile(file);
            (wfName, wfDialog) = (name, WfDialog.None);
            if (AdoptIfLive()) return Task.CompletedTask;   // this workflow is running (started on another page): that execution is shown, never a second one
            Report($"Loaded '{name}'.");
            SyncAgentMemory(name, file, replaced: false);
            SyncTasks(name, file, replaced: false);
            return Task.CompletedTask;
        });
    }

    private void DeleteWorkflow()
    {
        if (running || wfName is null) return;
        var name = wfName;
        var taskCount = 0;
        try { taskCount = TaskStore.CountTasks(name); } catch (Exception) { } // only for the question below
        var tasksNote = taskCount > 0 ? $" and its {taskCount} task(s)" : "";
        (wfDialog, wfConfirmText, wfError) = (WfDialog.Confirm, $"Delete the saved workflow '{name}'? The file is removed for good (and so is the memory its agents saved{tasksNote}); the workflow stays on the canvas.", null);
        wfConfirmAction = () =>
        {
            try
            {
                WorkflowStore.Delete(name);
                AgentMemoryStore.DeleteWorkflow(name); // the individual memories belong to the saved workflow
                TaskStore.DeleteWorkflow(name);        // and so do its task boards
                (wfName, savedSnapshot) = (null, null); // the design is no longer saved anywhere
                Report($"Deleted '{name}'.");
                ReloadAgentMemory();
            }
            catch (Exception ex)
            {
                Report($"Could not delete: {ex.Message}", error: true);
            }
            return Task.CompletedTask;
        };
    }
}
