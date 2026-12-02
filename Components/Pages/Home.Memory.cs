namespace AIOrchestrator.Components.Pages;

// Shared Workflow Memory panel: the user edits the INITIAL memory (saved with the workflow); every run works on its own
// copy (runMemory), which agents may read and write, and which the panel shows live. A run never changes the initial memory.
public partial class Home
{
    private SharedMemory initialMemory = new();
    private SharedMemory? runMemory;      // the memory of the current / last run (null before the first run)
    private bool memOpen;
    private string memKey = "";
    private string memValue = "";
    private string? memError;
    private int memEpoch;                 // bumped after a rejected edit so the input shows the real value again

    private void ToggleMemory() => memOpen = !memOpen;

    private void AddMemory()
    {
        if (running) return;
        var key = memKey.Trim();
        if (SharedMemory.ValidateKey(key) is { } keyError) { memError = keyError; return; }
        if (initialMemory.Contains(key)) { memError = $"'{key}' already exists: edit its value in the list."; return; }
        if (!TrySetMemory(key, memValue)) return;
        (memKey, memValue) = ("", "");
    }

    private void EditMemory(string key, string? value)
    {
        if (!running) TrySetMemory(key, value ?? "");
    }

    private void DeleteMemory(string key)
    {
        if (running) return;
        initialMemory.Remove(key);
        memError = null;
    }

    private bool TrySetMemory(string key, string value)
    {
        try
        {
            initialMemory.Apply(new Dictionary<string, string> { [key] = value }, SharedMemory.InitialSource);
            memError = null;
            return true;
        }
        catch (InvalidDataException ex)
        {
            (memError, memEpoch) = (ex.Message, memEpoch + 1);
            return false;
        }
    }

    // A new run starts from a copy of the initial memory; changes made by the agents show up in the panel as they happen.
    private SharedMemory StartRunMemory()
    {
        var memory = new SharedMemory(initialMemory.Snapshot().ToDictionary(e => e.Key, e => e.Value));
        memory.Changed += () => _ = InvokeAsync(StateHasChanged);
        return runMemory = memory;
    }
}
