using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeskFerry.Core;

namespace DeskFerry.App;

public partial class SecurityPage : UserControl
{
    public SecurityPage()
    {
        InitializeComponent();
        VersionText.Text = $"Version {typeof(SecurityPage).Assembly.GetName().Version?.ToString(3)}, protocol {ProductInfo.ProtocolVersion}";
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel model)
            model.Page = Page.Settings;
    }

    private void ShowLicenses(object sender, RoutedEventArgs e)
    {
        using var reader = new StreamReader(typeof(SecurityPage).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")!);
        Licenses.Text = reader.ReadToEnd();
        Licenses.Visibility = Visibility.Visible;
    }
}
