using System.Diagnostics;
using System.Text;

// Runs an authorized verification command in Codex's own command sandbox (`codex sandbox`): the same restrictions as a workspace-write agent
// (SecurityConfig.Overrides: writes only inside the folder, network_access=false, no extra writable roots), with no model and no tokens.
//   - The network rule is not taken on trust: Codex's other Windows sandbox mode ("unelevated") only points tools at a dead proxy, and a direct connection
//     leaves the computer. So the SAME sandboxed run that is about to start the command first tries a direct connection, and the command is started only
//     when Windows itself refuses it (AccessDenied). Anything else - an answer, no answer, no PowerShell - refuses the command. The addresses tried are
//     documentation addresses (RFC 5737), which lead nowhere: nothing is sent to anyone.
//   - NOT blocked by Codex, and so not by this: services on this computer (loopback) and name lookups through Windows' own DNS service.
//   - The command is written into a script inside <workspace>\.aio-tmp\<run>\ (so no quoting can change it); TEMP and TMP point into that folder, because
//     the sandbox does not allow the system's temporary folder. The folder is removed afterwards and is never part of a checkpoint or a fingerprint.
//   - Environment variables whose names contain KEY, SECRET, TOKEN or PASSWORD are not passed on.
//   - A command that runs too long is stopped with everything it started.
// ProbeAsync confirms the confinement really holds here (network refused, a write inside works, a write outside is refused) before any command is run.
public sealed class CodexSandbox(string? overrides = null) : ICommandSandbox
{
    private const string TempFolder = ".aio-tmp";
    private const string Blocked = "AIO-NETWORK-BLOCKED", Open = "AIO-NETWORK-OPEN";
    private const int Confirmed = 42;                  // the check's exit code when every connection was refused

    // (no cmdlets: Windows PowerShell started from a PowerShell 7 environment may not find its modules)
    private const string NetworkCheck = """
        foreach ($target in @(@('192.0.2.1', 443), @('198.51.100.1', 80))) {
            $result = 'Connected'
            try {
                $socket = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetwork, [Net.Sockets.SocketType]::Stream, [Net.Sockets.ProtocolType]::Tcp)
                $attempt = $socket.BeginConnect([Net.IPAddress]::Parse($target[0]), $target[1], $null, $null)
                if (-not $attempt.AsyncWaitHandle.WaitOne(3000)) { $result = 'NoAnswer' } else { $socket.EndConnect($attempt) }
            }
            catch {
                $e = $_.Exception
                while ($e.InnerException) { $e = $e.InnerException }
                $result = if ($e -is [Net.Sockets.SocketException]) { [string]$e.SocketErrorCode } else { $e.GetType().Name }
            }
            if ($result -ne 'AccessDenied') { [Console]::WriteLine('AIO-NETWORK-OPEN ' + $target[0] + ':' + $target[1] + ' ' + $result); exit 1 }
        }
        [Console]::WriteLine('AIO-NETWORK-BLOCKED')
        exit 42
        """;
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
            if (inside.Exit != 0) return "Codex's command sandbox did not run: " + Short(inside.Output);
            var escaped = await RunAsync($"echo x> \"{target}\"", workspace, TimeSpan.FromSeconds(60), ct);
            if (escaped.Infra is not null) return escaped.Infra;
            return File.Exists(target) ? "writing outside the project folder was not blocked by Codex's sandbox." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "The sandbox could not be checked: " + ex.Message; }
        finally { try { Directory.Delete(outside, true); } catch (Exception) { } }
    }

    // The script of one run: the network check first (net.ps1 beside it), and the command only after it.
    public static string Script(string command) =>
        "@echo off\r\nchcp 65001 >nul\r\nset \"TEMP=%~dp0t\"\r\nset \"TMP=%~dp0t\"\r\n"
        + "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0net.ps1\"\r\n"
        + $"if not \"%ERRORLEVEL%\"==\"{Confirmed}\" exit /b 1\r\n"      // a code of its own: a script that fails to run may still end with 0
        + "call " + command + "\r\nexit /b %ERRORLEVEL%\r\n";

    public Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct) => RunAsync(command, workspace, timeout, (_, _) => { }, ct);

    public async Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, Action<string, bool> shown, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var run = Guid.NewGuid().ToString("N")[..10];
        var root = Path.Combine(workspace, TempFolder);
        var folder = Path.Combine(root, run);
        try
        {
            if (Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return new(null, "", $"{TempFolder} is a link: refused.", 0);
            Directory.CreateDirectory(Path.Combine(folder, "t"));
            File.WriteAllText(Path.Combine(folder, "net.ps1"), NetworkCheck, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(folder, "run.cmd"), Script(command), new UTF8Encoding(false));
            var psi = new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/d /s /c \"codex sandbox {overrides ?? SecurityConfig.Overrides(SandboxMode.WorkspaceWrite)} cmd.exe /d /c {TempFolder}\\{run}\\run.cmd\"",
                WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            CodexProcess.UseUtf8(psi);
            foreach (var name in psi.Environment.Keys.Where(k => SecretNames.Any(s => k.Contains(s, StringComparison.OrdinalIgnoreCase))).ToList()) psi.Environment.Remove(name);

            using var process = Process.Start(psi);
            if (process is null) return new(null, "", "The command could not be started.", 0);
            process.StandardInput.Close();
            var output = new StringBuilder();
            var blocked = false;          // the check's line, written before the command starts (kept apart: a long output loses its beginning)
            void Keep(string? line, bool error)
            {
                if (line is null) return;
                if (!blocked && line == Blocked) { blocked = true; return; }
                shown(line, error);
                lock (output) { output.AppendLine(line); if (output.Length > 40_000) output.Remove(0, output.Length - 20_000); }   // the end is what tells
            }
            process.OutputDataReceived += (_, e) => Keep(e.Data, false);
            process.ErrorDataReceived += (_, e) => Keep(e.Data, true);
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                CodexProcess.KillTree(process);
                ct.ThrowIfCancellationRequested();
                lock (output) return new(null, output.ToString(), $"timed out after {timeout.TotalSeconds:0} s", watch.ElapsedMilliseconds) { TimedOut = true };
            }
            process.WaitForExit();   // (the last lines of the redirected streams)
            lock (output)
                return blocked ? new(process.ExitCode, output.ToString(), null, watch.ElapsedMilliseconds)
                    : new(null, output.ToString(), WhyNot(output.ToString()), watch.ElapsedMilliseconds) { Refused = true };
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

    private static string WhyNot(string output)
    {
        var open = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(Open, StringComparison.Ordinal));
        if (open is not null)
            return $"outgoing connections are not blocked by Codex's sandbox here (a direct connection to {open[Open.Length..].Trim()}), so the command was not started. "
                 + "On Windows set sandbox = \"elevated\" under [windows] in Codex's config.toml and run Codex once to set it up.";
        return output.Contains("'codex' is not recognized", StringComparison.OrdinalIgnoreCase) ? "Codex was not found."
            : "the network restriction could not be checked in Codex's sandbox, so the command was not started: " + Short(output);
    }

    private static string Short(string text) { var one = text.ReplaceLineEndings(" ").Trim(); return one.Length <= 300 ? one : one[..300] + "…"; }
}
