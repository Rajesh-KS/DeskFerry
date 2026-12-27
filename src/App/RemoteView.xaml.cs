using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskFerry.Core.Session;
using DeskFerry.Windows;

namespace DeskFerry.App;

/// <summary>Shows the other PC's screen and sends it the mouse and the keyboard.</summary>
public partial class RemoteView : UserControl
{
    private RemoteViewModel? _remote;
    private WriteableBitmap? _bitmap;
    private byte _monitor;
    private KeyboardHook? _keyboard;
    private MouseMove? _nextMove;
    private bool _isMoving;

    public RemoteView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not MainViewModel model)
                return;
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(MainViewModel.Remote))
                    Follow(model.Remote);
            };
            model.Messages.CollectionChanged += (_, _) => ChatScroll.ScrollToEnd();
            model.Messages.CollectionChanged += (_, change) =>
            {
                if (change.NewItems is [ChatLine { IsMine: false }, ..] && ChatPanel.Visibility != Visibility.Visible)
                    ChatText.Text = "Chat (new)";
            };
        };
    }

    public event Action<bool>? FullScreenChanged;
    public bool IsFullScreen { get; private set; }

    /// <summary>The picture as it is now, for tests.</summary>
    internal BitmapSource? Shown => _bitmap;

    private void Follow(RemoteViewModel? remote)
    {
        if (_remote is not null)
        {
            _remote.FrameArrived -= Draw;
            _remote.PropertyChanged -= Adjust;
        }

        StopKeyboard();
        _remote = remote;
        _bitmap = null;
        Picture.Source = null;
        ChatPanel.Visibility = Visibility.Collapsed;
        FilesPanel.Visibility = Visibility.Collapsed;
        ChatText.Text = "Chat";
        if (remote is null)
        {
            SetFullScreen(false);
            return;
        }

        remote.FrameArrived += Draw;
        remote.PropertyChanged += Adjust;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Surface.Focus()); // when it is visible
    }

    private void Draw(FrameUpdate frame)
    {
        _monitor = frame.Monitor;
        if (_bitmap is null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
        {
            _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
            Picture.Source = _bitmap;
            FitPicture();
        }

        foreach (var (rect, pixels) in frame.Parts)
            _bitmap.WritePixels(new Int32Rect(rect.X, rect.Y, rect.Width, rect.Height), pixels, rect.Width * 4, 0);
    }

    private void Adjust(object? sender, PropertyChangedEventArgs e)
    {
        if (_remote is null)
            return;
        Picture.Cursor = CursorOf(_remote.Cursor);
        if (e.PropertyName is nameof(RemoteViewModel.IsFit))
            FitPicture();
        if (_keyboard is null && Surface.IsKeyboardFocused)
            StartKeyboard(); // the permission came after the focus
        else if (_keyboard is not null && !_remote.CanControl)
            StopKeyboard();
    }

    private void FitPicture()
    {
        if (_remote is null || _bitmap is null)
            return;
        var bars = _remote.IsFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Scroller.HorizontalScrollBarVisibility = Scroller.VerticalScrollBarVisibility = bars;
        var scale = VisualTreeHelper.GetDpi(this);
        (Picture.Width, Picture.Height) = _remote.IsFit
            ? (double.NaN, double.NaN)
            : (_bitmap.PixelWidth / scale.DpiScaleX, _bitmap.PixelHeight / scale.DpiScaleY); // one pixel there is one pixel here
    }

    // Mouse

    private MouseMove? PositionOf(MouseEventArgs e)
    {
        if (_bitmap is null || Picture.ActualWidth <= 0 || Picture.ActualHeight <= 0)
            return null;
        var at = e.GetPosition(Picture);
        return new MouseMove(_monitor,
            Math.Clamp((int)(at.X / Picture.ActualWidth * _bitmap.PixelWidth), 0, _bitmap.PixelWidth - 1),
            Math.Clamp((int)(at.Y / Picture.ActualHeight * _bitmap.PixelHeight), 0, _bitmap.PixelHeight - 1));
    }

    private bool CanControl => _remote?.CanControl == true;

    private async void OnMove(object sender, MouseEventArgs e)
    {
        if (!CanControl)
            return;
        _nextMove = PositionOf(e);
        if (_isMoving)
            return;
        _isMoving = true;
        while (_nextMove is { } move && _remote is { } remote)
        {
            _nextMove = null;
            await remote.Send(move);
            await Task.Delay(8); // the mouse reports faster than anyone can see
        }

        _isMoving = false;
    }

    private void OnDown(object sender, MouseButtonEventArgs e) => Press(e, isDown: true);

    private void OnUp(object sender, MouseButtonEventArgs e) => Press(e, isDown: false);

    private void Press(MouseButtonEventArgs e, bool isDown)
    {
        Surface.Focus();
        if (!CanControl || PositionOf(e) is not { } position)
            return;
        if (isDown)
            Picture.CaptureMouse(); // so that dragging out of the picture works
        else if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
            Picture.ReleaseMouseCapture();

        _nextMove = null;
        _ = _remote!.Send(position); // sent in this order
        _ = _remote.Send(new Core.Session.MouseButton(e.ChangedButton switch
        {
            System.Windows.Input.MouseButton.Left => PointerButton.Left,
            System.Windows.Input.MouseButton.Right => PointerButton.Right,
            System.Windows.Input.MouseButton.Middle => PointerButton.Middle,
            System.Windows.Input.MouseButton.XButton1 => PointerButton.Back,
            _ => PointerButton.Forward,
        }, isDown));
        e.Handled = true;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!CanControl)
            return;
        _ = _remote!.Send(new Core.Session.MouseWheel(e.Delta, IsHorizontal: false));
        e.Handled = true;
    }

    // Keyboard: goes to the other PC while the picture has the focus

    private void StartKeyboard(object? sender = null, KeyboardFocusChangedEventArgs? e = null)
    {
        if (_keyboard is not null || _remote is not { CanControl: true } remote)
            return;
        _keyboard = new KeyboardHook(key => _ = remote.Send(key));
        KeyboardText.Text = "All keys go to the other PC. Click outside the picture to use them here.";
    }

    private void StopKeyboard(object? sender = null, KeyboardFocusChangedEventArgs? e = null)
    {
        KeyboardText.Text = "";
        if (_keyboard is null)
            return;
        _keyboard.Dispose();
        _keyboard = null;
        _ = _remote?.Send(new ReleaseAll()); // no key stays pressed over there
    }

    // Toolbar

    private void ToggleChat(object sender, RoutedEventArgs e)
    {
        var show = ChatPanel.Visibility != Visibility.Visible;
        ChatPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChatText.Text = "Chat";
        if (!show)
            Surface.Focus();
    }

    private void ToggleFiles(object sender, RoutedEventArgs e)
    {
        var show = FilesPanel.Visibility != Visibility.Visible;
        FilesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            Surface.Focus();
    }

    private void ToggleFullScreen(object sender, RoutedEventArgs e) => SetFullScreen(!IsFullScreen);

    private void SetFullScreen(bool full)
    {
        if (IsFullScreen == full)
            return;
        IsFullScreen = full;
        FullScreenText.Text = full ? "Leave full screen" : "Full screen";
        FullScreenChanged?.Invoke(full);
    }

    private static Cursor CursorOf(CursorShape shape) => shape switch
    {
        CursorShape.Text => Cursors.IBeam,
        CursorShape.Wait => Cursors.Wait,
        CursorShape.Cross => Cursors.Cross,
        CursorShape.SizeNwse => Cursors.SizeNWSE,
        CursorShape.SizeNesw => Cursors.SizeNESW,
        CursorShape.SizeWe => Cursors.SizeWE,
        CursorShape.SizeNs => Cursors.SizeNS,
        CursorShape.SizeAll => Cursors.SizeAll,
        CursorShape.No => Cursors.No,
        CursorShape.Hand => Cursors.Hand,
        CursorShape.AppStarting => Cursors.AppStarting,
        _ => Cursors.Arrow, // also when it is hidden there: people need to see where they are
    };
}
