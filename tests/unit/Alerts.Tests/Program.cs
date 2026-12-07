// Tests of the alerts (Alerts.cs): which project states raise one, the reason (redacted, one line, cut), the settings (validation, save / load, a damaged file),
// the sinks (a failing sender never throws; ntfy gets one JSON message to the topic). The Windows toast itself is checked by hand (Notifications > Send a test).
// Run: dotnet run --project tests/unit/Alerts.Tests
using System.Net;
using System.Text.Json;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-alerts-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_ALERTS", Path.Combine(temp, "alerts.json"));   // before AlertStore is first used

Console.WriteLine("Which states raise an alert");
Check(Alert.For(ProjectStatus.Completed, "done", "p") is null, "Completed: no alert");
Check(Alert.For(ProjectStatus.Stopped, "stopped by the person", "p") is null, "Stopped (the person's own Stop): no alert");
Check(Alert.For(ProjectStatus.Running, null, "p") is null && Alert.For(ProjectStatus.Idle, null, "p") is null, "Running / Idle: no alert");
Check(Alert.For(ProjectStatus.Failed, "boom", "p")?.Kind == AlertKind.Failed, "Failed -> Failed");
Check(Alert.For(ProjectStatus.AwaitingApproval, "approve the plan", "p")?.Kind == AlertKind.AwaitingApproval, "AwaitingApproval -> AwaitingApproval");
Check(Alert.For(ProjectStatus.NeedsAttention, "task-3 is Blocked: tests fail", "p")?.Kind == AlertKind.Blocked, "NeedsAttention with a Blocked task -> Blocked");
Check(Alert.For(ProjectStatus.NeedsAttention, "The final review found problems", "p")?.Kind == AlertKind.NeedsAttention, "NeedsAttention otherwise -> NeedsAttention");
Check(Alert.For(ProjectStatus.Failed, "boom", "Shop")!.Title.StartsWith("❗") && Alert.For(ProjectStatus.Failed, "boom", "Shop")!.Title.Contains("Shop"), "the title starts with the exclamation mark and names the project");

Console.WriteLine("The reason");
var long1 = Alert.For(ProjectStatus.Failed, new string('x', 2000), "p")!;
Check(long1.Reason.Length == Alert.MaxReason && long1.Reason.EndsWith("…"), "a long reason is cut");
Check(Alert.For(ProjectStatus.Failed, "line one\r\n\r\n   line two", "p")!.Reason == "line one line two", "whitespace and line breaks become one space");
Check(!Alert.For(ProjectStatus.Failed, "the call used --token abc123secret and Bearer abcdefghijklmnopqrstuvwxyz0123", "p")!.Reason.Contains("abc123secret"), "a secret is redacted");
Check(Alert.For(ProjectStatus.Failed, null, "p")!.Reason == "No reason was reported.", "no message: a plain fallback");
Check(Alert.Budget("p", "Budget reached: 20 of 20 credits").Kind == AlertKind.BudgetPaused, "a budget pause is its own kind");

Console.WriteLine("Settings");
Check(AlertStore.Load().Windows && !AlertStore.Load().Phone, "no file: Windows on, phone off");
var s = new AlertSettings { NtfyTopic = " aiorch-1234567890ab ", NtfyServer = "https://ntfy.sh/" };
Check(AlertStore.Validate(s) is null && s.NtfyTopic == "aiorch-1234567890ab" && s.NtfyServer == "https://ntfy.sh", "a good topic and server pass and are tidied");
AlertStore.Save(s);
var back = AlertStore.Load();
Check(back.NtfyTopic == "aiorch-1234567890ab" && back.Phone && back.Windows, "saved settings load again");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "short" }) is not null, "a short topic is refused");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "has spaces in it" }) is not null, "a topic with spaces is refused");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "aiorch-1234567890ab", NtfyServer = "http://example.com" }) is not null, "plain http to another computer is refused");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "aiorch-1234567890ab", NtfyServer = "http://localhost:8080" }) is null, "http to this computer is allowed");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "aiorch-1234567890ab", NtfyServer = "https://user:pw@ntfy.sh" }) is not null, "credentials in the server address are refused");
Check(AlertStore.Validate(new AlertSettings { NtfyTopic = "", NtfyServer = "nonsense" }) is null, "no topic: the server is not used, nothing to refuse");
Check(AlertStore.NewTopic().Length >= 16 && AlertStore.Validate(new AlertSettings { NtfyTopic = AlertStore.NewTopic() }) is null, "a generated topic is valid and long");
File.WriteAllText(AlertStore.FilePath, "{ not json");
Check(!AlertStore.Load().Phone, "a damaged file: the defaults, nothing is sent anywhere");
File.WriteAllText(AlertStore.FilePath, JsonSerializer.Serialize(new AlertSettings { NtfyTopic = "x", NtfyServer = "http://evil.example" }));
Check(!AlertStore.Load().Phone, "a file with an invalid topic / server is ignored");
Check(throws(() => AlertStore.Save(new AlertSettings { NtfyTopic = "x" })), "saving invalid settings throws");
static bool throws(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }

Console.WriteLine("Sinks");
Check(AlertCenter.SinksFor(new AlertSettings { Windows = false }).Count == 0, "everything off: no sink");
Check(AlertCenter.SinksFor(new AlertSettings { Windows = true }).Count == 1, "Windows only: one sink");
Check(AlertCenter.SinksFor(new AlertSettings { Windows = false, NtfyTopic = "aiorch-1234567890ab" }).Count == 1, "phone only: one sink");
Check(AlertCenter.SinksFor(new AlertSettings { Windows = false, NtfyTopic = "bad topic" }).Count == 0, "an invalid topic never creates a sender");

var alert = Alert.For(ProjectStatus.NeedsAttention, "task-2 is Blocked: npm test fails", "Shop")!;
var sent = new List<string>();
var problems = await AlertCenter.RaiseAsync(alert, [new FakeSink("A", sent, false), new FakeSink("B", sent, true), new FakeSink("C", sent, false)]);
Check(sent.SequenceEqual(["A", "B", "C"]), "a failing sink does not stop the others");
Check(problems.Count == 1 && problems[0].StartsWith("B:"), "and is reported as one line naming it");

string? posted = null; string? url = null; var status = HttpStatusCode.OK;
var ntfy = new NtfySink("https://ntfy.example", "aiorch-1234567890ab", new FakeHandler(async r => { url = r.RequestUri!.ToString(); posted = await r.Content!.ReadAsStringAsync(); return new HttpResponseMessage(status); }));
Check((await AlertCenter.RaiseAsync(alert, [ntfy])).Count == 0, "ntfy: delivered");
using (var doc = JsonDocument.Parse(posted!))
{
    var root = doc.RootElement;
    Check(url!.TrimEnd('/') == "https://ntfy.example" && root.GetProperty("topic").GetString() == "aiorch-1234567890ab", "ntfy: one JSON message to the server's root with the topic");
    Check(root.GetProperty("title").GetString()!.StartsWith("❗") && root.GetProperty("message").GetString()!.Contains("npm test fails"), "ntfy: the title and the reason");
    Check(root.GetProperty("priority").GetInt32() == 4, "ntfy: high priority");
}
status = HttpStatusCode.Forbidden;
var bad = await AlertCenter.RaiseAsync(alert, [ntfy]);
Check(bad.Count == 1 && bad[0].Contains("403"), "ntfy: an error status is reported, not thrown");

Directory.Delete(temp, true);
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

sealed class FakeSink(string name, List<string> log, bool fail) : IAlertSink
{
    public string Name => name;
    public Task SendAsync(Alert alert, CancellationToken ct) { log.Add(name); return fail ? Task.FromException(new InvalidOperationException("no way")) : Task.CompletedTask; }
}
sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
}
