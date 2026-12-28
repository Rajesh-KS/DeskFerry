using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Files;

/// <summary>
/// All files of one session, in both directions. Nothing is written before the user of this PC says
/// yes, or asked for the file. A file gets its real name only when it is complete and undamaged.
/// </summary>
public sealed class FileTransfers : IAsyncDisposable
{
    private const int MaxOpen = 100;
    private const int MaxOnTheWay = 1024 * 1024;
    private const int ConfirmEvery = 256 * 1024;

    private readonly string _receiveFolder;
    private readonly Func<SessionMessage, ValueTask<bool>> _send;
    private readonly Func<bool> _isAllowed;
    private readonly Func<bool> _canBrowse;
    private readonly bool _isUnattended;
    private readonly Lock _lock = new();
    private readonly List<Transfer> _all = [];
    private readonly Dictionary<Transfer, Incoming> _incoming = [];
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly Channel<Transfer> _ready = Channel.CreateUnbounded<Transfer>();
    private readonly CancellationTokenSource _over = new();
    private readonly Task _sending;
    private uint _lastId;
    private uint _lastRequest;

    /// <param name="isAllowed">The permission for files.</param>
    /// <param name="canBrowse">On the host: the permission to look into folders. The controller leaves it out.</param>
    /// <param name="isUnattended">Nobody is at this PC to say yes, because its owner connected with the access password.</param>
    public FileTransfers(string receiveFolder, Func<SessionMessage, ValueTask<bool>> send, Func<bool> isAllowed, Func<bool>? canBrowse = null, bool isUnattended = false)
    {
        _receiveFolder = receiveFolder;
        _send = send;
        _isAllowed = isAllowed;
        _canBrowse = canBrowse ?? (() => false);
        _isUnattended = isUnattended;
        _sending = Task.Run(SendFilesAsync);
    }

    private sealed class Incoming(FileStream file)
    {
        public FileStream File => file;
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Received;
        public long Reported;
    }

    /// <summary>A transfer is new or changed. Can come from any thread.</summary>
    public event Action<Transfer>? Changed;

    /// <summary>The answer to <see cref="ListAsync"/>. Can come from any thread.</summary>
    public event Action<FolderListing>? Listed;

    /// <summary>In the order in which they started.</summary>
    public IReadOnlyList<Transfer> All { get { lock (_lock) return [.. _all]; } }

    /// <param name="folder">A folder of the other PC, or empty for its usual folder.</param>
    public Transfer Send(string path, string folder = "")
    {
        var transfer = Outgoing(path, TransferState.WaitingForThem);
        transfer.Folder = folder;
        if (!transfer.IsOver)
            _ = OfferAsync(transfer);
        return transfer;
    }

    /// <summary>Controller: asks for the content of a folder of the host.</summary>
    public async Task<uint> ListAsync(string path)
    {
        var request = NextRequest();
        await _send(new ListFolder(request, path));
        return request;
    }

    /// <summary>Controller: asks for a file of the host. It is saved without another question.</summary>
    public async Task<Transfer> GetAsync(string path, long size)
    {
        var transfer = new Transfer { Name = FileNames.Clean(path), IsSending = false, Size = size, Request = NextRequest() };
        Add(transfer);
        await _send(new GetFile(transfer.Request, path));
        return transfer;
    }

    /// <summary>The user of this PC said yes or no to a transfer in the state <see cref="TransferState.Asking"/>.</summary>
    public async Task AnswerAsync(Transfer transfer, bool accept)
    {
        if (!Move(transfer, TransferState.Asking, accept ? TransferState.WaitingForThem : TransferState.Declined))
            return;
        if (transfer.IsSending)
            await (accept ? OfferAsync(transfer) : _send(new GetFileRefused(transfer.Request)).AsTask());
        else if (accept)
            await StartReceivingAsync(transfer);
        else
            await _send(new FileAnswer(transfer.Id, false));
        Changed?.Invoke(transfer);
    }

    public async Task CancelAsync(Transfer transfer)
    {
        if (await StopAsync(transfer, TransferState.Cancelled))
            await _send(transfer.IsSending || transfer.Id != 0 ? new FileCancel(transfer.Id, transfer.IsSending) : new GetFileRefused(transfer.Request));
    }

    /// <summary>Call this for one message at a time, in the order of arrival.</summary>
    /// <exception cref="ProtocolException">The other PC broke the rules. End the session.</exception>
    public async Task HandleAsync(SessionMessage message)
    {
        switch (message)
        {
            case FileOffer offer:
                await TakeOfferAsync(offer);
                break;
            case FileAnswer answer when Find(answer.Id, isSending: true) is { State: TransferState.WaitingForThem } transfer:
                if (Move(transfer, TransferState.WaitingForThem, answer.Accept ? TransferState.Running : TransferState.Declined) && answer.Accept)
                    _ready.Writer.TryWrite(transfer);
                Changed?.Invoke(transfer);
                break;
            case FilePart part when Find(part.Id, isSending: false) is { State: TransferState.Running } transfer:
                await WriteAsync(transfer, part.Bytes);
                break;
            case FileEnd end when Find(end.Id, isSending: false) is { State: TransferState.Running } transfer:
                await FinishAsync(transfer, end.Hash);
                break;
            case FileProgress progress when Find(progress.Id, isSending: true) is { State: TransferState.Running } transfer:
                Interlocked.Exchange(ref transfer.Confirmed, Math.Min(progress.Received, transfer.Size));
                transfer.Room.Release();
                Changed?.Invoke(transfer);
                break;
            case FileResult result when Find(result.Id, isSending: true) is { State: TransferState.Running } transfer:
                if (result.IsSaved)
                    Interlocked.Exchange(ref transfer.Confirmed, transfer.Size);
                await StopAsync(transfer, result.IsSaved ? TransferState.Finished : TransferState.Failed);
                break;
            case FileCancel cancel when Find(cancel.Id, isSending: !cancel.BySender) is { } transfer:
                await StopAsync(transfer, TransferState.Cancelled);
                break;

            case ListFolder list:
                _ = Task.Run(() => ShowFolderAsync(list)); // a sleeping disk needs seconds
                break;
            case FolderListing listing:
                Listed?.Invoke(listing);
                break;
            case GetFile get:
                await AskToSendAsync(get);
                break;
            case GetFileRefused refused:
                Transfer? waiting;
                lock (_lock)
                    waiting = _all.Find(t => t.Request == refused.Request && t.Request != 0 && !t.IsOver);
                if (waiting is not null)
                    await StopAsync(waiting, waiting.IsSending ? TransferState.Cancelled : TransferState.Declined);
                break;
        }
    }

    /// <summary>Ends everything and removes half files.</summary>
    public async ValueTask DisposeAsync()
    {
        await _over.CancelAsync();
        foreach (var transfer in All)
            await StopAsync(transfer, TransferState.Cancelled);
        await _sending;
    }

    private async Task ShowFolderAsync(ListFolder list)
    {
        await _reading.WaitAsync();
        try
        {
            var (status, entries) = _canBrowse() ? FolderReader.Read(list.Path) : (FolderStatus.Denied, []);
            foreach (var listing in FolderListing.Split(list.Request, status, entries))
                if (!await _send(listing))
                    return;
        }
        finally
        {
            _reading.Release();
        }
    }

    // Sending

    private Transfer Outgoing(string path, TransferState state)
    {
        var transfer = new Transfer { Name = FileNames.Clean(path), IsSending = true, LocalPath = path, State = state };
        try
        {
            transfer.Size = new FileInfo(path).Length;
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            transfer.State = TransferState.Failed;
        }

        if (!_isAllowed())
            transfer.State = TransferState.Failed;
        lock (_lock)
            transfer.Id = ++_lastId;
        Add(transfer);
        return transfer;
    }

    private Task OfferAsync(Transfer transfer) =>
        _send(new FileOffer(transfer.Id, transfer.Size, transfer.Request, transfer.Name, transfer.Folder)).AsTask();

    /// <summary>One file after the other.</summary>
    private async Task SendFilesAsync()
    {
        try
        {
            await foreach (var transfer in _ready.Reader.ReadAllAsync(_over.Token))
            {
                try
                {
                    await SendFileAsync(transfer, transfer.Stop.Token);
                }
                catch (OperationCanceledException)
                {
                    // cancelled by one of the two
                }
                catch (Exception e) when (IsFileProblem(e))
                {
                    if (await StopAsync(transfer, TransferState.Failed))
                        await _send(new FileCancel(transfer.Id, BySender: true));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the session is over
        }
    }

    private async Task SendFileAsync(Transfer transfer, CancellationToken stop)
    {
        await using var file = new FileStream(transfer.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[FilePart.MaxBytes];
        for (long sent = 0; sent < transfer.Size;)
        {
            while (sent + buffer.Length - transfer.Done > MaxOnTheWay)
                await transfer.Room.WaitAsync(stop);
            var count = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, transfer.Size - sent)), stop);
            if (count == 0)
                throw new EndOfStreamException(); // the file became shorter
            hash.AppendData(buffer, 0, count);
            stop.ThrowIfCancellationRequested();
            await _send(new FilePart(transfer.Id, buffer[..count]));
            sent += count;
        }

        await _send(new FileEnd(transfer.Id, hash.GetHashAndReset()));
    }

    /// <summary>Host: the controller wants a file. The user of this PC decides.</summary>
    private async Task AskToSendAsync(GetFile get)
    {
        if (!_canBrowse() || !_isAllowed() || !FileNames.IsLocalPath(get.Path) || !File.Exists(get.Path) || CountOpen() >= MaxOpen)
        {
            await _send(new GetFileRefused(get.Request));
            return;
        }

        var transfer = Outgoing(get.Path, TransferState.Asking);
        transfer.Request = get.Request;
        Changed?.Invoke(transfer);
        if (_isUnattended)
            await AnswerAsync(transfer, accept: true);
    }

    // Receiving

    private async Task TakeOfferAsync(FileOffer offer)
    {
        if (Find(offer.Id, isSending: false) is not null)
            throw new ProtocolException("This file number was used before.");

        // A file that we asked for
        Transfer? wanted;
        lock (_lock)
            wanted = offer.Request == 0 ? null : _all.Find(t => !t.IsSending && t.Id == 0 && t.Request == offer.Request && t.State == TransferState.WaitingForThem);
        if (wanted is not null)
        {
            (wanted.Id, wanted.Size) = (offer.Id, offer.Size);
            await StartReceivingAsync(wanted);
            Changed?.Invoke(wanted);
            return;
        }

        var isFolderFine = offer.Folder.Length == 0 || _canBrowse() && FileNames.IsLocalPath(offer.Folder) && Directory.Exists(offer.Folder);
        if (!_isAllowed() || !isFolderFine || CountOpen() >= MaxOpen)
        {
            await _send(new FileAnswer(offer.Id, false));
            return;
        }

        var transfer = new Transfer { Name = FileNames.Clean(offer.Name), IsSending = false, Id = offer.Id, Size = offer.Size, Folder = offer.Folder, State = TransferState.Asking };
        Add(transfer);
        if (_isUnattended)
            await AnswerAsync(transfer, accept: true);
    }

    private async Task StartReceivingAsync(Transfer transfer)
    {
        var isOpen = false;
        await _writing.WaitAsync();
        try
        {
            var folder = transfer.Folder.Length > 0 ? transfer.Folder : _receiveFolder;
            Directory.CreateDirectory(folder);
            if (!HasRoom(folder, transfer.Size))
                throw new IOException("Not enough space.");
            transfer.LocalPath = Path.Combine(folder, $"{transfer.Name}.{Guid.NewGuid():N}.part");
            _incoming[transfer] = new Incoming(new FileStream(transfer.LocalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0, useAsync: true));
            isOpen = Move(transfer, TransferState.WaitingForThem, TransferState.Running);
            if (!isOpen) // cancelled in the meantime
                await RemoveHalfFileAsync(transfer);
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            Move(transfer, TransferState.WaitingForThem, TransferState.Failed);
        }
        finally
        {
            _writing.Release();
        }

        await _send(new FileAnswer(transfer.Id, isOpen));
    }

    private static bool HasRoom(string folder, long size)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        // Nobody can say for a network folder. Then writing itself will show it.
        return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).AvailableFreeSpace > size;
    }

    private async Task WriteAsync(Transfer transfer, byte[] bytes)
    {
        long? report = null;
        var failed = false;
        await _writing.WaitAsync();
        try
        {
            if (!_incoming.TryGetValue(transfer, out var incoming))
                return;
            if (incoming.Received + bytes.Length > transfer.Size)
                throw new ProtocolException("The file is longer than promised.");
            await incoming.File.WriteAsync(bytes);
            incoming.Hash.AppendData(bytes);
            incoming.Received += bytes.Length;
            Interlocked.Exchange(ref transfer.Confirmed, incoming.Received);
            if (incoming.Received - incoming.Reported >= ConfirmEvery)
                report = incoming.Reported = incoming.Received;
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            failed = true; // for example a full disk
        }
        finally
        {
            _writing.Release();
        }

        if (failed && await StopAsync(transfer, TransferState.Failed))
            await _send(new FileResult(transfer.Id, false));
        if (report is not { } received)
            return;
        await _send(new FileProgress(transfer.Id, received));
        Changed?.Invoke(transfer);
    }

    private async Task FinishAsync(Transfer transfer, byte[] hash)
    {
        var isGood = false;
        await _writing.WaitAsync();
        try
        {
            if (!_incoming.Remove(transfer, out var incoming))
                return;
            isGood = incoming.Received == transfer.Size && incoming.Hash.GetHashAndReset().AsSpan().SequenceEqual(hash);
            await incoming.File.DisposeAsync();
            if (isGood)
            {
                transfer.SavedAs = GiveName(transfer);
                lock (_lock)
                    transfer.State = TransferState.Finished; // also when a cancel came too late
            }
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            isGood = false;
        }
        finally
        {
            _writing.Release();
        }

        if (!isGood)
            await StopAsync(transfer, TransferState.Failed);
        await _send(new FileResult(transfer.Id, isGood));
        Changed?.Invoke(transfer);
    }

    /// <summary>Renames the finished file. A file that exists already is never replaced.</summary>
    private static string GiveName(Transfer transfer)
    {
        var folder = Path.GetDirectoryName(transfer.LocalPath)!;
        for (var number = 0; ; number++)
        {
            var name = number == 0 ? transfer.Name : $"{Path.GetFileNameWithoutExtension(transfer.Name)} ({number}){Path.GetExtension(transfer.Name)}";
            var path = Path.Combine(folder, name);
            if (File.Exists(path) || Directory.Exists(path))
                continue;
            MarkAsForeign(transfer.LocalPath);
            File.Move(transfer.LocalPath, path, overwrite: false);
            return path;
        }
    }

    /// <summary>The same mark that browsers use, so that Windows warns before a program is opened.</summary>
    private static void MarkAsForeign(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            // USB sticks with FAT cannot store it
        }
    }

    // Both

    /// <summary>False if it was over already.</summary>
    private async Task<bool> StopAsync(Transfer transfer, TransferState state)
    {
        lock (_lock)
        {
            if (transfer.IsOver)
                return false;
            transfer.State = state;
        }

        await transfer.Stop.CancelAsync();
        await _writing.WaitAsync();
        try
        {
            await RemoveHalfFileAsync(transfer);
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            // nothing more to do
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke(transfer);
        return true;
    }

    /// <summary>The caller holds <see cref="_writing"/>.</summary>
    private async Task RemoveHalfFileAsync(Transfer transfer)
    {
        if (_incoming.Remove(transfer, out var incoming))
            await incoming.File.DisposeAsync();
        if (!transfer.IsSending && transfer.LocalPath.EndsWith(".part", StringComparison.Ordinal))
            File.Delete(transfer.LocalPath);
    }

    /// <summary>The user and the network can change a transfer at the same moment. Only one of them wins.</summary>
    private bool Move(Transfer transfer, TransferState from, TransferState to)
    {
        lock (_lock)
        {
            if (transfer.State != from)
                return false;
            transfer.State = to;
            return true;
        }
    }

    private Transfer? Find(uint id, bool isSending)
    {
        lock (_lock)
            return id == 0 ? null : _all.Find(t => t.Id == id && t.IsSending == isSending);
    }

    private int CountOpen()
    {
        lock (_lock)
            return _all.Count(t => !t.IsOver);
    }

    private void Add(Transfer transfer)
    {
        lock (_lock)
            _all.Add(transfer);
        Changed?.Invoke(transfer);
    }

    private uint NextRequest()
    {
        lock (_lock)
            return ++_lastRequest;
    }

    private static bool IsFileProblem(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;
}
