using System.Text;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Session;

/// <summary>
/// Copied text appears on the other PC too. Only what is copied during the session is shared,
/// never what was there before.
/// </summary>
public sealed class ClipboardShare : IDisposable
{
    public const int MaxBytes = 2 * 1024 * 1024;

    private readonly IClipboard _clipboard;
    private readonly Func<SessionMessage, ValueTask<bool>> _send;
    private readonly Func<bool> _isAllowed;
    private readonly MemoryStream _incoming = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private volatile string? _last;

    public ClipboardShare(IClipboard clipboard, Func<SessionMessage, ValueTask<bool>> send, Func<bool> isAllowed)
    {
        _clipboard = clipboard;
        _send = send;
        _isAllowed = isAllowed;
        clipboard.Copied += Send;
    }

    public void Dispose() => _clipboard.Copied -= Send;

    /// <exception cref="ProtocolException">The text is far too long.</exception>
    public Task HandleAsync(ClipboardPart part)
    {
        if (_incoming.Length + part.Bytes.Length > MaxBytes)
            throw new ProtocolException("The copied text is too long.");
        _incoming.Write(part.Bytes);
        if (!part.IsLast)
            return Task.CompletedTask;

        var text = Encoding.UTF8.GetString(_incoming.ToArray());
        _incoming.SetLength(0);
        if (!_isAllowed())
            return Task.CompletedTask;
        _last = text; // Windows will report it as copied; then it must not go back
        _clipboard.Set(text);
        return Task.CompletedTask;
    }

    private async void Send(string text)
    {
        if (!_isAllowed() || text == _last)
            return;
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length is 0 or > MaxBytes)
            return;
        _last = text;
        await _sending.WaitAsync(); // the parts of two texts must not mix
        try
        {
            await SendPartsAsync(bytes);
        }
        finally
        {
            _sending.Release();
        }
    }

    private async Task SendPartsAsync(byte[] bytes)
    {
        for (var start = 0; start < bytes.Length; start += ClipboardPart.MaxBytes)
        {
            var end = Math.Min(start + ClipboardPart.MaxBytes, bytes.Length);
            if (!await _send(new ClipboardPart(end == bytes.Length, bytes[start..end])))
                return;
        }
    }
}
