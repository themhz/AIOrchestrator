using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Every process this app starts lives no longer than the app (M2 of the v1.0 security audit). At start the app puts ITSELF into a Windows Job Object
// with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: every process it starts from then on (codex exec and app-server through cmd.exe, Git, MCP servers it
// queries, the agents' own commands and whatever they start) belongs to that job automatically, from its first instruction - there is no moment
// in which a child could escape. Only the app holds the job's handle (it is not inheritable), so when the app ends in any way - closed, crashed or
// killed - Windows closes the handle and ends every process of the job. Stop still ends one agent's process tree at once (CodexProcess.KillTree).
// The one process that must outlive the app, the browser opened with the sign-in link, is started outside the job (CREATE_BREAKAWAY_FROM_JOB).
// If the job cannot be set up, the app does not start (Program.cs).
public static class ProcessJob
{
    private static SafeFileHandle? job;   // kept for the whole life of the process: never closed by the app itself

    public static bool Active => job is not null;

    // Puts this process into a new kill-on-close job. Returns why that failed, or null.
    public static string? Enter()
    {
        if (job is not null) return null;
        if (!OperatingSystem.IsWindows()) return "AI Orchestrator runs on Windows only (it relies on a Windows Job Object to end every process it starts).";
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle.IsInvalid) return Failed("create a Job Object");
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_BREAKAWAY_OK;
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        { var why = Failed("configure the Job Object"); handle.Dispose(); return why; }
        if (!AssignProcessToJobObject(handle, Process.GetCurrentProcess().Handle))
        { var why = Failed("put itself into its Job Object"); handle.Dispose(); return why; }
        job = handle;
        return null;
    }

    private static string Failed(string what) =>
        $"AI Orchestrator could not {what} ({new Win32Exception(Marshal.GetLastPInvokeError()).Message}). Without it, the processes it starts could outlive it, so it does not start.";

    // Is <process> in this app's job (and so ended with the app)?
    public static bool Contains(Process process) => job is not null && IsProcessInJob(process.Handle, job, out var inJob) && inJob;

    // Opens <url> in the default browser OUTSIDE the job, so that the browser does not close when the app stops. Falls back to an ordinary start
    // (inside the job) if the system does not allow breaking away; returns false if nothing could be started.
    public static bool OpenOutsideJob(string url)
    {
        var rundll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "rundll32.exe");
        var commandLine = $"\"{rundll}\" url.dll,FileProtocolHandler {url}".ToCharArray().Append('\0').ToArray();
        var startup = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        if (CreateProcessW(rundll, commandLine, IntPtr.Zero, IntPtr.Zero, false, CREATE_BREAKAWAY_FROM_JOB | CREATE_NO_WINDOW, IntPtr.Zero, null, ref startup, out var pi))
        {
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            return true;
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); return true; } catch (Exception) { return false; }
    }

    // ---- Win32 -------------------------------------------------------------------------------------------------------------------------

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_BREAKAWAY_OK = 0x00000800;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    private const uint CREATE_NO_WINDOW = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
                                              uint flags, IntPtr environment, string? currentDirectory, ref STARTUPINFOW startup, out PROCESS_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
