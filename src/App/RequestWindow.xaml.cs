using System.ComponentModel;
using System.Windows;

namespace DeskFerry.App;

/// <summary>
/// Asks the person at this PC. It does not take the keyboard, so nobody accepts by accident
/// while typing something else.
/// </summary>
public partial class RequestWindow : Window
{
    private readonly MainViewModel _model;

    public RequestWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        SourceInitialized += (_, _) => TitleBar.Darken(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_model.Stage == Stage.Asked)
            _ = _model.DeclineAsync(); // closed with the X
    }
}
