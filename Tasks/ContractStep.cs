// One agent run whose answer must be a contract (see Contracts.cs), with at most ONE correction run - never a loop.
//
//  - The run is given the contract's schema file (--output-schema, SchemaFiles.cs) and one line naming the fields. Without a usable schema file
//    the prompt carries the compact template instead; the validation is exactly as strict either way.
//  - A mismatch (wrong shape, a limit, an unknown ID, a contradiction) gets one correction run with ALL the errors:
//      * a role whose work is read-only (Architect, Project Manager, Reviewer) runs its prompt again with the errors appended;
//      * the Developer (spec.Reformat) gets a READ-ONLY reformat run: its whole previous answer (never cut: an answer over MaxReformatInput is not
//        reformatted at all), the errors and the commands the app observed. It is told to invent nothing and to do no work, and the app checks
//        that: a file or a command outcome the previous answer (or the observed commands) did not hold is a mismatch.
//  - EXCEPT when only the length of some texts is wrong: then those fields alone are recovered (FieldRecovery.cs) - without a run where nothing has
//    to be reworded, otherwise with one read-only run that is given only those texts. The role's work (a whole review) is never repeated for it.
//  - A schema the service refuses is not sent again: the same run goes with the template in the prompt, and the app's validation is the same.
//  - Still a mismatch: the caller gets Mismatch (and the last answer) and fails the step its own way. A failed or cancelled run is never corrected.
//  - Both runs are ordinary steps (AgentStepRunner): recorded in the history, counted in usage and cost, and waiting at the pause / budget gate.
//  - Observed: the commands Codex reported running in these runs, with their exit codes (evidence the app saw, not what the agent claims).
public sealed record ContractSpec<T>(ContractKind Kind, Func<string, IReadOnlyList<CommandEvidence>, (T? Value, string? Error)> Parse,
    Func<T, string, IReadOnlyList<CommandEvidence>, IReadOnlyList<string>>? Reformat = null) where T : class;

public sealed record ContractRun<T>(T? Value, string? Error, bool Cancelled, string? Mismatch, string? LastOutput, IReadOnlyList<CommandEvidence> Observed) where T : class;

public static class ContractStep
{
    public const int MaxReformatInput = 50_000;

    public static string CorrectionNote(string errors) =>
        $"\n\nYour previous answer did not match the required format: {errors}\nAnswer again with ONE JSON object of that format and nothing else.";

    public static string ReformatPrompt(string previous, string errors, IReadOnlyList<CommandEvidence> observed, string instructions)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("Your previous answer (below) did not match the required format: ").Append(errors).Append('\n');
        sb.Append("Write it again in the required format. Use ONLY the facts it states");
        if (observed.Count > 0) sb.Append(" and the commands observed while you worked (listed below)");
        sb.Append(". Where it does not state a fact, use an empty value, or not-run for a command's outcome: never invent a file, a command or a result. " +
                  "Do not run any command, do not change any file and do not do the work again: only rewrite the answer.\n");
        if (observed.Count > 0)
        {
            sb.Append("\nCommands observed while you worked (command → exit code):\n");
            foreach (var c in observed) sb.Append("- ").Append(c.Command).Append(" → exit ").Append(c.ExitCode).Append('\n');
        }
        sb.Append("\nYour previous answer:\n").Append(previous).Append("\n\n").Append(instructions);
        return sb.ToString();
    }

    // schemas (optional): where the schema file of a contract is (default SchemaFiles.PathOf; null = none can be used).
    public static async Task<ContractRun<T>> RunAsync<T>(AgentStepRunner steps, string nodeId, Agent agent, ContractSpec<T> spec, string prompt, StepInfo info,
        string? where, string? sessionKey, CancellationToken ct, Func<ContractKind, string?>? schemas = null) where T : class
    {
        var path = (schemas ?? SchemaFiles.PathOf)(spec.Kind);
        var instructions = Contracts.Instructions(spec.Kind, enforced: path is not null);
        var observed = new List<CommandEvidence>();
        var run = 0;

        // what can be recovered without a run is recovered as part of reading the answer (the history keeps the answer as it was written)
        (T? Value, string? Error) Parsed(string output)
        {
            var read = spec.Parse(output, observed);
            if (read.Value is not null || Contracts.Overflows(spec.Kind, output) is null) return read;
            var split = FieldRecovery.Split(spec.Kind, output);
            return split != output && spec.Parse(split, observed) is { Value: not null } recovered ? recovered : read;
        }

        async Task<(string? Output, string? Error, bool Cancelled, T? Value)> Once(Agent who, string text, Func<string, (T? Value, string? Error)> parse, string? key, bool correction, string? schema)
        {
            var number = ++run;
            var seen = new HashSet<string>();
            T? value = null;
            var step = info with
            {
                Watch = e =>
                {
                    info.Watch?.Invoke(e);
                    if (e.Kind == ActivityKind.Command && e.ExitCode is int code && seen.Add(e.Id))
                        lock (observed) observed.Add(new CommandEvidence { Command = e.Text, ExitCode = code, Role = info.Phase, Round = info.Round ?? 0, At = e.EndedAt ?? e.At });
                },
                Evaluate = output =>
                {
                    var (v, error) = parse(output);
                    if (v is null) return (null, (correction ? "format still wrong: " : "") + (error ?? "the answer does not match its contract."));
                    value = v;
                    var decision = info.Evaluate?.Invoke(output).Decision ?? $"{spec.Kind} answer valid";
                    return (correction ? decision + " (format corrected)" : decision, null);
                },
            };
            var (output, err, cancelled) = await steps.RunAsync(nodeId, who.WithOutputSchema(schema), text, step, where, key, ct);
            return (output, err, cancelled, value);
        }

        var first = await Once(agent, prompt + "\n\n" + instructions, Parsed, sessionKey, correction: false, path);
        if (first.Output is null && !first.Cancelled && path is not null && SchemaRefused(first.Error))
        {
            (path, instructions) = (null, Contracts.Instructions(spec.Kind, enforced: false));
            first = await Once(agent, prompt + "\n\n" + instructions, Parsed, sessionKey, correction: false, path);
        }
        if (first.Cancelled) return new(null, null, true, null, null, observed);
        if (first.Output is null) return new(null, first.Error, false, null, null, observed);
        if (first.Value is not null) return new(first.Value, null, false, null, first.Output, observed);

        var errors = first.Error ?? "the answer does not match its contract.";
        var split = FieldRecovery.Split(spec.Kind, first.Output);
        if (Contracts.Overflows(spec.Kind, split) is { } over)
        {
            var fieldsSchema = (schemas ?? SchemaFiles.PathOf)(ContractKind.Fields);
            string? merged = null;
            var recovery = await Once(agent.AsReadOnly(), FieldRecovery.Prompt(over) + "\n\n" + Contracts.Instructions(ContractKind.Fields, enforced: fieldsSchema is not null), reply =>
            {
                var (answer, why) = FieldRecovery.Apply(split, over, reply);
                if (answer is null) return (null, why);
                var (v, error) = spec.Parse(answer, observed);
                if (v is not null) merged = answer;
                return (v, error);
            }, null, correction: true, fieldsSchema);
            if (recovery.Cancelled) return new(null, null, true, null, null, observed);
            if (recovery.Value is not null) return new(recovery.Value, null, false, null, merged, observed);
            return new(null, null, false, $"{errors} The fields that are too long could not be recovered: {recovery.Error}", first.Output, observed);
        }
        (string? Output, string? Error, bool Cancelled, T? Value) second;
        if (spec.Reformat is { } check)
        {
            if (first.Output.Length > MaxReformatInput)
                return new(null, null, false, $"the answer is too long to reformat ({first.Output.Length:N0} characters, at most {MaxReformatInput:N0}): it is never cut. {errors}", first.Output, observed);
            var previous = first.Output;
            var before = observed.ToList();   // what the reformat run itself executes supports nothing it claims (it must do no work)
            second = await Once(agent.AsReadOnly(), ReformatPrompt(previous, errors, [.. observed], instructions), output =>
            {
                var (v, error) = Parsed(output);
                if (v is null) return (null, error);
                var unsupported = check(v, previous, before);
                return unsupported.Count == 0 ? (v, null) : (null, "the corrected answer states what the previous one did not: " + string.Join("; ", unsupported) + ".");
            }, null, correction: true, path);
        }
        else second = await Once(agent, prompt + "\n\n" + instructions + CorrectionNote(errors), Parsed, sessionKey, correction: true, path);

        if (second.Cancelled) return new(null, null, true, null, null, observed);
        if (second.Output is null) return new(null, second.Error, false, null, null, observed);
        if (second.Value is not null) return new(second.Value, null, false, null, second.Output, observed);
        var mismatch = second.Error ?? "the answer does not match its contract.";
        return new(null, null, false, mismatch.StartsWith("format still wrong: ") ? mismatch["format still wrong: ".Length..] : mismatch, second.Output, observed);
    }

    // The service answers an output schema it does not support with an error: the run then goes without one.
    private static bool SchemaRefused(string? error) => error is not null && new[] { "invalid_json_schema", "Invalid schema for response_format", "text.format.schema" }.Any(s => error.Contains(s, StringComparison.OrdinalIgnoreCase));
}
