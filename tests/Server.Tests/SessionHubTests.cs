using DeskFerry.Core.Protocol;
using Xunit;

namespace DeskFerry.Server.Tests;

public class SessionHubTests
{
    private readonly ManualTime _time = new();
    private readonly SessionHub _hub;
    private readonly FakePeer _controller = new(111_111_111);
    private readonly FakePeer _host = new(222_222_222);
    private readonly FakePeer _third = new(333_333_333);

    public SessionHubTests()
    {
        _hub = new SessionHub(_time);
        _hub.Add(_controller);
        _hub.Add(_host);
        _hub.Add(_third);
    }

    private uint Ask()
    {
        _hub.Connect(_controller, _host.Id);
        var session = Assert.IsType<Incoming>(Assert.Single(_host.Received())).Session;
        Assert.Equal([new ConnectPending(session, _host.Id)], _controller.Received());
        return session;
    }

    private uint Join()
    {
        var session = Ask();
        _hub.Answer(_host, session, accept: true);
        Assert.Equal([new SessionStarted(session, _controller.Id, SessionRole.Host)], _host.Received());
        Assert.Equal([new SessionStarted(session, _host.Id, SessionRole.Controller)], _controller.Received());
        return session;
    }

    /// <summary>Both sides are free when they can start a new session.</summary>
    private void AssertBothFree() => Join();

    [Fact]
    public void Shows_who_is_online()
    {
        Assert.True(_hub.IsOnline(_host.Id));
        _hub.Remove(_host);
        Assert.False(_hub.IsOnline(_host.Id));
    }

    [Fact]
    public void Data_flows_both_ways_only_after_the_host_accepts()
    {
        var session = Ask();
        Assert.Null(_hub.DataTarget(_controller, session));
        Assert.Null(_hub.DataTarget(_host, session));

        _hub.Answer(_host, session, accept: true);
        Assert.Equal(_host, _hub.DataTarget(_controller, session));
        Assert.Equal(_controller, _hub.DataTarget(_host, session));
    }

    [Fact]
    public void The_controller_cannot_accept_for_the_host()
    {
        var session = Ask();
        _hub.Answer(_controller, session, accept: true);
        _hub.Answer(_third, session, accept: true);
        Assert.Null(_hub.DataTarget(_controller, session));
        Assert.Empty(_controller.Received());
    }

    [Fact]
    public void A_stranger_cannot_reach_into_a_session()
    {
        var session = Join();
        Assert.Null(_hub.DataTarget(_third, session));
        _hub.End(_third, session);
        Assert.Equal(_host, _hub.DataTarget(_controller, session));
        Assert.Null(_hub.DataTarget(_controller, session + 1));
    }

    [Fact]
    public void Decline_tells_the_controller_and_frees_both()
    {
        var session = Ask();
        _hub.Answer(_host, session, accept: false);
        Assert.Equal([new ConnectFailed(_host.Id, ConnectFailure.Declined)], _controller.Received());
        Assert.Empty(_host.Received());
        AssertBothFree();
    }

    [Fact]
    public void No_answer_in_30_seconds_counts_as_no()
    {
        var session = Ask();
        _time.Advance(29.9);
        _hub.ExpirePending();
        Assert.Empty(_controller.Received());

        _time.Advance(0.2);
        _hub.ExpirePending();
        Assert.Equal([new ConnectFailed(_host.Id, ConnectFailure.TimedOut)], _controller.Received());
        Assert.Equal([new SessionEnded(session, EndReason.TimedOut)], _host.Received());

        _hub.Answer(_host, session, accept: true); // pressed Accept a moment too late
        Assert.Null(_hub.DataTarget(_controller, session));
        AssertBothFree();
    }

    [Fact]
    public void An_accepted_session_does_not_time_out()
    {
        var session = Join();
        _time.Advance(3600);
        _hub.ExpirePending();
        Assert.Equal(_host, _hub.DataTarget(_controller, session));
    }

    [Fact]
    public void The_controller_can_cancel_while_waiting()
    {
        var session = Ask();
        _hub.End(_controller, session);
        Assert.Equal([new SessionEnded(session, EndReason.Ended)], _host.Received());
        Assert.Equal([new SessionEnded(session, EndReason.Ended)], _controller.Received());
        AssertBothFree();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Either_side_can_end_the_session(bool hostEnds)
    {
        var session = Join();
        _hub.End(hostEnds ? _host : _controller, session);
        Assert.Equal([new SessionEnded(session, EndReason.Ended)], _host.Received());
        Assert.Equal([new SessionEnded(session, EndReason.Ended)], _controller.Received());
        Assert.Null(_hub.DataTarget(_controller, session));
        AssertBothFree();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Losing_one_side_ends_the_session_for_the_other(bool hostLeaves)
    {
        var session = Join();
        var (gone, left) = hostLeaves ? (_host, _controller) : (_controller, _host);
        _hub.Remove(gone);
        Assert.Equal([new SessionEnded(session, EndReason.ConnectionLost)], left.Received());

        _hub.Add(gone);
        AssertBothFree();
    }

    [Fact]
    public void A_host_that_leaves_before_answering_is_offline_for_the_controller()
    {
        Ask();
        _hub.Remove(_host);
        Assert.Equal([new ConnectFailed(_host.Id, ConnectFailure.Offline)], _controller.Received());
    }

    [Fact]
    public void A_controller_that_leaves_before_the_answer_closes_the_question()
    {
        var session = Ask();
        _hub.Remove(_controller);
        Assert.Equal([new SessionEnded(session, EndReason.ConnectionLost)], _host.Received());
    }

    [Fact]
    public void Offline_unknown_and_own_ids_are_refused()
    {
        _hub.Remove(_host);
        _hub.Connect(_controller, _host.Id);
        _hub.Connect(_controller, _controller.Id);
        Assert.Equal([
            new ConnectFailed(_host.Id, ConnectFailure.Offline),
            new ConnectFailed(_controller.Id, ConnectFailure.OwnId),
        ], _controller.Received());
    }

    [Fact]
    public void A_pc_can_be_in_only_one_session()
    {
        Join();
        _hub.Connect(_third, _host.Id);
        _hub.Connect(_third, _controller.Id);
        _hub.Connect(_host, _third.Id);
        Assert.Equal([
            new ConnectFailed(_host.Id, ConnectFailure.Busy),
            new ConnectFailed(_controller.Id, ConnectFailure.Busy),
        ], _third.Received());
        Assert.Equal([new ConnectFailed(_third.Id, ConnectFailure.Busy)], _host.Received());
    }

    [Fact]
    public void The_same_device_opened_again_replaces_the_old_connection()
    {
        var session = Join();
        var again = new FakePeer(_host.Id.Value);
        _hub.Add(again);
        Assert.Equal(ErrorCode.Replaced, _host.ClosedWith);
        Assert.Equal([new SessionEnded(session, EndReason.ConnectionLost)], _controller.Received());

        _hub.Remove(_host); // the old connection finishes closing after the new one is in
        Assert.True(_hub.IsOnline(again.Id));
    }
}
