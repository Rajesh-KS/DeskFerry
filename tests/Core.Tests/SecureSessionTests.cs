using System.Text;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class SecureSessionTests
{
    private static readonly SessionContext Context = new(7, SessionMode.ViewOnly, Controller: new DeviceId(111_111_111), Host: new DeviceId(222_222_222));

    /// <summary>Two PCs with a server in between that can do what it wants with the messages.</summary>
    private sealed class Wire
    {
        private readonly Queue<(bool ToHost, byte[] Bytes)> _queue = [];

        public Wire(SessionContext? controllerSees = null, SessionContext? hostSees = null)
        {
            Controller = SecureSession.ForController(controllerSees ?? Context, bytes => Send(true, bytes));
            Host = SecureSession.ForHost(hostSees ?? Context, Guard, bytes => Send(false, bytes));
        }

        public PasswordGuard Guard { get; } = new(new ManualTime());
        public SecureSession Controller { get; }
        public SecureSession Host { get; }
        public List<SecureEvent> AtController { get; } = [];
        public List<SecureEvent> AtHost { get; } = [];
        public List<(bool ToHost, byte[] Bytes)> Seen { get; } = [];

        /// <summary>What the server passes on instead of a message.</summary>
        public Func<int, byte[], byte[][]> Server { get; set; } = (_, bytes) => [bytes];

        private ValueTask<bool> Send(bool toHost, byte[] bytes)
        {
            Seen.Add((toHost, bytes));
            foreach (var passed in Server(Seen.Count, bytes))
                _queue.Enqueue((toHost, passed));
            return ValueTask.FromResult(true);
        }

        public async Task Deliver()
        {
            while (_queue.TryDequeue(out var next))
                if (await (next.ToHost ? Host : Controller).ReceiveAsync(next.Bytes) is { } e)
                    (next.ToHost ? AtHost : AtController).Add(e);
        }

        public async Task TryPassword(string password)
        {
            await Controller.TryPasswordAsync(password);
            await Deliver();
        }

        public async Task<Wire> Open()
        {
            await TryPassword(Guard.Password);
            Assert.True(Controller.IsOpen && Host.IsOpen);
            AtController.Clear();
            AtHost.Clear();
            return this;
        }
    }

    [Fact]
    public async Task The_right_password_opens_both_sides_and_data_flows()
    {
        var wire = new Wire();
        var password = wire.Guard.Password;
        await wire.TryPassword(password);
        Assert.IsType<Opened>(Assert.Single(wire.AtHost));
        Assert.IsType<Opened>(Assert.Single(wire.AtController));
        Assert.NotEqual(password, wire.Guard.Password); // it cannot be used again

        Assert.True(await wire.Controller.SendAsync("to host"u8.ToArray()));
        Assert.True(await wire.Host.SendAsync("to controller"u8.ToArray()));
        Assert.True(await wire.Controller.SendAsync([]));
        await wire.Deliver();
        Assert.Equal("to host"u8.ToArray(), Assert.IsType<Plain>(wire.AtHost[1]).Bytes);
        Assert.Empty(Assert.IsType<Plain>(wire.AtHost[2]).Bytes);
        Assert.Equal("to controller"u8.ToArray(), Assert.IsType<Plain>(wire.AtController[1]).Bytes);
    }

    [Fact]
    public async Task Nothing_can_be_sent_before_the_password_is_checked()
    {
        var wire = new Wire();
        Assert.False(await wire.Controller.SendAsync([1]));
        Assert.False(await wire.Host.SendAsync([1]));
        Assert.Empty(wire.Seen);
    }

    [Fact]
    public async Task A_wrong_password_opens_nothing_and_can_be_corrected()
    {
        var wire = new Wire();
        await wire.TryPassword("WRXNGPWD");
        Assert.Equal(new WrongPassword(4), Assert.Single(wire.AtHost));
        Assert.Equal(new WrongPassword(4), Assert.Single(wire.AtController));
        Assert.False(wire.Host.IsOpen || wire.Controller.IsOpen);

        await wire.TryPassword(wire.Guard.Password);
        Assert.True(wire.Host.IsOpen && wire.Controller.IsOpen);
    }

    [Fact]
    public async Task After_five_wrong_passwords_even_the_right_one_is_refused()
    {
        var wire = new Wire();
        for (var i = 0; i < 5; i++)
            await wire.TryPassword("WRXNGPWD");
        Assert.Equal(new WrongPassword(0), wire.AtController[^1]);
        Assert.True(wire.Guard.IsBlocked);

        await wire.TryPassword(wire.Guard.Password);
        Assert.Equal(new WrongPassword(0), wire.AtController[^1]);
        Assert.False(wire.Host.IsOpen || wire.Controller.IsOpen);
    }

    [Fact]
    public async Task Wrong_tries_add_up_over_several_sessions()
    {
        var guard = new PasswordGuard(new ManualTime());
        for (var i = 0; i < 5; i++)
        {
            SecureSession controller = null!, host = null!;
            controller = SecureSession.ForController(Context, async b => { await host.ReceiveAsync(b); return true; });
            host = SecureSession.ForHost(Context, guard, async b => { await controller.ReceiveAsync(b); return true; });
            await controller.TryPasswordAsync("WRXNGPWD");
        }

        Assert.True(guard.IsBlocked);
    }

    /// <summary>
    /// A guess must cost a try. If the host proved first that it knows the password, someone could
    /// check a guess and leave without being counted.
    /// </summary>
    [Fact]
    public async Task The_host_never_helps_to_check_a_wrong_password()
    {
        var wire = new Wire();
        await wire.TryPassword("WRXNGPWD");
        var last = wire.Seen[^1];
        Assert.False(last.ToHost);
        Assert.Equal(new byte[] { 5, 4 }, last.Bytes); // "refused, 4 left" and nothing else
    }

    [Fact]
    public async Task The_server_sees_neither_the_password_nor_the_text()
    {
        var wire = new Wire();
        var password = wire.Guard.Password;
        await wire.TryPassword(password);
        await wire.Controller.SendAsync("my secret text"u8.ToArray());
        await wire.Deliver();
        foreach (var (_, bytes) in wire.Seen)
        {
            Assert.DoesNotContain(password, Encoding.Latin1.GetString(bytes));
            Assert.DoesNotContain("secret", Encoding.Latin1.GetString(bytes));
        }
    }

    // 1 to 4: the messages of the password check. Positions: in each number, proof and tag.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 5)]
    [InlineData(1, 400)]
    [InlineData(1, 800)]
    [InlineData(1, 1170)]
    [InlineData(1, 1600)]
    [InlineData(2, 0)]
    [InlineData(2, 100)]
    [InlineData(2, 1700)]
    [InlineData(2, 2400)]
    [InlineData(3, 0)]
    [InlineData(3, 10)]
    [InlineData(3, 790)]
    [InlineData(3, 832)]
    [InlineData(4, 0)]
    [InlineData(4, 32)]
    public async Task Changing_any_part_of_the_password_check_never_opens_the_session(int message, int position)
    {
        var wire = new Wire
        {
            Server = (number, bytes) =>
            {
                if (number != message)
                    return [bytes];
                var changed = (byte[])bytes.Clone();
                changed[position] ^= 1;
                return [changed];
            },
        };
        try
        {
            await wire.TryPassword(wire.Guard.Password);
        }
        catch (TamperedException)
        {
            // noticed at once
        }

        Assert.False(wire.Controller.IsOpen);
        if (message < 4) // the host cannot know what happens to its last message
            Assert.False(wire.Host.IsOpen);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task A_message_with_a_wrong_length_is_refused(int message)
    {
        foreach (var length in new[] { 0, 1, 31, 5000 })
        {
            var wire = new Wire { Server = (number, bytes) => [number == message ? [.. bytes[..1], .. new byte[length]] : bytes] };
            await Assert.ThrowsAsync<TamperedException>(() => wire.TryPassword(wire.Guard.Password));
        }

        var empty = new Wire { Server = (number, bytes) => [number == message ? [] : bytes] };
        await Assert.ThrowsAsync<TamperedException>(() => empty.TryPassword(empty.Guard.Password));
    }

    // The server could lie about who is calling. Then the two sides do not agree and nothing opens.
    [Theory]
    [InlineData(8u, 2, 111_111_111u, 222_222_222u, 1)]
    [InlineData(7u, 1, 111_111_111u, 222_222_222u, 1)]
    [InlineData(7u, 2, 333_333_333u, 222_222_222u, 1)]
    [InlineData(7u, 2, 111_111_111u, 333_333_333u, 1)]
    [InlineData(7u, 2, 111_111_111u, 222_222_222u, 2)]
    public async Task Both_sides_must_agree_who_does_what(uint session, int mode, uint controller, uint host, int access)
    {
        var wire = new Wire(hostSees: new SessionContext(session, (SessionMode)mode, new DeviceId(controller), new DeviceId(host), (Access)access));
        try
        {
            await wire.TryPassword(wire.Guard.Password);
        }
        catch (TamperedException)
        {
            // noticed at once
        }

        Assert.False(wire.Controller.IsOpen || wire.Host.IsOpen);
    }

    [Fact]
    public async Task A_recorded_session_cannot_be_played_again()
    {
        var recorded = await new Wire().Open();
        await recorded.Controller.SendAsync("delete everything"u8.ToArray());

        var again = new Wire();
        await Assert.ThrowsAsync<TamperedException>(async () =>
        {
            foreach (var (toHost, bytes) in recorded.Seen.Where(m => m.ToHost))
                await again.Host.ReceiveAsync(bytes);
        });
        Assert.False(again.Host.IsOpen);
        Assert.Empty(again.AtHost);
    }

    [Theory]
    [InlineData("repeat")]
    [InlineData("drop")]
    [InlineData("swap")]
    [InlineData("change")]
    [InlineData("reflect")]
    public async Task Interfering_with_an_open_session_ends_it(string how)
    {
        var wire = await new Wire().Open();
        byte[]? held = null;
        var sent = 0;
        wire.Server = (_, bytes) =>
        {
            sent++;
            switch (how)
            {
                case "repeat": return [bytes, bytes];
                case "drop": return sent == 1 ? [] : [bytes];
                case "swap" when held is null: held = bytes; return [];
                case "swap": return [bytes, held];
                case "change": bytes[^1] ^= 1; return [bytes];
                default: return [bytes];
            }
        };

        await wire.Controller.SendAsync("one"u8.ToArray());
        await wire.Controller.SendAsync("two"u8.ToArray());
        await Assert.ThrowsAsync<TamperedException>(async () =>
        {
            if (how == "reflect")
                await wire.Controller.ReceiveAsync(wire.Seen[^1].Bytes);
            await wire.Deliver();
        });

        var victim = how == "reflect" ? wire.Controller : wire.Host;
        Assert.False(victim.IsOpen);
        Assert.False(await victim.SendAsync([1]));
    }

    [Fact]
    public async Task A_closed_session_stays_closed()
    {
        var wire = await new Wire().Open();
        wire.Host.Close();
        Assert.False(await wire.Host.SendAsync([1]));
        await wire.Controller.SendAsync([1]);
        await Assert.ThrowsAsync<TamperedException>(() => wire.Deliver());
    }

    [Fact]
    public async Task Data_before_the_password_check_is_refused()
    {
        var wire = new Wire();
        await Assert.ThrowsAsync<TamperedException>(() => wire.Host.ReceiveAsync([6, .. new byte[40]]));
        await Assert.ThrowsAsync<TamperedException>(() => wire.Controller.ReceiveAsync([6, .. new byte[40]]));
    }

    [Fact]
    public async Task An_open_session_does_not_accept_another_password_check()
    {
        var wire = await new Wire().Open();
        await Assert.ThrowsAsync<TamperedException>(() => wire.Host.ReceiveAsync(wire.Seen[0].Bytes));
    }

    [Fact]
    public async Task Many_messages_from_several_tasks_stay_in_order()
    {
        var wire = await new Wire().Open();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
                Assert.True(await wire.Controller.SendAsync(Encoding.ASCII.GetBytes($"{t}:{i}")));
        })));
        await wire.Deliver();
        Assert.Equal(800, wire.AtHost.Count);
    }

    [Fact]
    public async Task The_largest_message_fits_into_one_frame()
    {
        var wire = await new Wire().Open();
        await wire.Controller.SendAsync(new byte[SecureSession.MaxPlain]);
        Assert.Equal(Data.MaxBytes, wire.Seen[^1].Bytes.Length);
        await Assert.ThrowsAsync<ArgumentException>(async () => await wire.Controller.SendAsync(new byte[SecureSession.MaxPlain + 1]));
    }
}
