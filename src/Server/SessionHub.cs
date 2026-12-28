using System.Security.Cryptography;
using DeskFerry.Core;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Server;

/// <summary>One logged-in device. Both methods only queue work and return at once.</summary>
public interface IPeer
{
    DeviceId Id { get; }
    void Send(Message message);
    void Close(ErrorCode code);
}

/// <summary>
/// Knows who is online and who is in a session with whom. All rules about sessions are here;
/// there is no networking in this class.
/// </summary>
/// <param name="only">Sessions are possible only with this device.</param>
public sealed class SessionHub(TimeProvider time, DeviceId? only = null)
{
    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Dictionary<DeviceId, IPeer> _online = [];
    private readonly Dictionary<IPeer, Session> _sessions = []; // each session is in here twice
    private uint _lastSession = (uint)RandomNumberGenerator.GetInt32(int.MaxValue);

    private sealed class Session(uint id, IPeer controller, IPeer host, long askedAt)
    {
        public uint Id => id;
        public IPeer Controller => controller;
        public IPeer Host => host;
        public long AskedAt => askedAt;
        public bool Accepted;
        public IPeer Other(IPeer peer) => peer == controller ? host : controller;
    }

    /// <summary>If the same device is already online, the old connection is closed.</summary>
    public void Add(IPeer peer)
    {
        lock (_lock)
        {
            if (_online.TryGetValue(peer.Id, out var old))
            {
                Leave(old);
                old.Close(ErrorCode.Replaced);
            }

            _online[peer.Id] = peer;
        }
    }

    public void Remove(IPeer peer)
    {
        lock (_lock)
        {
            if (_online.TryGetValue(peer.Id, out var current) && current == peer)
                Leave(peer);
        }
    }

    public bool IsOnline(DeviceId id)
    {
        lock (_lock)
            return IsReachable(id) && _online.ContainsKey(id);
    }

    public void Connect(IPeer controller, Connect request)
    {
        var target = request.Target;
        lock (_lock)
        {
            if (target == controller.Id)
                controller.Send(new ConnectFailed(target, ConnectFailure.OwnId));
            else if (!IsReachable(target) || !_online.TryGetValue(target, out var host))
                controller.Send(new ConnectFailed(target, ConnectFailure.Offline));
            else if (_sessions.ContainsKey(controller) || _sessions.ContainsKey(host))
                controller.Send(new ConnectFailed(target, ConnectFailure.Busy));
            else
            {
                var session = new Session(++_lastSession, controller, host, time.GetTimestamp());
                _sessions.Add(controller, session);
                _sessions.Add(host, session);
                controller.Send(new ConnectPending(session.Id, target));
                host.Send(new Incoming(session.Id, controller.Id, request.Mode, request.Name, request.Access));
            }
        }
    }

    /// <summary>Answers that are late or not from the host are ignored.</summary>
    public void Answer(IPeer peer, uint sessionId, AnswerKind answer)
    {
        lock (_lock)
        {
            if (Find(peer, sessionId) is not { Accepted: false } session || session.Host != peer)
                return;

            if (answer != AnswerKind.Yes)
            {
                Free(session);
                session.Controller.Send(new ConnectFailed(peer.Id, answer == AnswerKind.Busy ? ConnectFailure.Busy : ConnectFailure.Declined));
                return;
            }

            session.Accepted = true;
            session.Host.Send(new SessionStarted(session.Id, session.Controller.Id, SessionRole.Host));
            session.Controller.Send(new SessionStarted(session.Id, session.Host.Id, SessionRole.Controller));
        }
    }

    public void End(IPeer peer, uint sessionId)
    {
        lock (_lock)
        {
            if (Find(peer, sessionId) is not { } session)
                return;
            Free(session);
            session.Controller.Send(new SessionEnded(session.Id, EndReason.Ended));
            session.Host.Send(new SessionEnded(session.Id, EndReason.Ended));
        }
    }

    /// <summary>Who gets data that <paramref name="from"/> sends, or null if it must be dropped.</summary>
    public IPeer? DataTarget(IPeer from, uint sessionId)
    {
        lock (_lock)
            return Find(from, sessionId) is { Accepted: true } session ? session.Other(from) : null;
    }

    /// <summary>Call this about once a second.</summary>
    public void ExpirePending()
    {
        lock (_lock)
        {
            foreach (var session in _sessions.Values.Distinct().ToList())
            {
                if (session.Accepted || time.GetElapsedTime(session.AskedAt) < AnswerTime)
                    continue;
                Free(session);
                session.Controller.Send(new ConnectFailed(session.Host.Id, ConnectFailure.TimedOut));
                session.Host.Send(new SessionEnded(session.Id, EndReason.TimedOut));
            }
        }
    }

    private bool IsReachable(DeviceId id) => only is null || only == id;

    private Session? Find(IPeer peer, uint sessionId) =>
        _sessions.TryGetValue(peer, out var session) && session.Id == sessionId ? session : null;

    private void Free(Session session)
    {
        _sessions.Remove(session.Controller);
        _sessions.Remove(session.Host);
    }

    private void Leave(IPeer peer)
    {
        _online.Remove(peer.Id);
        if (!_sessions.TryGetValue(peer, out var session))
            return;
        Free(session);
        session.Other(peer).Send(!session.Accepted && peer == session.Host
            ? new ConnectFailed(peer.Id, ConnectFailure.Offline)
            : new SessionEnded(session.Id, EndReason.ConnectionLost));
    }
}
