using System.IO;
using System.Security.Cryptography;
using System.Windows;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Security;
using DeskFerry.Windows;

namespace DeskFerry.App;

public partial class App : Application
{
    private Mutex? _onlyOne;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _onlyOne = new Mutex(initiallyOwned: true, @"Local\DeskFerry", out var first);
        if (!first)
        {
            Fail("DeskFerry is already open.");
            return;
        }

        // The folder of this PC, not the roaming one: the key must not travel to other PCs.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskFerry");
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
            server => new UdpNetwork(server));
        var model = new MainViewModel(key, settings, devices, action => Dispatcher.InvokeAsync(action).Task);
        new MainWindow(model).Show();
        await model.StartAsync();
    }

    private void Fail(string message)
    {
        MessageBox.Show(message, "DeskFerry", MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown(1);
    }
}
