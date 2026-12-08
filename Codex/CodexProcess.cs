using System.Diagnostics;
using System.Text;

// Every text that travels to or from a Codex process (prompts on stdin, JSON events on stdout, messages on stderr) is UTF-8 WITHOUT a
// byte-order mark. Without this, .NET uses the machine's console/ANSI code page for redirected streams: Greek letters, the euro sign,
// smart quotes and emoji turn into invalid bytes or '?' and Codex refuses the prompt ("input is not valid UTF-8").
public static class CodexProcess
{
    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    // Stops a process WE started and everything it started (cmd.exe -> codex -> node -> its children). Only this tree: processes are never
    // looked up by name, so other Codex sessions or unrelated processes are not touched.
    public static void KillTree(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }

    public static void UseUtf8(ProcessStartInfo psi)
    {
        psi.StandardInputEncoding = Utf8;   // no BOM is written in front of the prompt
        psi.StandardOutputEncoding = Utf8;
        psi.StandardErrorEncoding = Utf8;
    }
}
