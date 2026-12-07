using System.Diagnostics;
using System.Text;

// Runs an authorized verification command in Codex's own command sandbox (`codex sandbox`): the same restrictions as a workspace-write agent
// (SecurityConfig.Overrides: writes only inside the folder, no network, no extra writable roots), with no model and no tokens.
//   - The command is written into a script inside <workspace>\.aio-tmp\<run>\ (so no quoting can change it); TEMP and TMP point into that folder, because
//     the sandbox does not allow the system's temporary folder. The folder is removed afterwards and is never part of a checkpoint or a fingerprint.
//   - Environment variables whose names contain KEY, SECRET, TOKEN or PASSWORD are not passed on.
//   - A command that runs too long is stopped with everything it started.
// ProbeAsync confirms the confinement really holds here (a write inside works, a write outside is refused) before any command is run.
public sealed class CodexSandbox : ICommandSandbox
{
    private const string TempFolder = ".aio-tmp";
    private static readonly string[] SecretNames = ["KEY", "SECRET", "TOKEN", "PASSWORD", "PASSWD"];

    public async Task<string?> ProbeAsync(string workspace, CancellationToken ct)
    {
        var outside = Path.Combine(Path.GetTempPath(), "aio-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(outside);
            var target = Path.Combine(outside, "written.txt");
            var inside = await RunAsync("echo ok", workspace, TimeSpan.FromSeconds(60), ct);
            if (inside.Infra is not null) return inside.Infra;
            if (inside.Exit != 0) return inside.Output.Contains("not recognized", StringComparison.OrdinalIgnoreCase) ? "Codex was not found." : "Codex's command sandbox did not run: " + Short(inside.Output);
            var escaped = await RunAsync($"echo x> \"{target}\"", workspace, TimeSpan.FromSeconds(60), ct);
            if (escaped.Infra is not null) return escaped.Infra;
            return File.Exists(target) ? "writing outside the project folder was not blocked by Codex's sandbox." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "The sandbox could not be checked: " + ex.Message; }
        finally { try { Directory.Delete(outside, true); } catch (Exception) { } }
    }

    public async Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var run = Guid.NewGuid().ToString("N")[..10];
        var root = Path.Combine(workspace, TempFolder);
        var folder = Path.Combine(root, run);
        try
        {
            if (Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return new(null, "", $"{TempFolder} is a link: refused.", 0);
            Directory.CreateDirectory(Path.Combine(folder, "t"));
            File.WriteAllText(Path.Combine(folder, "run.cmd"),
                "@echo off\r\nchcp 65001 >nul\r\nset \"TEMP=%~dp0t\"\r\nset \"TMP=%~dp0t\"\r\ncall " + command + "\r\nexit /b %ERRORLEVEL%\r\n", new UTF8Encoding(false));
            var psi = new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/d /s /c \"codex sandbox {SecurityConfig.Overrides(SandboxMode.WorkspaceWrite)} cmd.exe /d /c {TempFolder}\\{run}\\run.cmd\"",
                WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            CodexProcess.UseUtf8(psi);
            foreach (var name in psi.Environment.Keys.Where(k => SecretNames.Any(s => k.Contains(s, StringComparison.OrdinalIgnoreCase))).ToList()) psi.Environment.Remove(name);

            using var process = Process.Start(psi);
            if (process is null) return new(null, "", "The command could not be started.", 0);
            process.StandardInput.Close();
            var output = new StringBuilder();
            void Keep(string? line)
            {
                if (line is null) return;
                lock (output) { output.AppendLine(line); if (output.Length > 40_000) output.Remove(0, output.Length - 20_000); }   // the end is what tells
            }
            process.OutputDataReceived += (_, e) => Keep(e.Data);
            process.ErrorDataReceived += (_, e) => Keep(e.Data);
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                CodexProcess.KillTree(process);
                ct.ThrowIfCancellationRequested();
                lock (output) return new(null, output.ToString(), $"timed out after {timeout.TotalSeconds:0} s", watch.ElapsedMilliseconds);
            }
            process.WaitForExit();   // (the last lines of the redirected streams)
            lock (output) return new(process.ExitCode, output.ToString(), null, watch.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(null, "", "The command could not be started: " + ex.Message, watch.ElapsedMilliseconds);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (Exception) { }
            try { if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root); } catch (Exception) { }
        }
    }

    private static string Short(string text) { var one = text.ReplaceLineEndings(" ").Trim(); return one.Length <= 300 ? one : one[..300] + "…"; }
}
