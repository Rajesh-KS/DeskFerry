using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Lan;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>
/// The part that the service starts as the system: a host without a main window, reachable also on the
/// lock screen. It gives only the screen, mouse and keyboard. Files would go around the sign-in of Windows.
/// </summary>
internal sealed class LockedHost
{
    private readonly MainViewModel _model;
    private readonly LockScreenSign _lockSign;
    private HostSign? _sign;

    private LockedHost(MainViewModel model)
    {
        _model = model;
        _lockSign = new LockScreenSign(() => Application.Current.Dispatcher.InvokeAsync(() => model.DisconnectCommand.Execute(null)));
        model.PropertyChanged += Follow;
    }

    public static async Task RunAsync(Dispatcher dispatcher)
    {
        var settings = new AppSettings(LockedAccess.DataFolder);
        var key = KeyStore.LoadOrCreate(LockedAccess.DataFolder, DataProtectionScope.LocalMachine);
        var limit = Permissions.Screen | Permissions.Control | (LockedAccess.CanCtrlAltDel ? Permissions.CtrlAltDel : 0);
        var devices = new AppDevices(Environment.MachineName, Path.Combine(LockedAccess.DataFolder, "received"),
            () => new WindowsScreen(followsDesktop: true), new JpegCodec(), new H264Codec(), new WindowsInput(followsDesktop: true),
            new Nothing(), new Nothing(), server => new UdpNetwork(server), new SecretStore(DataProtectionScope.LocalMachine), new Nothing())
        {
            NeedsAccessPassword = true,
            Network = new LanFinder(),
            Limit = limit,
        };
        var model = new MainViewModel(key, settings, devices, action => dispatcher.InvokeAsync(action).Task);
        _ = new LockedHost(model);
        await model.StartAsync();
    }

    /// <summary>Whoever is connected is always shown, on the lock screen too.</summary>
    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.Stage) or nameof(MainViewModel.HostText)))
            return;
        var isHosting = _model.Stage == Stage.InSession;
        _lockSign.Show(isHosting ? _model.HostText : null);
        if (isHosting && _sign is null)
        {
            _sign = new HostSign(_model);
            _sign.Show();
        }
        else if (!isHosting && _sign is { } sign)
        {
            _sign = null;
            sign.Close();
        }
    }

    /// <summary>What this host does not have.</summary>
    private sealed class Nothing : IClipboard, ISoundDevices, IStartup, IDisposable
    {
        public event Action<string>? Copied { add { } remove { } }
        public void Set(string text) { }
        public IDisposable OpenMicrophone(Action<short[]> heard, Action<string> problem) => this;
        public IDisposable OpenSystemSound(Action<short[]> heard, Action<string> problem) => this;
        public IDisposable OpenSpeaker(int channels, SoundFiller fill, Action<string> problem) => this;
        public bool IsOn { get => false; set { } }
        public void Dispose() { }
    }
}

/// <summary>
/// The sign on the desktop of the lock screen and the security prompts. It has a thread of its own,
/// because all windows of a thread are on the same desktop.
/// </summary>
internal sealed class LockScreenSign
{
    private readonly Action _disconnect;
    private Dispatcher? _dispatcher;
    private Window? _window;
    private TextBlock? _text;

    public LockScreenSign(Action disconnect)
    {
        _disconnect = disconnect;
        var thread = new Thread(Run) { IsBackground = true, Name = "Lock screen sign" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <param name="text">Null hides it.</param>
    public void Show(string? text) => _dispatcher?.InvokeAsync(() =>
    {
        if (text is not null)
            _text!.Text = text;
        if (text is null)
            _window!.Hide();
        else
            _window!.Show();
    });

    private void Run()
    {
        if (!DesktopOfThisThread.Enter("Winlogon"))
            return; // the normal sign is still there
        _text = new TextBlock { Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var button = new Button { Content = "Disconnect", Padding = new Thickness(12, 5, 12, 5) };
        button.Click += (_, _) => _disconnect();
        _window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x11, 0x20)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)), BorderThickness = new Thickness(2), Top = 12,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 8, 8), Children = { _text, button } },
        };
        NeverInFront.Make(_window);
        _window.SizeChanged += (_, _) => _window.Left = (SystemParameters.PrimaryScreenWidth - _window.ActualWidth) / 2;
        _dispatcher = Dispatcher.CurrentDispatcher;
        Dispatcher.Run();
    }
}
