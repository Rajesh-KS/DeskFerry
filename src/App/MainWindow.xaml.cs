using System.ComponentModel;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DeskFerry.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private RequestWindow? _request;
    private HostSign? _sign;
    private FileQuestionWindow? _fileQuestion;
    private WindowState _before;

    public MainWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.PropertyChanged += FollowStage;
        model.Messages.CollectionChanged += (_, _) => MessageScroll.ScrollToEnd();
        RemoteScreen.FullScreenChanged += SetFullScreen;
        SourceInitialized += (_, _) => TitleBar.Darken(this);
    }

    /// <summary>The windows that belong to this one, for tests.</summary>
    internal Window? Request => _request;
    internal Window? Sign => _sign;
    internal Window? FileQuestion => _fileQuestion;

    /// <summary>Set before the program really ends. Otherwise closing can mean: go on next to the clock.</summary>
    internal bool IsQuitting { get; set; }

    /// <summary>In front of the other windows, also from next to the clock.</summary>
    public void ShowAgain()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (IsQuitting || !_model.Settings.KeepsRunning)
            return;
        e.Cancel = true;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _request?.Close();
        _sign?.Close();
        _fileQuestion?.Close();
    }

    /// <summary>A window for each file that needs a yes or no, as long as there is one.</summary>
    private void FollowFiles()
    {
        if (_model.Files is not { } files)
        {
            _fileQuestion?.Close();
            return;
        }

        files.Questions.CollectionChanged += (_, _) =>
        {
            if (files.Questions.Count == 0)
                _fileQuestion?.Close();
            else if (_fileQuestion is null)
            {
                _fileQuestion = new FileQuestionWindow(_model);
                _fileQuestion.Closed += (_, _) => _fileQuestion = null;
                _fileQuestion.Show();
                SystemSounds.Exclamation.Play();
            }
        };
    }

    private void FollowStage(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.PasswordInput) && _model.PasswordInput.Length == 0)
            AccessBox.Clear();
        if (e.PropertyName == nameof(MainViewModel.Files))
            FollowFiles();
        if (e.PropertyName != nameof(MainViewModel.Stage))
            return;

        if (_model.Stage == Stage.Asked && _request is null)
        {
            _request = new RequestWindow(_model);
            _request.Show();
            SystemSounds.Exclamation.Play();
        }
        else if (_model.Stage != Stage.Asked && _request is { } request)
        {
            _request = null;
            request.Close();
        }

        // Whoever is connected to this PC is always shown, also when this window is minimized.
        var isHosting = _model.Stage == Stage.InSession && _model.IsHost;
        if (isHosting && _sign is null)
        {
            _sign = new HostSign(_model);
            _sign.Show();
        }
        else if (!isHosting && _sign is { } sign)
        {
            _sign = null;
            sign.Close();
        }

        if (_model.Stage == Stage.Verifying)
        {
            ShowAgain(); // the password is needed now, on both PCs
            if (!_model.IsHost)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => (_model.NeedsAccessPassword ? (UIElement)AccessBox : PasswordBox).Focus());
        }
    }

    private void SetFullScreen(bool full)
    {
        if (full)
        {
            _before = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal; // otherwise the taskbar stays visible
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _before;
        }
    }

    private void TypedAccess(object sender, RoutedEventArgs e) => _model.PasswordInput = AccessBox.Password;

    private void CopyId(object sender, RoutedEventArgs e) => Copy(_model.MyId, CopyIdText, "Copy ID");

    private void CopyIdAndPassword(object sender, RoutedEventArgs e) => Copy(_model.IdAndPassword, CopyBothText, "Copy ID + password");

    private void CopyServerCode(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SharedCode shared, Content: TextBlock label })
            Copy(shared.Code, label, "Copy server code");
    }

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
}
