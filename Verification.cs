// Verification the ORCHESTRATOR runs itself (Autonomous Repair, Phase 1): no agent, no AI call. The person authorizes the exact build and test commands of a
// project; the app runs them in Codex's own command sandbox (CodexSandbox.cs: writes only inside the project, outgoing connections refused) and records
// what happened. A sandbox that cannot show that refusal runs nothing.
//   - A result holds only for the code it ran on (CodePrint). Only a PASSED result is ever reused, and only for exactly the same code.
//   - A command that exits with an error is a failure of the APPLICATION. A sandbox that cannot be confirmed, a missing tool, a download that cannot happen
//     or a run that does not finish is a failure of the ENVIRONMENT: nothing is learned about the application.
// Records are redacted, capped (200) and written atomically; a damaged file is ignored and never overwritten.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// A command the person authorized for a project (stored on the board). Kind: build (run first) or test.
public sealed class VerifyCommand
{
    public string Id { get; set; } = "";          // V1, V2, ...
    public string Command { get; set; } = "";
    public string Kind { get; set; } = VerifyCommands.Test;
    public int TimeoutSeconds { get; set; } = VerifyCommands.DefaultTimeout;
}

public static class VerifyCommands
{
    public const string Build = "build", Test = "test";
    public const int MaxCommands = 10, MaxLength = 300, DefaultTimeout = 600, MinTimeout = 10, MaxTimeout = 1800;

    public static string? Problem(VerifyCommand c)
    {
        if (c is null || c.Command is null || !Regex.IsMatch(c.Id ?? "", @"\AV[1-9]\d?\z")) return "A verification command is incomplete.";
        if (c.Command.Trim().Length == 0 || c.Command.Length > MaxLength || c.Command.Any(char.IsControl)) return $"A command is one line of at most {MaxLength} characters.";
        if (c.Kind is not (Build or Test)) return "A command is a build or a test.";
        if (c.TimeoutSeconds is < MinTimeout or > MaxTimeout) return "The time limit of a command is out of range.";
        var external = ExternalActions.Detect(c.Command);
        return external.Count > 0 ? $"\"{c.Command}\" is {ExternalActions.Name(external[0].Action)}: that is never run as a verification." : null;
    }

    // One command per line, "build: ..." or "test: ..." (a line without either is a test).
    public static (IReadOnlyList<VerifyCommand> Commands, string? Error) Parse(string? text)
    {
        var list = new List<VerifyCommand>();
        foreach (var line in (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var m = Regex.Match(line, @"\A(build|test)\s*:\s*(.*)\z", RegexOptions.IgnoreCase);
            var command = new VerifyCommand { Id = "V" + (list.Count + 1), Kind = m.Success ? m.Groups[1].Value.ToLowerInvariant() : Test, Command = m.Success ? m.Groups[2].Value.Trim() : line };
            if (list.Count == MaxCommands) return ([], $"At most {MaxCommands} commands.");
            if (Problem(command) is { } why) return ([], why);
            list.Add(command);
        }
        return (list, null);
    }

    public static string Text(IEnumerable<VerifyCommand> commands) => string.Join("\n", commands.Select(c => $"{c.Kind}: {c.Command}"));

    // What the project itself names (the Architect's build and test commands, the tasks' required tests that are commands). Only a PROPOSAL: it comes from agents,
    // so nothing of it runs until the person saves it.
    public static string Suggest(TaskBoard board)
    {
        var found = new List<(string Kind, string Command)>();
        void Add(string kind, string? command)
        {
            var c = command?.Trim() ?? "";
            if (c.Length == 0 || found.Count >= MaxCommands || !LooksLikeCommand(c) || found.Any(f => string.Equals(f.Command, c, StringComparison.OrdinalIgnoreCase))) return;
            if (Problem(new VerifyCommand { Id = "V1", Kind = kind, Command = c }) is null) found.Add((kind, c));
        }
        if (board.Project.Architecture is { } json)
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("commands", out var commands))
                {
                    if (commands.TryGetProperty("build", out var b)) Add(Build, b.GetString());
                    if (commands.TryGetProperty("test", out var t)) Add(Test, t.GetString());
                }
            }
            catch (JsonException) { }
        foreach (var test in board.Tasks.SelectMany(t => t.Tests)) Add(Regex.IsMatch(test.Text, @"\bbuild\b", RegexOptions.IgnoreCase) ? Build : Test, test.Text);
        return string.Join("\n", found.Select(f => $"{f.Kind}: {f.Command}"));
    }

    // A required test written as a description ("check the page by eye") is not a command.
    private static bool LooksLikeCommand(string text) =>
        Regex.IsMatch(text, @"\A(?:npm|npx|yarn|pnpm|node|php|composer|vendor[\\/]|\./|\.\\|dotnet|python|py|pytest|tox|poetry|go|cargo|mvn|gradle|gradlew|make|ruby|bundle|rake|artisan|phpunit|jest|vitest|msbuild)", RegexOptions.IgnoreCase);
}

// Strict: the exact bytes (a result holds only for these). Meaning: the same without whitespace (whether anything changed that is worth another review).
public sealed record CodePrint(string Strict, string Meaning);

public static class WorkspacePrint
{
    // What is not the application's code: databases and their journals, caches, logs, uploads, installed dependencies, test reports. (Build output, node_modules,
    // temporary folders and secrets are already excluded for every checkpoint.) Running the app or its tests must not change the fingerprint of the code.
    private static readonly string[] NotCode =
    [
        "*.sqlite", "*.sqlite3", "*.sqlite-journal", "*.sqlite-wal", "*.sqlite-shm", "*.db", "*.db-journal", "*.db-wal", "*.db-shm", ".phpunit.result.cache", ".phpunit.cache",
        "storage/framework", "storage/logs", "storage/app", "vendor", "coverage", "playwright-report", "test-results",
    ];

    public static (CodePrint? Print, string? Why) Of(string workspace, IReadOnlyList<string>? userExcludes)
    {
        var scan = WorkspaceScan.Run(workspace, [.. userExcludes ?? [], .. NotCode]);
        if (scan.Error is not null) return (null, scan.Error);
        using var strict = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var meaning = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var rel in scan.Files)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(Path.Combine(workspace, rel.Replace('/', '\\'))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, $"{rel} cannot be read"); }
            var name = Encoding.UTF8.GetBytes(rel + "\0");
            strict.AppendData(name);
            strict.AppendData(SHA256.HashData(bytes));
            if (bytes.Length <= ProgressTracker.MaxFileBytes && !bytes.Contains((byte)0))
                bytes = Encoding.UTF8.GetBytes(Regex.Replace(Encoding.UTF8.GetString(bytes), @"\s+", ""));
            meaning.AppendData(name);
            meaning.AppendData(SHA256.HashData(bytes));
        }
        return (new CodePrint(Convert.ToHexString(strict.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(meaning.GetHashAndReset()).ToLowerInvariant()), null);
    }
}

public sealed record SandboxRun(int? Exit, string Output, string? Infra, long Ms)
{
    public bool Refused { get; init; }        // the required restrictions could not be confirmed, so the command was NOT started (Infra says why)
    public bool TimedOut { get; init; }       // it was stopped at its time limit
}

// Runs one authorized command confined to the project folder. The tests give a fake.
public interface ICommandSandbox
{
    Task<string?> ProbeAsync(string workspace, CancellationToken ct);       // why commands cannot be run safely here, or null
    Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct);
    // The same run, telling every line as it is printed (true: on the error stream). One that cannot gives its output only at the end.
    Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, Action<string, bool> output, CancellationToken ct) => RunAsync(command, workspace, timeout, ct);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VerificationOutcome { Passed, Failed, Infrastructure }

public sealed class VerificationRecord
{
    public string Id { get; set; } = "";              // V1, V2, ... (the records' own numbering)
    public string CommandId { get; set; } = "";
    public string Command { get; set; } = "";
    public string Kind { get; set; } = "";
    public VerificationOutcome Outcome { get; set; }
    public int? Exit { get; set; }
    public string Tail { get; set; } = "";            // the end of the output, redacted
    public string Print { get; set; } = "";           // the code it ran on (CodePrint.Strict)
    public DateTime At { get; set; }
    public long Ms { get; set; }
}

public sealed class VerificationStore(string path)
{
    public const int MaxRecords = 200, MaxTail = 4000;
    private static readonly object Gate = new();
    private sealed class IndexFile { public int NextNumber { get; set; } = 1; public List<VerificationRecord> Items { get; set; } = []; }

    public bool Damaged { get; private set; }

    private IndexFile Read()
    {
        Damaged = false;
        try
        {
            if (!File.Exists(path)) return new();
            if (new FileInfo(path).Length > 4_000_000) { Damaged = true; return new(); }
            var file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(path, Encoding.UTF8));
            if (file?.Items is null || file.Items.Count > MaxRecords || file.Items.Any(r => r is null || r.Command is null || (r.Tail?.Length ?? 0) > MaxTail + 100 || !Enum.IsDefined(r.Outcome))) { Damaged = true; return new(); }
            return file;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Damaged = true; return new(); }
    }

    public IReadOnlyList<VerificationRecord> Load() { lock (Gate) return [.. Read().Items]; }

    // The newest passing result of exactly this command on exactly this code.
    public VerificationRecord? Passed(string command, string print) =>
        Load().Where(r => r.Command == command && r.Print == print && r.Outcome == VerificationOutcome.Passed).OrderByDescending(r => r.At).FirstOrDefault();

    // Numbers and stores the records; a file that cannot be written only means they are run again next time.
    public void Add(IReadOnlyList<VerificationRecord> records)
    {
        lock (Gate)
        {
            var index = Read();
            if (Damaged) return;
            foreach (var r in records) { r.Id = "V" + index.NextNumber++; index.Items.Add(r); }
            if (index.Items.Count > MaxRecords) index.Items.RemoveRange(0, index.Items.Count - MaxRecords);
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); AtomicFile.WriteAllText(path, JsonSerializer.Serialize(index)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

public sealed record VerificationReport(CodePrint? Print, IReadOnlyList<VerificationRecord> Records, string? Infra)
{
    public bool Passed => Infra is null && Records.Count > 0 && Records.All(r => r.Outcome == VerificationOutcome.Passed);
    public IReadOnlyList<VerificationRecord> Failures => [.. Records.Where(r => r.Outcome == VerificationOutcome.Failed)];
}

public static partial class VerificationSignature
{
    // What the evidence SAYS, without timings and wording: which checks ran and how each ended.
    public static string Of(IEnumerable<VerificationRecord> records, IEnumerable<BrowserRecord> browser)
    {
        var parts = records.Select(r => $"cmd|{r.Command}|{r.Outcome}|{r.Exit}").Concat(browser.Select(b => $"browser|{b.TaskId}|{b.Spec}|{b.Outcome}")).Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts)))).ToLowerInvariant();
    }
}

public sealed partial class VerificationService(ICommandSandbox sandbox, VerificationStore store, string workspace, IReadOnlyList<string>? excludes, Action<string?>? running = null)
{
    // The environment, not the application: nothing could be downloaded, a tool is not there, the sandbox refused the operation.
    [GeneratedRegex(@"could not resolve host|ENOTFOUND|EAI_AGAIN|network is unreachable|getaddrinfo failed|is not recognized as an internal or external command|operation not permitted|EPERM", RegexOptions.IgnoreCase)]
    private static partial Regex Environmental();

    // what the person sees of it while it runs (LiveOperations.cs)
    public LiveOperation? Live { get; init; }

    // A result holds only for code that was there the whole time. A command may write files of its own, and the person may edit while it runs: then everything
    // runs once more (it costs no tokens).
    public async Task<VerificationReport> RunAsync(IReadOnlyList<VerifyCommand> commands, CancellationToken ct)
    {
        var (report, moved) = await OnceAsync(commands, ct);
        if (!moved) return report;
        Live?.Note("The project's files changed while the commands ran: everything runs once more.");
        (report, moved) = await OnceAsync(commands, ct);
        return !moved ? report : new(report.Print, [], "The project's files changed while they were verified, twice, so no result holds for the code that is there. If a command writes them, add them to the project's excluded patterns.");
    }

    private async Task<(VerificationReport Report, bool Moved)> OnceAsync(IReadOnlyList<VerifyCommand> commands, CancellationToken ct)
    {
        if (commands.Count == 0) return (new(null, [], null), false);
        if (commands.Select(VerifyCommands.Problem).FirstOrDefault(p => p is not null) is { } invalid) return (new(null, [], invalid), false);
        var (before, why) = WorkspacePrint.Of(workspace, excludes);
        if (before is null) return (new(null, [], "The project's files cannot be read, so nothing can be verified: " + why), false);

        var records = new List<VerificationRecord>();
        var fresh = new List<VerificationRecord>();
        string? infra = null, probed = null;
        var probeDone = false;
        Live?.Stage("sandbox", StepStatus.Pending);
        foreach (var kind in new[] { VerifyCommands.Build, VerifyCommands.Test })
        {
            Live?.Stage(kind, StepStatus.Pending);
            if (!commands.Any(c => c.Kind == kind)) Live?.Stage(kind, StepStatus.Skipped, $"no {kind} command is authorized");
        }
        // the sandbox could not be confirmed: no command was or is started
        (VerificationReport, bool) Unsafe(string reason)
        {
            Live?.Stage("sandbox", StepStatus.Failed, reason);
            foreach (var kind in commands.Select(c => c.Kind).Distinct()) Live?.Stage(kind, StepStatus.Skipped, "not started: the sandbox is not confirmed");
            return (new(before, [], "Verification commands cannot be run safely here: " + reason), false);
        }
        var ordered = commands.OrderBy(c => c.Kind == VerifyCommands.Build ? 0 : 1).ToList();
        // a stage ends as soon as its last command did
        void Close(VerifyCommand done)
        {
            if (!ReferenceEquals(ordered.Last(c => c.Kind == done.Kind), done)) return;
            var mine = records.Where(r => r.Kind == done.Kind).ToList();
            var bad = mine.FirstOrDefault(r => r.Outcome != VerificationOutcome.Passed);
            Live?.Stage(done.Kind, bad is null ? StepStatus.Passed : StepStatus.Failed, bad is null ? $"{mine.Count} command(s) passed"
                : bad.Outcome == VerificationOutcome.Failed ? $"{bad.Command} failed (exit {bad.Exit})" : $"{bad.Command} could not be verified (a problem of the environment)");
        }
        foreach (var command in ordered)
        {
            ct.ThrowIfCancellationRequested();
            if (store.Passed(command.Command, before.Strict) is { } kept)
            {
                records.Add(kept);
                Live?.Note($"{command.Kind} `{command.Command}` passed earlier on exactly this code: not run again.");
                Close(command);
                continue;
            }
            if (!probeDone)
            {
                Live?.Stage("sandbox", StepStatus.Running, "checking that nothing can be sent out and nothing written outside the project folder");
                (probed, probeDone) = (await sandbox.ProbeAsync(workspace, ct), true);
                if (probed is null) Live?.Stage("sandbox", StepStatus.Passed, "no outgoing connection, no write outside the project folder");
            }
            if (probed is not null) return Unsafe(probed);
            running?.Invoke(command.Command);
            var limit = TimeSpan.FromSeconds(command.TimeoutSeconds);
            Live?.Stage(command.Kind, StepStatus.Running, command.Command);
            var shown = Live?.Command(command.Kind, command.Command, limit);
            SandboxRun run;
            try { run = shown is null ? await sandbox.RunAsync(command.Command, workspace, limit, ct) : await sandbox.RunAsync(command.Command, workspace, limit, shown.Output, ct); }
            finally { running?.Invoke(null); }
            if (shown is { HasOutput: false }) foreach (var line in run.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Where(l => l.Length > 0)) shown.Output(line, false);
            shown?.Done(run.Exit, run.Infra);
            if (run.Refused) return Unsafe(run.Infra ?? "the sandbox refused the command");
            var tail = Redaction.Redact(run.Output.Length <= VerificationStore.MaxTail ? run.Output : run.Output[^VerificationStore.MaxTail..]);
            var outcome = run.Infra is not null || run.Exit is null ? VerificationOutcome.Infrastructure
                : run.Exit == 0 ? VerificationOutcome.Passed
                : Environmental().IsMatch(run.Output) ? VerificationOutcome.Infrastructure
                : VerificationOutcome.Failed;
            var record = new VerificationRecord { CommandId = command.Id, Command = command.Command, Kind = command.Kind, Outcome = outcome, Exit = run.Exit, Tail = tail, At = DateTime.UtcNow, Ms = run.Ms };
            records.Add(record);
            fresh.Add(record);
            if (outcome == VerificationOutcome.Infrastructure)
                infra ??= run.TimedOut
                    ? $"\"{command.Command}\" was stopped at its time limit of {command.TimeoutSeconds} s. Run it yourself to see where it waits (a question it asks, a watch mode, a server it keeps running), fix that, then continue."
                    : $"\"{command.Command}\" could not be verified ({(run.Infra ?? Line(tail))}). Run it yourself once if it needs to download something, then continue.";
            Close(command);
        }
        if (!probeDone) Live?.Stage("sandbox", StepStatus.Skipped, "no command had to run");
        var (after, whyAfter) = WorkspacePrint.Of(workspace, excludes);
        if (after is null) return (new(null, records, "The project's files cannot be read after the commands: " + whyAfter), false);
        foreach (var r in records) r.Print = after.Strict;
        if (after.Strict != before.Strict) return (new(after, records, infra), true);
        if (fresh.Count > 0) store.Add(fresh);
        return (new(after, records, infra), false);
    }

    private static string Line(string tail) { var one = Regex.Replace(tail, @"\s+", " ").Trim(); return one.Length <= 200 ? one : "…" + one[^200..]; }
}
