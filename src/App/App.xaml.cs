using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Security;
using DeskFerry.Windows;

namespace DeskFerry.App;

public partial class App : Application
{
    private Mutex? _onlyOne;
    private EventWaitHandle? _showAgain;
    private TrayIcon? _tray;

    internal Job Job { get; init; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // it can go on without a window
        if (Job == Job.LockedHost)
        {
            await LockedHost.RunAsync(Dispatcher);
            return;
        }

        // The folder of this PC, not the roaming one: the key must not travel to other PCs.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskFerry");
        if (Job == Job.Setup)
        {
            var setup = new SetupWindow(e.Args.SkipWhile(a => a != Program.SetupArgument).Skip(1).FirstOrDefault());
            setup.Closed += (_, _) => Shutdown();
            setup.Show();
            return;
        }

        _onlyOne = new Mutex(initiallyOwned: true, @"Local\DeskFerry", out var first);
        _showAgain = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeskFerry.Show");
        if (!first)
        {
            _showAgain.Set(); // the open one comes to the front
            Shutdown();
            return;
        }

        DeviceKey key;
        AppSettings settings;
        try
        {
            key = KeyStore.LoadOrCreate(folder);
            settings = new AppSettings(folder);
        }
        catch (CryptographicException)
        {
            Fail($"The key of this PC cannot be read. Nothing was changed.\n\nTo get a new ID, rename this file and start DeskFerry again:\n{KeyStore.FileIn(folder)}");
            return;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Fail($"DeskFerry cannot use its folder.\n\n{problem.Message}");
            return;
        }

        var devices = new AppDevices(Environment.MachineName,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DeskFerry"),
            () => new WindowsScreen(), new JpegCodec(), new H264Codec(), new WindowsInput(), new WindowsClipboard(), new WindowsSound(),
            server => new UdpNetwork(server), new SecretStore(), new Startup());
        var model = new MainViewModel(key, settings, devices, action => Dispatcher.InvokeAsync(action).Task);
        var window = new MainWindow(model);
        window.Closed += (_, _) => Shutdown();
        ThreadPool.RegisterWaitForSingleObject(_showAgain, (_, _) => Dispatcher.InvokeAsync(window.ShowAgain), null, Timeout.Infinite, executeOnlyOnce: false);
        ShowTrayIcon(window);
        if (!e.Args.Contains(WindowsStartup.InBackground))
            window.Show();
        await model.StartAsync();
        if (model.IsEditingServer)
            window.ShowAgain(); // it needs its user: there is no server, or the one in this app did not start
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void ShowTrayIcon(MainWindow window)
    {
        var tray = _tray = new TrayIcon("DeskFerry");
        tray.Clicked += window.ShowAgain;
        tray.MenuWanted += () =>
        {
            var open = new MenuItem { Header = "Open DeskFerry", FontWeight = FontWeights.SemiBold };
            open.Click += (_, _) => window.ShowAgain();
            var quit = new MenuItem { Header = "Quit" };
            quit.Click += (_, _) =>
            {
                window.IsQuitting = true;
                window.Close();
            };
            tray.ComeToFront();
            new ContextMenu { Items = { open, quit }, Placement = PlacementMode.MousePoint, IsOpen = true }.Focus();
        };
    }

    private void Fail(string message)
    {
        MessageBox.Show(message, "DeskFerry", MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown(1);
    }
}
