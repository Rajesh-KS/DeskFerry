using System.Collections.ObjectModel;
using System.Globalization;
using DeskFerry.Core.Files;
using DeskFerry.Core.Session;

namespace DeskFerry.App;

/// <summary>One line in the list of transfers.</summary>
public sealed class TransferItem : Observable
{
    private readonly Transfer _transfer;
    private readonly FileTransfers _files;

    public TransferItem(Transfer transfer, FileTransfers files)
    {
        _transfer = transfer;
        _files = files;
        AllowCommand = new Command(() => _files.AnswerAsync(_transfer, true));
        RefuseCommand = new Command(() => _files.AnswerAsync(_transfer, false));
        CancelCommand = new Command(() => _files.CancelAsync(_transfer));
        AgainCommand = new Command(() =>
        {
            _files.Send(_transfer.Place);
            return Task.CompletedTask;
        });
    }

    internal Transfer Transfer => _transfer;
    public Command AllowCommand { get; }
    public Command RefuseCommand { get; }
    public Command CancelCommand { get; }
    public Command AgainCommand { get; }

    public string Name => _transfer.Name;
    public string SizeText => FilesViewModel.Size(_transfer.Size);
    public double Percent => _transfer.Size == 0 ? 0 : 100.0 * _transfer.Done / _transfer.Size;
    public string? SavedAs => _transfer.SavedAs;

    public bool IsAsking => _transfer.State == TransferState.Asking;
    public bool IsRunning => _transfer.State == TransferState.Running;
    public bool CanCancel => _transfer.State is TransferState.Running or TransferState.WaitingForThem;
    public bool CanSendAgain => _transfer.IsSending && _transfer.State is TransferState.Declined or TransferState.Cancelled or TransferState.Failed && _transfer.IsSending;
    public bool HasFile => _transfer.SavedAs is not null;

    public string StatusText => (_transfer.State, _transfer.IsSending) switch
    {
        (TransferState.WaitingForThem, _) => "Waiting for them to allow",
        (TransferState.Asking, true) => "They want a copy of this file",
        (TransferState.Asking, false) => "They want to send you this file",
        (TransferState.Running, true) => $"Sending… {Percent:0}%",
        (TransferState.Running, false) => $"Receiving… {Percent:0}%",
        (TransferState.Finished, true) => "Sent",
        (TransferState.Finished, false) => "Received from them",
        (TransferState.Declined, _) => "Declined",
        (TransferState.Cancelled, _) => "Cancelled",
        _ => _transfer.IsSending ? "Could not be sent" : "Could not be saved",
    };

    /// <summary>For the question: exactly what happens after "Allow".</summary>
    public string AskText => _transfer.IsSending ? $"Copy from this PC: {_transfer.Place}"
        : _transfer.Place.Length > 0 ? $"Save in: {_transfer.Place}"
        : "Save in: Downloads, DeskFerry";

    public void Refresh() => Changed("");
}

/// <summary>One line in the list of the other PC's folder.</summary>
public sealed record BrowseItem(string Name, string Path, bool IsFolder, string SizeText, string DateText, long Size);

/// <summary>Files of the open session, and on the controller the folders of the host.</summary>
public sealed class FilesViewModel : Observable
{
    private readonly FileTransfers _files;
    private readonly List<BrowseItem> _arriving = [];
    private uint _listing;

    public FilesViewModel(FileTransfers files, Func<Action, Task> onUi)
    {
        _files = files;
        files.Changed += transfer => _ = onUi(() => Show(transfer));
        files.Listed += listing => _ = onUi(() => Show(listing));
        UpCommand = new Command(() => OpenAsync(Parent(Path)), () => Path.Length > 0);
        RefreshCommand = new Command(() => OpenAsync(Path));
    }

    public Command UpCommand { get; }
    public Command RefreshCommand { get; }

    /// <summary>Newest first.</summary>
    public ObservableCollection<TransferItem> Transfers { get; } = [];

    /// <summary>Files that need a yes or no from the user of this PC.</summary>
    public ObservableCollection<TransferItem> Questions { get; } = [];

    public void Send(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            _files.Send(path);
    }

    // Folders of the host

    /// <summary>The open folder. Empty: the list of drives.</summary>
    public string Path { get => field; private set => Set(ref field, value); } = "";
    public string PathText => Path.Length == 0 ? "Drives and usual folders" : Path;
    public string BrowseNotice { get => field; private set => Set(ref field, value); } = "";
    public ObservableCollection<BrowseItem> Items { get; } = [];

    public async Task OpenAsync(string path)
    {
        Path = path;
        Changed(nameof(PathText));
        UpCommand.Refresh();
        BrowseNotice = "Loading…";
        _arriving.Clear();
        Items.Clear();
        _listing = 0;
        _listing = await _files.ListAsync(path);
    }

    public Task CopyHereAsync(BrowseItem item) => item.IsFolder ? Task.CompletedTask : _files.GetAsync(item.Path, item.Size);

    public void SendToOpenFolder(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            _files.Send(path, Path);
    }

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };

    /// <summary>The folder above. From a drive it goes back to the list of drives.</summary>
    internal static string Parent(string path)
    {
        var end = path.TrimEnd('\\').LastIndexOf('\\');
        return end < 0 ? "" : path[..(end == 2 ? 3 : end)];
    }

    private void Show(Transfer transfer)
    {
        var item = Transfers.FirstOrDefault(i => i.Transfer == transfer);
        if (item is null)
            Transfers.Insert(0, item = new TransferItem(transfer, _files));
        item.Refresh();
        if (item.IsAsking && !Questions.Contains(item))
            Questions.Add(item);
        else if (!item.IsAsking)
            Questions.Remove(item);
    }

    private void Show(FolderListing listing)
    {
        if (_listing != 0 && listing.Request != _listing)
            return; // an older answer
        _arriving.AddRange(listing.Entries.Select(e => new BrowseItem(
            e.Name, Path.Length == 0 ? e.Name : System.IO.Path.Join(Path, e.Name).Replace('/', '\\'), e.IsFolder, e.IsFolder ? "" : Size(e.Size),
            e.Modified == 0 ? "" : DateTimeOffset.FromUnixTimeSeconds(Math.Min(e.Modified, 253402300799)).LocalDateTime.ToString("g", CultureInfo.CurrentCulture), e.Size)));
        if (!listing.IsLast)
            return;
        foreach (var item in _arriving)
            Items.Add(item);
        _arriving.Clear();
        BrowseNotice = listing.Status switch
        {
            FolderStatus.Denied => "This folder cannot be opened.",
            FolderStatus.NotFound => "This folder does not exist.",
            _ => Items.Count == 0 ? "This folder is empty." : "",
        };
    }
}
