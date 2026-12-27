using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>Runs as an administrator, after Windows has asked. The password is typed here, so that it never leaves this program.</summary>
public partial class SetupWindow : Window
{
    private readonly string? _serverCode;

    /// <param name="serverCode">The server that the app uses.</param>
    public SetupWindow(string? serverCode)
    {
        _serverCode = serverCode;
        InitializeComponent();
        SourceInitialized += (_, _) => TitleBar.Darken(this);
        AllowKeys.IsChecked = LockedAccess.InstalledId is not null && LockedAccess.CanCtrlAltDel;
        ShowState();
    }

    private void ShowState()
    {
        var id = LockedAccess.InstalledId;
        RemoveButton.Visibility = id is null ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Content = id is null ? "Install" : "Save changes";
        if (id is not null)
            Say($"Installed. The ID for this access is {id}. On your other PC, add it to My devices as your own PC.", isProblem: false);
    }

    private async void Install(object sender, RoutedEventArgs e)
    {
        if (First.Password != Second.Password)
        {
            Say("The two passwords are not the same.", isProblem: true);
            return;
        }

        await WorkAsync("Installing…", async () =>
        {
            await LockedAccessSetup.InstallAsync(Environment.ProcessPath!, _serverCode ?? "", First.Password, AllowKeys.IsChecked == true);
            First.Clear();
            Second.Clear();
        });
    }

    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove the service, its ID and its password from this PC?", "DeskFerry", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await WorkAsync("Removing…", () => Task.Run(LockedAccess.Remove));
        if (LockedAccess.InstalledId is null)
            Say("Removed.", isProblem: false);
    }

    private async Task WorkAsync(string text, Func<Task> work)
    {
        IsEnabled = false;
        Say(text, isProblem: false);
        try
        {
            await work();
            ShowState();
        }
        catch (Exception problem) when (problem is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            Say(problem.Message, isProblem: true);
        }

        IsEnabled = true;
    }

    private void Say(string text, bool isProblem)
    {
        Result.Text = text;
        Result.Foreground = (Brush)FindResource(isProblem ? "Red" : "Text");
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
