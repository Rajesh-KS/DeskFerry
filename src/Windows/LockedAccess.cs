using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace DeskFerry.Windows;

/// <summary>
/// The Windows service that makes this PC reachable while it is locked or nobody is signed in: where
/// its files are, and how it is installed and removed. Everything here needs an administrator.
/// </summary>
public static class LockedAccess
{
    public const string ServiceName = "DeskFerry";
    public const string FirewallRule = "DeskFerry (locked PC)";
    public const string ServiceArgument = "--service", HostArgument = "--locked-host";
    internal const string CtrlAltDelEvent = @"Global\DeskFerry.CtrlAltDel";
    private const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", PolicyValue = "SoftwareSASGeneration";

    /// <summary>Only administrators can change files here. So nobody else can change what runs as the system.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeskFerry");

    public static string Program => Path.Combine(Folder, "DeskFerry.exe");

    /// <summary>The key and the access password. Users cannot even read it.</summary>
    public static string DataFolder => Path.Combine(Folder, "data");

    /// <summary>For the settings page: the ID for this access. Everyone may read it.</summary>
    private static string IdFile => Path.Combine(Folder, "id.txt");

    /// <summary>Without this, the parts of the program would be unpacked into a folder that all users can write to.</summary>
    internal static string RuntimeFolder => Path.Combine(Folder, "runtime");

    public static bool IsAdministrator => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>The ID of this access, or null if it is not installed.</summary>
    public static string? InstalledId
    {
        get
        {
            try
            {
                return File.Exists(IdFile) ? File.ReadAllText(IdFile) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Another version of the program is installed than the one that runs now.</summary>
    public static bool IsOutdated =>
        InstalledId is not null && File.Exists(Program) && Environment.ProcessPath is { } mine
        && FileVersionInfo.GetVersionInfo(Program).ProductVersion != FileVersionInfo.GetVersionInfo(mine).ProductVersion;

    /// <summary>Copies the program and makes the folder for the secrets. A running service is stopped first.</summary>
    public static void CopyProgram(string from)
    {
        Stop();
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(RuntimeFolder);
        if (!string.Equals(Path.GetFullPath(from), Program, StringComparison.OrdinalIgnoreCase))
            File.Copy(from, Program, overwrite: true);

        var access = new DirectorySecurity();
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            access.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(DataFolder))
            new DirectoryInfo(DataFolder).SetAccessControl(access);
        else
            access.CreateDirectory(DataFolder);
    }

    public static void CreateAndStart(string id)
    {
        File.WriteAllText(IdFile, id);
        using var manager = Handle(OpenSCManager(null, null, ManagerAccess));
        var line = $"\"{Program}\" {ServiceArgument}";
        var raw = OpenService(manager.Value, ServiceName, AllAccess);
        if (raw == 0)
            raw = CreateService(manager.Value, ServiceName, "DeskFerry (locked PC)", AllAccess, OwnProcess, StartWithWindows, LogErrors, line, null, 0, null, null, null);
        using var service = Handle(raw);
        var description = new SERVICE_DESCRIPTION { Text = "Lets the owner of this PC connect with DeskFerry while it is locked. Needs the access password." };
        ChangeServiceConfig2(service.Value, 1, ref description);
        using (var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}", writable: true))
            key?.SetValue("Environment", new[] { $"DOTNET_BUNDLE_EXTRACT_BASE_DIR={RuntimeFolder}" }, RegistryValueKind.MultiString);
        AllowInFirewall(true);
        if (!StartService(service.Value, 0, 0) && Marshal.GetLastWin32Error() != AlreadyRunning)
            throw new Win32Exception();
    }

    /// <summary>Removes the service, its files and its change of the policy.</summary>
    public static void Remove()
    {
        Stop();
        var manager = OpenSCManager(null, null, ManagerAccess);
        if (manager != 0)
        {
            var service = OpenService(manager, ServiceName, AllAccess);
            if (service != 0)
            {
                DeleteService(service);
                CloseServiceHandle(service);
            }

            CloseServiceHandle(manager);
        }

        AllowCtrlAltDel(false);
        AllowInFirewall(false);
        for (var tries = 0; Directory.Exists(Folder); tries++)
        {
            try
            {
                Directory.Delete(Folder, recursive: true); // only our own files are here
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 20)
            {
                Thread.Sleep(250); // the program is just ending
            }
        }
    }

    /// <summary>
    /// Windows asks its user about the firewall for normal programs, but a service gets no question. PCs in the
    /// same private network can then find this one. In public networks they still cannot.
    /// </summary>
    private static void AllowInFirewall(bool allow)
    {
        Netsh("delete", "rule", $"name={FirewallRule}");
        if (allow)
            Netsh("add", "rule", $"name={FirewallRule}", "dir=in", "action=allow", $"program={Program}", "profile=private,domain", "enable=yes");

        static void Netsh(params string[] command)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe")) { CreateNoWindow = true, UseShellExecute = false };
            foreach (var word in (string[])["advfirewall", "firewall", .. command])
                start.ArgumentList.Add(word);
            using var netsh = Process.Start(start);
            netsh?.WaitForExit(TimeSpan.FromSeconds(20)); // without the rule only the way inside the network is missing
        }
    }

    /// <summary>
    /// Windows lets no program press Ctrl+Alt+Del, unless this policy allows it for services. The value
    /// from before is kept and comes back.
    /// </summary>
    public static void AllowCtrlAltDel(bool allow)
    {
        const string before = "CtrlAltDelPolicyBefore";
        using var own = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\DeskFerry");
        using var policy = Registry.LocalMachine.CreateSubKey(PolicyKey);
        if (allow)
        {
            var now = policy.GetValue(PolicyValue) as int?;
            if (now is 1 or 3)
                return; // allowed already, not by us
            own.SetValue(before, now ?? -1, RegistryValueKind.DWord);
            policy.SetValue(PolicyValue, 1, RegistryValueKind.DWord);
        }
        else if (own.GetValue(before) is int old)
        {
            if (old == -1)
                policy.DeleteValue(PolicyValue, throwOnMissingValue: false);
            else
                policy.SetValue(PolicyValue, old, RegistryValueKind.DWord);
            own.DeleteValue(before);
        }
    }

    public static bool CanCtrlAltDel
    {
        get
        {
            using var policy = Registry.LocalMachine.OpenSubKey(PolicyKey);
            return policy?.GetValue(PolicyValue) is 1 or 3;
        }
    }

    private static void Stop()
    {
        var manager = OpenSCManager(null, null, ManagerAccess);
        if (manager == 0)
            throw new Win32Exception();
        var service = OpenService(manager, ServiceName, AllAccess);
        if (service != 0)
        {
            ControlService(service, 1, out _);
            for (var i = 0; i < 60 && QueryServiceStatus(service, out var status) && status.State != Stopped; i++)
                Thread.Sleep(250);
            CloseServiceHandle(service);
        }

        CloseServiceHandle(manager);
    }

    private const int ManagerAccess = 0xF003F, AllAccess = 0xF01FF, OwnProcess = 0x10, StartWithWindows = 2, LogErrors = 1, Stopped = 1, AlreadyRunning = 1056;

    private sealed class ServiceHandle(nint value) : IDisposable
    {
        public nint Value => value;
        public void Dispose() => CloseServiceHandle(value);
    }

    private static ServiceHandle Handle(nint value) => value != 0 ? new ServiceHandle(value) : throw new Win32Exception();

    [StructLayout(LayoutKind.Sequential)]
    internal struct SERVICE_STATUS { public int Type, State, Accepts, ExitCode, SpecificExitCode, CheckPoint, WaitHint; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_DESCRIPTION { [MarshalAs(UnmanagedType.LPWStr)] public string Text; }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManager(string? machine, string? database, int access);
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenService(nint manager, string name, int access);
    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateService(nint manager, string name, string display, int access, int type, int start, int errors, string program, string? group, nint tag, string? dependencies, string? account, string? password);
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfig2(nint service, int level, ref SERVICE_DESCRIPTION info);
    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)] private static extern bool StartService(nint service, int count, nint arguments);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ControlService(nint service, int control, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(nint service, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DeleteService(nint service);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(nint handle);
}
