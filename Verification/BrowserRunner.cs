using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

// Browser Testing, the part that runs a browser (Part 3). Everything an agent can ask for was validated first (BrowserSpec.cs); here the ORCHESTRATOR
// - not the agent's sandbox - starts the app under test (only with the command the PERSON configured), drives headless Chromium and stops everything.
//
// What a run reports, per viewport: console errors, page errors, failed and 4xx / 5xx requests, requests to addresses that are not authorized (blocked),
// horizontal overflow, images that did not load, navigation links without an accessible name, and the steps that did not hold.
// A page opened by a goto that answers 4xx / 5xx is a "status" finding of its own, unless the step declares that status (an error page under test);
// a declared status that does not come is a step that did not hold. An HTTP status is never an infrastructure failure: the app answered.
//
// Two kinds of "not passed", never mixed up:
//   Failed          the APPLICATION has a defect: the findings go to the Developer like a failed required test.
//   Infrastructure  the TEST ENVIRONMENT failed (Chromium missing, the browser would not start or hung, the app did not answer at all): nothing is learned
//                   about the application, so nothing goes back to the Developer and no acceptance criterion is verified.
// Everything a page says is untrusted data: it is redacted, cut and only ever shown, never obeyed.
public enum BrowserOutcome { Passed, Failed, Infrastructure }
public enum InfraKind { NotInstalled, LaunchFailed, BrowserTimeout, TargetUnreachable }

public sealed record BrowserFinding(string Kind, string Text);   // Kind: step | status | console | pageerror | request | violation | overflow | image | nav
public static class BrowserStatus
{
    // The one way a "status" finding names a page: what the person accepts is matched against exactly this.
    public static string Text(int status, string url) => Alert.Clean($"{status} GET {url}", 300, "status");
    public static int? Code(string finding) => int.TryParse(finding.Split(' ')[0], out var code) ? code : null;
}
public sealed record BrowserShot(int Width, string Name, byte[] Png);
public sealed record ViewportResult(int Width, IReadOnlyList<BrowserFinding> Findings, int StepsDone, int StepsTotal)
{
    public bool Passed => Findings.Count == 0 && StepsDone == StepsTotal;
}
public sealed record BrowserProgress(int Width, string Step);
public sealed record BrowserRunResult(BrowserOutcome Outcome, IReadOnlyList<ViewportResult> Viewports, IReadOnlyList<BrowserShot> Shots, InfraKind? Infra, string? InfraDetail, long Ms)
{
    public static BrowserRunResult Infrastructure(InfraKind kind, string detail, long ms = 0) =>
        new(BrowserOutcome.Infrastructure, [], [], kind, Alert.Clean(detail, 400, kind.ToString()), ms);

    // What the person is told to do about an infrastructure failure (null for a result that is not one).
    public string? Fix => Infra switch
    {
        InfraKind.NotInstalled => "Open Browser Testing in the project panel and press Install browser, then retry the browser check.",
        InfraKind.LaunchFailed => "Chromium is installed but did not start. Install the browser again (Browser Testing > Install browser) and retry; if it keeps failing, see the detail.",
        InfraKind.BrowserTimeout => "The browser run hit the time limit. Raise the timeout in Browser Testing or check that the app responds, then retry.",
        InfraKind.TargetUnreachable => "The app under test did not answer. Start it (or set a start command in Browser Testing) and retry.",
        _ => null,
    };
}

public interface IBrowserDriver
{
    Task<BrowserRunResult> RunAsync(BrowserSpec spec, BrowserSettings settings, Action<BrowserProgress>? progress, CancellationToken ct);
}

// Starts the app under test with the person's command, waits until it answers, and ends its whole process tree afterwards. An app that already
// answers is used as it is (the command is not run then).
public sealed class AppHost : IAsyncDisposable
{
    private Process? process;
    public string? Note { get; private set; }

    public static async Task<bool> AnswersAsync(BrowserSettings s, HttpClient http, CancellationToken ct)
    {
        try
        {
            if (!Uri.TryCreate(s.BaseUrl, UriKind.Absolute, out var b) || !Uri.TryCreate(b, s.ReadyPath, out var url) || !BrowserPolicy.Allows(url, s)) return false;
            using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            return (int)r.StatusCode < 500;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    // null = the app answers; otherwise why not.
    public async Task<string?> StartAsync(BrowserSettings s, string workspace, CancellationToken ct, Action<string, bool>? shown = null)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        if (await AnswersAsync(s, http, ct)) { Note = "The app already answered; its start command was not run."; return null; }
        if (s.StartCommand is not { } command) return $"The app at {s.BaseUrl} does not answer and no start command is set.";
        var psi = new ProcessStartInfo("cmd.exe") { WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("/d"); psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(command);
        try { process = Process.Start(psi); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "The start command could not be started: " + Alert.Clean(ex.Message, 200); }
        if (process is null) return "The start command could not be started.";
        var output = new System.Text.StringBuilder();
        void Keep(string? line, bool error) { if (line is null) return; shown?.Invoke("app: " + line, error); lock (output) { if (output.Length < 2000) output.AppendLine(line); } }
        process.OutputDataReceived += (_, e) => Keep(e.Data, false);
        process.ErrorDataReceived += (_, e) => Keep(e.Data, true);
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        var wait = Math.Min(60, Math.Max(10, s.TimeoutSeconds / 2));
        var until = DateTime.UtcNow.AddSeconds(wait);
        while (DateTime.UtcNow < until)
        {
            ct.ThrowIfCancellationRequested();
            if (await AnswersAsync(s, http, ct)) { Note = "Started with: " + Alert.Clean(command, 120); return null; }
            if (process.HasExited) { string tail; lock (output) tail = output.ToString(); return $"The start command ended (exit code {process.ExitCode}) before the app answered. {Alert.Clean(tail, 300)}"; }
            await Task.Delay(400, ct);
        }
        return $"The app did not answer at {s.BaseUrl}{s.ReadyPath} within {wait} seconds of its start command.";
    }

    public ValueTask DisposeAsync()
    {
        try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); } catch (Exception) { }
        process?.Dispose();
        return ValueTask.CompletedTask;
    }
}

public static class BrowserRunner
{
    // The whole check: the app is started (or found running), the browser runs the spec, the app is stopped. Never throws except for cancellation.
    public static async Task<BrowserRunResult> RunAsync(BrowserSpec spec, BrowserSettings settings, string workspace, IBrowserDriver driver, Action<BrowserProgress>? progress, CancellationToken ct, Action<string, bool>? appOutput = null)
    {
        var clock = Stopwatch.StartNew();
        await using var app = new AppHost();
        try
        {
            if (await app.StartAsync(settings, workspace, ct, appOutput) is { } why) return BrowserRunResult.Infrastructure(InfraKind.TargetUnreachable, why, clock.ElapsedMilliseconds);
            if (app.Note is { } note) appOutput?.Invoke(note, false);
            return await driver.RunAsync(spec, settings, progress, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return BrowserRunResult.Infrastructure(InfraKind.LaunchFailed, ex.Message, clock.ElapsedMilliseconds); }
    }
}

// Headless Chromium through Microsoft.Playwright, one isolated context per viewport: no stored state, no downloads, no permissions, no service workers,
// every request outside the authorized origins aborted and reported, popups closed. The whole run has a hard time limit; the browser is closed in every case.
public sealed class PlaywrightDriver(Func<BrowserInstallState>? status = null) : IBrowserDriver
{
    private readonly Func<BrowserInstallState> installed = status ?? BrowserInstall.Status;
    private const int StepTimeoutMs = 10_000, MaxShotBytes = 1_500_000, MaxFindings = 25;

    private const string Probe = """
        () => {
          const de = document.documentElement, out = { overflow: null, images: [], nav: [] };
          if (de.scrollWidth > de.clientWidth + 1) {
            const names = [...document.querySelectorAll('body *')].filter(e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.right > de.clientWidth + 1 && getComputedStyle(e).position !== 'fixed'; })
              .slice(0, 3).map(e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + (typeof e.className === 'string' && e.className.trim() ? '.' + e.className.trim().split(/\s+/)[0] : ''));
            out.overflow = { scroll: de.scrollWidth, client: de.clientWidth, names };
          }
          out.images = [...document.images].filter(i => i.complete && i.naturalWidth === 0 && i.currentSrc).slice(0, 5).map(i => i.currentSrc.slice(0, 160));
          out.nav = [...document.querySelectorAll('nav a, header a, [role=navigation] a')].filter(a => !((a.innerText || a.getAttribute('aria-label') || a.getAttribute('title') || (a.querySelector('img[alt]') || {}).alt || '').trim()))
            .slice(0, 5).map(a => (a.getAttribute('href') || '').slice(0, 100));
          return out;
        }
        """;

    private static int HeightFor(int width) => width >= 1024 ? 900 : width >= 600 ? 1024 : 844;

    public async Task<BrowserRunResult> RunAsync(BrowserSpec spec, BrowserSettings settings, Action<BrowserProgress>? progress, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        if (installed() != BrowserInstallState.Installed) return BrowserRunResult.Infrastructure(InfraKind.NotInstalled, "Chromium is not installed.", clock.ElapsedMilliseconds);
        BrowserInstall.Configure();
        IPlaywright pw;
        IBrowser browser;
        try
        {
            pw = await Playwright.CreateAsync();
            browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, Timeout = 30_000 });
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            var missing = ex.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase);
            return BrowserRunResult.Infrastructure(missing ? InfraKind.NotInstalled : InfraKind.LaunchFailed, ex.Message, clock.ElapsedMilliseconds);
        }
        using (pw)
        {
            var viewports = new List<ViewportResult>();
            var shots = new List<BrowserShot>();
            string? unreachable = null;
            var work = Task.Run(async () =>
            {
                foreach (var width in spec.Viewports)
                {
                    ct.ThrowIfCancellationRequested();
                    var (result, unreached) = await RunViewportAsync(browser, spec, settings, width, shots, progress);
                    viewports.Add(result);
                    if (unreached is not null) { unreachable = unreached; return; }
                }
            }, CancellationToken.None);
            var limit = Task.Delay(TimeSpan.FromSeconds(settings.TimeoutSeconds), ct);
            var winner = await Task.WhenAny(work, limit);
            try
            {
                if (winner != work)
                {
                    try { await browser.CloseAsync(); } catch (Exception) { }
                    ct.ThrowIfCancellationRequested();
                    return BrowserRunResult.Infrastructure(InfraKind.BrowserTimeout, $"The browser run did not finish within {settings.TimeoutSeconds} seconds.", clock.ElapsedMilliseconds);
                }
                await work;
            }
            catch (PlaywrightException ex) { return BrowserRunResult.Infrastructure(InfraKind.LaunchFailed, ex.Message, clock.ElapsedMilliseconds); }
            finally { try { await browser.CloseAsync(); } catch (Exception) { } }
            if (unreachable is not null) return BrowserRunResult.Infrastructure(InfraKind.TargetUnreachable, unreachable, clock.ElapsedMilliseconds);
            var outcome = viewports.All(v => v.Passed) ? BrowserOutcome.Passed : BrowserOutcome.Failed;
            return new BrowserRunResult(outcome, viewports, shots, null, null, clock.ElapsedMilliseconds);
        }
    }

    private static async Task<(ViewportResult, string? Unreachable)> RunViewportAsync(IBrowser browser, BrowserSpec spec, BrowserSettings settings, int width, List<BrowserShot> shots, Action<BrowserProgress>? progress)
    {
        var findings = new List<BrowserFinding>();
        void Add(string kind, string text)
        {
            lock (findings)
            {
                var t = Alert.Clean(text, 300, kind);
                if (findings.Count < MaxFindings && !findings.Any(f => f.Kind == kind && f.Text == t)) findings.Add(new BrowserFinding(kind, t));
            }
        }
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = HeightFor(width) },
            AcceptDownloads = false,
            ServiceWorkers = ServiceWorkerPolicy.Block,
            IsMobile = width < 600,
            HasTouch = width < 600,
            JavaScriptEnabled = true,
        });
        await context.RouteAsync("**/*", async route =>
        {
            var url = route.Request.Url;
            if (BrowserPolicy.Allows(url, settings) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) await route.ContinueAsync();
            else { Add("violation", $"A request to an address that is not authorized was blocked: {url}"); await route.AbortAsync("blockedbyclient"); }
        });
        var page = await context.NewPageAsync();
        context.Page += (_, popup) => { _ = popup.CloseAsync(); };
        page.Console += (_, m) => { if (m.Type == "error" && !m.Text.StartsWith("Failed to load resource", StringComparison.OrdinalIgnoreCase)) Add("console", m.Text); };
        page.PageError += (_, e) => Add("pageerror", e);
        page.RequestFailed += (_, r) => { if (r.Failure is { } f && !f.Contains("BLOCKED_BY_CLIENT", StringComparison.OrdinalIgnoreCase) && !f.Contains("ERR_ABORTED", StringComparison.OrdinalIgnoreCase)) Add("request", $"{r.Method} {r.Url} failed: {f}"); };
        var navigating = false;   // a goto is running: its own page answer is judged by the step, not as a failed request
        page.Response += (_, r) => { if (r.Status >= 400 && !(navigating && r.Request.IsNavigationRequest && r.Request.Frame == page.MainFrame)) Add("request", $"{r.Status} {r.Request.Method} {r.Url}"); };

        var done = 0;
        string? unreachable = null;
        for (var i = 0; i < spec.Steps.Count; i++)
        {
            var step = spec.Steps[i];
            progress?.Invoke(new BrowserProgress(width, Describe(step)));
            try
            {
                navigating = step.Op == "goto";
                var answered = await DoAsync(page, step, width, shots);
                navigating = false;
                if (step.Op == "goto" && step.Status is { } want && answered != want) throw new InvalidOperationException($"the page answered {answered?.ToString() ?? "no status"}, expected {want}.");
                if (step.Op == "goto" && step.Status is null && answered >= 400) lock (findings) { if (findings.Count < MaxFindings && BrowserStatus.Text(answered.Value, step.Url!) is var t && !findings.Any(f => f.Kind == "status" && f.Text == t)) findings.Add(new BrowserFinding("status", t)); }
                done++;
                if (step.Op == "goto") await ProbeAsync(page, Add);
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException or InvalidOperationException)
            {
                if (i == 0 && step.Op == "goto" && Unreachable(ex.Message)) { unreachable = $"The browser could not reach {step.Url}: {Alert.Clean(ex.Message, 200)}"; break; }
                Add("step", $"Step {i + 1} ({Describe(step)}) did not hold: {FirstLine(ex.Message)}");
                break;   // later steps depend on this one
            }
        }
        if (unreachable is null && done == spec.Steps.Count) await ProbeAsync(page, Add);
        return (new ViewportResult(width, [.. findings], done, spec.Steps.Count), unreachable);
    }

    private static bool Unreachable(string m) => m.Contains("ERR_CONNECTION_REFUSED", StringComparison.OrdinalIgnoreCase) || m.Contains("ERR_NAME_NOT_RESOLVED", StringComparison.OrdinalIgnoreCase)
        || m.Contains("ERR_CONNECTION_RESET", StringComparison.OrdinalIgnoreCase) || m.Contains("ERR_CONNECTION_TIMED_OUT", StringComparison.OrdinalIgnoreCase) || m.Contains("ERR_ADDRESS_UNREACHABLE", StringComparison.OrdinalIgnoreCase);

    private static string FirstLine(string m) => m.Split('\n')[0].Trim();
    private static string Describe(BrowserStep s) => s.Op switch
    {
        "goto" => "goto " + Alert.Clean(s.Url, 80),
        "expect" => $"expect {s.Kind} {Alert.Clean(s.Selector ?? s.Value, 60)}",
        "screenshot" => "screenshot " + s.Name,
        _ => $"{s.Op} {Alert.Clean(s.Selector, 60)}",
    };

    // Returns the HTTP status of the page a goto opened (null for every other step).
    private static async Task<int?> DoAsync(IPage page, BrowserStep s, int width, List<BrowserShot> shots)
    {
        switch (s.Op)
        {
            case "goto":
                var response = await page.GotoAsync(s.Url!, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = StepTimeoutMs });
                try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 3_000 }); } catch (Exception ex) when (ex is TimeoutException or PlaywrightException) { }
                return response?.Status;
            case "click": await page.Locator(s.Selector!).First.ClickAsync(new LocatorClickOptions { Timeout = StepTimeoutMs }); break;
            case "fill": await page.Locator(s.Selector!).First.FillAsync(s.Value!, new LocatorFillOptions { Timeout = StepTimeoutMs }); break;
            case "press": await page.Locator(s.Selector!).First.PressAsync(s.Value!, new LocatorPressOptions { Timeout = StepTimeoutMs }); break;
            case "screenshot":
                var png = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = true });
                if (png.Length > MaxShotBytes) png = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = false });
                if (png.Length <= MaxShotBytes) shots.Add(new BrowserShot(width, s.Name!, png));
                break;
            case "expect":
                switch (s.Kind)
                {
                    case "visible": await page.Locator(s.Selector!).First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = StepTimeoutMs }); break;
                    case "text": await page.Locator(s.Selector!).Filter(new LocatorFilterOptions { HasTextString = s.Value }).First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = StepTimeoutMs }); break;
                    case "count": await PollAsync(async () => await page.Locator(s.Selector!).CountAsync() == s.Count, async () => $"found {await page.Locator(s.Selector!).CountAsync()}, expected {s.Count}"); break;
                    case "url": await PollAsync(() => Task.FromResult(page.Url.Contains(s.Value!, StringComparison.Ordinal)), () => Task.FromResult($"the address is {Alert.Clean(page.Url, 120)}")); break;
                }
                break;
        }
        return null;
    }

    private static async Task PollAsync(Func<Task<bool>> holds, Func<Task<string>> why)
    {
        var until = DateTime.UtcNow.AddMilliseconds(StepTimeoutMs);
        while (!await holds()) { if (DateTime.UtcNow > until) throw new TimeoutException(await why()); await Task.Delay(200); }
    }

    private static async Task ProbeAsync(IPage page, Action<string, string> add)
    {
        try
        {
            var r = await page.EvaluateAsync<JsonElement>(Probe);
            if (r.TryGetProperty("overflow", out var o) && o.ValueKind == JsonValueKind.Object)
            {
                var names = o.TryGetProperty("names", out var n) && n.ValueKind == JsonValueKind.Array ? string.Join(", ", n.EnumerateArray().Select(x => x.GetString())) : "";
                add("overflow", $"The page is wider than the viewport ({o.GetProperty("scroll").GetInt32()} px of content in {o.GetProperty("client").GetInt32()} px){(names.Length > 0 ? "; wide elements: " + names : "")}.");
            }
            if (r.TryGetProperty("images", out var im)) foreach (var i in im.EnumerateArray()) add("image", "An image did not load: " + i.GetString());
            if (r.TryGetProperty("nav", out var nv)) foreach (var a in nv.EnumerateArray()) add("nav", $"A navigation link has no accessible name (href \"{a.GetString()}\").");
        }
        catch (Exception ex) when (ex is PlaywrightException or JsonException or KeyNotFoundException or InvalidOperationException) { add("step", "The page could not be inspected: " + FirstLine(ex.Message)); }
    }
}
