using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskFerry.Core.Direct;

/// <summary>
/// Carries the encrypted messages of one session: first through the server, then directly, and again
/// through the server if the direct link dies. Every message arrives once and in order, because the
/// encryption counts them.
/// </summary>
public sealed class SessionRoute : IAsyncDisposable
{
    /// <summary>The first byte of a message through the server that is for this class. The others are for the session.</summary>
    public const byte Resume = 7;

    private const int ResumeSize = 1 + 8 + 32;

    private readonly Func<byte[], ValueTask<bool>> _relay;
    private readonly Func<byte[], Task> _deliver;
    private readonly SemaphoreSlim _sending = new(1, 1), _delivering = new(1, 1);
    private readonly Queue<byte[]> _pending = []; // while the link is dead and the other PC has not said what it has
    private DirectLink? _link;
    private byte[] _resumeKey = [];
    private Task _reading = Task.CompletedTask;
    private volatile bool _sendsDirect, _receivesDirect;
    private int _hasReported;
    private bool _isBack; // everything goes through the server again, for good

    /// <param name="relay">Sends through the server. False if there is no connection.</param>
    /// <param name="deliver">Gets the messages of the other PC, one at a time and in order.</param>
    public SessionRoute(Func<byte[], ValueTask<bool>> relay, Func<byte[], Task> deliver)
    {
        _relay = relay;
        _deliver = deliver;
    }

    /// <summary>The way changed. Can come from any thread.</summary>
    public event Action? Changed;

    /// <summary>Both directions go without the server.</summary>
    public bool IsDirect => _sendsDirect && _receivesDirect;

    /// <summary>Keeps the order of the callers, as <see cref="Security.SecureSession"/> needs it.</summary>
    public async ValueTask<bool> SendAsync(byte[] message)
    {
        await _sending.WaitAsync();
        try
        {
            if (!_sendsDirect)
                return await _relay(message);
            // Never wait for the other PC here: its answer could be waiting behind the caller.
            if (_pending.Count > 0 || !await _link!.SendAsync(message))
                _pending.Enqueue(message);
            return true;
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>For every message that comes through the server, in the order of arrival.</summary>
    public async Task ReceiveRelayedAsync(byte[] message)
    {
        if (message.Length > 0 && message[0] == Resume)
            await GoBackAsync(message);
        else
            await DeliverAsync(message);
    }

    /// <summary>Nothing uses the link before <see cref="SendDirectly"/> and <see cref="ReceiveDirectly"/>.</summary>
    /// <param name="resumeKey">32 bytes to sign with, then 32 bytes for the signature of the other PC.</param>
    public void Add(DirectLink link, byte[] resumeKey)
    {
        _resumeKey = resumeKey;
        _link = link;
        link.Failed += ReportIfUsed;
    }

    /// <summary>From the next message on. Call it in the same step in which the last one was sent through the server.</summary>
    public void SendDirectly()
    {
        if (_isBack || _link is null)
            return;
        _sendsDirect = true;
        ReportIfUsed();
        Changed?.Invoke();
    }

    /// <summary>The message that is just being delivered was the last one through the server.</summary>
    /// <exception cref="Protocol.ProtocolException">There is no link.</exception>
    public void ReceiveDirectly()
    {
        if (_link is not { } link || _receivesDirect || _isBack)
            throw new Protocol.ProtocolException("There is no direct connection.");
        _receivesDirect = true;
        _reading = Task.Run(async () =>
        {
            while (await link.ReceiveAsync() is { } message)
                await DeliverAsync(message);
        });
        ReportIfUsed();
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_link is { } link)
            await link.DisposeAsync(); // does not report any more
    }

    private async Task DeliverAsync(byte[] message)
    {
        await _delivering.WaitAsync();
        try
        {
            await _deliver(message);
        }
        finally
        {
            _delivering.Release();
        }
    }

    private void ReportIfUsed()
    {
        if (_link!.IsOver && (_sendsDirect || _receivesDirect))
            _ = ReportAsync();
    }

    /// <summary>Tells the other PC once how many messages came directly, so that it can send the rest again.</summary>
    private async Task ReportAsync()
    {
        if (Interlocked.Exchange(ref _hasReported, 1) != 0)
            return;
        var message = new byte[ResumeSize];
        message[0] = Resume;
        BinaryPrimitives.WriteUInt64BigEndian(message.AsSpan(1), _link!.Received);
        Sign(message, isMine: true).CopyTo(message, 9);
        await _relay(message);
    }

    private async Task GoBackAsync(byte[] report)
    {
        // The server could invent this message, so it is signed.
        if (_isBack || _link is not { } link || report.Length != ResumeSize || !CryptographicOperations.FixedTimeEquals(report.AsSpan(9), Sign(report, isMine: false)))
            return;
        link.Stop();
        await ReportAsync();
        await _sending.WaitAsync();
        try
        {
            _isBack = true;
            foreach (var missing in link.NotReceived(BinaryPrimitives.ReadUInt64BigEndian(report.AsSpan(1))) ?? [])
                await _relay(missing);
            while (_pending.TryDequeue(out var waiting))
                await _relay(waiting);
            _sendsDirect = false;
        }
        finally
        {
            _sending.Release();
        }

        // What arrived directly comes before everything that now comes through the server.
        await _reading;
        _receivesDirect = false;
        Changed?.Invoke();
    }

    // Each side signs with its own half of the key, so a message cannot be sent back to its author.
    private byte[] Sign(byte[] message, bool isMine) =>
        HMACSHA256.HashData(_resumeKey.AsSpan(isMine ? 0 : 32, 32), message.AsSpan(0, 9));
}
