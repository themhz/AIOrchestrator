// The browser Playwright drives (headless Chromium): where it lives, whether it is there, and how it gets there.
// It is downloaded ONLY when the person presses "Install browser" (about 150 MB from Playwright's download servers) into this app's own folder -
// never into a project and never into the shared Playwright cache. AIORCHESTRATOR_BROWSERS overrides the folder (the tests use it).
public enum BrowserInstallState { Missing, Installed }

public static class BrowserInstall
{
    public static string Folder { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_BROWSERS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "browsers"));

    // Playwright reads this variable when it starts its driver: set before every use.
    public static void Configure() => Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", Folder);

    public static BrowserInstallState Status()
    {
        try
        {
            if (!Directory.Exists(Folder)) return BrowserInstallState.Missing;
            var has = Directory.EnumerateDirectories(Folder).Any(d => Path.GetFileName(d).StartsWith("chromium_headless_shell-", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(d).StartsWith("chromium-", StringComparison.OrdinalIgnoreCase));
            return has ? BrowserInstallState.Installed : BrowserInstallState.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return BrowserInstallState.Missing; }
    }

    // null = installed; otherwise why not. Never throws.
    public static async Task<string?> InstallAsync(CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Configure();
            var work = Task.Run(() => Microsoft.Playwright.Program.Main(["install", "chromium"]), CancellationToken.None);
            var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromMinutes(10), ct));
            if (finished != work) return ct.IsCancellationRequested ? "The installation was cancelled." : "The installation took longer than 10 minutes and was abandoned.";
            var exit = await work;
            if (exit != 0) return $"The Playwright installer failed (exit code {exit}). Check the internet connection and that {Folder} is writable.";
            return Status() == BrowserInstallState.Installed ? null : "The installer finished but no Chromium was found in " + Folder + ".";
        }
        catch (OperationCanceledException) { return "The installation was cancelled."; }
        catch (Exception ex) { return "The installation failed: " + Alert.Clean(ex.Message, 300); }
    }
}
