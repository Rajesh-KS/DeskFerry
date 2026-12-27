using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DeskFerry.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.PropertyChanged += FollowStage;
        model.Messages.CollectionChanged += (_, _) => MessageScroll.ScrollToEnd();
        SourceInitialized += (_, _) => DarkenTitleBar();
    }

    private void FollowStage(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Stage))
            return;
        if (_model.Stage == Stage.Asked)
        {
            // Someone wants to connect: bring the window up so that the request is not missed.
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }
        else if (_model.Stage == Stage.Verifying && !_model.IsHost)
        {
            // Wait until the box is visible.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => PasswordBox.Focus());
        }
    }

    private void CopyId(object sender, RoutedEventArgs e) => Copy(_model.MyId, CopyIdText, "Copy ID");

    private void CopyIdAndPassword(object sender, RoutedEventArgs e) => Copy(_model.IdAndPassword, CopyBothText, "Copy ID + password");

    private static async void Copy(string text, TextBlock label, string normal)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            label.Text = "Copied";
        }
        catch (COMException)
        {
            label.Text = "Clipboard is busy";
        }

        await Task.Delay(1500);
        label.Text = normal;
    }

    private void DarkenTitleBar()
    {
        const int useDarkMode = 20;
        const int captionColour = 35; // Windows 11; ignored by older versions
        var handle = new WindowInteropHelper(this).Handle;
        var on = 1;
        var colour = 0x0020110B; // 00BBGGRR
        _ = DwmSetWindowAttribute(handle, useDarkMode, ref on, sizeof(int));
        _ = DwmSetWindowAttribute(handle, captionColour, ref colour, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
