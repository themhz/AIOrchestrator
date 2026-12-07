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

//@@APPEND@@
try { Directory.Delete(temp, true); } catch (IOException) { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
