using System.Diagnostics;

// Thrown when the user stops a run while codex exec is running. Partial = the last complete message the agent had written (null: none yet).
public sealed class RunCancelledException(string? partial, CancellationToken ct) : OperationCanceledException("Cancelled by user.", ct)
{
    public string? Partial { get; } = partial;
}

public class Agent(string name, string instructions, IReadOnlyDictionary<string, McpPermission>? mcpPermissions = null,
                   bool readsMemory = false, bool writesMemory = false, bool hasMemory = false, SandboxMode sandbox = SandboxMode.ReadOnly, bool reuseSession = false,
                   string? model = null, string? reasoningEffort = null)
{
    // Model and reasoning effort (null = Default: Codex's own configuration, as before). A selection is checked against Codex's model list
    // before every run, applied as runtime overrides of that run, and verified in the effective configuration. See CodexModels.cs.
    public string? Model { get; } = model;
    public string? ReasoningEffort { get; } = reasoningEffort;
    // "Reuse session during workflow execution" (off by default): in one workflow execution the agent's later runs (loop iterations)
    // resume its own Codex session, by explicit id, instead of starting a new one. See Sessions.cs.
    public bool ReuseSession { get; } = reuseSession;
    // Read-only (default) or Workspace-write (only inside the workflow's Project Workspace): see ProjectWorkspace.cs.
    public SandboxMode Sandbox { get; } = sandbox;
    // Individual persistent memory (see AgentMemory.cs): off by default. When on, the agent gets its own memory in its
    // prompt and may update it through an "agent_memory" object in its JSON output.
    public bool HasMemory { get; } = hasMemory;
    // Shared workflow memory (see SharedMemory): both are off by default.
    public bool ReadsMemory { get; } = readsMemory;   // the memory entries are added to this agent's prompt
    public bool WritesMemory { get; } = writesMemory; // a "memory" object in its JSON output is applied (after validation)
    public string Name { get; } = name;
    public string Instructions { get; } = instructions;
    // MCP servers and tools this agent may use (server -> allowed/denied tools). Default: nothing: every server,
    // and every tool of a server without allowed tools, is disabled for this agent's run.
    public IReadOnlyDictionary<string, McpPermission> McpPermissions { get; } = mcpPermissions ?? new Dictionary<string, McpPermission>();

    // A copy of this agent that can only READ: sandbox read-only, no memory, no session reuse; instructions, model, reasoning effort and MCP permissions stay. The autonomous
    // project uses it for the Architect and the final review, whatever sandbox their nodes have. (virtual only so that tests can keep their fake.)
    // The same agent with another reasoning effort (an execution profile chooses it, see ExecutionProfiles.cs; only for an agent with a model, and only an effort
    // that model offers - Agent.RunAsync checks it again before every run). (virtual only so that tests can keep their fake.)
    public virtual Agent WithReasoningEffort(string? effort) => new(Name, Instructions, McpPermissions, ReadsMemory, WritesMemory, HasMemory, Sandbox, ReuseSession, Model, effort);

    // Agent contracts (see Contracts.cs, SchemaFiles.cs): the JSON schema file Codex is given with --output-schema for this run (null = none). Set on a
    // COPY (WithOutputSchema), which keeps everything else, the runtime type included (so a test's fake stays a fake).
    public string? OutputSchema { get; private set; }

    public Agent WithOutputSchema(string? path)
    {
        var copy = (Agent)MemberwiseClone();
        copy.OutputSchema = path;
        return copy;
    }

    // The project chat's "Ask with AI" (Phase 5): the same model and effort, but read-only, no MCP tools, no memory, no session and instructions that only answer from the data given.
    public const string ChatInstructions = "Project Chat\nYou answer ONE question of the person who owns a project, using ONLY the project data in this message. Do not run commands, do not read, create or change files, do not use any tool or the network. If the data does not contain the answer, say so briefly. Answer in the language of the question, in a few sentences.";
    public virtual Agent AsAnswerOnly() => new("Project Chat", ChatInstructions, null, false, false, false, SandboxMode.ReadOnly, false, Model, ReasoningEffort);

    // The one focused question about what a change request concerns (ChangeResolver): the same model and effort, read-only, nothing else allowed.
    public const string AnalystInstructions = "Impact Analyst\nYou decide which of the listed features of an application a change request concerns, using ONLY the text in this message. Do not run commands, do not read, create or change files, do not use any tool or the network.";
    public virtual Agent AsAnalyst(string instructions) => new("Impact Analyst", instructions, null, false, false, false, SandboxMode.ReadOnly, false, Model, ReasoningEffort);

    public virtual Agent AsReadOnly() => new(Name, Instructions, McpPermissions, false, false, false, SandboxMode.ReadOnly, false, Model, ReasoningEffort);

    // (virtual only so that tests can replace the Codex run with a fake: the real run below keeps every check.)
    // onTool (optional) is called in real time for every MCP tool call: server, tool, status and duration only.
    // onUsage (optional) receives the token usage Codex reports (turn.completed events).
    // resume (optional) = the session of this agent to continue; onSession receives the session id Codex reports (also when the run fails).
    // onActivity (optional) receives every event Codex reports while the agent runs (messages, commands, file changes, tool calls, ...):
    // see AgentActivity.cs. Only what was observed, redacted and cut; it changes nothing about how the agent is run.
    public virtual async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                       CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                       Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // A session is only resumed by an agent that asked for it, and only with the sandbox and workspace it was started with.
        if (resume is not null)
        {
            if (!ReuseSession) throw new InvalidOperationException($"'{Name}' does not reuse sessions.");
            if (!CodexSession.IsValidId(resume.Id)) throw new InvalidOperationException("The session id is not valid: the session is not resumed.");
            if (resume.Sandbox != Sandbox || !string.Equals(resume.Workspace, workspace is null ? null : ProjectWorkspace.Normalize(workspace), StringComparison.OrdinalIgnoreCase)
                || resume.Model != Model || resume.Effort != ReasoningEffort)
                throw new InvalidOperationException($"The session of '{Name}' was started with another sandbox, workspace, model or reasoning effort: it is not resumed.");
        }

        // The Project Workspace (if any) is checked again right before every run; Workspace-write cannot run without one.
        if (Sandbox == SandboxMode.WorkspaceWrite && workspace is null)
            throw new InvalidOperationException($"{Name} uses Workspace-write but no Project Workspace is set.");
        if (workspace is not null && ProjectWorkspace.Validate(workspace) is { } workspaceError)
            throw new InvalidOperationException($"Project Workspace: {workspaceError}");

        // Verify Codex CLI is installed and logged in with ChatGPT (not an API key).
        var (code, status) = await RunCodexAsync("login status", ct: ct);
        if (code == -1)
            throw new InvalidOperationException("Codex CLI not found. Install it with: npm i -g @openai/codex");
        if (code != 0 || !status.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Codex is not authenticated with ChatGPT. Run 'codex login'.\n{status}");

        // A selected model / reasoning effort must be one Codex offers (ChatGPT login, no inference): otherwise the agent does not run. The
        // Default selection asks nothing and changes nothing.
        if (CodexModels.ValidateSelection(Model, ReasoningEffort) is { } selectionError) throw new InvalidOperationException($"{Name}: {selectionError}");
        if (Model is not null)
        {
            var available = await CodexModels.ListAsync(ct);
            if (CodexModels.Validate(available, Model, ReasoningEffort) is { } unavailable) throw new InvalidOperationException($"{Name}: {unavailable}");
        }

        // Disable every MCP server this agent may not use, for this run only (runtime `-c` overrides; the shared
        // Codex configuration is not modified). Throws, so the agent does not run, if that cannot be enforced.
        var (mcpOverrides, expectedMcp) = await McpServers.IsolateAsync(McpPermissions, workspace, ct);

        // The security overrides of this run, and proof from Codex itself that they (and the MCP isolation) are the effective
        // configuration in the folder the agent will run in. Throws, so the agent does not run, if that cannot be verified.
        var security = $"{SecurityConfig.Overrides(Sandbox)} {CodexModels.Overrides(Model, ReasoningEffort)}".Trim();
        var model = await SecurityConfig.VerifyAsync($"{mcpOverrides} {security}".Trim(), workspace ?? Directory.GetCurrentDirectory(), Sandbox, expectedMcp, ct, Model, ReasoningEffort);
        onModel?.Invoke(model); // the model, reasoning effort and speed this run uses (for the cost estimate)

        // The official Codex sandbox of this agent: read-only (default) or workspace-write. Approvals are never escalated
        // (approval_policy=never, no --full-auto, never danger-full-access). Workspace-write is limited to the Project Workspace:
        // extra writable roots, temp folders and network access from the shared configuration are switched off for this run.
        // The agent runs inside the Project Workspace (--cd) when there is one. The instructions and prompt go via stdin ("-").
        // With --json codex prints one JSON event per line, which are read as they arrive; the final response is the last agent_message.
        var cd = workspace is null ? "" : $" --cd \"{ProjectWorkspace.Normalize(workspace)}\""; // validated: no quotes, no cmd.exe metacharacters
        var events = new ExecEvents(onTool, onUsage, onActivity);
        var command = Command(mcpOverrides, security, ProjectWorkspace.FlagOf(Sandbox), cd, resume, OutputSchema);
        int execCode; string errors;
        try
        {
            (execCode, errors) = await RunCodexAsync(command, $"{Instructions}\n\n{prompt}", events.OnLine,
                resume is null || workspace is null ? null : ProjectWorkspace.Normalize(workspace), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new RunCancelledException(events.FinalMessage, ct); // codex and its child processes are already stopped; what it had written is kept
        }
        finally
        {
            if (events.ThreadId is { } id) onSession?.Invoke(id); // known even when the run failed (it is shown and recorded)
        }
        if (execCode != 0 || events.Errors.Count > 0 && events.FinalMessage is null)
        {
            // Only error messages and stderr are reported: the event stream itself may contain tool data.
            var reason = string.Join("\n", events.Errors.Append(errors.Trim()).Where(s => s.Length > 0));
            throw new InvalidOperationException(resume is null
                ? $"codex exec failed (exit {execCode}):\n{reason}"
                : $"Could not resume the Codex session {resume.Id} (exit {execCode}); nothing was started instead:\n{reason}");
        }
        // Resuming must continue exactly the requested session: anything else is refused (the result is not used).
        if (resume is not null && events.ThreadId != resume.Id)
            throw new InvalidOperationException($"Codex resumed another session ({events.ThreadId ?? "none"}) than the requested {resume.Id}: refused.");
        return events.FinalMessage
            ?? throw new InvalidOperationException("codex exec finished without a final response (no agent_message event).");
    }

    // The codex command line of a run. Resuming: `codex exec resume <id>` takes no --sandbox / --cd, so the SAME security overrides (sandbox_mode,
    // approval_policy, hooks, workspace-write limits, MCP isolation) verified before are given again, and codex runs in the workspace folder. The
    // id is a validated UUID. The instructions are sent again with the new prompt. outputSchema (agent contracts): a path SchemaFiles validated
    // (no quotes, no cmd.exe metacharacters), given to both forms.
    internal static string Command(string mcpOverrides, string security, string sandbox, string cd, CodexSession? resume, string? outputSchema)
    {
        var schema = outputSchema is null ? "" : $" --output-schema \"{outputSchema}\"";
        return resume is null
            ? $"exec {mcpOverrides} {security} --json --sandbox {sandbox}{cd}{schema} --skip-git-repo-check --color never -"
            : $"exec resume {mcpOverrides} {security} --json{schema} --skip-git-repo-check {resume.Id} -";
    }

    // Runs codex (an npm .cmd shim on Windows, hence cmd.exe /c) and returns exit code + output.
    // With onStdoutLine, stdout is delivered line by line while codex runs and is not kept in the returned output.
    // ct: when it is cancelled, THIS process and its child processes (the tree started here, nothing else) are killed and OperationCanceledException is thrown.
    private static async Task<(int Code, string Output)> RunCodexAsync(string args, string? stdin = null, Action<string>? onStdoutLine = null, string? cwd = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo("cmd.exe", "/c codex " + args)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        CodexProcess.UseUtf8(psi); // the prompt (stdin), the JSON events (stdout) and messages (stderr) are UTF-8, no BOM
        if (cwd is not null) psi.WorkingDirectory = cwd;
        // Make sure an API key in the environment can never be used: ChatGPT login only.
        psi.Environment.Remove("OPENAI_API_KEY");
        psi.Environment.Remove("CODEX_API_KEY");

        using var p = Process.Start(psi)!;
        using var stopper = ct.Register(() => CodexProcess.KillTree(p)); // Stop: kills only the process tree started here
        var stdout = onStdoutLine is null ? p.StandardOutput.ReadToEndAsync() : PumpLinesAsync(p.StandardOutput, onStdoutLine);
        var stderr = p.StandardError.ReadToEndAsync();
        try
        {
            if (stdin is not null) await p.StandardInput.WriteAsync(stdin);
            p.StandardInput.Close();
        }
        catch (IOException) when (ct.IsCancellationRequested) { /* the process was stopped while the prompt was being written */ }
        await p.WaitForExitAsync();
        if (ct.IsCancellationRequested)
        {
            await Task.WhenAny(Task.WhenAll(stdout, stderr), Task.Delay(2000)); // let what it had printed be read; never wait for long
            throw new OperationCanceledException(ct);
        }

        // codex prints the final answer on stdout and progress/logs on stderr;
        // `login status` may write to either, so combine them unless the run succeeded.
        var text = p.ExitCode == 0 && stdin is not null ? await stdout : await stdout + await stderr;
        // cmd.exe reports a missing command as exit code 1 with this message.
        if (p.ExitCode != 0 && text.Contains("is not recognized", StringComparison.OrdinalIgnoreCase)) return (-1, text);
        return (p.ExitCode, text);
    }

    private static async Task<string> PumpLinesAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line) onLine(line);
        return "";
    }
}
