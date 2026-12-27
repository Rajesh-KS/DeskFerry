using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskFerry.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.PropertyChanged += ShowRequest;
        model.Messages.CollectionChanged += (_, _) => MessageScroll.ScrollToEnd();
        SourceInitialized += (_, _) => DarkenTitleBar();
    }

    /// <summary>Someone wants to connect: bring the window up so that the request is not missed.</summary>
    private void ShowRequest(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Stage) || _model.Stage != Stage.Asked)
            return;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private async void CopyId(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(_model.MyId, copy: true);
            CopyText.Text = "Copied";
        }
        catch (COMException)
        {
            CopyText.Text = "Clipboard is busy";
        }

        await Task.Delay(1500);
        CopyText.Text = "Copy ID";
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
