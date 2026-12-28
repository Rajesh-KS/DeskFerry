using DeskFerry.Core.Direct;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>The sending half with a clock and a network that the test moves by hand.</summary>
public class DirectSenderTests
{
    private readonly DirectSender _sender = new();
    private readonly List<ulong> _onTheWay = [];
    private ulong _oldest; // place in the stream
    private TimeSpan _now = TimeSpan.FromSeconds(1);
    private ulong _next;

    private void Wait(int milliseconds) => _now += TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>Sends as much as the window allows, over some time because of the budget.</summary>
    private void SendAll()
    {
        for (var quiet = 0; quiet < 5; Wait(1))
        {
            quiet++;
            while (_sender.Take(_next, _now) is var (offset, _))
            {
                if (_onTheWay.Count == 0)
                    _oldest = offset;
                _onTheWay.Add(_next++);
                quiet = 0;
            }
        }
    }

    private void Ack(params ulong[] missing)
    {
        var set = new RangeSet();
        set.Add(0, _next);
        IEnumerable<(ulong Start, ulong End)> ranges = set.Ranges;
        foreach (var gap in missing)
            ranges = ranges.SelectMany(r => r.Start <= gap && gap < r.End ? new[] { (r.Start, gap), (gap + 1, r.End) } : [r]).Where(r => r.Item1 < r.Item2);
        _sender.Acked(new Ack(TimeSpan.Zero, ulong.MaxValue / 2, [.. ranges.Reverse()]), _now);
        _onTheWay.Clear();
    }

    private void Prepare()
    {
        _sender.Write(new byte[900_000]);
        for (var i = 0; i < 3; i++)
        {
            SendAll();
            Wait(50);
            Ack();
        }

        SendAll();
    }

    private void SilentTimes(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _now = _sender.Deadline(_now)!.Value + TimeSpan.FromMilliseconds(1);
            _sender.CheckTime(_now);
        }
    }

    [Fact]
    public void A_lost_packet_makes_the_window_smaller()
    {
        Prepare();
        var before = _sender.Window;
        Wait(50);
        Ack(missing: _onTheWay[3]);
        Assert.InRange(_sender.Window / before, 0.6, 0.8);
    }

    [Fact]
    public void A_false_alarm_changes_nothing()
    {
        Prepare();
        var before = _sender.Window;
        SilentTimes(3);
        Assert.True(_sender.Window < before / 4);
        Ack(); // everything was only late
        Assert.True(_sender.Window >= before);
    }

    /// <summary>Otherwise a jam that comes with every false alarm is never noticed, and the network is flooded.</summary>
    [Fact]
    public void A_real_loss_counts_also_right_after_a_false_alarm()
    {
        Prepare();
        var before = _sender.Window;
        var lost = _onTheWay[^12];
        SilentTimes(3);
        Ack(missing: [.. Enumerable.Range(0, 12).Select(i => lost + (ulong)i)]); // the end is not known yet
        Wait(5);
        _sender.Acked(new Ack(TimeSpan.Zero, ulong.MaxValue / 2, [(lost + 11, lost + 12), (0, lost)]), _now);
        Assert.InRange(_sender.Window / before, 0.05, 0.85);
    }

    [Fact]
    public void Silence_ends_with_the_oldest_bytes_again()
    {
        Prepare();
        SilentTimes(1);
        var again = _sender.Take(_next++, _now);
        Assert.NotNull(again);
        Assert.Equal(_oldest, again!.Value.Offset);
    }
}
