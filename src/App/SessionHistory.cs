using System.IO;
using DeskFerry.Core.Protocol;

namespace DeskFerry.App;

/// <param name="IsHost">True if the other PC connected to this one.</param>
public sealed record PastSession(DateTimeOffset Start, TimeSpan Length, string PeerId, string PeerName, bool IsHost, SessionMode Mode, bool WasUnattended = false);

/// <summary>Someone typed a wrong password for this PC.</summary>
public sealed record WrongTry(DateTimeOffset At, string PeerId, string PeerName, bool WasAccessPassword)
{
    public string Who => PeerName.Length > 0 ? $"{PeerId}   {PeerName}" : PeerId;
    public string What => WasAccessPassword ? "Wrong access password" : "Wrong one-time password";
    public string When => At.LocalDateTime.ToString("g");
}

/// <summary>One line on the history page.</summary>
public sealed record HistoryItem(string Who, string What, string When, string Length)
{
    public static HistoryItem From(PastSession s) => new(
        s.PeerName.Length > 0 ? $"{s.PeerId}   {s.PeerName}" : s.PeerId,
        (s.IsHost ? "Connected to this PC" : "You connected") + ", " + s.Mode switch
        {
            SessionMode.RemoteControl => "remote control",
            SessionMode.ViewOnly => "view only",
            SessionMode.FilesOnly => "files only",
            _ => "chat only",
        } + (s.WasUnattended ? ", with the access password" : ""),
        s.Start.LocalDateTime.ToString("g"),
        s.Length.TotalMinutes < 1 ? $"{s.Length.TotalSeconds:0} s" : $"{(int)s.Length.TotalHours}:{s.Length.Minutes:00}:{s.Length.Seconds:00}");
}

/// <summary>The sessions of this PC, and the wrong passwords that others tried on it.</summary>
public sealed class SessionHistory(string folder)
{
    private readonly JsonLines<PastSession> _sessions = new(Path.Combine(folder, "history.jsonl"));
    private readonly JsonLines<WrongTry> _wrong = new(Path.Combine(folder, "wrong-passwords.jsonl"));

    /// <summary>Newest first.</summary>
    public IReadOnlyList<PastSession> All => _sessions.All;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<WrongTry> Wrong => _wrong.All;

    /// <summary>True if this ID has been connected to this PC before, with the right password.</summary>
    public bool WasHere(string peerId) => All.Any(s => s.IsHost && s.PeerId == peerId);

    public void Add(PastSession session) => _sessions.Add(session);

    public void Add(WrongTry wrong) => _wrong.Add(wrong);
}
