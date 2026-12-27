using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using static DeskFerry.Windows.LockedAccess;

namespace DeskFerry.Windows;

/// <summary>
/// The service itself. It has no window and no network: it only keeps the host program running in the
/// session that is at the screen of this PC, and presses Ctrl+Alt+Del when that program asks for it.
/// </summary>
public static class LockedAccessService
{
    private const int Running = 4, StopPending = 3, Stopped = 1;
    private const int AcceptStop = 1, AcceptShutdown = 4, AcceptSessionChange = 0x80;
    private const int ControlStop = 1, ControlInterrogate = 4, ControlShutdown = 5, ControlSessionChange = 14;

    private static readonly ManualResetEvent Stopping = new(false);
    private static readonly AutoResetEvent SessionChanged = new(false);

    // Kept here, or they could be collected while Windows still calls them.
    private static readonly ServiceMain Main = RunService;
    private static readonly ServiceHandler Handler = Handle;
    private static nint _status;

    /// <summary>Called by Windows with <see cref="ServiceArgument"/>. Returns when the service has ended.</summary>
    public static int Run()
    {
        SERVICE_TABLE_ENTRY[] table = [new() { Name = ServiceName, Main = Marshal.GetFunctionPointerForDelegate(Main) }, new()];
        return StartServiceCtrlDispatcher(table) ? 0 : Marshal.GetLastWin32Error();
    }

    private static void RunService(int count, nint arguments)
    {
        _status = RegisterServiceCtrlHandlerEx(ServiceName, Handler, 0);
        Tell(Running, AcceptStop | AcceptShutdown | AcceptSessionChange);
        try
        {
            KeepHostRunning();
            Tell(Stopped, 0);
        }
        catch (Exception e)
        {
            File.AppendAllText(Path.Combine(DataFolder, "service.log"), $"{DateTime.Now:u} {e}\n");
            Tell(Stopped, 0, exitCode: 1);
        }
    }

    private static int Handle(int control, int type, nint data, nint context)
    {
        switch (control)
        {
            case ControlStop or ControlShutdown:
                Tell(StopPending, 0);
                Stopping.Set();
                return 0;
            case ControlSessionChange:
                SessionChanged.Set();
                return 0;
            case ControlInterrogate:
                return 0;
            default:
                return 120; // not implemented
        }
    }

    private static void Tell(int state, int accepts, int exitCode = 0)
    {
        var status = new SERVICE_STATUS { Type = 0x10, State = state, Accepts = accepts, ExitCode = exitCode, WaitHint = state == StopPending ? 5000 : 0 };
        SetServiceStatus(_status, ref status);
    }

    private static void KeepHostRunning()
    {
        // Only the system may ask for Ctrl+Alt+Del.
        var onlySystem = new EventWaitHandleSecurity();
        onlySystem.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        using var ctrlAltDel = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, CtrlAltDelEvent, out _, onlySystem);

        using var job = new Job();
        Process? host = null;
        var hostSession = -1;
        var pause = TimeSpan.FromSeconds(1);
        var startedAt = 0L;
        while (true)
        {
            var session = WTSGetActiveConsoleSessionId();
            if (host is not null && (host.HasExited || session != hostSession))
            {
                if (!host.HasExited)
                    host.Kill();
                // A host that ends at once again and again must not keep the processor busy.
                pause = Stopwatch.GetElapsedTime(startedAt) > TimeSpan.FromMinutes(1) || session != hostSession ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Min(pause.TotalSeconds * 2, 60));
                host.Dispose();
                host = null;
            }

            if (host is null && session != -1)
            {
                try
                {
                    host = StartHost(session, job);
                    (hostSession, startedAt) = (session, Stopwatch.GetTimestamp());
                }
                catch (Win32Exception)
                {
                    // The session is just being made or closed. Try again.
                }
            }

            switch (WaitHandle.WaitAny([Stopping, ctrlAltDel, SessionChanged], pause))
            {
                case 0:
                    if (host is { HasExited: false })
                        host.Kill();
                    return;
                case 1:
                    SendSAS(asUser: false);
                    break;
            }
        }
    }

    /// <summary>The same program as the system, but in the session of the user, because only there is a screen.</summary>
    private static Process StartHost(int session, Job job)
    {
        const int maximumAllowed = 0x02000000, impersonation = 2, primary = 1, sessionId = 12;
        const int newConsole = 0x10, unicodeEnvironment = 0x400, suspended = 4;
        Check(OpenProcessToken(Process.GetCurrentProcess().Handle, maximumAllowed, out var mine));
        nint token = 0, environment = 0;
        try
        {
            Check(DuplicateTokenEx(mine, maximumAllowed, 0, impersonation, primary, out token));
            Check(SetTokenInformation(token, sessionId, ref session, sizeof(int)));
            Check(CreateEnvironmentBlock(out environment, token, inherit: true)); // with the folder for unpacking
            var start = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            var line = new System.Text.StringBuilder($"\"{Program}\" {HostArgument}");
            Check(CreateProcessAsUser(token, Program, line, 0, 0, false, newConsole | unicodeEnvironment | suspended, environment, Folder, ref start, out var made));
            job.Add(made.hProcess);
            _ = ResumeThread(made.hThread);
            CloseHandle(made.hThread);
            var process = Process.GetProcessById(made.dwProcessId);
            CloseHandle(made.hProcess);
            return process;
        }
        finally
        {
            if (environment != 0)
                DestroyEnvironmentBlock(environment);
            if (token != 0)
                CloseHandle(token);
            CloseHandle(mine);
        }
    }

    private static void Check(bool ok)
    {
        if (!ok)
            throw new Win32Exception();
    }

    /// <summary>Windows ends everything in it when the service ends, however that happens.</summary>
    private sealed class Job : IDisposable
    {
        private readonly nint _job = CreateJobObject(0, null);

        public Job()
        {
            var limits = new JOB_LIMITS { LimitFlags = 0x2000 }; // kill on close
            Check(SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf<JOB_LIMITS>()));
        }

        public void Add(nint process) => Check(AssignProcessToJobObject(_job, process));
        public void Dispose() => CloseHandle(_job);
    }

    private delegate void ServiceMain(int count, nint arguments);
    private delegate int ServiceHandler(int control, int type, nint data, nint context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY { [MarshalAs(UnmanagedType.LPWStr)] public string? Name; public nint Main; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public nint hProcess, hThread; public int dwProcessId, dwThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOB_LIMITS
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public int LimitFlags;
        public nint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public int ActiveProcessLimit;
        public nint Affinity;
        public int PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool StartServiceCtrlDispatcher([In] SERVICE_TABLE_ENTRY[] table);
    [DllImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RegisterServiceCtrlHandlerEx(string name, ServiceHandler handler, nint context);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetServiceStatus(nint service, ref SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, int access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(nint token, int access, nint attributes, int level, int type, out nint copy);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(nint token, int kind, ref int value, int size);
    [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUser(nint token, string program, System.Text.StringBuilder line, nint processAttributes, nint threadAttributes, bool inherit, int flags, nint environment, string folder, ref STARTUPINFO start, out PROCESS_INFORMATION made);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out nint environment, nint token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(nint environment);
    [DllImport("kernel32.dll")] private static extern int WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern int ResumeThread(nint thread);
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref JOB_LIMITS limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("sas.dll")] private static extern void SendSAS(bool asUser);
}
