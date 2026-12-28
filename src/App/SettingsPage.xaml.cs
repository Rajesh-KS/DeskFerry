using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DeskFerry.Core;
using DeskFerry.Windows;
using Microsoft.Win32;

namespace DeskFerry.App;

public partial class SettingsPage : UserControl
{
    public static readonly DependencyProperty HasSuggestionProperty =
        DependencyProperty.Register(nameof(HasSuggestion), typeof(bool), typeof(SettingsPage));

    public SettingsPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is MainViewModel model)
            {
                model.Settings.PropertyChanged += Follow;
                model.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(MainViewModel.CloudToken) && Token.Password != model.CloudToken)
                        Token.Password = model.CloudToken;
                };
            }
        };
        IsVisibleChanged += (_, _) => ShowLockedAccess();
    }

    public bool HasSuggestion { get => (bool)GetValue(HasSuggestionProperty); set => SetValue(HasSuggestionProperty, value); }

    private SettingsViewModel? Settings => (DataContext as MainViewModel)?.Settings;

    /// <summary>A password box cannot be bound, so that its content is not copied around by accident.</summary>
    private void Typed(object sender, RoutedEventArgs e)
    {
        if (Settings is not { } settings)
            return;
        if (sender == First)
            settings.NewPassword = First.Password;
        else
            settings.Repeated = Second.Password;
    }

    private void TypedToken(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel model)
            model.CloudToken = Token.Password;
    }

    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (Settings is not { } settings)
            return;
        if (e.PropertyName == nameof(SettingsViewModel.NewPassword) && First.Password != settings.NewPassword)
            First.Password = settings.NewPassword;
        if (e.PropertyName == nameof(SettingsViewModel.Repeated) && Second.Password != settings.Repeated)
            Second.Password = settings.Repeated;
        HasSuggestion = settings.Suggested.Length > 0;
    }

    private void ShowLockedAccess() => LockedText.Text = LockedAccess.InstalledId is not { } id ? "Not installed"
        : LockedAccess.IsOutdated ? $"Installed, ID {id}. It is from another version: open the setup and save it again."
        : $"Installed, ID {id}";

    private void CopyServerCode(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel model)
            MainWindow.Copy(model.UsedServerCode, ShareText, "Copy code for a friend");
    }

    private void OpenServerSetup(object sender, RoutedEventArgs e) => OpenInBrowser(ProductInfo.ServerSetupPage);
    private void OpenServerGuide(object sender, RoutedEventArgs e) => OpenInBrowser(ProductInfo.ServerGuide);

    private void OpenInBrowser(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            MessageBox.Show(Window.GetWindow(this)!, $"Windows could not open the browser. The address is:\n\n{address}", ProductInfo.Name);
        }
    }

    /// <summary>Starts this program once more as an administrator. Windows asks the user first.</summary>
    private async void SetUpLockedAccess(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model)
            return;
        try
        {
            using var setup = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", ArgumentList = { Program.SetupArgument, model.UsedServerCode },
            });
            if (setup is not null)
                await setup.WaitForExitAsync();
        }
        catch (Win32Exception)
        {
            // The user said no.
        }

        ShowLockedAccess();
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Where should received files be saved?", InitialDirectory = Settings?.ReceiveFolder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Settings?.SetReceiveFolder(dialog.FolderName);
    }
}
