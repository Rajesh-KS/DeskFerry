using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskFerry.Core.Security;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>
/// Opens the real window, goes through every state against a real server, and saves a picture of
/// each. CI keeps the pictures, so that people can look at them.
/// </summary>
public class ScreenTests
{
    private static readonly string Pictures =
        Environment.GetEnvironmentVariable("DESKFERRY_PICTURES") ?? Path.Combine(AppContext.BaseDirectory, "pictures");

    [Fact]
    public void Every_state_of_the_window_shows_the_right_things() => OnUiThread(async () =>
    {
        var bindingErrors = new StringWriter();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new TextWriterTraceListener(bindingErrors));

        using var folder = new TempFolder();
        await using var server = RelayServer.Start(new ServerOptions { DataFolder = folder.File("server"), Port = 0 });
        await using var mine = Open(folder.File("a"));
        await using var other = Open(folder.File("b"));

        await mine.Model.StartAsync();
        await mine.Until(m => m.IsEditingServer);
        await mine.Expect("1-first-start", ["Which server should this PC use?", "Not connected"], ["Try again"]);

        foreach (var app in new[] { mine, other })
        {
            app.Model.ServerCode = $"127.0.0.1:{server.Port}#{server.Fingerprint}";
            await app.Model.SaveServerAsync();
            await app.Until(m => m.IsOnline);
        }

        mine.Model.PartnerId = other.Model.MyId;
        await mine.Until(m => m.PartnerStatus == "Online");
        await mine.Expect("2-ready",
            ["Ready to connect", mine.Model.MyId, mine.Model.Password, "Online", "Connect", "Server online", "Copy ID + password"],
            ["Which server should this PC use?", "Accept", "Disconnect", "Cancel", "Enter password", "End-to-end encrypted"]);

        await mine.Model.ConnectAsync();
        await other.Until(m => m.Stage == Stage.Asked);
        await mine.Expect("3-calling", [$"Waiting for {other.Model.MyId}…  Cancel"], ["Connect"]);
        await other.Expect("4-asked", [$"{mine.Model.MyId} wants to connect", "Accept", "Decline"], []);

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
        mine.Model.Draft = "Hello from my PC";
        await mine.Model.SendAsync();
        other.Model.Draft = "नमस्ते, message mil gaya";
        await other.Model.SendAsync();
        await mine.Until(m => m.Messages.Count == 2);
        await mine.Expect("7-session",
            ["End-to-end encrypted", $"{other.Model.MyId} is connected", "Hello from my PC", "नमस्ते, message mil gaya", "Disconnect", "Send"],
            ["Connect", "Accept"]);

        // The session uses the whole window, and many messages scroll instead of pushing "Send" out.
        for (var i = 1; i <= 40; i++)
        {
            mine.Model.Draft = $"Line {i}";
            await mine.Model.SendAsync();
        }

        await mine.Expect("8-many-messages", ["Send", "Line 40"], []);
        var root = (FrameworkElement)mine.Window.Content;
        var card = (FrameworkElement)mine.Window.FindName("SessionCard");
        Assert.InRange(card.TranslatePoint(new Point(0, card.ActualHeight), root).Y, root.ActualHeight - 30, root.ActualHeight);

        await other.Model.DisconnectAsync();
        await mine.Until(m => m.Stage == Stage.Idle);
        await mine.Expect("9-ended", ["The session has ended.", "Connect"], ["Disconnect", "End-to-end encrypted"]);

        Assert.Equal("", bindingErrors.ToString());
    });

    private sealed record OpenApp(MainViewModel Model, MainWindow Window) : IAsyncDisposable
    {
        public Task Until(Func<MainViewModel, bool> condition) =>
            Wait.Until(() => Task.FromResult(condition(Model)), "the next state");

        public async Task Expect(string picture, string[] visible, string[] hidden)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)Window.Content;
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

        public async ValueTask DisposeAsync()
        {
            await Model.DisposeAsync();
            Window.Close();
        }
    }

    private static OpenApp Open(string folder)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var model = new MainViewModel(DeviceKey.Create(), new AppSettings(folder), a => dispatcher.InvokeAsync(a).Task);
        var window = new MainWindow(model)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false,
        };
        window.Show();
        return new OpenApp(model, window);
    }

    private static IEnumerable<string> Texts(DependencyObject parent)
    {
        if (parent is TextBlock { IsVisible: true } block)
            yield return block.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var text in Texts(VisualTreeHelper.GetChild(parent, i)))
                yield return text;
    }

    /// <summary>Windows need a thread of their own kind with a message loop.</summary>
    private static void OnUiThread(Func<Task> test)
    {
        Exception? problem = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception e)
                {
                    problem = e;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (problem is not null)
            ExceptionDispatchInfo.Throw(problem);
    }
}
