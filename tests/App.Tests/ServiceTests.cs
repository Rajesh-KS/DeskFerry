using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskFerry.Core;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Lan;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;
using DeskFerry.Core.Tests;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using DeskFerry.Windows;
using Xunit;
using Xunit.Abstractions;

namespace DeskFerry.App.Tests;

/// <summary>
/// Installs the real service, connects to it, locks the PC and removes everything again. It runs only on
/// a machine of GitHub that is thrown away afterwards, when DESKFERRY_PROGRAM names the published program.
/// </summary>
[Collection("Screen")]
public class ServiceTests(ITestOutputHelper output)
{
    private const string Password = "blue house 47 river";

    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();

    /// <summary>A program of the user cannot open the desktop of the lock screen.</summary>
    private static bool IsSecureDesktop()
    {
        var desktop = Native.OpenInputDesktop(0, false, 1);
        if (desktop != 0)
            Native.CloseDesktop(desktop);
        return desktop == 0;
    }

    private static bool HasFirewallRule()
    {
        using var netsh = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh.exe", $"advfirewall firewall show rule \"name={LockedAccess.FirewallRule}\"") { CreateNoWindow = true })!;
        netsh.WaitForExit();
        return netsh.ExitCode == 0;
    }

    [Fact]
    public void The_service_shows_and_controls_the_lock_screen()
    {
        if (Environment.GetEnvironmentVariable("DESKFERRY_PROGRAM") is not { Length: > 0 } program)
        {
            output.WriteLine("Not run: DESKFERRY_PROGRAM is not set.");
            return;
        }

        try
        {
            UiThread.Run(() => RunAsync(program));
        }
        catch
        {
            var log = Path.Combine(LockedAccess.DataFolder, "service.log");
            output.WriteLine(File.Exists(log) ? File.ReadAllText(log) : "no service.log");
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("DeskFerry"))
                output.WriteLine($"DeskFerry runs in session {process.SessionId}");
            throw;
        }
        finally
        {
            LockedAccess.Remove();
        }

        Assert.Null(LockedAccess.InstalledId);
        Assert.False(Directory.Exists(LockedAccess.Folder));
        Assert.False(LockedAccess.CanCtrlAltDel);
        Assert.False(HasFirewallRule());
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("DeskFerry"));
    }

    private async Task RunAsync(string program)
    {
        using var folder = new TempFolder();
        await using var server = RelayServer.Start(new ServerOptions { DataFolder = folder.File("server"), Port = 0 });
        var code = $"127.0.0.1:{server.Port}#{server.Fingerprint}";
        Assert.False(LockedAccess.CanCtrlAltDel);
        var id = await LockedAccessSetup.InstallAsync(program, code, Password, allowCtrlAltDel: true);
        output.WriteLine($"Installed with ID {id}, this process is in session {System.Diagnostics.Process.GetCurrentProcess().SessionId}");
        Assert.Equal(id, LockedAccess.InstalledId);
        Assert.True(LockedAccess.CanCtrlAltDel);
        Assert.True(HasFirewallRule());
        if (LanFinder.HasBroadcast)
        {
            // Without any server: the service answers for its ID in the network of this machine.
            ServerAddress? near = null;
            for (var tries = 0; near is null && tries < 30; tries++)
                near = await new LanFinder().FindAsync(new DeviceId(uint.Parse(id.Replace(" ", ""))), TimeSpan.FromSeconds(1));
            output.WriteLine($"Found in the network: {near?.Host}:{near?.Port}");
            Assert.NotNull(near);
        }

        var rights = new DirectoryInfo(LockedAccess.DataFolder).GetAccessControl();
        Assert.True(rights.AreAccessRulesProtected);
        Assert.Equal(2, rights.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count);

        var dispatcher = Dispatcher.CurrentDispatcher;
        var model = new MainViewModel(DeviceKey.Create(), new AppSettings(folder.File("app")), new AppDevices("TEST-PC", folder.File("received"),
            () => new FakeScreen(), new JpegCodec(), new H264Codec(), new FakeInput(), new FakeClipboard(), new FakeSound(), a => new UdpNetwork(a), new FakeSecrets(), new FakeStartup()),
            a => dispatcher.InvokeAsync(a).Task);
        await model.StartAsync();
        model.ServerCode = code;
        await model.SaveServerAsync();
        await Until(() => model.IsOnline, "the server");
        model.PartnerId = id;
        for (var tries = 0; model.PartnerStatus != "Online" && tries < 60; tries++)
        {
            await Task.Delay(500);
            await model.CheckPartnerAsync();
        }

        Assert.Equal("Online", model.PartnerStatus);

        // The ordinary desktop
        model.UsesAccessPassword = true;
        await model.ConnectAsync();
        await Until(() => model.Stage == Stage.Verifying, "the question for the password: " + model.Notice);
        model.PasswordInput = Password;
        await model.EnterPasswordAsync();
        await Until(() => model.Remote is not null, "the session: " + model.PasswordError);
        var remote = model.Remote!;
        byte[] picture = [];
        var frames = 0;
        remote.FrameArrived += frame =>
        {
            if (picture.Length != frame.Width * frame.Height * 4)
                picture = new byte[frame.Width * frame.Height * 4];
            foreach (var (rect, pixels) in frame.Parts)
                for (var row = 0; row < rect.Height; row++)
                    pixels.AsSpan(row * rect.Width * 4, rect.Width * 4).CopyTo(picture.AsSpan(((rect.Y + row) * frame.Width + rect.X) * 4));
            frames++;
        };
        var window = new Window { WindowStyle = WindowStyle.None, Topmost = true, Left = 0, Top = 100, Width = 300, Height = 300, Background = new SolidColorBrush(Color.FromRgb(20, 200, 60)) };
        window.Show();
        await Until(() => picture.Length > 0 && IsGreen(picture), "the green window");
        Assert.Equal(Permissions.Screen | Permissions.Control | Permissions.CtrlAltDel, remote.Allowed);
        output.WriteLine($"Desktop: {Describe(picture)}, {remote.Status}");

        // Ctrl+Alt+Del shows the security screen, Escape closes it.
        remote.CtrlAltDelCommand.Execute(null);
        var hasScreen = await Happens(IsSecureDesktop);
        output.WriteLine($"Ctrl+Alt+Del: secure desktop {hasScreen}, {Describe(picture)}");
        if (hasScreen)
        {
            await Until(() => !IsGreen(picture), "the security screen");
            for (var tries = 0; IsSecureDesktop() && tries < 10; tries++)
            {
                await remote.Send(new Key(1, 0x1B, false, true));
                await remote.Send(new Key(1, 0x1B, false, false));
                await Task.Delay(1000);
                output.WriteLine($"Escape {tries + 1}: secure desktop {IsSecureDesktop()}, {Describe(picture)}, {remote.Status}");
            }

            Assert.False(IsSecureDesktop(), "Escape did not arrive");
            await Until(() => IsGreen(picture), "the green window again");
        }

        // The lock screen
        Assert.True(LockWorkStation());
        var isLocked = await Happens(IsSecureDesktop);
        output.WriteLine($"Locked: {isLocked}");
        Assert.True(isLocked && hasScreen, "this machine did not show the secure desktop");
        await Until(() => !IsGreen(picture), "the lock screen");
        await Task.Delay(3000);
        Assert.Equal("", remote.Hint);
        var (before, count) = (picture.ToArray(), frames);
        output.WriteLine($"Lock screen: {Describe(before)}");
        Assert.True(before.Distinct().Count() > 5, "the lock screen is empty");
        await remote.Send(new Key(0x39, 0x20, false, true)); // any key shows the field for the password
        await remote.Send(new Key(0x39, 0x20, false, false));
        var reacts = await Happens(() => frames > count && !picture.AsSpan().SequenceEqual(before));
        output.WriteLine($"After a key: changed {reacts}, {Describe(picture)}");
        if (!reacts)
        {
            // Servers want Ctrl+Alt+Del before they show the field.
            remote.CtrlAltDelCommand.Execute(null);
            reacts = await Happens(() => frames > count && !picture.AsSpan().SequenceEqual(before));
            output.WriteLine($"After Ctrl+Alt+Del: changed {reacts}, {Describe(picture)}");
        }

        Assert.True(reacts, "the lock screen does not react");
        window.Close();
        await model.DisconnectAsync();
        await model.DisposeAsync();
    }

    private static bool IsGreen(byte[] picture)
    {
        // Row 200, column 100. The width is not known here, so look for a long green run anywhere.
        var run = 0;
        for (var i = 0; i < picture.Length && run < 200; i += 4)
            run = Math.Abs(picture[i] - 60) < 12 && Math.Abs(picture[i + 1] - 200) < 12 && Math.Abs(picture[i + 2] - 20) < 12 ? run + 1 : 0;
        return run >= 200;
    }

    private static string Describe(byte[] picture)
    {
        long blue = 0, green = 0, red = 0;
        var colours = new HashSet<int>();
        for (var i = 0; i < picture.Length; i += 4)
        {
            (blue, green, red) = (blue + picture[i], green + picture[i + 1], red + picture[i + 2]);
            colours.Add(picture[i] >> 3 | picture[i + 1] >> 3 << 5 | picture[i + 2] >> 3 << 10);
        }

        var pixels = Math.Max(1, picture.Length / 4);
        return $"{pixels} pixels, average {red / pixels},{green / pixels},{blue / pixels}, {colours.Count} colours";
    }

    private static async Task<bool> Happens(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++, await Task.Delay(100))
            if (condition())
                return true;
        return false;
    }

    private static Task Until(Func<bool> condition, string what) => Wait.Until(() => Task.FromResult(condition()), what);
}
