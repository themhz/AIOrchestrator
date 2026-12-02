using Microsoft.AspNetCore.Components;

namespace AIOrchestrator.Components.Pages;

// Project Workspace: ONE folder per workflow (saved with it). Agents run inside it; agents set to Workspace-write may change
// files only there (see ProjectWorkspace.cs for what is accepted). The path is typed or pasted: a web page cannot open a
// native folder dialog, so it is validated instead.
public partial class Home
{
    private string? workspace;            // the validated, canonical path (null = none)
    private string? workspaceError;       // why the current workspace cannot be used right now (for example the folder is gone)
    private bool wsOpen;
    private string wsInput = "";
    private string? wsPanelError;

    private void OpenWorkspace()
    {
        (wsOpen, wsInput, wsPanelError) = (true, workspace ?? "", null);
        (formOpen, mcpOpen, histOpen, limOpen, wfDialog) = (false, false, false, false, WfDialog.None);
    }

    private void CloseWorkspace() => (wsOpen, wsPanelError) = (false, null);

    private void SetWorkspace()
    {
        if (running) return;
        var path = wsInput.Trim();
        if (ProjectWorkspace.Validate(path) is { } error)
        {
            wsPanelError = error; // the previous workspace stays
            return;
        }
        (workspace, workspaceError, wsPanelError) = (ProjectWorkspace.Normalize(path), null, null);
        wsInput = workspace;
    }

    private void ClearWorkspace()
    {
        if (running) return;
        (workspace, workspaceError, wsPanelError, wsInput) = (null, null, null, "");
    }

    // The workspace of a loaded / saved workflow may have been moved or deleted since: shown instead of failing a run.
    private void RecheckWorkspace() => workspaceError = workspace is null ? null : ProjectWorkspace.Validate(workspace);

    private void SetSandbox(ChangeEventArgs e) =>
        formSandbox = ProjectWorkspace.TryParse(e.Value?.ToString(), out var mode) ? mode : SandboxMode.ReadOnly;

    private string? WorkspaceBlocker() => workspaceError is null ? null : $"Project Workspace: {workspaceError}";
}
