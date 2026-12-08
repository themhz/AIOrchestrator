using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Alerts: when a project stops or is blocked and waits for the person, one message goes to a Windows notification and (optionally) to the phone.
//
//  - What triggers one: the project ends Failed, NeedsAttention (including a Blocked task), AwaitingApproval, or pauses itself because the budget
//    is reached. A Completed project, a person's own Stop and everything that keeps running send nothing.
//  - The reason is the project's own message, redacted (Redaction.cs) and cut short. The "!" in the dashboard and the project panel show the same text.
//  - Windows: a toast from Windows PowerShell 5.1 (the only PowerShell with the toast API), started without a window; the text travels in environment
//    variables, never inside the script, so it cannot change what the script does.
//  - Phone: ntfy (https://ntfy.sh or your own server). It is OFF until a topic is entered, because it is the only thing in the app that sends text off
//    this computer. The topic works like a password: anyone who knows it can read the alerts, so the settings ask for a long random one.
//  - An alert never affects the run: every sender failure is caught and returned as a line for the person to read.
public enum AlertKind { Failed, Blocked, NeedsAttention, AwaitingApproval, BudgetPaused }

public sealed record Alert(AlertKind Kind, string Project, string Reason)
{
    public const int MaxReason = 500;

    public string Title => Kind switch
    {
        AlertKind.Failed => $"❗ {Project}: the project failed",
        AlertKind.Blocked => $"❗ {Project}: blocked",
        AlertKind.NeedsAttention => $"❗ {Project}: needs your attention",
        AlertKind.AwaitingApproval => $"❗ {Project}: waiting for your approval",
        AlertKind.BudgetPaused => $"❗ {Project}: paused (budget)",
        _ => $"❗ {Project}",
    };

    // The alert a finished run raises, or null when nothing needs the person (Completed, Stopped by the person, Idle, Running).
    public static Alert? For(ProjectStatus status, string? message, string project)
    {
        var kind = status switch
        {
            ProjectStatus.Failed => AlertKind.Failed,
            ProjectStatus.NeedsAttention => message is not null && message.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ? AlertKind.Blocked : AlertKind.NeedsAttention,
            ProjectStatus.AwaitingApproval => AlertKind.AwaitingApproval,
            _ => (AlertKind?)null,
        };
        return kind is { } k ? new Alert(k, Clean(project, 80), Clean(message, MaxReason, "No reason was reported.")) : null;
    }

    public static Alert Budget(string project, string reason) => new(AlertKind.BudgetPaused, Clean(project, 80), Clean(reason, MaxReason, "The budget is reached."));

    // Redacted, one line of whitespace, cut.
    public static string Clean(string? text, int max, string fallback = "")
    {
        var t = Regex.Replace(Redaction.Redact(text ?? ""), @"\s+", " ").Trim();
        if (t.Length == 0) return fallback;
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}

// What the person turned on. Saved in %LOCALAPPDATA%\AIOrchestrator\alerts.json (AIORCHESTRATOR_ALERTS overrides the file; the tests use it).
public sealed class AlertSettings
{
    public bool Windows { get; set; } = true;
    public string NtfyServer { get; set; } = "https://ntfy.sh";
    public string NtfyTopic { get; set; } = "";     // empty: no phone alerts
    public bool Phone => NtfyTopic.Length > 0;
}

public static class AlertStore
{
    public static string FilePath { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_ALERTS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "alerts.json"));

    private static readonly Regex TopicPattern = new(@"\A[A-Za-z0-9_-]{8,64}\z");

    // Missing or unreadable: the defaults (Windows alerts on, no phone). Always checked again, so that a damaged file cannot send anything somewhere.
    public static AlertSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length <= 10_000
                && JsonSerializer.Deserialize<AlertSettings>(File.ReadAllText(FilePath)) is { } s && Validate(s) is null)
                return s;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AlertSettings();
    }

    public static void Save(AlertSettings s)
    {
        if (Validate(s) is { } problem) throw new ArgumentException(problem);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(s));
    }

    // null = fine. The server must be https (or this computer, for a self-hosted test); the topic is letters, digits, _ and - only.
    public static string? Validate(AlertSettings s)
    {
        s.NtfyTopic = (s.NtfyTopic ?? "").Trim();
        s.NtfyServer = (s.NtfyServer ?? "").Trim().TrimEnd('/');
        if (s.NtfyTopic.Length == 0) return null;   // phone alerts off: the server is not used
        if (!TopicPattern.IsMatch(s.NtfyTopic)) return "The ntfy topic must be 8 to 64 letters, digits, _ or - (use a long random one: anyone who knows it can read your alerts).";
        if (!Uri.TryCreate(s.NtfyServer, UriKind.Absolute, out var uri) || uri.Query.Length > 0 || uri.UserInfo.Length > 0 || (uri.AbsolutePath.Length > 1))
            return "The ntfy server must be a plain address such as https://ntfy.sh.";
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            return "The ntfy server must use https (http only for this computer).";
        return null;
    }

    public static string NewTopic() => "aiorch-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
}

public interface IAlertSink
{
    string Name { get; }
    Task SendAsync(Alert alert, CancellationToken ct);
}

public sealed class WindowsToastSink : IAlertSink
{
    public string Name => "Windows notification";

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
        [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
        $t = [System.Security.SecurityElement]::Escape($env:AIO_ALERT_TITLE)
        $m = [System.Security.SecurityElement]::Escape($env:AIO_ALERT_TEXT)
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text>$t</text><text>$m</text></binding></visual></toast>")
        $app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show([Windows.UI.Notifications.ToastNotification]::new($xml))
        """;

    public async Task SendAsync(Alert alert, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(exe)) throw new InvalidOperationException("Windows PowerShell is not available.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)) }) psi.ArgumentList.Add(a);
        psi.Environment["AIO_ALERT_TITLE"] = alert.Title;
        psi.Environment["AIO_ALERT_TEXT"] = alert.Reason;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Windows PowerShell did not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (Exception) { } throw new TimeoutException("The Windows notification took too long."); }
        if (process.ExitCode != 0) throw new InvalidOperationException("The Windows notification failed: " + Alert.Clean(await error, 200));
    }
}

public sealed class NtfySink(string server, string topic, HttpMessageHandler? handler = null) : IAlertSink
{
    public string Name => "phone notification (ntfy)";
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient http = handler is null ? Shared : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

    public async Task SendAsync(Alert alert, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { topic, title = alert.Title, message = alert.Reason, priority = 4, tags = new[] { "warning" } });
        using var response = await http.PostAsync(server, new StringContent(body, Encoding.UTF8, "application/json"), ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"ntfy answered {(int)response.StatusCode}.");
    }
}

public static class AlertCenter
{
    public static IReadOnlyList<IAlertSink> SinksFor(AlertSettings s)
    {
        var sinks = new List<IAlertSink>();
        if (s.Windows) sinks.Add(new WindowsToastSink());
        if (s.Phone && AlertStore.Validate(s) is null) sinks.Add(new NtfySink(s.NtfyServer, s.NtfyTopic));
        return sinks;
    }

    // Sends the alert to every sink. Never throws: what failed comes back as lines ("Windows notification: ..."), empty when all went out.
    public static async Task<IReadOnlyList<string>> RaiseAsync(Alert alert, IEnumerable<IAlertSink> sinks, CancellationToken ct = default)
    {
        var problems = new List<string>();
        foreach (var sink in sinks)
        {
            try { await sink.SendAsync(alert, ct); }
            catch (Exception ex) { problems.Add($"{sink.Name}: {Alert.Clean(ex.Message, 200, "failed")}"); }
        }
        return problems;
    }

    public static Task<IReadOnlyList<string>> RaiseAsync(Alert alert) => RaiseAsync(alert, SinksFor(AlertStore.Load()));
}
