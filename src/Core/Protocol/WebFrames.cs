using System.Diagnostics;
using System.Net.WebSockets;

namespace DeskFerry.Core.Protocol;

/// <summary>
/// Frames over a WebSocket, for a server on the web. Each binary message is u8 type and payload.
/// Ping and Pong are the texts "ping" and "pong", which Cloudflare answers without waking the server.
/// </summary>
public sealed class WebFrames(WebSocket socket) : IFrames
{
    // The server is shared and closes connections that send much more than this.
    private const double BytesPerSecond = 3 * 1024 * 1024, Burst = 4 * 1024 * 1024;

    private readonly SemaphoreSlim _writing = new(1, 1);
    private double _free = Burst;
    private long _countedAt = Stopwatch.GetTimestamp();

    public async ValueTask<Frame?> ReadAsync(int maxPayload, CancellationToken ct)
    {
        var buffer = new byte[Math.Min(maxPayload + 1, 4096)];
        var length = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            if (part.MessageType == WebSocketMessageType.Close)
                return null;
            length += part.Count;
            if (part.EndOfMessage)
            {
                if (part.MessageType == WebSocketMessageType.Text)
                    return buffer.AsSpan(0, length).SequenceEqual("pong"u8) ? new Pong().Encode() : throw new ProtocolException("Unknown text.");
                return length > 0 ? new Frame(buffer[0], buffer[1..length]) : throw new ProtocolException("An empty message.");
            }

            if (length == maxPayload + 1)
                throw new ProtocolException("The message is too long.");
            if (length == buffer.Length)
                Array.Resize(ref buffer, maxPayload + 1);
        }
    }

    public async ValueTask WriteAsync(Frame frame, CancellationToken ct)
    {
        await _writing.WaitAsync(ct);
        try
        {
            if (frame.Type == Ping.Type)
            {
                await socket.SendAsync("ping"u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, ct);
                return;
            }

            await KeepPaceAsync(frame.Payload.Length, ct);
            await socket.SendAsync((byte[])[frame.Type, .. frame.Payload], WebSocketMessageType.Binary, endOfMessage: true, ct);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async ValueTask KeepPaceAsync(int bytes, CancellationToken ct)
    {
        var now = Stopwatch.GetTimestamp();
        _free = Math.Min(Burst, _free + Stopwatch.GetElapsedTime(_countedAt, now).TotalSeconds * BytesPerSecond) - bytes;
        _countedAt = now;
        if (_free < 0)
            await Task.Delay(TimeSpan.FromSeconds(-_free / BytesPerSecond), ct);
    }
}
