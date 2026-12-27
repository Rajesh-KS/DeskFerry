using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace DeskFerry.App;

/// <summary>Sending, receiving and, on the controller, the folders of the other PC.</summary>
public partial class FilesView : UserControl
{
    public FilesView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is MainViewModel model)
                model.PropertyChanged += (_, change) =>
                {
                    // The folders open by themselves the first time they may be seen.
                    if (change.PropertyName is nameof(MainViewModel.CanBrowse) && model is { CanBrowse: true, Files: { BrowseNotice: "", Items.Count: 0 } files })
                        _ = files.OpenAsync("");
                };
        };
    }

    private FilesViewModel? Files => (DataContext as MainViewModel)?.Files;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            Files?.Send(paths.Where(File.Exists)); // folders are not sent
    }

    private void ChooseFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Choose files to send" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Files?.Send(dialog.FileNames);
    }

    private void SendHere(object sender, RoutedEventArgs e)
    {
        if (Files is not { Path.Length: > 0 } files)
            return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = $"Choose files for {files.Path}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            files.SendToOpenFolder(dialog.FileNames);
    }

    private void CopyHere(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is BrowseItem item)
            _ = Files?.CopyHereAsync(item);
    }

    private void OpenItem(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OpenItemWithKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
            OpenSelected();
    }

    private void OpenSelected()
    {
        if (FolderList.SelectedItem is BrowseItem { IsFolder: true } folder)
            _ = Files?.OpenAsync(folder.Path);
    }

    /// <summary>Shows the file in Explorer. It is never opened from here.</summary>
    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TransferItem { SavedAs: { } path } && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path } });
    }
}
