namespace AIOrchestrator.Components.Pages;

// Individual persistent memory of an agent ("Enable Agent Memory" in Agent Settings): this panel views, edits and clears
// it. It is stored per saved workflow and stable agent id (see AgentMemory.cs), so it needs a saved workflow.
// Changes made here are saved at once; they are not part of the workflow file. The workflow run reads/updates the same files.
public partial class Home
{
    private AgentNode? amNode;            // the agent whose memory is shown (null = panel closed)
    private SharedMemory amMemory = new();
    private string amKey = "";
    private string amValue = "";
    private string? amError;
    private bool amConfirmClear;          // "Clear Memory" waits for a second click
    private int amEpoch;                  // bumped after a rejected edit so the input shows the real value again

    private void OpenAgentMemory(AgentNode node)
    {
        (amNode, amKey, amValue, amError, amConfirmClear) = (node, "", "", null, false);
        ReloadAgentMemory();
    }

    private void CloseAgentMemory() => (amNode, amError, amConfirmClear) = (null, null, false);

    // (Re)reads the stored memory of the shown agent; also used after a run, a save, a load or a delete.
    private void ReloadAgentMemory()
    {
        if (amNode is null) return;
        if (wfName is null || !amNode.Agent.HasMemory)
        {
            amMemory = new SharedMemory();
            return;
        }
        try
        {
            amMemory = AgentMemoryStore.Load(wfName, amNode.Id);
        }
        catch (Exception ex)
        {
            (amMemory, amError) = (new SharedMemory(), ex.Message);
        }
    }

    private bool AgentMemoryEditable => !running && wfName is not null && amNode is { Agent.HasMemory: true };

    private void AddAgentMemory()
    {
        var key = amKey.Trim();
        if (!AgentMemoryEditable) return;
        if (SharedMemory.ValidateKey(key) is { } keyError) { amError = keyError; return; }
        if (amMemory.Contains(key)) { amError = $"'{key}' already exists: edit its value in the list."; return; }
        if (TrySetAgentMemory(key, amValue)) (amKey, amValue) = ("", "");
    }

    private void EditAgentMemory(string key, string? value)
    {
        if (AgentMemoryEditable) TrySetAgentMemory(key, value ?? "");
    }

    private void DeleteAgentMemory(string key)
    {
        if (!AgentMemoryEditable) return;
        amMemory.Remove(key);
        SaveAgentMemory();
    }

    // Clear Memory: removes every entry of this agent (two clicks: the first one asks for confirmation).
    private void ClearAgentMemory()
    {
        if (!AgentMemoryEditable) return;
        if (!amConfirmClear) { amConfirmClear = true; return; }
        amConfirmClear = false;
        try
        {
            AgentMemoryStore.Clear(wfName!, amNode!.Id);
            (amMemory, amError) = (new SharedMemory(), null);
        }
        catch (Exception ex)
        {
            amError = ex.Message;
        }
    }

    private bool TrySetAgentMemory(string key, string value)
    {
        try
        {
            amMemory.Apply(new Dictionary<string, string> { [key] = value }, SharedMemory.InitialSource);
            return SaveAgentMemory();
        }
        catch (InvalidDataException ex)
        {
            (amError, amEpoch) = (ex.Message, amEpoch + 1);
            return false;
        }
    }

    private bool SaveAgentMemory()
    {
        amConfirmClear = false;
        try
        {
            AgentMemoryStore.Save(wfName!, amNode!.Id, amMemory);
            amError = null;
            return true;
        }
        catch (Exception ex)
        {
            amError = $"Could not save: {ex.Message}";
            return false;
        }
    }

    // The saved workflow decides which agents exist: when it is saved or loaded, memories of other agents are removed,
    // and when it replaces another workflow's file, that workflow's memories go too. Never fails the save / load.
    private void SyncAgentMemory(string workflow, WorkflowFile file, bool replaced)
    {
        try
        {
            if (replaced) AgentMemoryStore.DeleteWorkflow(workflow);
            AgentMemoryStore.Prune(workflow, file.Nodes.Where(n => n.Type == "agent").Select(n => n.Id));
        }
        catch (Exception ex)
        {
            Report($"Could not update the agent memory files: {ex.Message}", error: true);
        }
    }

    // The memory problem that blocks a run, or null: agent memory is stored per saved workflow.
    private string? AgentMemoryBlocker() =>
        wfName is null && nodes.Any(n => n.Agent.HasMemory) ? "Agent memory is stored per saved workflow: save the workflow first." : null;
}
