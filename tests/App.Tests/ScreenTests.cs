using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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

namespace DeskFerry.App.Tests;

/// <summary>
/// Opens the real window, goes through every state against a real server, and saves a picture of
/// each. CI keeps the pictures, so that people can look at them.
/// </summary>
[Collection("Screen")]
public class ScreenTests
{
    private static readonly string Pictures =
        Environment.GetEnvironmentVariable("DESKFERRY_PICTURES") ?? Path.Combine(AppContext.BaseDirectory, "pictures");

    [Fact]
    public void Every_state_of_the_window_shows_the_right_things() => UiThread.Run(async () =>
    {
        var bindingErrors = new StringWriter();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new TextWriterTraceListener(bindingErrors));

        using var folder = new TempFolder();
        await using var server = RelayServer.Start(new ServerOptions { DataFolder = folder.File("server"), Port = 0 });
        await using var mine = Open(folder.File("a"), 0);
        await using var other = Open(folder.File("b"), 1);

        await mine.Model.StartAsync();
        await mine.Until(m => m.LinkText == "This network only");
        await mine.Expect("1-first-start", ["Ready to connect", mine.Model.MyId, "PCs in the same network can connect. For other networks, set an internet server in the settings.", "Connect"], ["Try again", "Internet server, for PCs in different networks"]);
        mine.Click("Copy ID");
        await mine.Until(_ => Clipboard.GetText() == mine.Model.MyId);

        // Nobody's server is in the program. The settings show how to get one.
        mine.Model.Page = Page.Settings;
        await mine.Expect("1b-no-server", ["None", "Set up"], ["Copy code for a friend", "Open the Cloudflare page"]);
        await mine.Model.EditServer();
        await mine.Expect("1c-own-server", ["You have a code from a friend", "Your own server, free", "Open the Cloudflare page", "Read all steps", "Set up my server", "Save"], ["Copy code for a friend", "Use no internet server"]);
        await mine.Model.EditServer();
        mine.Model.Page = Page.Home;

        foreach (var app in new[] { mine, other })
        {
            app.Model.ServerCode = $"127.0.0.1:{server.Port}#{server.Fingerprint}";
            await app.Model.SaveServerAsync();
            await app.Until(m => m.IsOnline);
        }

        mine.Model.PartnerId = other.Model.MyId;
        await mine.Until(m => m.PartnerStatus == "Online");
        await mine.Expect("2-ready",
            ["Ready to connect", mine.Model.MyId, mine.Model.Password, "Online", "Connect", "This PC can connect with any PC that is online.", "Copy ID + password"],
            ["PCs in the same network can connect. For other networks, set an internet server in the settings.", "Accept", "Disconnect", "Cancel", "Enter password", "End-to-end encrypted"]);

        await mine.Model.ConnectAsync();
        await other.Until(m => m.Stage == Stage.Asked);
        await mine.Expect("3-calling", [$"Waiting for {other.Model.MyId}…  Cancel"], ["Connect"]);
        await other.Expect("4-asked", ["Connection request", mine.Model.MyId, "TEST-PC", "First time", "Mouse + keyboard", "Clipboard", "Files (asks each time)", "Look into folders", "Chat", "Talk (your mic starts off)", "Sound of this PC", "Accept", "Decline"], [],
            other.Window.Request);

        await other.Model.AcceptAsync();
        await mine.Until(m => m.Stage == Stage.Verifying);
        await other.Until(m => m.Stage == Stage.Verifying);
        await other.Expect("5-tell-password", ["Tell them this password", other.Model.Password, "Cancel"],
            ["Enter password", "Disconnect", "Send", "End-to-end encrypted"]);
        mine.Model.PasswordInput = "WRXN GPWD";
        await mine.Model.EnterPasswordAsync();
        await mine.Until(m => m.PasswordError != "");
        await mine.Expect("6-enter-password", ["Enter password", "Password", "Wrong password. 4 tries left.", "Cancel"],
            ["Tell them this password", "Disconnect", "Send", "End-to-end encrypted"]);

        mine.Model.PasswordInput = other.Model.Password;
        await mine.Model.EnterPasswordAsync();
        await mine.Until(m => m.Stage == Stage.InSession);
        await other.Until(m => m.Stage == Stage.InSession);

        // The controller sees the real screen of this machine.
        await mine.Until(_ => mine.Window.RemoteScreen.Shown is not null);
        await mine.Until(m => m.Remote?.CanControl == true);
        var shown = mine.Window.RemoteScreen.Shown!;
        using (var screen = new WindowsScreen())
            Assert.Equal((screen.Monitors()[0].Width, screen.Monitors()[0].Height), (shown.PixelWidth, shown.PixelHeight));
        var pixels = new byte[shown.PixelWidth * shown.PixelHeight * 4];
        shown.CopyPixels(pixels, shown.PixelWidth * 4, 0);
        Assert.True(pixels.Distinct().Count() > 20, "the picture is empty");
        await mine.Expect("7-remote-screen", ["End-to-end encrypted", "Mic", other.Model.MyId, "Real size", "Auto", "Full screen", "Disconnect"],
            ["Ready to connect", "This PC", "Copy ID"]);

        // Something that moves arrives as video, and as a sharp image when it stops.
        var film = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false, Left = 20, Top = 20, Width = 520, Height = 420 };
        var colour = new SolidColorBrush(Colors.Red);
        film.Background = colour;
        film.Show();
        colour.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Red, Colors.Blue, TimeSpan.FromSeconds(1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        await mine.Until(m => m.Remote!.Status.Contains("FPS video"));
        colour.BeginAnimation(SolidColorBrush.ColorProperty, null);
        colour.Color = Color.FromRgb(30, 200, 60);
        var inFilm = film.PointToScreen(new Point(250, 200));
        await mine.Until(m => !m.Remote!.Status.Contains("video"));
        await mine.Until(_ =>
        {
            var pixel = new byte[4];
            mine.Window.RemoteScreen.Shown!.CopyPixels(new Int32Rect((int)inFilm.X, (int)inFilm.Y, 1, 1), pixel, 4, 0);
            return Math.Abs(pixel[0] - 60) + Math.Abs(pixel[1] - 200) + Math.Abs(pixel[2] - 30) < 12;
        });
        film.Close();

        // The host sees who is connected, and can chat.
        await other.Expect("8-host-sign", [$"{mine.Model.MyId} can see and control this PC", "Stop control", "Mic", "Disconnect"], [], other.Window.Sign);
        other.Model.Draft = "नमस्ते, message mil gaya";
        await other.Model.SendAsync();
        for (var i = 1; i <= 40; i++)
        {
            other.Model.Draft = $"Line {i}";
            await other.Model.SendAsync();
        }

        await mine.Until(m => m.Messages.Count == 41);
        await other.Expect("9-host-session", [$"{mine.Model.MyId} is connected", "End-to-end encrypted", "Line 40", "Send"], ["This PC"]);
        var root = (FrameworkElement)other.Window.Content;
        var card = (FrameworkElement)other.Window.FindName("SessionCard");
        Assert.InRange(card.TranslatePoint(new Point(0, card.ActualHeight), root).Y, root.ActualHeight - 30, root.ActualHeight);

        // A file: the question on the host, then the finished transfer on both sides.
        var sent = folder.File("printer-driver.zip");
        await File.WriteAllBytesAsync(sent, new byte[300_000]);
        mine.Model.Files!.Send([sent]);
        await other.Until(_ => other.Window.FileQuestion is not null);
        await other.Expect("10-file-question", ["printer-driver.zip", "293 KB", "Allow", "Decline"], [], other.Window.FileQuestion);
        other.Model.Files!.Questions[0].AllowCommand.Execute(null);
        await other.Until(m => m.Files!.Transfers[0].HasFile);
        await mine.Until(m => m.Files!.Transfers[0].StatusText == "Sent");
        await other.Expect("11-host-files", ["Files", "Drop files here to send", "printer-driver.zip", "Open folder"], ["Their folders"]);
        Assert.Null(other.Window.FileQuestion);

        await other.Model.DisconnectAsync();
        await mine.Until(m => m.Stage == Stage.Idle);
        await mine.Expect("12-ended", ["The session has ended.", "Connect"], ["Disconnect", "End-to-end encrypted"]);
        Assert.Null(other.Window.Sign);
        other.Model.Page = Page.History;
        await other.Expect("13-history", ["Session history", $"{mine.Model.MyId}   TEST-PC", "Connected to this PC, remote control"], ["This PC"]);
        other.Model.Page = Page.Home;

        // Files only, with the folders of the host.
        mine.Model.Mode = SessionMode.FilesOnly;
        await mine.Model.ConnectAsync();
        await other.Until(m => m.Stage == Stage.Asked);
        other.Model.AllowBrowse = true;
        await other.Model.AcceptAsync();
        await mine.Until(m => m.Stage == Stage.Verifying);
        mine.Model.PasswordInput = other.Model.Password;
        await mine.Model.EnterPasswordAsync();
        await mine.Until(m => m.CanBrowse && m.Files?.Items.Count > 0);
        await mine.Expect("14-files-only", ["Their folders", "Drives and usual folders", @"C:\", "Copy to this PC"], ["This PC"]);

        await mine.Model.Files!.OpenAsync(folder.Path);
        await mine.Until(m => m.Files!.Items.Any(i => i.Name == "printer-driver.zip"));
        await mine.Expect("15-open-folder", [folder.Path, "printer-driver.zip"], []);
        await mine.Model.Files!.CopyHereAsync(mine.Model.Files.Items.First(i => i.Name == "printer-driver.zip"));
        await other.Until(m => m.Files!.Questions.Count == 1);
        Assert.Contains(sent, other.Model.Files!.Questions[0].AskText);
        other.Model.Files!.Questions[0].AllowCommand.Execute(null);
        await mine.Until(m => m.Files!.Transfers.Any(t => t.HasFile));
        var saved = mine.Model.Files!.Transfers.First(t => t.HasFile).SavedAs!;
        Assert.Equal(300_000, new FileInfo(saved).Length);
        Assert.Contains("ZoneId=3", await File.ReadAllTextAsync(saved + ":Zone.Identifier"));

        // And into a folder that the controller chose
        var target = Directory.CreateDirectory(folder.File("target")).FullName;
        await mine.Model.Files!.OpenAsync(target);
        mine.Model.Files!.SendToOpenFolder([sent]);
        await other.Until(m => m.Files!.Questions.Count == 1);
        Assert.Contains(target, other.Model.Files!.Questions[0].AskText);
        other.Model.Files!.Questions[0].AllowCommand.Execute(null);
        await other.Until(_ => File.Exists(Path.Combine(target, "printer-driver.zip")));
        await mine.Model.DisconnectAsync();
        await other.Until(m => m.Stage == Stage.Idle);

        // The other pages, and a PC that opens with its access password.
        other.Model.Page = Page.Settings;
        await other.Expect("16-settings", ["PCs in the same network can find this PC by its ID", "Unattended access", "Unattended access is off", "Turn on", "Access while this PC is locked", "Not installed", "Start DeskFerry when I sign in to Windows", "Name shown to others", "Received files are saved in"], ["This PC is protected", "Write it down before you turn it on. It is not shown again."]);
        await other.Model.EditServer();
        await other.Expect("16b-server", ["Copy code for a friend", "Use no internet server", $"127.0.0.1:{server.Port}"], []);
        other.Click("Copy code for a friend");
        await other.Until(m => Clipboard.GetText() == m.UsedServerCode);
        await other.Model.EditServer();
        other.Model.Settings.SuggestCommand.Execute(null);
        await other.Expect("17-suggested-password", ["Write it down before you turn it on. It is not shown again."], []);
        var password = other.Model.Settings.Suggested;
        await other.Model.Settings.TurnOnAsync();
        await other.Expect("18-access-is-on", ["Unattended access is on", "Change password", "Turn off"], ["Write it down before you turn it on. It is not shown again."]);
        other.Model.Page = Page.Home;

        mine.Model.Page = Page.Devices;
        await mine.Expect("19-no-devices", ["My devices", "No devices yet.", "Add"], []);
        (mine.Model.Devices.NewId, mine.Model.Devices.NewName, mine.Model.Devices.NewIsMine) = (other.Model.MyId, "Home PC", true);
        mine.Model.Devices.AddCommand.Execute(null);
        await mine.Until(m => m.Devices.Items is [{ Status: "Online" }]);
        await mine.Expect("20-devices", ["Home PC", "Connect", "Remove"], ["No devices yet.", "Forget password"]);
        mine.Model.Mode = SessionMode.RemoteControl;
        mine.Model.Devices.Items[0].ConnectCommand.Execute(null);
        await mine.Until(m => m.Stage == Stage.Verifying);
        await mine.Expect("21-access-password", ["Enter password", "Remember it on this PC", "The access password that you chose in the settings of that PC. The password itself is never sent, and five wrong tries block it for a while."], []);
        Assert.Null(other.Window.Request); // nobody is asked
        await other.Expect("22-unattended", ["This PC", $"{mine.Model.MyId} is typing the access password of this PC."], ["Tell them this password"]);
        mine.Model.PasswordInput = "not this password";
        await mine.Model.EnterPasswordAsync();
        await mine.Until(m => m.PasswordError.Contains("4 tries left"));
        mine.Model.PasswordInput = password;
        await mine.Model.EnterPasswordAsync();
        await mine.Until(m => m.Stage == Stage.InSession);
        await other.Until(m => m.Stage == Stage.InSession);
        await other.Expect("23-unattended-sign", [$"{mine.Model.MyId} can see and control this PC", "Disconnect"], [], other.Window.Sign);
        await other.Model.DisconnectAsync();
        await mine.Until(m => m.Stage == Stage.Idle);
        other.Model.Page = Page.Security;
        await other.Expect("24-security", ["How this PC is protected", "End-to-end encrypted", "Wrong access password", "About DeskFerry", "Show licenses"], ["Nobody typed a wrong password for this PC."]);

        // Unattended access must survive closing the window.
        other.Window.Close();
        Assert.False(other.Window.IsVisible);
        other.Window.ShowAgain();
        Assert.True(other.Window.IsVisible);

        Assert.Equal("", bindingErrors.ToString());
    });

    private sealed record OpenApp(MainViewModel Model, MainWindow Window) : IAsyncDisposable
    {
        public Task Until(Func<MainViewModel, bool> condition) =>
            Wait.Until(() => Task.FromResult(condition(Model)), "the next state");

        public async Task Expect(string picture, string[] visible, string[] hidden, Window? window = null)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)(window ?? Window).Content;
            var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            Directory.CreateDirectory(Pictures);
            using (var file = File.Create(Path.Combine(Pictures, picture + ".png")))
                png.Save(file);

            var texts = Texts(root).ToHashSet();
            foreach (var text in visible)
                Assert.True(texts.Contains(text), $"{picture}: \"{text}\" is missing. Visible: {string.Join(" | ", texts)}");
            foreach (var text in hidden)
                Assert.False(texts.Contains(text), $"{picture}: \"{text}\" should be hidden.");
        }

        public void Click(string text)
        {
            var button = All((DependencyObject)Window.Content).OfType<Button>().First(b => b.IsVisible && Texts(b).Contains(text));
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        public async ValueTask DisposeAsync()
        {
            await Model.DisposeAsync();
            Window.IsQuitting = true;
            Window.Close();
        }
    }

    /// <summary>A pretended network: both apps have the same address, so each has its own port.</summary>
    private static readonly IPEndPoint[] Network = [new(IPAddress.Loopback, 27441), new(IPAddress.Loopback, 27442)];

    private static OpenApp Open(string folder, int place)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var model = new MainViewModel(DeviceKey.Create(), new AppSettings(folder), new AppDevices("TEST-PC", Path.Combine(folder, "received"), () => new WindowsScreen(), new JpegCodec(), new H264Codec(), new FakeInput(), new FakeClipboard(), new FakeSound(), server => new UdpNetwork(server), new FakeSecrets(), new FakeStartup())
        {
            Network = new LanFinder(Network[place].Port, Network),
        }, a => dispatcher.InvokeAsync(a).Task);
        var window = new MainWindow(model)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false,
        };
        window.Show();
        return new OpenApp(model, window);
    }

    private static IEnumerable<string> Texts(DependencyObject parent) => All(parent).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text);

    private static IEnumerable<DependencyObject> All(DependencyObject parent)
    {
        yield return parent;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in All(VisualTreeHelper.GetChild(parent, i)))
                yield return child;
    }
}
