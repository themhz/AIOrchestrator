namespace AIOrchestrator.Components.Pages;

// Browser Testing (Part 3; see BrowserSpec.cs, BrowserRunner.cs, BrowserGate.cs): the project's settings, the installation of Chromium (only when the person presses
// the button), a "Check now" smoke test, and what the person decides when the test ENVIRONMENT failed: retry, install, or go on without browser evidence.
public partial class Home
{
    private BrowserSettings bwEdit = new();
    private string bwOrigins = "", bwViewports = "";
    private string? bwNotice, bwError, bwCheck;
    private bool bwBusy;
    private TaskBoard? bwFor;

    private BrowserEvidence? BrowserEvidenceNow() => board is null || wfName is null || workspace is null ? null
        : new BrowserEvidence(CheckpointStore.Default.BrowserPath(wfName, board.Workspace), CheckpointStore.Default.BrowserFolder(wfName, board.Workspace), workspace, board.Project.CheckpointExcludes);

    private string? BrowserShotUri(string recordId, string file) =>
        BrowserEvidenceNow()?.Screenshot(recordId, file) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    // The form shows the settings of the open board; it is filled again when another board is opened.
    private void EnsureBrowserForm()
    {
        if (board is null || ReferenceEquals(bwFor, board)) return;
        var s = board.Project.Browser ?? new BrowserSettings();
        bwEdit = new BrowserSettings { Enabled = s.Enabled, BaseUrl = s.BaseUrl, Origins = [.. s.Origins], StartCommand = s.StartCommand, ReadyPath = s.ReadyPath, Viewports = [.. s.Viewports], TimeoutSeconds = s.TimeoutSeconds };
        (bwOrigins, bwViewports, bwFor, bwNotice, bwError, bwCheck) = (string.Join(", ", s.Origins), string.Join(", ", s.Viewports), board, null, null, null);
    }

    // The form as settings (null with bwError when it cannot be read).
    private BrowserSettings? ReadBrowserForm()
    {
        var viewports = new List<int>();
        foreach (var part in bwViewports.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out var w)) { bwError = $"\"{part}\" is not a viewport width in pixels."; return null; }
            viewports.Add(w);
        }
        return new BrowserSettings
        {
            Enabled = bwEdit.Enabled, BaseUrl = bwEdit.BaseUrl, StartCommand = bwEdit.StartCommand, ReadyPath = bwEdit.ReadyPath, TimeoutSeconds = bwEdit.TimeoutSeconds, Viewports = viewports,
            Origins = [.. bwOrigins.Split([',', ' ', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        };
    }

    private void SaveBrowser()
    {
        (bwNotice, bwError) = (null, null);
        if (ProjectSettingsLocked || board is null) { bwError = "Settings cannot be changed while the project runs."; return; }
        if (ReadBrowserForm() is not { } settings) return;
        if (board.SetBrowser(settings) is { } problem) { bwError = problem; return; }
        if (!TrySaveBoard()) { bwError = projNotice; return; }
        (bwFor, bwNotice) = (null, "Saved.");   // (the form shows what was saved, tidied)
        EnsureBrowserForm();
        bwNotice = "Saved.";
    }

    private async Task InstallBrowserAsync()
    {
        (bwNotice, bwError, bwBusy) = (null, null, true);
        await Render();
        try { bwError = await BrowserInstall.InstallAsync(); if (bwError is null) bwNotice = "Chromium is installed."; }
        finally { bwBusy = false; }
    }

    // One page load per viewport: is the app answering, and is its first page healthy? Not stored as evidence of any task.
    private async Task CheckBrowserNowAsync()
    {
        (bwNotice, bwError, bwCheck) = (null, null, null);
        if (workspace is null) { bwError = "Choose the Project Workspace first."; return; }
        if (ReadBrowserForm() is not { } settings) return;
        if (settings.Validate() is { } problem) { bwError = problem; return; }
        var (spec, errors) = BrowserSpec.Parse("""{"version":1,"steps":[{"op":"goto","url":"/"}]}""", settings);
        if (spec is null) { bwError = string.Join(" ", errors); return; }
        bwBusy = true;
        await Render();
        try
        {
            var result = await BrowserRunner.RunAsync(spec, settings, workspace, new PlaywrightDriver(), null, CancellationToken.None);
            bwCheck = result.Outcome switch
            {
                BrowserOutcome.Passed => $"The first page is healthy at {string.Join(", ", result.Viewports.Select(v => v.Width))} px ({result.Ms} ms).",
                BrowserOutcome.Failed => "The first page has problems: " + string.Join(" | ", result.Viewports.SelectMany(v => v.Findings.Select(f => $"{v.Width} px {f.Kind}: {f.Text}")).Take(6)),
                _ => $"The test environment failed ({result.Infra}): {result.InfraDetail} {result.Fix}",
            };
        }
        finally { bwBusy = false; }
    }

    // What the person decides for a task whose browser check could not run.
    private async Task RetryBrowserAsync(string id)
    {
        if (ProjectActive || board is null) return;
        if (board.RetryBrowser(id) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) await ContinueAfterBrowserAsync();
    }

    private async Task InstallAndRetryAsync(string id)
    {
        await InstallBrowserAsync();
        if (bwError is null) await RetryBrowserAsync(id); else (projNotice, projNoticeIsError) = (bwError, true);
    }

    private async Task WaiveBrowserAsync(string id)
    {
        if (ProjectActive || board is null) return;
        if (board.WaiveBrowser(id) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) await ContinueAfterBrowserAsync();
    }

    private async Task ExpectStatusesAsync(string id)
    {
        if (ProjectActive || board is null) return;
        if (board.ExpectStatuses(id) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) await ContinueAfterBrowserAsync();
    }

    private async Task SendBackStatusesAsync(string id)
    {
        if (ProjectActive || board is null) return;
        if (board.SendBackStatuses(id) is { } error) { (projNotice, projNoticeIsError) = (error, true); return; }
        if (TrySaveBoard()) await ContinueAfterBrowserAsync();
    }

    private async Task ContinueAfterBrowserAsync()
    {
        if (board is { } b && b.Project.Status is ProjectStatus.NeedsAttention && b.ResumeBlocker is null && ProjectBlocker() is null) await ContinueProjectAsync();   // (it asked for this decision)
    }
}
