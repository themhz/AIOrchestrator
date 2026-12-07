// Tests of Browser Testing (Part 3): the spec an agent writes (strict, untrusted), the settings and the origin policy, the runner's classification of
// application defects vs infrastructure failures (with a fake driver), the evidence store, and - when Chromium is installed - a real run against a local
// page. Run: dotnet run --project tests/unit/Browser.Tests
using System.Text.Json;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-browser-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
string Fresh(string name) { var d = Path.Combine(temp, name + Guid.NewGuid().ToString("N")[..4]); Directory.CreateDirectory(d); return d; }

var settings = new BrowserSettings { Enabled = true, BaseUrl = "http://127.0.0.1:8123" };
Check(settings.Validate() is null, "default settings are valid");

Console.WriteLine("Settings");
Check(new BrowserSettings { BaseUrl = "ftp://x" }.Validate() is not null, "a non-http base URL is refused");
Check(new BrowserSettings { BaseUrl = "http://u:p@localhost" }.Validate() is not null, "credentials in the base URL are refused");
Check(new BrowserSettings { Origins = ["http://api.local:9000/path"] }.Validate() is not null, "an origin with a path is refused");
Check(new BrowserSettings { Origins = ["http://api.local:9000"] }.Validate() is null, "a plain origin is accepted");
Check(new BrowserSettings { Viewports = [100] }.Validate() is not null && new BrowserSettings { Viewports = [1, 2, 3, 4] }.Validate() is not null && new BrowserSettings { Viewports = [] }.Validate() is not null, "viewports: 1 to 3 widths of 320 to 3840");
Check(new BrowserSettings { TimeoutSeconds = 5 }.Validate() is not null && new BrowserSettings { TimeoutSeconds = 301 }.Validate() is not null, "the timeout is 10 to 300 seconds");
Check(new BrowserSettings { StartCommand = "php artisan serve\nrm -rf /" }.Validate() is not null, "a multi-line start command is refused");
Check(new BrowserSettings { ReadyPath = "health" }.Validate() is not null && new BrowserSettings { ReadyPath = "//evil" }.Validate() is not null, "the ready path starts with a single /");
var tidy = new BrowserSettings { BaseUrl = " http://localhost:8000 ", StartCommand = "  ", Origins = [" http://a.b:1 ", "http://A.B:1"] };
Check(tidy.Validate() is null && tidy.BaseUrl == "http://localhost:8000" && tidy.StartCommand is null && tidy.Origins.Count == 1, "values are tidied (trim, blank command = none, duplicate origins merged)");

Console.WriteLine("Policy");
Check(BrowserPolicy.Allows("http://127.0.0.1:8123/products?x=1", settings), "the base URL's origin is allowed");
Check(!BrowserPolicy.Allows("http://127.0.0.1:9999/", settings), "another port is not");
Check(!BrowserPolicy.Allows("https://evil.example/", settings), "another host is not");
Check(!BrowserPolicy.Allows("file:///c:/windows/win.ini", settings) && !BrowserPolicy.Allows("javascript:alert(1)", settings), "file: and javascript: are not");
Check(!BrowserPolicy.Allows("http://user:pw@127.0.0.1:8123/", settings), "an address with credentials is not");
Check(BrowserPolicy.Allows("http://api.local:9000/x", new BrowserSettings { BaseUrl = "http://127.0.0.1:8123", Origins = ["http://api.local:9000"] }), "a listed origin is allowed");

Console.WriteLine("Spec");
string Spec(string steps, string extra = "") => $$"""{"version":1{{extra}},"steps":[{{steps}}]}""";
var (ok1, e1) = BrowserSpec.Parse("""
{"version":1,"covers":["AC6"],"viewports":[1440,390],"steps":[
 {"op":"goto","url":"/"},{"op":"click","selector":"a.nav"},{"op":"fill","selector":"#q","value":"laptop"},{"op":"press","selector":"#q","value":"Enter"},
 {"op":"expect","kind":"text","selector":"h1","value":"Products"},{"op":"expect","kind":"count","selector":".card","count":12},{"op":"expect","kind":"visible","selector":".card"},
 {"op":"expect","kind":"url","value":"/products"},{"op":"screenshot","name":"catalogue"}]}
""", settings);
Check(ok1 is not null && e1.Count == 0 && ok1.Steps.Count == 9 && ok1.Covers.SequenceEqual(["AC6"]) && ok1.Viewports.SequenceEqual([1440, 390]), "a valid spec parses");
Check(ok1!.Steps[0].Url == "http://127.0.0.1:8123/", "a relative url is resolved against the base URL");
var (def, _) = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"}"""), settings);
Check(def is not null && def.Viewports.SequenceEqual([1440, 768, 390]), "no viewports: the project's");
Check(BrowserSpec.Parse("{ not json", settings).Spec is null, "invalid JSON is refused");
Check(BrowserSpec.Parse("[]", settings).Spec is null, "a non-object is refused");
Check(BrowserSpec.Parse(new string(' ', 100_001), settings).Spec is null, "an oversized spec is refused");
var (bad, errs) = BrowserSpec.Parse("""{"version":2,"extra":1,"covers":["x"],"viewports":[10],"steps":[{"op":"explode"},{"op":"goto","url":"https://evil.example/"},{"op":"click"},{"op":"expect","kind":"count","selector":"a"},{"op":"screenshot","name":"a b"}]}""", settings);
Check(bad is null && errs.Count >= 8, $"every problem is listed at once ({errs.Count})");
Check(errs.Any(e => e.Contains("authorized")), "an unauthorized goto url is named as such");
Check(BrowserSpec.Parse(Spec("""{"op":"goto","url":"file:///c:/x"}"""), settings).Spec is null && BrowserSpec.Parse(Spec("""{"op":"goto","url":"javascript:alert(1)"}"""), settings).Spec is null && BrowserSpec.Parse(Spec("""{"op":"goto","url":"//evil.example/x"}"""), settings).Spec is null, "file:, javascript: and protocol-relative urls are refused");
Check(BrowserSpec.Parse(Spec("""{"op":"goto","url":"http://127.0.0.1:8123@evil.example/"}"""), settings).Spec is null, "a userinfo trick (host after @) is refused");
Check(BrowserSpec.Parse(Spec("""{"op":"click","selector":"a"}"""), settings).Spec is null, "the first step must be a goto");
Check(BrowserSpec.Parse(Spec(string.Join(",", Enumerable.Repeat("""{"op":"goto","url":"/"}""", 31))), settings).Spec is null, "more than 30 steps are refused");
Check(BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"}""", ""","viewports":[320,500,900,1200]"""), settings).Spec is null, "more than 3 viewports are refused");
Check(BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"},{"op":"click","selector":"x","bogus":1}"""), settings).Spec is null, "an unknown property in a step is refused");
var (st, ste) = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/x","status":404},{"op":"goto","url":"/y","status":403}"""), settings);
Check(st is not null && st.Steps.Select(s => s.Status).SequenceEqual([404, 403]), "a goto may declare the error status its page is meant to answer: " + string.Join(" ", ste));
Check(BrowserSpec.Parse(Spec("""{"op":"goto","url":"/x","status":200}"""), settings).Spec is null && BrowserSpec.Parse(Spec("""{"op":"goto","url":"/x","status":500}"""), settings).Spec is null && BrowserSpec.Parse(Spec("""{"op":"goto","url":"/x","status":"404"}"""), settings).Spec is null && BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"},{"op":"click","selector":"a","status":404}"""), settings).Spec is null, "only 400-499, as a number, and only on a goto");
var secret = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"},{"op":"fill","selector":"#k","value":"--token abc123secret"}"""), settings).Spec;
Check(secret is not null && !secret.Steps[1].Value!.Contains("abc123secret"), "values are redacted");

Console.WriteLine("Spec files");
var ws = Fresh("ws");
Directory.CreateDirectory(Path.Combine(ws, ".aio", "browser"));
File.WriteAllText(Path.Combine(ws, ".aio", "browser", "task-3.json"), Spec("""{"op":"goto","url":"/"}"""));
File.WriteAllText(Path.Combine(ws, ".aio", "browser", "task-3-mobile.json"), Spec("""{"op":"goto","url":"/"}"""));
File.WriteAllText(Path.Combine(ws, ".aio", "browser", "task-33.json"), "x");
File.WriteAllText(Path.Combine(ws, ".aio", "browser", "task-4.json"), "x");
Check(BrowserSpecFiles.Find(ws, "task-3").Select(f => f.Name).SequenceEqual(["task-3-mobile.json", "task-3.json"]), "files for task-3 are found (task-33 and task-4 are not)");
Check(BrowserSpecFiles.Find(Fresh("empty"), "task-3").Count == 0, "no folder: nothing");
File.WriteAllText(Path.Combine(ws, ".aio", "browser", "task-5.json"), new string('x', 100_001));
Check(BrowserSpec.Parse(BrowserSpecFiles.Find(ws, "task-5").Single().Json, settings).Spec is null, "an oversized file is refused when parsed");


Console.WriteLine("Runner: the app under test, infrastructure vs defect");
var listener = new System.Net.HttpListener();
var port = 18000 + Random.Shared.Next(1000);
var alive = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{port}", TimeoutSeconds = 30 };
Check(alive.Validate() is null, "test settings valid");
var specOk = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"}"""), alive).Spec!;
var fakeCalls = 0;
var passing = new FakeDriver(_ => { fakeCalls++; return new BrowserRunResult(BrowserOutcome.Passed, [new ViewportResult(1440, [], 1, 1)], [], null, null, 5); });
var down = await BrowserRunner.RunAsync(specOk, alive, ws, passing, null, CancellationToken.None);
Check(down.Outcome == BrowserOutcome.Infrastructure && down.Infra == InfraKind.TargetUnreachable && fakeCalls == 0, "nothing answers and no start command: TargetUnreachable, the browser is not even started");
Check(down.Fix is not null && down.InfraDetail!.Contains("start command"), "and the person is told what to do");
var exits = new BrowserSettings { Enabled = true, BaseUrl = alive.BaseUrl, StartCommand = "exit 3", TimeoutSeconds = 20 };
Check(exits.Validate() is null, "start command valid");
var exited = await BrowserRunner.RunAsync(specOk, exits, ws, passing, null, CancellationToken.None);
Check(exited.Infra == InfraKind.TargetUnreachable && exited.InfraDetail!.Contains("exit code 3"), "a start command that ends early: TargetUnreachable with its exit code");
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
_ = Task.Run(async () => { while (listener.IsListening) { try { var c = await listener.GetContextAsync(); c.Response.StatusCode = 200; var b = System.Text.Encoding.UTF8.GetBytes("<html><body>ok</body></html>"); await c.Response.OutputStream.WriteAsync(b); c.Response.Close(); } catch (Exception) { } } });
var up = await BrowserRunner.RunAsync(specOk, alive, ws, passing, null, CancellationToken.None);
Check(up.Outcome == BrowserOutcome.Passed && fakeCalls == 1, "an app that answers: the driver runs and its result is returned");
var throwing = await BrowserRunner.RunAsync(specOk, alive, ws, new FakeDriver(_ => throw new InvalidOperationException("driver exploded")), null, CancellationToken.None);
Check(throwing.Outcome == BrowserOutcome.Infrastructure && throwing.Infra == InfraKind.LaunchFailed, "a driver that throws is an infrastructure failure, never a pass or a defect");
var cts = new CancellationTokenSource(); cts.Cancel();
Check(await ThrowsCancel(() => BrowserRunner.RunAsync(specOk, alive, ws, passing, null, cts.Token)), "cancellation propagates");
static async Task<bool> ThrowsCancel(Func<Task> f) { try { await f(); return false; } catch (OperationCanceledException) { return true; } }
var noBrowser = await new PlaywrightDriver(() => BrowserInstallState.Missing).RunAsync(specOk, alive, null, CancellationToken.None);
Check(noBrowser.Outcome == BrowserOutcome.Infrastructure && noBrowser.Infra == InfraKind.NotInstalled && noBrowser.Viewports.Count == 0 && noBrowser.Fix!.Contains("Install browser"), "Chromium missing: NotInstalled, no viewport results, the fix names the button");
Check(new ViewportResult(390, [new BrowserFinding("overflow", "x")], 1, 1).Passed == false && new ViewportResult(390, [], 1, 2).Passed == false && new ViewportResult(390, [], 2, 2).Passed, "a viewport passes only with no finding and every step done");
Check(BrowserRunResult.Infrastructure(InfraKind.NotInstalled, "token=abc123secretvalue").InfraDetail!.Contains("abc123secretvalue") == false, "infrastructure details are redacted");

Console.WriteLine("Real Chromium");
if (Environment.GetEnvironmentVariable("AIO_TEST_INSTALL") == "1" && BrowserInstall.Status() != BrowserInstallState.Installed)
{
    var why = await BrowserInstall.InstallAsync();
    Check(why is null && BrowserInstall.Status() == BrowserInstallState.Installed, "Install browser: Chromium is installed into " + BrowserInstall.Folder + (why is null ? "" : " - " + why));
}
if (BrowserInstall.Status() != BrowserInstallState.Installed) Console.WriteLine("  SKIPPED (Chromium is not installed in " + BrowserInstall.Folder + "; press Install browser in the app, or set AIO_TEST_INSTALL=1 to install it here)");
else
{
    var page = """
    <html><head><title>t</title><meta name="viewport" content="width=device-width"></head><body>
    <nav><a href="/a">Home</a> <a href="/b"><span></span></a></nav>
    <h1 id="h">Products</h1>
    <div class="card">1</div><div class="card">2</div><div class="card">3</div>
    <div id="wide" style="width:900px;height:20px;background:#ccc"></div>
    <img src="/missing.png" width="20" height="20">
    <script>console.error("boom from page");</script>
    <a id="out" href="https://evil.example/x">out</a>
    <script>fetch("https://evil.example/data").catch(()=>{});</script>
    </body></html>
    """;
    var clean = "<html><body><nav><a href='/'>Home</a></nav><h1>Hello</h1><ul><li class='card'>a</li><li class='card'>b</li></ul><input id='q'><p id='out'></p><script>document.getElementById('q').addEventListener('keydown',e=>{if(e.key==='Enter')document.getElementById('out').textContent='searched '+e.target.value})</script></body></html>";
    var site = new System.Net.HttpListener(); var sp = 19000 + Random.Shared.Next(900); site.Prefixes.Add($"http://127.0.0.1:{sp}/"); site.Start();
    _ = Task.Run(async () => { while (site.IsListening) { try { var c = await site.GetContextAsync(); var path = c.Request.Url!.AbsolutePath; var body = path == "/missing.png" ? null : System.Text.Encoding.UTF8.GetBytes(path == "/bad" ? page : clean); c.Response.StatusCode = body is null ? 404 : 200; c.Response.ContentType = "text/html"; if (body is not null) await c.Response.OutputStream.WriteAsync(body); c.Response.Close(); } catch (Exception) { } } });
    var rs = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{sp}", TimeoutSeconds = 60 };
    rs.Validate();
    var driver = new PlaywrightDriver();
    var steps = new List<string>();
    var good = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"},{"op":"expect","kind":"text","selector":"h1","value":"Hello"},{"op":"expect","kind":"count","selector":".card","count":2},{"op":"fill","selector":"#q","value":"lamp"},{"op":"press","selector":"#q","value":"Enter"},{"op":"expect","kind":"text","selector":"#out","value":"searched lamp"},{"op":"screenshot","name":"home"}""", ""","viewports":[1440,768,390]"""), rs).Spec!;
    var r1 = await BrowserRunner.RunAsync(good, rs, ws, driver, p => steps.Add($"{p.Width}:{p.Step}"), CancellationToken.None);
    Check(r1.Outcome == BrowserOutcome.Passed && r1.Viewports.Count == 3 && r1.Viewports.All(v => v.Passed), "a healthy page passes at 1440, 768 and 390: " + string.Join("; ", r1.Viewports.SelectMany(v => v.Findings).Select(f => f.Text)));
    Check(r1.Shots.Count == 3 && r1.Shots.All(s => s.Png.Length > 100 && s.Png[1] == (byte)'P') && steps.Count >= 21, "three screenshots (PNG) and live progress for every step");
    var badSpec = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/bad"},{"op":"expect","kind":"count","selector":".card","count":3},{"op":"screenshot","name":"bad"}""", ""","viewports":[390]"""), rs).Spec!;
    var r2 = await BrowserRunner.RunAsync(badSpec, rs, ws, driver, null, CancellationToken.None);
    var kinds = r2.Viewports.SelectMany(v => v.Findings).Select(f => f.Kind).ToHashSet();
    Check(r2.Outcome == BrowserOutcome.Failed, "a defective page is Failed (an application defect), not Infrastructure");
    Check(kinds.Contains("overflow") && kinds.Contains("image") && kinds.Contains("console") && kinds.Contains("nav") && kinds.Contains("request"), "it reports overflow, a broken image, a console error, a nameless nav link and a failed request: " + string.Join(",", kinds));
    Check(kinds.Contains("violation") || r2.Viewports.SelectMany(v => v.Findings).Any(f => f.Text.Contains("evil.example")), "the request to the unauthorized address was blocked and reported");
    var missingEl = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"},{"op":"click","selector":"#nope"},{"op":"screenshot","name":"never"}""", ""","viewports":[1440]"""), rs).Spec!;
    var r3 = await BrowserRunner.RunAsync(missingEl, rs, ws, driver, null, CancellationToken.None);
    Check(r3.Outcome == BrowserOutcome.Failed && r3.Viewports[0].StepsDone == 1 && r3.Viewports[0].Findings.Any(f => f.Kind == "step") && r3.Shots.Count == 0, "a step that does not hold fails the run and stops that viewport (a missing element is an application finding)");
    // error pages: an app whose /gone answers 404 and /private 403, each with a Greek page
    {
        var pages = new System.Net.HttpListener(); var ep = 23000 + Random.Shared.Next(900); pages.Prefixes.Add($"http://127.0.0.1:{ep}/"); pages.Start();
        _ = Task.Run(async () => { while (pages.IsListening) { try { var c = await pages.GetContextAsync(); var path = c.Request.Url!.AbsolutePath;
            var code = path == "/gone" ? 404 : path == "/private" ? 403 : path == "/boom" ? 500 : path == "/favicon.ico" ? 204 : 200;
            var html = path == "/links" ? "<main><h1>Links</h1><a id='dead' href='/gone'>dead</a></main>" : path == "/withimg" ? "<main><h1>Σελίδα</h1><img src='/gone' width='10' height='10'></main>" : "<main><h1>Η σελίδα " + code + "</h1></main>";
            c.Response.StatusCode = code; c.Response.ContentType = "text/html; charset=utf-8"; if (code != 204) await c.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(html)); c.Response.Close(); } catch (Exception) { } } });
        var es = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{ep}", TimeoutSeconds = 60 }; es.Validate();
        async Task<BrowserRunResult> Check1(string steps) => await BrowserRunner.RunAsync(BrowserSpec.Parse(Spec(steps, ""","viewports":[390]"""), es).Spec!, es, ws, driver, null, CancellationToken.None);
        string Found(BrowserRunResult r) => string.Join(" | ", r.Viewports.SelectMany(v => v.Findings).Select(f => f.Kind + ": " + f.Text));
        var declared = await Check1("""{"op":"goto","url":"/gone","status":404},{"op":"expect","kind":"text","selector":"h1","value":"404"},{"op":"goto","url":"/private","status":403},{"op":"expect","kind":"text","selector":"h1","value":"403"}""");
        Check(declared.Outcome == BrowserOutcome.Passed, "declared 404 and 403 pages pass: " + Found(declared));
        var undeclared = await Check1("""{"op":"goto","url":"/gone"},{"op":"expect","kind":"text","selector":"h1","value":"404"},{"op":"goto","url":"/private"}""");
        Check(undeclared.Outcome == BrowserOutcome.Failed && undeclared.Viewports[0].StepsDone == 3 && undeclared.Viewports[0].Findings.Select(f => f.Kind + " " + f.Text).SequenceEqual([$"status 404 GET http://127.0.0.1:{ep}/gone", $"status 403 GET http://127.0.0.1:{ep}/private"]),
              "undeclared: every step runs, the two statuses are reported as such, never as an infrastructure failure: " + undeclared.Outcome + " " + Found(undeclared));
        var wrong = await Check1("""{"op":"goto","url":"/","status":404}""");
        Check(wrong.Outcome == BrowserOutcome.Failed && wrong.Viewports[0].Findings.Any(f => f.Kind == "step" && f.Text.Contains("200") && f.Text.Contains("404")), "an expected 404 that answers 200 does not hold: " + Found(wrong));
        var image = await Check1("""{"op":"goto","url":"/withimg"}""");
        Check(image.Outcome == BrowserOutcome.Failed && image.Viewports[0].Findings.Any(f => f.Kind == "request"), "a missing file inside a page is still a failed request: " + Found(image));
        var clicked = await Check1("""{"op":"goto","url":"/links"},{"op":"click","selector":"#dead"},{"op":"expect","kind":"text","selector":"h1","value":"404"}""");
        Check(clicked.Outcome == BrowserOutcome.Failed && clicked.Viewports[0].Findings.Any(f => f.Kind == "request" && f.Text.Contains("/gone")), "a link that leads to a 404 is still a defect: " + Found(clicked));
        pages.Stop();
    }
    site.Stop();
    var gone = await BrowserRunner.RunAsync(good, new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{sp}", TimeoutSeconds = 30 }, ws, driver, null, CancellationToken.None);
    Check(gone.Outcome == BrowserOutcome.Infrastructure && gone.Infra == InfraKind.TargetUnreachable, "the app goes away: TargetUnreachable, not a defect");
    var timeoutSettings = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{port}", TimeoutSeconds = 10 };
    var slow = new System.Net.HttpListener(); var slowPort = 20000 + Random.Shared.Next(900); slow.Prefixes.Add($"http://127.0.0.1:{slowPort}/"); slow.Start();
    _ = Task.Run(async () => { while (slow.IsListening) { try { var c = await slow.GetContextAsync(); _ = Task.Run(async () => { await Task.Delay(30000); try { c.Response.Close(); } catch (Exception) { } }); } catch (Exception) { } } });
    var ts = new BrowserSettings { Enabled = true, BaseUrl = $"http://127.0.0.1:{slowPort}", ReadyPath = "/", TimeoutSeconds = 10, StartCommand = null };
    ts.Validate();
    var slowSpec = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"}"""), ts).Spec!;
    var r4 = await driver.RunAsync(slowSpec, ts, null, CancellationToken.None);   // (the readiness check is the runner's: here the driver itself meets a server that never answers)
    Check(r4.Outcome == BrowserOutcome.Infrastructure && r4.Infra is InfraKind.BrowserTimeout or InfraKind.TargetUnreachable, "a server that never answers ends within the time limit as an infrastructure failure: " + r4.Infra);
    slow.Stop();
    await Task.Delay(500);
    Check(!System.Diagnostics.Process.GetProcessesByName("chrome-headless-shell").Any(p => { try { return p.StartTime > DateTime.Now.AddMinutes(-2); } catch (Exception) { return false; } }), "no headless browser process is left behind");
}
listener.Stop();

Console.WriteLine("Evidence store");
var evWs = Fresh("evws"); Directory.CreateDirectory(Path.Combine(evWs, "src")); File.WriteAllText(Path.Combine(evWs, "src", "a.txt"), "one");
var store = new BrowserEvidence(Path.Combine(Fresh("evidx"), "x.browser.json"), Path.Combine(Fresh("shots"), "s"), evWs);
var storeIdx = Path.Combine(Fresh("idx"), "y.browser.json");
store = new BrowserEvidence(storeIdx, Path.Combine(Path.GetDirectoryName(storeIdx)!, "y.browser"), evWs);
var task = new TaskItem { Id = "task-3", Title = "t", Files = ["src/a.txt"] };
var specEv = BrowserSpec.Parse(Spec("""{"op":"goto","url":"/"}""", ""","covers":["AC6","AC7"]"""), alive).Spec!;
var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3 };
BrowserRunResult Pass() => new(BrowserOutcome.Passed, [new ViewportResult(1440, [], 1, 1), new ViewportResult(390, [], 1, 1)], [new BrowserShot(1440, "home", png), new BrowserShot(390, "home", png)], null, null, 12);
var rec = store.Record(task, "task-3.json", specEv, Pass())!;
Check(rec.Id == "BE1" && rec.Passed && rec.Viewports.Count == 2 && rec.Shots.Count == 2 && rec.Files.ContainsKey("src/a.txt"), "a run is stored with its viewports, screenshots and a fingerprint");
Check(store.Load().Count == 1 && store.Passing("task-3", "AC6")?.Id == "BE1" && store.Passing("task-3", "AC7") is not null, "a Passed record that holds verifies the criteria it covers");
Check(store.Passing("task-3", "AC1") is null && store.Passing("task-4", "AC6") is null, "but not a criterion it does not cover, nor another task");
Check(store.Screenshot("BE1", rec.Shots[0].File)?.Length == png.Length, "a screenshot is read back");
Check(store.Screenshot("BE1", "..\\..\\x.png") is null && store.Screenshot("BE1", "BE2-1440-home.png") is null && store.Screenshot("BE1", "BE1-1440-nothere.png") is null && store.Screenshot("../BE1", rec.Shots[0].File) is null, "a screenshot name that is not one of the record's is refused (traversal, other record, unknown file)");
File.WriteAllText(Path.Combine(evWs, "src", "a.txt"), "two");
Check(store.Passing("task-3", "AC6") is null && store.Check(rec) is { Holds: false } && store.Check(rec).Why!.Contains("src/a.txt"), "a changed task file: the record no longer holds, and says which file");
File.WriteAllText(Path.Combine(evWs, "src", "a.txt"), "one");
Check(store.Passing("task-3", "AC6") is not null, "restored: holds again");
var failed = store.Record(task, "task-3.json", specEv, new BrowserRunResult(BrowserOutcome.Failed, [new ViewportResult(390, [new BrowserFinding("overflow", "wide")], 1, 1)], [], null, null, 5))!;
Check(failed.Id == "BE2" && store.Load().Count == 1 && store.Passing("task-3", "AC6") is null, "the newest run of a spec replaces the older: a Failed run leaves no Passing record");
var infra = store.Record(task, "task-3.json", specEv, BrowserRunResult.Infrastructure(InfraKind.NotInstalled, "Chromium is not installed."))!;
Check(infra.Outcome == "Infrastructure" && infra.Infra == "NotInstalled" && store.Passing("task-3", "AC6") is null && !infra.Passed, "an infrastructure record is stored but never verifies anything");
store.Record(task, "task-3.json", specEv, Pass());
Check(store.Invalidate(["task-3"], "CH2") == 1 && store.Passing("task-3", "AC6") is null && store.Load()[0].InvalidatedBy == "CH2", "a change (CH2) invalidates a record without a file change");
var noFiles = store.Record(new TaskItem { Id = "task-9", Files = [] }, "task-9.json", specEv, Pass())!;
Check(noFiles.Files.Count == 0 && store.Passing("task-9", "AC6") is null, "no files known: kept, but it never holds");
for (var i = 0; i < 12; i++) store.Record(new TaskItem { Id = "task-" + (20 + i), Files = ["src/a.txt"] }, "s.json", specEv, Pass());
Check(store.Load().Count <= BrowserEvidence.MaxRecords && Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(storeIdx)!, "y.browser"), "*.png").Count() <= BrowserEvidence.MaxShots, "screenshots are capped and old files are deleted");
File.WriteAllText(storeIdx, "{ broken");
Check(store.Load().Count == 0 && store.Damaged && store.Record(task, "task-3.json", specEv, Pass()) is null && File.ReadAllText(storeIdx) == "{ broken", "a damaged file is ignored and never overwritten");
//@@APPEND@@
try { Directory.Delete(temp, true); } catch (IOException) { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

sealed class FakeDriver(Func<BrowserSpec, BrowserRunResult> run) : IBrowserDriver
{
    public Task<BrowserRunResult> RunAsync(BrowserSpec spec, BrowserSettings settings, Action<BrowserProgress>? progress, CancellationToken ct) => Task.FromResult(run(spec));
}
