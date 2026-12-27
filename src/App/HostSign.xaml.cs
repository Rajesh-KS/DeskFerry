using System.Windows;
using System.Windows.Input;

namespace DeskFerry.App;

/// <summary>Always visible on the PC that someone is connected to. It can be moved but not closed.</summary>
public partial class HostSign : Window
{
    public HostSign(MainViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        NeverInFront.Make(this);
        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            Top = SystemParameters.WorkArea.Top + 8;
        };
    }

    private void Drag(object sender, MouseButtonEventArgs e) => DragMove();
}
