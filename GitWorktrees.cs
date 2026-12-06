using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Git worktree isolation for the tasks of a Task Board (optional; see TaskRunner.RunAsync). When it is on, every task works in a worktree of
// its own, on a branch of its own, so up to three independent tasks can run at once without touching each other's files. Approved work is
// merged, one task at a time, into a dedicated INTEGRATION branch (which has its own worktree); a task is Completed only after that merge
// succeeded. What this code will never do:
//   - merge into, check out, reset or otherwise change the branch or the working tree of the Project Workspace (it only reads it, and adds
//     the aio/... branches and the worktrees, which live in a folder next to the workspace) - EXCEPT the one merge a person approves
//     explicitly at the end of an autonomous project (MergeIntoUserBranchAsync), which refuses unless the workspace is clean and on the right branch,
//   - push, fetch or talk to any remote,
//   - delete a branch, or remove / reset / clean / force anything that has uncommitted work (a worktree is only ever removed by the plain
//     `git worktree remove`, which refuses when there is anything uncommitted, and only when the user asks),
//   - run a Git hook: every Git command of the orchestrator is started with core.hooksPath pointing at an empty folder of this app,
//   - run a program that the REPOSITORY's own configuration defines (filter, textconv, diff or merge driver, ...): see GitCli. Agents can write
//     files in their worktree (and, in sequential mode, in the Project Workspace), so nothing that lives there may decide what Git starts.
// A worktree is checked again before every agent run and before every Git operation on it (it must still be the registered worktree of this
// repository, on its own branch, a plain local folder passing every Project Workspace rule). A merge conflict blocks the task and keeps its
// worktree and branch exactly as they are.

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Worktrees.Tests")]

public sealed record GitResult(int Code, string Out, string Err)
{
    public bool Ok => Code == 0;
    // the orchestrator refused to run Git at all (the repository could not be verified as safe): nothing was started
    public bool Refused => Code == GitCli.RefusedCode;
    public string Message => string.IsNullOrWhiteSpace(Err) ? Out.Trim() : Err.Trim();
}

// The result of looking at the Project Workspace as a Git repository.
public sealed record GitInfo(bool Available, bool IsRepo, string? Branch, string? Head, int Uncommitted, string? Problem)
{
    public bool Usable => Problem is null;
}

// Every Git command of the orchestrator goes through GitCli, which runs Git only in a repository it has verified, and so that nothing the repository
// (or an agent that could write in it) controls can make Git start a program:
//   1. The Git metadata is located from TRUSTED places only, by reading files (no Git runs for it): the Project Workspace's own .git FOLDER, and for
//      a worktree the registration in <workspace>\.git\worktrees\* whose back-pointer names that worktree. The worktree's own .git FILE lies in a
//      folder an agent writes to: it is only compared with the registration (a changed one refuses everything), never followed. Links, a
//      'commondir' that leads elsewhere, a worktree registered twice: refused.
//   2. While Git runs, the metadata files it trusts (the repository's config, the worktree's registration files and its .git file) are held open
//      with read-only sharing: nobody can change, replace or delete them until Git has finished (no change between the check and the use). They
//      are located again once locked and must be the same.
//   3. Git is started with --git-dir and --work-tree given explicitly (it never searches for a repository), from an absolute path found on the PATH,
//      with an environment without any GIT_* variable of this app, and with overrides that switch off hooks, fsmonitor, signing, editors, pagers,
//      submodule recursion, automatic maintenance and every transport.
//   4. The effective configuration is read first (`git config --list --show-scope`): if the repository's OWN configuration (scope local or
//      worktree) defines a program Git could start - a filter, textconv, diff or merge driver, an external diff, an include of another file, a Git
//      LFS transfer program - nothing is run. The user's global and system configuration (outside every repository) stays trusted, so a Git LFS
//      installed there keeps working. Diffs are made with --no-ext-diff --no-textconv.
// Anything that cannot be verified is refused (GitResult.Refused): the caller blocks the task or fails the step with the reason.
public static class GitCli
{
    public const int RefusedCode = -3;
    private static readonly SemaphoreSlim Gate = new(1, 1);   // Git is asked one question at a time: worktree, branch and merge operations never race on the repository's locks

    // An empty folder of this app: every Git command is started with core.hooksPath pointing here, so no hook of the repository (or of the
    // user's global configuration) is ever run by an orchestrator-managed Git operation.
    public static string NoHooksFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "git-no-hooks");

    private static readonly string[] Safety =
    [
        "-c", "core.fsmonitor=false", "-c", "core.quotepath=false", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", "-c", "merge.autoEdit=no",
        "-c", "user.name=AI Orchestrator", "-c", "user.email=orchestrator@localhost", "-c", "core.editor=true", "-c", "sequence.editor=true",
        "-c", "protocol.allow=never", "-c", "credential.helper=", "-c", "submodule.recurse=false", "-c", "diff.ignoreSubmodules=all",
        "-c", "status.submoduleSummary=false", "-c", "gc.auto=0", "-c", "maintenance.auto=false",
    ];

    // Settings that make Git start a program and that the repository's own configuration may not contain (Git would start them; no override
    // can switch all of them off). Keys as `git config --list` prints them: section and key in lower case.
    private static readonly Regex RepositoryProgram = new(
        @"\A(?:filter\..+\.(?:clean|smudge|process)|diff\..+\.(?:textconv|command)|diff\.external|merge\..+\.driver|include\.path|includeif\..+\.path" +
        @"|lfs\.customtransfer\..+\.path|lfs\.extension\..+\.(?:clean|smudge)|lfs\.standalonetransferagent)\z", RegexOptions.IgnoreCase);

    // git.exe from an absolute folder of the PATH (never a relative entry, never the current folder), found once.
    private static readonly Lazy<string?> GitExe = new(() =>
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            var exe = Path.Combine(dir, "git.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    });

    private const string NotFound = "Git was not found: install Git for Windows and make sure `git` is on the PATH.";

    // The verified place of one Git operation: the working tree, its Git folder (the repository's .git, or a worktree's registration), the
    // repository's .git, and the metadata files that are locked while Git runs.
    private sealed record Scope(string WorkTree, string GitDir, string CommonDir, IReadOnlyList<string> Locked)
    {
        public bool SameAs(Scope o) => WorkTree == o.WorkTree && GitDir == o.GitDir && CommonDir == o.CommonDir && Locked.SequenceEqual(o.Locked);
    }

    // Test hook: called while the metadata is locked, right before Git starts (tests try to change the metadata there).
    internal static Func<Task>? WhileLockedForTests;

    // Runs Git in the MAIN working tree of the repository whose root folder is <root> (the Project Workspace).
    public static Task<GitResult> RunAsync(string root, CancellationToken ct, params string[] args) => RunAsync(root, args, ct);

    public static Task<GitResult> RunAsync(string root, IEnumerable<string> args, CancellationToken ct = default, int timeoutMs = 120_000) =>
        GuardedAsync(() => ResolveMain(root), args, ct, timeoutMs);

    // Runs Git in the linked worktree <worktree> of the repository whose root folder is <workspace>.
    public static Task<GitResult> RunInWorktreeAsync(string workspace, string worktree, CancellationToken ct, params string[] args) =>
        GuardedAsync(() => ResolveWorktree(workspace, worktree), args, ct, 120_000);

    // ---- the shadow repository of the checkpoints (ShadowRepo.cs) ------------------------------------------------------------------------------
    // A Git directory of this app (<home>\<key>.shadow, never inside the workspace) that tracks the Project Workspace from the outside: Git is
    // started with that directory as its --git-dir and the workspace as its --work-tree, with the same safety flags as every other command. The
    // workspace's own .git is never read, written or consulted.

    public static bool GitAvailable => GitExe.Value is not null;

    private static (string? Workspace, string? Shadow, string? Error) CheckShadow(string workspace, string shadowDir, string home)
    {
        var folder = ProjectWorkspace.Normalize(workspace);
        if (ProjectWorkspace.Validate(folder) is { } bad) return (null, null, $"The checkpoints are not made in {folder}: {bad}");
        var shadow = Path.GetFullPath(shadowDir).TrimEnd('\\', '/');
        var homeFull = Path.GetFullPath(home).TrimEnd('\\', '/');
        if (!shadow.EndsWith(".shadow", StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(shadow), homeFull, StringComparison.OrdinalIgnoreCase))
            return (null, null, $"The shadow repository {shadow} is not a .shadow folder directly inside {homeFull}: refused.");
        if (shadow.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) || folder.StartsWith(shadow + "\\", StringComparison.OrdinalIgnoreCase))
            return (null, null, "The shadow repository and the workspace may not contain each other.");
        foreach (var path in new[] { homeFull, shadow })
            if (Directory.Exists(path) && IsLink(path)) return (null, null, $"{path} is a link: refused.");
        return (folder, shadow, null);
    }

    private static (Scope?, string?) ResolveShadow(string workspace, string shadowDir, string home)
    {
        var (folder, shadow, error) = CheckShadow(workspace, shadowDir, home);
        if (folder is null) return (null, error);
        var config = Path.Combine(shadow!, "config");
        if (!File.Exists(Path.Combine(shadow!, "HEAD")) || !File.Exists(config)) return (null, $"The shadow repository {shadow} is not initialised.");
        if (File.Exists(Path.Combine(shadow!, "commondir")) || IsLink(config)) return (null, $"The shadow repository {shadow} points to other Git metadata: refused.");
        return (new Scope(folder, shadow!, shadow!, [config]), null);
    }

    // Creates the shadow repository when it is not there yet (nothing happens when it is).
    public static async Task<GitResult> InitShadowAsync(string workspace, string shadowDir, string home, CancellationToken ct)
    {
        if (GitExe.Value is not { } git) return new GitResult(-1, "", NotFound);
        var (folder, shadow, error) = CheckShadow(workspace, shadowDir, home);
        if (folder is null) return Refuse(error!);
        await Gate.WaitAsync(ct);
        try
        {
            if (File.Exists(Path.Combine(shadow!, "HEAD"))) return new GitResult(0, "", "");
            Directory.CreateDirectory(shadow!);
            if (IsLink(shadow!)) return Refuse($"{shadow} is a link: refused.");
            return await StartAsync(git, new Scope(folder, shadow!, shadow!, []), ["init", "-q"], ct, 60_000);
        }
        finally { Gate.Release(); }
    }

    public static Task<GitResult> RunShadowAsync(string workspace, string shadowDir, string home, IEnumerable<string> args, CancellationToken ct = default, int timeoutMs = 300_000) =>
        GuardedAsync(() => ResolveShadow(workspace, shadowDir, home), args, ct, timeoutMs);

    private static GitResult Refuse(string why) => new(RefusedCode, "", why);

    private static async Task<GitResult> GuardedAsync(Func<(Scope? Scope, string? Error)> resolve, IEnumerable<string> args, CancellationToken ct, int timeoutMs)
    {
        if (GitExe.Value is not { } git) return new GitResult(-1, "", NotFound);
        var arguments = args.ToList();
        await Gate.WaitAsync(ct);
        try
        {
            var (scope, error) = Safe(resolve);
            if (scope is null) return Refuse(error!);
            var locks = new List<FileStream>();
            try
            {
                foreach (var file in scope.Locked)
                {
                    try { locks.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return Refuse($"The Git metadata file {file} cannot be protected against changes while Git runs ({ex.Message.TrimEnd('.')}): nothing was run.");
                    }
                }
                // located again now that nothing can change it: it must still be exactly what was checked
                var (again, error2) = Safe(resolve);
                if (again is null || !again.SameAs(scope)) return Refuse(error2 ?? "The Git metadata changed while it was being checked: nothing was run.");

                var config = await StartAsync(git, scope, ["config", "--list", "--show-scope", "-z"], ct, 30_000);
                if (!config.Ok) return Refuse($"The Git configuration of {scope.WorkTree} cannot be read, so it cannot be verified ({config.Message}). Nothing was run.");
                if (UntrustedProgram(config.Out) is { } problem) return Refuse(problem);
                if (WhileLockedForTests is { } hook) await hook();
                return await StartAsync(git, scope, arguments, ct, timeoutMs);
            }
            finally
            {
                foreach (var l in locks) l.Dispose();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (Scope?, string?) Safe(Func<(Scope?, string?)> resolve)
    {
        try { return resolve(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"The Git metadata cannot be read safely ({ex.Message.TrimEnd('.')}): nothing was run.");
        }
    }

    // The configuration entries are "scope\0key\nvalue\0" (-z). System, global and our own command line are trusted; anything else is the repository's.
    internal static string? UntrustedProgram(string list)
    {
        var parts = list.Split('\0');
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var (scope, entry) = (parts[i], parts[i + 1]);
            if (scope is "system" or "global" or "command") continue;
            var newline = entry.IndexOf('\n');
            var key = newline < 0 ? entry : entry[..newline];
            var value = newline < 0 ? "true" : entry[(newline + 1)..];
            if (RepositoryProgram.IsMatch(key))
                return $"The repository's own Git configuration ({scope}) sets '{key}', which could make Git start a program that the repository controls. " +
                       "The orchestrator never runs Git there: remove that setting from .git/config (a filter or Git LFS belongs in your global configuration). Nothing was run.";
            if (key.Equals("extensions.worktreeconfig", StringComparison.OrdinalIgnoreCase) && value.Trim().ToLowerInvariant() is "true" or "yes" or "on" or "1")
                return "The repository uses per-worktree configuration files (extensions.worktreeConfig), which the orchestrator cannot protect while Git runs. Nothing was run.";
        }
        return null;
    }

    private static async Task<GitResult> StartAsync(string git, Scope scope, IEnumerable<string> args, CancellationToken ct, int timeoutMs)
    {
        Directory.CreateDirectory(NoHooksFolder);
        var psi = new ProcessStartInfo(git) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = scope.WorkTree };
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = CodexProcess.Utf8;
        psi.ArgumentList.Add("--no-pager");
        psi.ArgumentList.Add("--git-dir=" + scope.GitDir);     // never searched for: only the verified metadata is used
        psi.ArgumentList.Add("--work-tree=" + scope.WorkTree);
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.hooksPath=" + NoHooksFolder);   // no hook of any kind is ever run
        foreach (var a in Safety) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        // nothing from this app's environment may redirect Git (another repository, index, configuration, attributes, exec path, editor, pager,
        // ssh or askpass program, extra configuration through GIT_CONFIG_COUNT/PARAMETERS) or make it wait for a person
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList()) psi.Environment.Remove(name);
        foreach (var name in new[] { "SSH_ASKPASS", "EDITOR", "VISUAL", "PAGER" }) psi.Environment.Remove(name);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["GIT_MERGE_AUTOEDIT"] = "no";
        psi.Environment["LC_ALL"] = "C";
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("git did not start.");
            using var stopper = ct.Register(() => CodexProcess.KillTree(p));
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(timeoutMs);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { CodexProcess.KillTree(p); return new GitResult(-2, "", "git took too long and was stopped."); }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            return new GitResult(p.ExitCode, await stdout, await stderr);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new GitResult(-1, "", NotFound);
        }
    }

    // ---- locating the metadata (files only, no Git) -------------------------------------------------------------------------------------------

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    // The first line of a small metadata file.
    private static string ReadSmall(string file)
    {
        if (new FileInfo(file).Length > 4096) throw new IOException($"{file} is too large");
        return File.ReadAllText(file).Split('\n')[0].Trim();
    }

    private static string Full(string baseDir, string path) => Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(baseDir, path)).TrimEnd('\\', '/');

    // The main working tree: <root>\.git must be a real folder of this repository.
    private static (Scope?, string?) ResolveMain(string root)
    {
        var folder = ProjectWorkspace.Normalize(root);
        if (ProjectWorkspace.Validate(folder) is { } bad) return (null, $"Git is not run in {folder}: {bad}");
        var dotGit = Path.Combine(folder, ".git");
        if (!Directory.Exists(dotGit))
            return (null, File.Exists(dotGit)
                ? $"{folder} is a linked worktree or a submodule of another repository (its .git is a file): the orchestrator only works in the main folder of a repository."
                : $"{folder} is not the root folder of a Git repository (it has no .git folder).");
        if (IsLink(dotGit)) return (null, $"The .git folder of {folder} is a link: refused.");
        if (File.Exists(Path.Combine(dotGit, "commondir"))) return (null, $"The .git folder of {folder} points to the metadata of another repository (commondir): refused.");
        return (new Scope(folder, dotGit, dotGit, [Path.Combine(dotGit, "config")]), null);
    }

    // A linked worktree: found through its registration in the repository's .git\worktrees (never through the worktree's own .git file).
    private static (Scope?, string?) ResolveWorktree(string workspace, string worktree)
    {
        var (main, error) = ResolveMain(workspace);
        if (main is null) return (null, error);
        var folder = ProjectWorkspace.Normalize(worktree);
        if (ProjectWorkspace.Validate(folder) is { } bad) return (null, $"The worktree {folder}: {bad}");
        var pointer = Path.Combine(folder, ".git");
        if (!File.Exists(pointer) || IsLink(pointer)) return (null, $"{folder} is not a linked worktree of this repository (its .git is missing, a folder or a link): nothing was run.");
        var registrations = Path.Combine(main.CommonDir, "worktrees");
        if (!Directory.Exists(registrations) || IsLink(registrations)) return (null, $"{folder} is not a registered worktree of {main.WorkTree}.");
        string? admin = null;
        foreach (var dir in Directory.EnumerateDirectories(registrations))
        {
            var back = Path.Combine(dir, "gitdir");
            if (!File.Exists(back) || !string.Equals(Full(dir, ReadSmall(back)), pointer, StringComparison.OrdinalIgnoreCase)) continue;
            if (admin is not null) return (null, $"{folder} is registered twice in {registrations}: refused.");
            admin = dir;
        }
        if (admin is null) return (null, $"{folder} is not a registered worktree of {main.WorkTree}.");
        if (IsLink(admin)) return (null, $"The registration {admin} is a link: refused.");
        var commondir = Path.Combine(admin, "commondir");
        if (!File.Exists(commondir) || !string.Equals(Full(admin, ReadSmall(commondir)), main.CommonDir, StringComparison.OrdinalIgnoreCase))
            return (null, $"The registration of the worktree {folder} does not lead back to {main.CommonDir} (commondir): refused.");
        var text = ReadSmall(pointer);
        if (!text.StartsWith("gitdir:", StringComparison.Ordinal) || !string.Equals(Full(folder, text["gitdir:".Length..].Trim()), admin, StringComparison.OrdinalIgnoreCase))
            return (null, $"The .git file of the worktree {folder} was changed: it no longer points to the worktree's registered Git metadata. Nothing was run (check the worktree, then repair or remove it yourself).");
        return (new Scope(folder, admin, main.CommonDir, [Path.Combine(main.CommonDir, "config"), commondir, Path.Combine(admin, "gitdir"), pointer]), null);
    }

    // `git --version` (no repository is read).
    private static async Task<GitResult> VersionAsync(CancellationToken ct)
    {
        if (GitExe.Value is not { } git) return new GitResult(-1, "", NotFound);
        Directory.CreateDirectory(NoHooksFolder);
        var psi = new ProcessStartInfo(git) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = NoHooksFolder };
        psi.ArgumentList.Add("--version");
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList()) psi.Environment.Remove(name);
        try
        {
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return new GitResult(p.ExitCode, output, "");
        }
        catch (System.ComponentModel.Win32Exception) { return new GitResult(-1, "", NotFound); }
    }

    // What the Project Workspace is as a Git repository (read-only questions).
    public static async Task<GitInfo> InspectAsync(string workspace, CancellationToken ct = default)
    {
        var folder = ProjectWorkspace.Normalize(workspace);
        var version = await VersionAsync(ct);
        if (!version.Ok) return new GitInfo(false, false, null, null, 0, version.Message);
        if (!Directory.Exists(Path.Combine(folder, ".git")) && !File.Exists(Path.Combine(folder, ".git")))
        {
            for (var d = Directory.GetParent(folder); d is not null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git")))
                    return new GitInfo(true, false, null, null, 0, $"The Project Workspace must be the root folder of the repository: the root is {d.FullName}.");
            return new GitInfo(true, false, null, null, 0, "The Project Workspace is not a Git repository (git init it first).");
        }
        var head = await RunAsync(folder, ct, "rev-parse", "--verify", "HEAD");
        if (head.Refused || head.Code == -1) return new GitInfo(true, false, null, null, 0, head.Message);
        if (!head.Ok) return new GitInfo(true, true, null, null, 0, "The repository has no commit yet: make a first commit.");
        var branch = await RunAsync(folder, ct, "symbolic-ref", "--short", "-q", "HEAD");
        var status = await RunAsync(folder, ct, "status", "--porcelain");
        if (!status.Ok) return new GitInfo(true, true, null, null, 0, status.Refused ? status.Message : $"git status failed: {status.Message}");
        return new GitInfo(true, true, branch.Ok ? branch.Out.Trim() : null, head.Out.Trim(), status.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, null);
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a.Trim()).TrimEnd('\\', '/'), Path.GetFullPath(b.Trim()).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

public sealed record IntegrationResult(bool Ok, string? Commit, IReadOnlyList<string> Conflicts, string? Error);

// One file the approval would change in the user's branch: its status (A added, M modified, D deleted, ...), its path, and why it deserves a careful look (null: ordinary).
public sealed record ChangedFile(string Status, string Path, string? Risk);

// What an approval would merge into the user's branch (L3 of the v1.0 security audit): the exact commit, the changed files (security-sensitive ones
// flagged) and the full diff. The approval merges exactly this commit: if the integration branch moved since, it is refused.
public sealed record MergePreview(string? Error, string Summary, string? Commit, IReadOnlyList<ChangedFile> Files, string Diff, bool DiffCut)
{
    public const int MaxDiff = 200_000;
    public static MergePreview Failed(string error) => new(error, "", null, [], "", false);
    public IReadOnlyList<ChangedFile> Sensitive => [.. Files.Where(f => f.Risk is not null)];
}

// Files that can run code, change how Git or tools behave, or hold secrets: highlighted before they go into the user's branch.
public static class SensitiveFiles
{
    private static readonly string[] ScriptExtensions = [".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".bash", ".vbs", ".wsf", ".reg", ".lnk", ".scr", ".exe", ".dll", ".msi", ".com", ".jar"];
    private static readonly string[] SecretExtensions = [".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".ppk", ".kdbx"];
    private static readonly string[] BuildFiles = ["package.json", ".npmrc", ".yarnrc", ".yarnrc.yml", "makefile", "dockerfile", "docker-compose.yml", "compose.yml", "setup.py", "setup.cfg", "pyproject.toml",
                                                   "requirements.txt", "build.gradle", "build.gradle.kts", "pom.xml", "cargo.toml", "build.rs", "nuget.config", "global.json", "directory.build.props", "directory.build.targets", "directory.packages.props"];

    public static string? Why(string path)
    {
        var p = path.Replace('\\', '/').ToLowerInvariant();
        var name = p[(p.LastIndexOf('/') + 1)..];
        var ext = Path.GetExtension(name);
        if (p.StartsWith(".github/workflows/") || p.StartsWith(".github/actions/") || p.StartsWith(".circleci/") || name is ".gitlab-ci.yml" or "azure-pipelines.yml" or "jenkinsfile")
            return "a CI pipeline: it runs code on your CI, with its secrets";
        if (name is ".gitattributes" or ".gitmodules" or ".gitconfig" or ".lfsconfig" || p.StartsWith(".githooks/") || p.StartsWith(".husky/"))
            return "changes how Git behaves or which hooks run";
        if (p.StartsWith(".codex/") || name is "agents.md" or "agents.override.md")
            return "configuration or instructions for Codex agents";
        if (p.StartsWith(".vscode/") || p.StartsWith(".devcontainer/") || p.StartsWith(".idea/"))
            return "editor or dev-container configuration: it can run tasks when the folder is opened";
        if (BuildFiles.Contains(name) || ext is ".csproj" or ".vbproj" or ".fsproj" or ".props" or ".targets" or ".sln")
            return "build configuration: it can run code when the project is built, restored or installed";
        if (ScriptExtensions.Contains(ext)) return "a script or program";
        if (name.StartsWith(".env") || SecretExtensions.Contains(ext) || name is "id_rsa" or "id_ecdsa" or "id_ed25519" or "credentials" or ".git-credentials" or ".netrc")
            return "may hold secrets";
        return null;
    }
}

// The worktrees of ONE workflow in ONE Project Workspace (a Git repository). It holds no state: what exists is recorded on the Task Board, and every
// call checks the real state of the repository again.
public sealed class WorktreeManager
{
    public string Workspace { get; }
    public string Workflow { get; }
    public string Slug { get; }

    public WorktreeManager(string workspace, string workflow)
    {
        Workspace = ProjectWorkspace.Normalize(workspace);
        Workflow = workflow;
        var words = Regex.Replace(workflow.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (words.Length > 24) words = words[..24].Trim('-');
        Slug = (words.Length == 0 ? "wf" : words) + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workflow)))[..6].ToLowerInvariant();
    }

    // The worktrees live next to the workspace, never inside it and never in this app's own data: <workspace>.aio-worktrees\<workflow>\task-N
    public string Root => $"{Workspace}.aio-worktrees\\{Slug}";
    public string IntegrationBranch => $"aio/{Slug}/integration";
    public string IntegrationPath => $"{Root}\\integration";
    public string TaskBranch(string taskId) => $"aio/{Slug}/{taskId}";
    public string TaskPath(string taskId) => $"{Root}\\{taskId}";

    private static readonly Regex TaskIdPattern = new(@"\Atask-[1-9][0-9]{0,5}\z");

    // Why worktrees cannot be used, or null.
    public async Task<string?> CheckWorkspaceAsync(CancellationToken ct)
    {
        if (ProjectWorkspace.Check(Root) is { } rootProblem) return $"The worktree folder {Root} cannot be used: {rootProblem}";
        var info = await GitCli.InspectAsync(Workspace, ct);
        return info.Problem;
    }

    // Revalidates a worktree before it is used (every agent run, every merge): the same folder rules as a Project Workspace, and it must still be
    // a worktree of THIS repository, on the branch it was made for, without a merge in progress. Returns the problem, or null.
    public async Task<string?> ValidateAsync(string path, string branch, CancellationToken ct)
    {
        if (ProjectWorkspace.Validate(path) is { } folder) return $"The worktree {path}: {folder}";
        if (!path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase)) return $"The worktree {path} is not inside {Root}.";
        // (GitCli itself already refuses a worktree whose registration or .git file does not lead back to this repository's .git)
        var top = await In(path, ct, "rev-parse", "--show-toplevel");
        if (top.Refused) return top.Message;
        if (!top.Ok || !GitCli.SamePath(top.Out.Trim(), path)) return $"The folder {path} is not a Git worktree root any more.";
        var common = await In(path, ct, "rev-parse", "--path-format=absolute", "--git-common-dir");
        if (common.Refused) return common.Message;
        if (!common.Ok || !GitCli.SamePath(common.Out.Trim(), Workspace + "\\.git")) return $"The worktree {path} does not belong to the repository of the Project Workspace.";
        var head = await In(path, ct, "symbolic-ref", "--short", "-q", "HEAD");
        if (head.Refused) return head.Message;
        if (!head.Ok || head.Out.Trim() != branch) return $"The worktree {path} is not on its branch {branch} (it is on {(head.Ok ? head.Out.Trim() : "no branch")}).";
        var merging = await In(path, ct, "rev-parse", "-q", "--verify", "MERGE_HEAD");
        if (merging.Refused) return merging.Message;
        if (merging.Ok) return $"A merge is in progress in {path}: finish or abort it first.";
        return null;
    }

    // Git in the Project Workspace (the repository's main folder) and in one of its worktrees: both verified by GitCli before every command.
    private Task<GitResult> Main(CancellationToken ct, params string[] args) => GitCli.RunAsync(Workspace, ct, args);
    private Task<GitResult> In(string worktree, CancellationToken ct, params string[] args) => GitCli.RunInWorktreeAsync(Workspace, worktree, ct, args);

    private async Task<bool> BranchExistsAsync(string branch, CancellationToken ct) =>
        (await Main(ct, "show-ref", "--verify", "--quiet", "refs/heads/" + branch)).Ok;

    // The integration branch and its worktree: created from the current commit of the workspace the first time, checked again afterwards.
    // <recorded> = what the board remembers (null: nothing yet). Returns the problem, or the (new) integration info to record.
    public async Task<(string? Error, (string Branch, string Path, string BaseCommit, string? BaseBranch)? Created)> PrepareAsync(string? recordedBranch, string? recordedPath, CancellationToken ct)
    {
        if (await CheckWorkspaceAsync(ct) is { } problem) return (problem, null);
        if (recordedBranch is not null && recordedPath is not null)
        {
            if (recordedBranch != IntegrationBranch || !GitCli.SamePath(recordedPath, IntegrationPath)) return ("The recorded integration branch does not belong to this workflow and workspace.", null);
            return (await ValidateAsync(recordedPath, recordedBranch, ct), null);
        }
        if (await BranchExistsAsync(IntegrationBranch, ct)) return ($"The branch {IntegrationBranch} already exists but this board did not make it: rename or remove it yourself first (nothing is deleted automatically).", null);
        if (Directory.Exists(IntegrationPath)) return ($"The folder {IntegrationPath} already exists: nothing is overwritten.", null);
        var info = await GitCli.InspectAsync(Workspace, ct);
        Directory.CreateDirectory(Root);
        var add = await Main(ct, "worktree", "add", "-b", IntegrationBranch, IntegrationPath, info.Head!);
        if (!add.Ok) return ($"Could not create the integration worktree: {add.Message}", null);
        return (await ValidateAsync(IntegrationPath, IntegrationBranch, ct), (IntegrationBranch, IntegrationPath, info.Head!, info.Branch));
    }

    // A worktree and a branch for one task, made from the CURRENT end of the integration branch (so a task starts with everything integrated so far,
    // which includes the tasks it depends on). Reuses the recorded one after checking it again.
    public async Task<(string? Error, string Path, string Branch)> EnsureTaskAsync(string taskId, string integrationBranch, string? recordedPath, string? recordedBranch, CancellationToken ct)
    {
        if (!TaskIdPattern.IsMatch(taskId)) return ("Invalid task id.", "", "");
        var (path, branch) = (TaskPath(taskId), TaskBranch(taskId));
        if (recordedPath is not null && recordedBranch is not null)
        {
            if (!GitCli.SamePath(recordedPath, path) || recordedBranch != branch) return ($"The recorded worktree of {taskId} does not belong to this workflow.", path, branch);
            return (await ValidateAsync(path, branch, ct), path, branch);
        }
        if (await BranchExistsAsync(branch, ct)) return ($"The branch {branch} already exists but this board did not make it: nothing is overwritten.", path, branch);
        if (Directory.Exists(path)) return ($"The folder {path} already exists: nothing is overwritten.", path, branch);
        var add = await Main(ct, "worktree", "add", "-b", branch, path, integrationBranch);
        if (!add.Ok) return ($"Could not create the worktree of {taskId}: {add.Message}", path, branch);
        return (await ValidateAsync(path, branch, ct), path, branch);
    }

    private static string OneLine(string text) { var t = Regex.Replace(text, @"\s+", " ").Trim(); return t.Length <= 100 ? t : t[..100]; }

    // Commits whatever is in a task's worktree (the orchestrator does it: the agent does not need Git). Returns (error, committed, commit).
    // The worktree is checked again first (an agent has just worked in it): still registered, on <branch>, its .git file unchanged.
    public async Task<(string? Error, bool Committed, string? Commit)> CommitAsync(string path, string branch, string message, CancellationToken ct)
    {
        if (await ValidateAsync(path, branch, ct) is { } invalid) return (invalid, false, null);
        var add = await In(path, ct, "add", "-A");
        if (!add.Ok) return (add.Refused ? add.Message : $"git add failed: {add.Message}", false, null);
        var status = await In(path, ct, "status", "--porcelain");
        if (!status.Ok) return (status.Refused ? status.Message : $"git status failed: {status.Message}", false, null);
        var committed = status.Out.Trim().Length > 0;
        if (committed)
        {
            var commit = await In(path, ct, "commit", "-m", OneLine(message));
            if (!commit.Ok) return (commit.Refused ? commit.Message : $"git commit failed: {commit.Message}", false, null);
        }
        var head = await In(path, ct, "rev-parse", "HEAD");
        return (head.Ok ? null : head.Message, committed, head.Ok ? head.Out.Trim() : null);
    }

    // What the task changed compared with <baseRef> (for the reviewer and the board): `git diff --stat` (no external diff, no textconv), cut.
    // The worktree <path> (on <branch>) is checked again first; Error is set when it cannot be used.
    public async Task<(string? Error, string Text)> DiffStatAsync(string path, string baseRef, string branch, CancellationToken ct)
    {
        if (await ValidateAsync(path, branch, ct) is { } invalid) return (invalid, "");
        var diff = await In(path, ct, "diff", "--no-ext-diff", "--no-textconv", "--stat", $"{baseRef}...{branch}");
        if (diff.Refused) return (diff.Message, "");
        var text = diff.Ok ? diff.Out.Trim() : "";
        return (null, text.Length == 0 ? "(no file changed)" : text.Length <= 3000 ? text : text[..3000] + "\n… (cut)");
    }

    // Merges a task's branch into the integration branch, in the integration worktree (never in the Project Workspace). A conflict is aborted
    // cleanly: the integration worktree is left exactly as it was, and the task's branch and worktree are not touched.
    public async Task<IntegrationResult> IntegrateAsync(string taskId, string title, string taskBranch, string integrationBranch, string integrationPath, CancellationToken ct)
    {
        if (await ValidateAsync(integrationPath, integrationBranch, ct) is { } invalid) return new(false, null, [], invalid);
        var dirty = await In(integrationPath, ct, "status", "--porcelain");
        if (dirty.Refused) return new(false, null, [], dirty.Message);
        if (!dirty.Ok || dirty.Out.Trim().Length > 0) return new(false, null, [], "The integration worktree has uncommitted changes: it is not touched.");
        var merge = await In(integrationPath, ct, "merge", "--no-ff", "--no-edit", "-m", $"Integrate {taskId}: {OneLine(title)}", taskBranch);
        if (merge.Refused) return new(false, null, [], merge.Message);   // nothing was started
        if (merge.Ok)
        {
            var head = await In(integrationPath, ct, "rev-parse", "HEAD");
            return new(true, head.Out.Trim(), [], null);
        }
        var conflicts = (await In(integrationPath, ct, "diff", "--no-ext-diff", "--no-textconv", "--name-only", "--diff-filter=U")).Out
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var abort = await In(integrationPath, ct, "merge", "--abort");
        var after = await In(integrationPath, ct, "status", "--porcelain");
        if (!abort.Ok || after.Out.Trim().Length > 0) return new(false, null, conflicts, $"The merge could not be aborted cleanly in {integrationPath}: {abort.Message}");
        return new(false, null, conflicts, conflicts.Count == 0 ? $"git merge failed: {merge.Message}" : null);
    }

    // ---- the user's own branch: only after an explicit approval (see ProjectDirector.ApproveAsync) ----------------------------------------------------

    // The conditions for merging into the user's branch; null = they hold. The workspace must be on <targetBranch>, with nothing uncommitted and no merge
    // in progress, and the integration worktree must be valid and fully committed.
    private async Task<string?> CheckUserBranchAsync(string integrationBranch, string integrationPath, string targetBranch, CancellationToken ct)
    {
        var info = await GitCli.InspectAsync(Workspace, ct);
        if (info.Problem is not null) return info.Problem;
        if (info.Branch != targetBranch) return $"The workspace is on {info.Branch ?? "a detached HEAD"}, but the project was made for {targetBranch}: switch back to {targetBranch} first (nothing was changed).";
        if (info.Uncommitted > 0) return $"The workspace has {info.Uncommitted} uncommitted file(s): commit or stash them first, so that nothing of yours is touched (nothing was changed).";
        var merging = await Main(ct, "rev-parse", "-q", "--verify", "MERGE_HEAD");
        if (merging.Refused) return merging.Message;
        if (merging.Ok) return "A merge is already in progress in the workspace: finish or abort it first.";
        var exists = await Main(ct, "show-ref", "--verify", "--quiet", "refs/heads/" + integrationBranch);
        if (exists.Refused) return exists.Message;
        if (!exists.Ok) return $"The integration branch {integrationBranch} does not exist.";
        if (await ValidateAsync(integrationPath, integrationBranch, ct) is { } invalid) return invalid;
        var dirty = await In(integrationPath, ct, "status", "--porcelain");
        if (dirty.Refused) return dirty.Message;
        if (!dirty.Ok || dirty.Out.Trim().Length > 0) return "The integration worktree has uncommitted changes: they would not be part of the merge.";
        return null;
    }

    // What the approval would bring into the user's branch (read-only): the exact commit of the integration branch, how many commits, the changed
    // files (security-sensitive ones flagged, see SensitiveFiles) and the full diff (no external diff, no textconv; cut after MergePreview.MaxDiff).
    public async Task<MergePreview> PreviewIntoUserBranchAsync(string integrationBranch, string targetBranch, CancellationToken ct)
    {
        var info = await GitCli.InspectAsync(Workspace, ct);
        if (info.Problem is not null) return MergePreview.Failed(info.Problem);
        var head = await Main(ct, "rev-parse", "--verify", "-q", integrationBranch + "^{commit}");
        if (!head.Ok || !CommitHash.IsMatch(head.Out.Trim())) return MergePreview.Failed(head.Refused ? head.Message : $"The integration branch {integrationBranch} cannot be read.");
        var commit = head.Out.Trim();
        var count = await Main(ct, "rev-list", "--count", $"{targetBranch}..{commit}");
        var stat = await Main(ct, "diff", "--no-ext-diff", "--no-textconv", "--stat", $"{targetBranch}...{commit}");
        var names = await Main(ct, "diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--name-status", "-z", $"{targetBranch}...{commit}");
        var patch = await Main(ct, "diff", "--no-ext-diff", "--no-textconv", "--no-color", $"{targetBranch}...{commit}");
        if (new[] { count, stat, names, patch }.FirstOrDefault(r => !r.Ok) is { } failed)
            return MergePreview.Failed($"Could not compare {targetBranch} with {integrationBranch}: {failed.Message}");
        var parts = names.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i + 1 < parts.Length; i += 2) files.Add(new ChangedFile(parts[i].Trim(), parts[i + 1], SensitiveFiles.Why(parts[i + 1])));
        var text = stat.Out.Trim();
        var summary = $"{count.Out.Trim()} commit(s) from {integrationBranch} would be merged into {targetBranch}:\n{(text.Length == 0 ? "(no file changed)" : text.Length <= 3000 ? text : text[..3000] + "\n… (cut)")}";
        var diff = patch.Out;
        var cut = diff.Length > MergePreview.MaxDiff;
        return new MergePreview(null, summary, commit, [.. files.OrderBy(f => f.Risk is null).ThenBy(f => f.Path, StringComparer.Ordinal)], cut ? diff[..MergePreview.MaxDiff] : diff, cut);
    }

    private static readonly Regex CommitHash = new(@"\A[0-9a-f]{40}(?:[0-9a-f]{24})?\z");

    // Merges EXACTLY <expectedCommit> - the commit the person reviewed in the preview - into the user's branch (a merge commit, no fast-forward).
    // Refused if the integration branch has moved since the preview. Never pushes. A conflict is aborted and the workspace is left as it was.
    public async Task<IntegrationResult> MergeIntoUserBranchAsync(string integrationBranch, string integrationPath, string targetBranch, string expectedCommit, string message, CancellationToken ct)
    {
        if (!CommitHash.IsMatch(expectedCommit)) return new(false, null, [], "There is no reviewed preview to approve: look at the preview first.");
        if (await CheckUserBranchAsync(integrationBranch, integrationPath, targetBranch, ct) is { } problem) return new(false, null, [], problem);
        var now = await Main(ct, "rev-parse", "--verify", "-q", integrationBranch + "^{commit}");
        if (now.Refused) return new(false, null, [], now.Message);
        if (!now.Ok || now.Out.Trim() != expectedCommit)
            return new(false, null, [], $"The integration branch {integrationBranch} changed after you reviewed it (it is no longer {expectedCommit[..8]}): nothing was merged. Look at the new preview and approve again.");
        var merge = await Main(ct, "merge", "--no-ff", "--no-edit", "-m", OneLine(message), expectedCommit);
        if (merge.Refused) return new(false, null, [], merge.Message);   // nothing was started
        if (merge.Ok)
        {
            var head = await Main(ct, "rev-parse", "HEAD");
            return new(true, head.Out.Trim(), [], null);
        }
        var conflicts = (await Main(ct, "diff", "--no-ext-diff", "--no-textconv", "--name-only", "--diff-filter=U")).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var abort = await Main(ct, "merge", "--abort");
        var after = await Main(ct, "status", "--porcelain");
        if (!abort.Ok || after.Out.Trim().Length > 0) return new(false, null, conflicts, $"The merge could not be aborted cleanly in the workspace: {abort.Message}");
        return new(false, null, conflicts, conflicts.Count == 0 ? $"git merge failed: {merge.Message}" : null);
    }

    // Removes the worktree of a finished task with the plain `git worktree remove`: Git refuses when anything is uncommitted. The branch stays.
    public async Task<string?> RemoveAsync(string path, string branch, CancellationToken ct)
    {
        if (await ValidateAsync(path, branch, ct) is { } invalid) return invalid;
        var remove = await Main(ct, "worktree", "remove", path);
        return remove.Ok ? null : $"Not removed: {remove.Message}";
    }
}
