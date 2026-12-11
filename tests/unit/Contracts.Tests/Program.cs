// Tests of the agent contracts (Contracts): the five built-in schemas, the instructions with and without schema enforcement, the strict
// parsers and validators (shape, limits, IDs, paths, redaction, never cut), the contradiction rules of a review, observed evidence, the
// "invents nothing" check of a reformat, and the renderings. No agents, no network, no files.
// Run: dotnet run --project tests/unit/Contracts.Tests
using System.Text.Json;
using System.Text.Json.Nodes;

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
string J(object o) => JsonSerializer.Serialize(o);

var reqs = new HashSet<string> { "R1", "R2" };
object Component(string name = "Cart", params string[] r) => new { name, responsibility = "holds the items", requirements = r.Length == 0 ? new[] { "R1" } : r, files = new[] { "src/cart.ts" } };
Dictionary<string, object> Architect() => new()
{
    ["summary"] = "A small shop.",
    ["components"] = new[] { Component(), Component("Checkout", "R2") },
    ["interfaces"] = new[] { new { name = "CartApi", between = new[] { "Cart", "Checkout" }, description = "REST" } },
    ["dataModel"] = new[] { new { name = "Item", description = "id, price" } },
    ["decisions"] = new[] { new { decision = "Use TypeScript", reason = "typed", requirements = new[] { "R1" } } },
    ["constraints"] = new[] { new { constraint = "No secrets in the client", kind = "security" }, new { constraint = "ESLint", kind = "convention" } },
    ["commands"] = new { build = "npm run build", test = "npm test", run = "npm start" },
    ["risks"] = new[] { "payment provider" },
    ["order"] = new[] { "Cart", "Checkout" },
};
Dictionary<string, object> Developer(string status = "done") => new()
{
    ["status"] = status, ["summary"] = "Added the cart.", ["filesChanged"] = new[] { "src/cart.ts" },
    ["commands"] = new[] { new { command = "npm test", outcome = "passed", note = "" } },
    ["decisions"] = new[] { "kept it small" }, ["limitations"] = Array.Empty<string>(), ["openIssues"] = new[] { "no discounts yet" }, ["notesForNext"] = "",
};
var criteria = new[] { "AC1", "AC2" };
var tests = new[] { new TaskCheck { Id = "T1", Text = "npm test" } };
var testIds = tests.Select(t => t.Id).ToList();
object Crit(string id, bool met = true) => new { id, met, details = "" };
object Test(string id, string result = "passed") => new { id, result, details = "" };
string Review(bool approved, object[]? crit = null, object[]? test = null, object[]? problems = null, string feedback = "") =>
    J(new { approved, criteria = crit ?? [Crit("AC1"), Crit("AC2")], tests = test ?? [Test("T1")], problems = problems ?? [], feedback });
var none = Array.Empty<CommandEvidence>();
CommandEvidence Ran(string command, int exit, int second) => new() { Command = command, ExitCode = exit, Role = "implement", Round = 0, At = new DateTime(2026, 1, 1, 0, 0, second, DateTimeKind.Utc) };

Console.WriteLine("1. the Architect's contract");
{
    var (ok, error) = Contracts.ParseArchitect(J(Architect()), reqs);
    Check(error is null && ok!.Components.Count == 2 && ok.Components[1].Requirements[0] == "R2" && ok.Constraints[0].Kind == "security" && ok.Commands.Test == "npm test", "a full valid answer parses: " + error);
    Check(Contracts.ParseArchitect("Here is my plan:\n```json\n" + J(Architect()) + "\n```\nThanks.", reqs).Error is null, "prose and a code fence around the JSON are ignored");
    var missing = Architect(); missing.Remove("dataModel");
    Check(Contracts.ParseArchitect(J(missing), reqs).Error is { } e1 && e1.Contains("dataModel") && e1.Contains("missing"), "a missing property is named");
    var extra = Architect(); extra["extra"] = 1;
    Check(Contracts.ParseArchitect(J(extra), reqs).Error is { } e2 && e2.Contains("extra"), "an unknown property is refused");
    var unknown = Architect(); unknown["components"] = new[] { Component("Cart", "R9") };
    Check(Contracts.ParseArchitect(J(unknown), reqs).Error is { } e3 && e3.Contains("components[0].requirements[0]") && e3.Contains("unknown requirement R9"), "an unknown requirement is refused, with its path");
    var legal = Architect(); legal["constraints"] = new[] { new { constraint = "GDPR", kind = "legal" } };
    Check(Contracts.ParseArchitect(J(legal), reqs).Error is { } e4 && e4.Contains("constraints[0].kind"), "a constraint kind outside security|technical|convention is refused");
    var longSummary = Architect(); longSummary["summary"] = new string('s', 4001);
    Check(Contracts.ParseArchitect(J(longSummary), reqs).Error is { } e5 && e5.Contains("summary") && e5.Contains("4000"), "a 4,001-character summary is a mismatch (never cut)");
    var secret = Architect(); secret["decisions"] = new[] { new { decision = "Use key sk-" + new string('a', 40), reason = "x", requirements = Array.Empty<string>() } };
    Check(Contracts.ParseArchitect(J(secret), reqs).Value is { } s && !s.Decisions[0].Decision.Contains("aaaaaaaaaa") && s.Decisions[0].Decision.Contains("[redacted]"), "a credential in a decision is redacted");
    var many = Architect(); many["components"] = Enumerable.Range(1, 51).Select(i => Component("C" + i)).ToArray();
    Check(Contracts.ParseArchitect(J(many), reqs).Error is { } e6 && e6.Contains("components") && e6.Contains("50"), "51 components are refused");
    var path = Architect(); path["components"] = new[] { new { name = "x", responsibility = "y", requirements = Array.Empty<string>(), files = new[] { "..\\x" } } };
    Check(Contracts.ParseArchitect(J(path), reqs).Error is { } e7 && e7.Contains("files[0]"), "a file outside the project is refused");
    Check(Contracts.ParseArchitect("no json here", reqs).Error is { } e8 && e8.Contains("JSON"), "no JSON object at all");
    var wrongType = Architect(); wrongType["risks"] = "none";
    Check(Contracts.ParseArchitect(J(wrongType), reqs).Error is { } e9 && e9.Contains("risks") && e9.Contains("list"), "a wrong type is named");
}

Console.WriteLine("2. the Developer's report");
{
    Check(Contracts.ParseDeveloper(J(Developer())).Value is { Status: "done" } d && d.Commands[0].Outcome == "passed", "done parses");
    Check(Contracts.ParseDeveloper(J(Developer("blocked"))).Value is { Status: "blocked" }, "blocked parses");
    Check(Contracts.ParseDeveloper(J(Developer("finished"))).Error is { } e1 && e1.Contains("status"), "status: finished is refused");
    var up = Developer(); up["filesChanged"] = new[] { "..\\x" };
    Check(Contracts.ParseDeveloper(J(up)).Error is { } e2 && e2.Contains("filesChanged[0]"), "a file ..\\x is refused");
    var rooted = Developer(); rooted["filesChanged"] = new[] { "C:\\x" };
    Check(Contracts.ParseDeveloper(J(rooted)).Error is not null, "a file C:\\x is refused");
    var ok = Developer(); ok["commands"] = new[] { new { command = "npm test", outcome = "ok", note = "" } };
    Check(Contracts.ParseDeveloper(J(ok)).Error is { } e3 && e3.Contains("commands[0].outcome"), "outcome ok is refused");
    var empty = Developer(); empty["summary"] = " ";
    Check(Contracts.ParseDeveloper(J(empty)).Error is { } e4 && e4.Contains("summary"), "an empty summary is refused (a blocked report must say why)");
}

Console.WriteLine("3. the Reviewer's assessment: shape and IDs");
{
    Check(Contracts.ReadReview(Review(true), criteria, testIds).Value is { Approved: true } r && r.Criteria.Count == 2 && r.Tests[0].Result == "passed", "a valid answer parses");
    Check(Contracts.ReadReview(Review(true, [Crit("AC9")]), criteria, testIds).Error is { } e1 && e1.Contains("unknown criterion AC9"), "an unknown criterion id is refused");
    Check(Contracts.ReadReview(Review(true, [Crit("AC1"), Crit("AC1")]), criteria, testIds).Error is { } e2 && e2.Contains("AC1") && e2.Contains("twice"), "a criterion reported twice is refused");
    Check(Contracts.ReadReview(Review(true, test: [Test("T7")]), criteria, testIds).Error is { } e3 && e3.Contains("unknown test T7"), "an unknown test id is refused");
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "AC3", file = "", problem = "x" }]), criteria, testIds).Error is { } e4 && e4.Contains("problems[0].criterion"), "a problem on an unknown criterion is refused");
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "", file = "src/a.ts", problem = "x" }]), criteria, testIds).Error is null, "a general problem (criterion \"\") is fine");
    Check(Contracts.ReadReview("{\"approved\":true,\"feedback\":\"\"}", criteria, testIds).Error is { } e5 && e5.Contains("criteria") && e5.Contains("missing"), "the legacy {approved, feedback} is not a contract answer");
    Check(Contracts.ReadReview(Review(true, test: [Test("T1", "skipped")]), criteria, testIds).Error is { } e6 && e6.Contains("tests[0].result"), "a test result outside passed|failed|not-run is refused");
}

Console.WriteLine("3b. the Reviewer confuses a TEST id (T1) with a criterion id (AC1): the real TechStoreV2 failure");
{
    // "The reviewer did not answer with a valid assessment twice (problems[3].criterion: unknown criterion T1)": a rejection whose 4th problem names the failed TEST as its criterion
    var four = new object[] { new { criterion = "AC1", file = "", problem = "no cart" }, new { criterion = "AC2", file = "src/a.ts", problem = "no totals" }, new { criterion = "", file = "", problem = "style" },
                              new { criterion = "T1", file = "", problem = "npm test fails: 3 specs red" } };
    var answer = Review(false, [Crit("AC1", false), Crit("AC2", false)], [Test("T1", "failed")], four, "fix the cart");
    var (fixedReport, fixedError) = Contracts.ReadReview(answer, criteria, testIds);
    Check(fixedError is null && fixedReport is { Approved: false } && fixedReport.Problems.Count == 4, "the exact failure is read: the problem is kept, the conclusion (rejected) is the Reviewer's: " + fixedError);
    Check(fixedReport is not null && fixedReport.Problems[3].Criterion == "" && fixedReport.Problems[3].Problem.StartsWith("[T1] ") && fixedReport.Problems[3].Problem.Contains("3 specs red"), "a test id as the criterion becomes a general problem that still names the test: nothing is lost");
    Check(fixedReport is not null && fixedReport.Problems[0].Criterion == "AC1" && fixedReport.Problems[1].Criterion == "AC2" && fixedReport.Tests[0].Result == "failed" && fixedReport.Criteria.All(c => !c.Met), "every other field is exactly what the Reviewer said");
    Check(Contracts.ParseReview(answer, criteria, tests, none).Value is { Approved: false } rejected && rejected.Problems.Count == 4, "ParseReview (what the runner uses) accepts it as a rejection: the Developer then gets all four problems");
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "t1", file = "", problem = "x" }]), criteria, testIds).Value is { } lower && lower.Problems[0].Criterion == "" && lower.Problems[0].Problem.StartsWith("[T1] "), "t1 (lower case) is the test T1 as well");
    // an approval can never be rescued by the correction
    Check(Contracts.ParseReview(Review(true, problems: [new { criterion = "T1", file = "", problem = "npm test fails" }]), criteria, tests, none).Error is { } approvalError && approvalError.Contains("approval lists problems"), "an approval that lists a problem (even one filed under T1) is still not an approval");
    Check(Contracts.ParseReview(Review(true, [Crit("AC1"), Crit("AC2")], [Test("T1", "failed")]), criteria, tests, none).Error is not null, "an approval with a failed test is still refused");
    // formatting only: case, brackets, spaces
    var formatted = Contracts.ReadReview(Review(true, [Crit(" ac1 "), Crit("[AC2]")], [Test("`T1`")]), criteria, testIds).Value;
    Check(formatted is not null && formatted.Criteria.Select(c => c.Id).SequenceEqual(["AC1", "AC2"]) && formatted.Tests[0].Id == "T1", "' ac1 ', '[AC2]' and '`T1`' are read as AC1, AC2 and T1");
    // what stays an error: an id that exists nowhere, a test reported as a criterion, ambiguity
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "AC9", file = "", problem = "x" }]), criteria, testIds).Error is { } e9 && e9.Contains("AC9"), "an id that is nobody's (AC9) is still refused");
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "T9", file = "", problem = "x" }]), criteria, testIds).Error is { } e10 && e10.Contains("T9"), "a test id the task does not have (T9) is still refused");
    Check(Contracts.ReadReview(Review(true, [Crit("AC1"), Crit("T1")]), criteria, testIds).Error is { } e11 && e11.Contains("T1") && e11.Contains("test") && e11.Contains("AC1"), "T1 in criteria[] is refused, and the error says it is a TEST id and which criterion ids exist");
    Check(Contracts.ReadReview(Review(false, problems: [new { criterion = "T1", file = "", problem = "x" }]), criteria, []).Error is { } e12 && e12.Contains("T1"), "when the task has no test T1, T1 is not rescued");
    // the output schema is constrained to the task's own ids
    var schema = JsonNode.Parse(Contracts.ReviewSchema(criteria, testIds))!;
    string[] Enum(JsonNode? n) => [.. n!["enum"]!.AsArray().Select(x => x!.GetValue<string>())];
    var props = schema["properties"]!;
    Check(Enum(props["criteria"]!["items"]!["properties"]!["id"]).SequenceEqual(["AC1", "AC2"]), "the schema allows only the task's criterion ids in criteria[].id");
    Check(Enum(props["tests"]!["items"]!["properties"]!["id"]).SequenceEqual(["T1"]), "the schema allows only the task's test ids in tests[].id");
    Check(Enum(props["problems"]!["items"]!["properties"]!["criterion"]).SequenceEqual(["", "AC1", "AC2"]), "problems[].criterion is a criterion id or \"\" (T1 cannot be written)");
    var noTests = JsonNode.Parse(Contracts.ReviewSchema(criteria, []))!;
    Check(noTests["properties"]!["tests"]!["items"]!["properties"]!["id"]!["enum"] is null && noTests["required"]!.AsArray().Count == 5, "a task without tests: no empty enum (invalid), the shape is the same");
    Check(Contracts.Schema(ContractKind.Review) == Contracts.ReviewSchema([], []) || Contracts.ReviewSchema([], []).Contains("\"criteria\""), "the generic schema is untouched");
    Check(Contracts.Instructions(ContractKind.Review, true).Contains("AC") && Contracts.Instructions(ContractKind.Review, true).Length < 900 && !Contracts.Instructions(ContractKind.Review, true).Contains('\n'), "the enforced instruction names the difference and stays one short line");
}

Console.WriteLine("4. contradictions");
{
    IReadOnlyList<string> C(string answer, IReadOnlyList<CommandEvidence>? seen = null) =>
        Contracts.ReadReview(answer, criteria, testIds).Value is { } r ? Contracts.Contradictions(r, criteria, tests, seen ?? none) : ["(did not parse)"];
    Check(C(Review(true)).Count == 0, "an approval with every criterion met and every required test passed is consistent");
    Check(C(Review(true, [Crit("AC1")])) is [var a] && a.Contains("AC2 is not reported met"), "an approval that leaves out a criterion: " + string.Join("; ", C(Review(true, [Crit("AC1")]))));
    Check(C(Review(true, [Crit("AC1"), Crit("AC2", false)])) is [var b] && b.Contains("AC2 is not reported met"), "an approval with a criterion not met");
    foreach (var result in new[] { "failed", "not-run" })
        Check(C(Review(true, test: [Test("T1", result)])) is [var t] && t.Contains("T1 (npm test) is not reported passed"), $"an approval with the required test {result}");
    Check(C(Review(true, test: [])) is [var m] && m.Contains("T1"), "an approval without the required test");
    Check(C(Review(true, problems: [new { criterion = "", file = "", problem = "typo" }])) is [var p] && p.Contains("an approval lists problems"), "an approval that lists a problem");
    Check(C(Review(false)) is [var n] && n.Contains("a rejection must say what to fix"), "a rejection without feedback or problems");
    Check(C(Review(false, feedback: "AC2 is missing")).Count == 0, "a rejection with feedback is consistent");
    Check(Contracts.ParseReview(Review(true, [Crit("AC1")]), criteria, tests, none).Error is { } e && e.Contains("AC2"), "ParseReview reports the contradictions as its error");
}

Console.WriteLine("5. observed evidence");
{
    Check(Contracts.MatchesTest("npm test", "powershell -Command \"NPM  test\""), "a test matches a command that contains it (case and whitespace aside)");
    Check(!Contracts.MatchesTest("npm test -- -u", "npm test"), "a command that runs less does not match");
    Check(!Contracts.MatchesTest("npm test", "npm testing"), "a longer word does not match");
    Check(!Contracts.MatchesTest("", "npm test"), "an empty test matches nothing");
    Check(!Contracts.MatchesTest("npm test", "echo \"npm test\"") && !Contracts.MatchesTest("npm test", "echo npm test"), "a command that only prints the test does not run it");
    Check(!Contracts.MatchesTest("npm test", "npm test || true") && !Contracts.MatchesTest("npm test", "npm test; exit 0") && !Contracts.MatchesTest("npm test", "npm test | tee log")
          && !Contracts.MatchesTest("npm test", "bash -lc 'npm test || true'"), "a command whose exit code is not the test's does not count");
    Check(!Contracts.MatchesTest("npm test", "npm test:unit"), "another script does not match");
    Check(Contracts.MatchesTest("npm test", "cd app && npm test") && Contracts.MatchesTest("npm test", "bash -lc 'cd app && npm test'") && Contracts.MatchesTest("npm test", "npm test -- --watch=false")
          && Contracts.MatchesTest("npm test", "cmd /c npm test"), "a test run after cd, through a shell, or with more arguments matches");
    Check(Contracts.ParseReview(Review(true), criteria, tests, [Ran("npm test", 1, 1), Ran("npm test || true", 0, 2)]).Error is { } masked && masked.Contains("observed failing"),
          "a masked exit code never turns an observed failure into a pass");
    var failed = Contracts.ParseReview(Review(true), criteria, tests, [Ran("bash -lc 'npm test'", 1, 1)]);
    Check(failed.Error is { } f && f.Contains("T1 (npm test) was observed failing (exit 1)"), "a reported pass contradicted by an observed failure: " + failed.Error);
    Check(Contracts.ParseReview(Review(true), criteria, tests, [Ran("npm test", 1, 1), Ran("npm test", 0, 2)]).Error is null, "failed, then passed: the latest result counts");
    Check(Contracts.ParseReview(Review(true), criteria, tests, [Ran("npm test", 1, 2), Ran("npm test", 0, 1)]).Error is not null
          && Contracts.ParseReview(Review(true), criteria, tests, [Ran("npm test", 0, 2), Ran("npm test", 1, 1)]).Error is null, "ordered by time, not by list position");
    Check(Contracts.ParseReview(Review(true), criteria, tests, [Ran("npm run lint", 1, 1)]).Error is null, "a failing command that is not the test does not count");
    Check(Contracts.LatestFor(tests[0], [Ran("npm test", 1, 1), Ran("npm test", 0, 2)]) is { ExitCode: 0 }, "LatestFor gives the latest matching command");
}

Console.WriteLine("6. a reformat invents nothing");
{
    var report = Contracts.ParseDeveloper(J(Developer())).Value!;
    Check(Contracts.Unsupported(report, "I changed src\\cart.ts and npm test passed.", none).Count == 0, "the file (with \\) and the command are in the previous answer");
    Check(Contracts.Unsupported(report, "I changed src/cart.ts.", [Ran("npm test", 0, 1)]).Count == 0, "a command found among the observed ones is supported");
    var invented = Developer(); invented["filesChanged"] = new[] { "src/cart.ts", "b.cs" }; invented["commands"] = new[] { new { command = "dotnet test", outcome = "passed", note = "" } };
    var listed = Contracts.Unsupported(Contracts.ParseDeveloper(J(invented)).Value!, "I changed src/cart.ts.", none);
    Check(listed.Count == 2 && listed.Any(x => x.Contains("b.cs")) && listed.Any(x => x.Contains("dotnet test")), "an invented file and command are listed: " + string.Join("; ", listed));
    var notRun = Developer(); notRun["commands"] = new[] { new { command = "dotnet test", outcome = "not-run", note = "" } };
    Check(Contracts.Unsupported(Contracts.ParseDeveloper(J(notRun)).Value!, "src/cart.ts", none).Count == 0, "a command reported not-run claims nothing");
    Check(Contracts.Unsupported(report, "I changed src/cart.ts and npm test passed.", [Ran("npm test", 1, 1)]) is [var against] && against.Contains("observed failing"),
          "a reported outcome the app observed otherwise is unsupported: " + string.Join("; ", Contracts.Unsupported(report, "I changed src/cart.ts and npm test passed.", [Ran("npm test", 1, 1)])));
    Check(Contracts.Unsupported(report, "I changed src/cart.ts.", [Ran("echo npm test", 0, 1)]).Count == 1, "a command that only names the test does not support it");
}

Console.WriteLine("7. the final review");
{
    string Final(bool approved, string req, string feedback = "") => J(new { approved, problems = req.Length == 0 ? Array.Empty<object>() : new object[] { new { requirement = req, problem = "missing" } }, feedback });
    Check(Contracts.ParseFinal(Final(false, "R1"), reqs).Value is { Approved: false } f && f.Problems[0].Requirement == "R1", "problems naming R1 parse");
    Check(Contracts.ParseFinal(Final(false, "R7"), reqs).Error is { } e1 && e1.Contains("unknown requirement R7"), "an unknown requirement is refused");
    Check(Contracts.ParseFinal(Final(true, "R1"), reqs).Error is { } e2 && e2.Contains("an approval lists problems"), "an approval with problems is contradictory");
    Check(Contracts.ParseFinal(Final(false, ""), reqs).Error is { } e3 && e3.Contains("a rejection must say what to fix"), "a rejection without problems or feedback is refused");
    Check(Contracts.ParseFinal(Final(true, ""), reqs).Error is null, "a plain approval is fine");
    var assessed = Contracts.ParseFinal(J(new { approved = true, problems = Array.Empty<object>(), resolved = new[] { new { issue = "IS1", evidence = "the row is locked before it is read", files = new[] { "app/Cart.php" } } }, feedback = "" }), reqs);
    Check(assessed.Value?.Resolved is [{ Issue: "IS1", Evidence: "the row is locked before it is read" } a] && a.Files.SequenceEqual(["app/Cart.php"]), "an assessment of an open issue is read: " + assessed.Error);
    Check(Contracts.ParseFinal(Final(true, ""), reqs).Value!.Resolved.Count == 0 && Contracts.Schema(ContractKind.FinalReview).Contains("\"resolved\""), "an answer without it assesses nothing; the schema asks for it");
    Check(Contracts.ParseFinal(J(new { approved = false, problems = new[] { new { requirement = "", problem = "does not start" } }, feedback = "" }), reqs).Error is null, "a general problem (requirement \"\") is fine");

    // each finding says what it is (Autonomous Repair, Phase 1); an answer without these fields still parses, and then it BLOCKS
    var plain = Contracts.ParseFinal(Final(false, "R1"), reqs).Value!.Problems[0];
    Check(plain is { Category: "defect", Severity: "high", Violates: "", Title: "", Issue: "", Pattern: "" } && plain.Files.Count == 0, "an old answer reads as a high defect with nothing stated about what it violates: " + plain);
    var full = J(new { approved = false, feedback = "", problems = new[] { new { requirement = "R1", problem = "stale stock", title = "Stock goes stale", severity = "low", category = "unverified", violates = "none", files = new[] { "app/Cart.php" }, issue = "", pattern = "read before lock" } } });
    Check(Contracts.ParseFinal(full, reqs).Value?.Problems[0] is { Title: "Stock goes stale", Severity: "low", Category: "unverified", Violates: "none", Pattern: "read before lock" } rich && rich.Files.SequenceEqual(["app/Cart.php"]), "the new fields are read: " + Contracts.ParseFinal(full, reqs).Error);
    Check(Contracts.ParseFinal(full.Replace("\"low\"", "\"tiny\""), reqs).Error is { } e4 && e4.Contains("severity"), "an unknown severity is refused");
    var schema = JsonNode.Parse(Contracts.Schema(ContractKind.FinalReview))!["properties"]!["problems"]!["items"]!["properties"]!.AsObject();
    Check(schema["severity"]!["enum"]![0]!.GetValue<string>() == "high" && schema["category"]!["enum"]![0]!.GetValue<string>() == "defect" && schema["violates"]!["enum"]![0]!.GetValue<string>() == "requirement"
          && new[] { "title", "files", "issue", "pattern" }.All(schema.ContainsKey), "the schema asks for them, the most cautious value first");
    var named = J(new { approved = false, feedback = "", problems = new[] { new { requirement = "R1", problem = "again", issue = "IS9" } } });
    Check(Contracts.ParseFinal(named, reqs, new HashSet<string> { "IS1" }).Error is { } e5 && e5.Contains("IS9"), "an issue id the registry does not have is refused");
    Check(Contracts.ParseFinal(named, reqs, new HashSet<string> { "IS9" }).Error is null && Contracts.ParseFinal(named, reqs).Error is null, "a known one is accepted (and without a registry the field is ignored)");
}

Console.WriteLine("8. renderings");
{
    var a = Contracts.ParseArchitect(J(Architect()), reqs).Value!;
    var text = Contracts.Render(a);
    Check(new[] { "A small shop.", "Cart", "Checkout", "CartApi", "Item", "Use TypeScript", "No secrets in the client", "npm test", "payment provider" }.All(text.Contains), "the plan rendering holds every part: " + text);
    Check(Contracts.Render(Contracts.ParseArchitect(J(Architect()), reqs).Value!) == text, "the same contract renders the same text");
    var d = Contracts.Render(Contracts.ParseDeveloper(J(Developer())).Value!);
    Check(d.StartsWith("Added the cart.") && d.Contains("src/cart.ts") && d.Contains("npm test") && d.Contains("no discounts yet"), "the report rendering starts with the summary and lists files, commands and open issues: " + d);
    var f = Contracts.Render(Contracts.ParseFinal(J(new { approved = false, problems = new[] { new { requirement = "R1", problem = "no cart" } }, feedback = "see R1" }), reqs).Value!);
    Check(f.Contains("R1: no cart") && f.Contains("see R1"), "the final rendering names the requirement: " + f);
}

Console.WriteLine("9. schemas and instructions");
{
    var allowed = new HashSet<string> { "type", "enum", "properties", "required", "items", "additionalProperties", "maxLength", "maxItems" };   // (the keywords strict structured output accepts)
    foreach (var kind in Enum.GetValues<ContractKind>())
    {
        JsonNode? root = null;
        try { root = JsonNode.Parse(Contracts.Schema(kind)); } catch (JsonException) { }
        Check(root is JsonObject, $"{kind}: the schema is valid JSON");
        var problems = new List<string>();
        void Walk(JsonNode? n, string path)
        {
            if (n is not JsonObject o) return;
            foreach (var (k, _) in o) if (!allowed.Contains(k)) problems.Add($"{path}: keyword {k}");
            if (o["properties"] is JsonObject props)
            {
                if (o["additionalProperties"]?.GetValue<bool>() != false) problems.Add($"{path}: additionalProperties is not false");
                var required = (o["required"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet() ?? [];
                if (!required.SetEquals(props.Select(p => p.Key))) problems.Add($"{path}: required differs from the properties");
                foreach (var (k, v) in props) Walk(v, path + "." + k);
            }
            if (o["items"] is { } items) Walk(items, path + "[]");
        }
        Walk(root, kind.ToString());
        Check(problems.Count == 0, $"{kind}: strict at every level, allowed keywords only {string.Join("; ", problems)}");
        var line = Contracts.Instructions(kind, enforced: true);
        Check(!line.Contains('\n') && line.Length < 900, $"{kind}: the enforced instruction is one short line ({line.Length})");
        var template = Contracts.Instructions(kind, enforced: false);
        var names = new HashSet<string>();
        void Names(JsonNode? n) { if (n is not JsonObject o) return; if (o["properties"] is JsonObject p) foreach (var (k, v) in p) { names.Add(k); Names(v); } if (o["items"] is { } i) Names(i); }
        Names(root);
        Check(names.All(n => template.Contains('"' + n + '"')) && template.Length < 2400, $"{kind}: the template names every property and is compact ({template.Length}): {string.Join(",", names.Where(n => !template.Contains('"' + n + '"')))}");
    }
    Check(Contracts.Instructions(ContractKind.Review, false).Contains("passed|failed|not-run"), "the template shows the allowed values");
}

Console.WriteLine("10. the length limits are told before the run, and a field over its limit is recovered alone");
{
    var final = JsonNode.Parse(Contracts.Schema(ContractKind.FinalReview))!["properties"]!;
    var resolvedItem = final["resolved"]!["items"]!["properties"]!;
    Check(resolvedItem["evidence"]!["maxLength"]?.GetValue<int>() == 1000 && resolvedItem["issue"]!["maxLength"]?.GetValue<int>() == 20 && final["resolved"]!["maxItems"]?.GetValue<int>() == 50
          && final["problems"]!["items"]!["properties"]!["problem"]!["maxLength"]?.GetValue<int>() == 1000 && final["feedback"]!["maxLength"]?.GetValue<int>() == 4000, "the output schema holds every length limit");
    Check(JsonNode.Parse(Contracts.ReviewSchema(criteria, testIds))!["properties"]!["criteria"]!["items"]!["properties"]!["details"]!["maxLength"]?.GetValue<int>() == 1000, "also the Reviewer's schema for one task");
    foreach (var enforced in new[] { true, false })
    {
        var told = Contracts.Instructions(ContractKind.FinalReview, enforced);
        Check(told.Contains("resolved[].evidence 1000") && told.Contains("resolved[].issue 20") && told.Contains("feedback 4000") && told.Contains("resolved 50 items") && told.Contains("never tasks"),
              $"the reviewer is told the limits, and that resolved is for registry issues only (schema {enforced}): {told}");
    }

    string Evidence(int criteria) => string.Join(" ", Enumerable.Range(1, criteria).Select(i => $"AC{i} PASS the check of point number {i} holds in the code and BE{100 + i} shows it."));
    var longEvidence = Evidence(16);
    var answer = J(new { approved = false, feedback = "two problems",
        problems = new object[] { new { requirement = "R1", problem = "the total is wrong" }, new { requirement = "R2", problem = "the cart is lost" } },
        resolved = new object[] { new { issue = "IS1", evidence = "short evidence of the fix", files = new[] { "a.cs" } }, new { issue = "task-33", evidence = longEvidence, files = new[] { "b.cs", "c.cs" } } } });
    var over = Contracts.Overflows(ContractKind.FinalReview, answer);
    Check(longEvidence.Length > 1000 && over is [{ Path: "resolved[1].evidence", Max: 1000 }] && over[0].Value == longEvidence, "only the field over its limit is named: " + string.Join(",", over?.Select(o => o.Path) ?? []));
    Check(Contracts.Overflows(ContractKind.FinalReview, J(new { approved = false, feedback = new string('x', 5000) })) is null, "with another error (problems missing) it is not a matter of length alone");
    Check(Contracts.Overflows(ContractKind.FinalReview, "no json") is null && Contracts.Overflows(ContractKind.FinalReview, J(new { approved = true, problems = Array.Empty<object>(), feedback = "" })) is null, "nothing to recover in unreadable or valid answers");

    var split = FieldRecovery.Split(ContractKind.FinalReview, answer);
    var parts = JsonNode.Parse(split)!["resolved"]!.AsArray();
    var evidences = parts.Skip(1).Select(p => p!["evidence"]!.GetValue<string>()).ToList();
    Check(Contracts.ParseFinal(split, reqs).Value is { Resolved.Count: 3, Problems.Count: 2 } && evidences.All(x => x.Length <= 1000) && string.Join(" ", evidences) == longEvidence
          && parts.Skip(1).All(p => p!["issue"]!.GetValue<string>() == "task-33" && p["files"]!.ToJsonString() == "[\"b.cs\",\"c.cs\"]"), "long evidence becomes two entries of the same issue: nothing is lost, no agent is asked");
    var ids = FieldRecovery.Split(ContractKind.FinalReview, J(new { approved = true, problems = Array.Empty<object>(), feedback = "", resolved = new[] { new { issue = "task-9, task-11, task-16", evidence = "the same evidence", files = new[] { "a.cs" } } } }));
    Check(Contracts.ParseFinal(ids, reqs).Value is { Resolved: var each } && each.Select(r => r.Issue).SequenceEqual(["task-9", "task-11", "task-16"]) && each.All(r => r.Evidence == "the same evidence"), "a list of ids in one issue field becomes one entry each");

    var problemText = "AC3 FAIL. " + new string('w', 1100) + " See BE177 in task-7.";
    var tooLong = J(new { approved = false, feedback = "f", problems = new object[] { new { requirement = "R1", problem = problemText }, new { requirement = "R2", problem = "the cart is lost" } } });
    var fields = Contracts.Overflows(ContractKind.FinalReview, tooLong)!;
    var prompt = FieldRecovery.Prompt(fields);
    Check(prompt.Contains("problems[0].problem") && prompt.Contains("1000") && prompt.Contains(problemText) && !prompt.Contains("the cart is lost"), "the recovery is asked about that field only");
    string Reply(string path, string text) => J(new { fields = new[] { new { path, text } } });
    var (fixedAnswer, error) = FieldRecovery.Apply(tooLong, fields, Reply("problems[0].problem", "AC3 FAIL. Shorter. See BE177 in task-7."));
    var expected = JsonNode.Parse(tooLong)!; expected["problems"]![0]!["problem"] = "AC3 FAIL. Shorter. See BE177 in task-7.";
    Check(error is null && JsonNode.DeepEquals(JsonNode.Parse(fixedAnswer!), expected), "only that field changes; every other finding is as it was: " + error);
    Check(FieldRecovery.Apply(tooLong, fields, Reply("problems[0].problem", "AC3 FAIL. Shorter.")).Error is { } lost && lost.Contains("BE177"), "a rewrite that loses a piece of evidence is refused");
    Check(FieldRecovery.Apply(tooLong, fields, Reply("problems[0].problem", "AC3 FAIL. See BE177 in task-7 and AC9 PASS.")).Error is { } added && added.Contains("AC9"), "and one that adds a claim");
    Check(FieldRecovery.Apply(tooLong, fields, Reply("problems[0].problem", problemText)).Error is not null && FieldRecovery.Apply(tooLong, fields, Reply("problems[1].problem", "x")).Error is not null
          && FieldRecovery.Apply(tooLong, fields, J(new { fields = Array.Empty<object>() })).Error is not null && FieldRecovery.Apply(tooLong, fields, "sorry").Error is not null, "still too long, another field, a missing one or no JSON: refused");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
