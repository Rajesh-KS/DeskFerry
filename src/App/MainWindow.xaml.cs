using System.Windows;
using DeskFerry.Core;

namespace DeskFerry.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = ProductInfo.Name;
        TitleText.Text = ProductInfo.Title;
    }
}
