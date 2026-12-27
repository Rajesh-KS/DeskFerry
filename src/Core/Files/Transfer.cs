namespace DeskFerry.Core.Files;

public enum TransferState
{
    /// <summary>The other PC has to allow it.</summary>
    WaitingForThem,

    /// <summary>The user of this PC has to allow it: call <see cref="FileTransfers.AnswerAsync"/>.</summary>
    Asking,
    Running,
    Finished,
    Declined,
    Cancelled,
    Failed,
}

/// <summary>One file on its way in or out.</summary>
public sealed class Transfer
{
    internal uint Id;
    internal uint Request;
    internal string LocalPath = "";
    internal string Folder = "";
    internal long Confirmed;
    internal readonly CancellationTokenSource Stop = new();
    internal readonly SemaphoreSlim Room = new(0);

    public required string Name { get; init; }
    public required bool IsSending { get; init; }
    public long Size { get; internal set; }
    public long Done => Interlocked.Read(ref Confirmed);
    public TransferState State { get; internal set; }

    /// <summary>Shown when the user is asked: the file that would leave this PC, or the folder it would be saved in.</summary>
    public string Place => IsSending ? LocalPath : Folder;

    /// <summary>Only for received files, when they are complete.</summary>
    public string? SavedAs { get; internal set; }

    public bool IsOver => State is TransferState.Finished or TransferState.Declined or TransferState.Cancelled or TransferState.Failed;
}
