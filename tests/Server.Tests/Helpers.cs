using System.IO;
using DeskFerry.Core;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Server.Tests;

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now.Ticks;
    public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds);
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("deskferry-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>Records what the server would send to one device.</summary>
internal sealed class FakePeer(uint id) : IPeer
{
    private readonly List<Message> _inbox = [];
    public DeviceId Id { get; } = new(id);
    public ErrorCode? ClosedWith { get; private set; }

    public void Send(Message message) => _inbox.Add(message);
    public void Close(ErrorCode code) => ClosedWith = code;

    /// <summary>Everything received since the last call.</summary>
    public Message[] Received()
    {
        var all = _inbox.ToArray();
        _inbox.Clear();
        return all;
    }
}
