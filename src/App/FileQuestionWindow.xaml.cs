using System.Windows;

namespace DeskFerry.App;

/// <summary>Asks for each file. Closing it leaves the question open in the list of files.</summary>
public partial class FileQuestionWindow : Window
{
    public FileQuestionWindow(MainViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        SourceInitialized += (_, _) => TitleBar.Darken(this);
    }
}
