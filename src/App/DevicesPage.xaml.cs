using System.Windows;
using System.Windows.Controls;

namespace DeskFerry.App;

public partial class DevicesPage : UserControl
{
    public DevicesPage() => InitializeComponent();

    private void Refresh(object sender, RoutedEventArgs e) => _ = (DataContext as MainViewModel)?.Devices.CheckAsync();
}
