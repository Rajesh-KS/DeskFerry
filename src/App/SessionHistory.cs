using System.IO;
using System.Text.Json;
using DeskFerry.Core.Protocol;

namespace DeskFerry.App;

/// <param name="IsHost">True if the other PC connected to this one.</param>
public sealed record PastSession(DateTimeOffset Start, TimeSpan Length, string PeerId, string PeerName, bool IsHost, SessionMode Mode);

/// <summary>The sessions of this PC, one JSON line for each. The file never leaves the PC.</summary>
public sealed class SessionHistory
{
    private const int Keep = 1000;
    private readonly string _file;
    private readonly List<PastSession> _all = [];

    public SessionHistory(string folder)
    {
        _file = Path.Combine(folder, "history.jsonl");
        if (!File.Exists(_file))
            return;
        foreach (var line in File.ReadLines(_file))
        {
            try
            {
                if (JsonSerializer.Deserialize<PastSession>(line) is { PeerId: not null } session)
                    _all.Add(session);
            }
            catch (JsonException)
            {
                // a damaged line: the others are still good
            }
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<PastSession> All => [.. _all.AsEnumerable().Reverse().Take(Keep)];

    /// <summary>True if this ID has been connected to this PC before, with the right password.</summary>
    public bool WasHere(string peerId) => _all.Any(s => s.IsHost && s.PeerId == peerId);

    public void Add(PastSession session)
    {
        _all.Add(session);
        try
        {
            File.AppendAllText(_file, JsonSerializer.Serialize(session) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The session itself matters more than its line in the history.
        }
    }
}
