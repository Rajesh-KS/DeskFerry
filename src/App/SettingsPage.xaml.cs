using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
                model.Settings.PropertyChanged += Follow;
        };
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

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Where should received files be saved?", InitialDirectory = Settings?.ReceiveFolder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Settings?.SetReceiveFolder(dialog.FolderName);
    }
}
