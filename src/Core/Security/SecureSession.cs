using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Security;

public abstract record SecureEvent;

/// <summary>Both sides know the password. From now on data is encrypted from PC to PC.</summary>
public sealed record Opened : SecureEvent;

/// <summary>At zero the host is blocked and the session should end.</summary>
public sealed record WrongPassword(int TriesLeft) : SecureEvent;

/// <summary>Decrypted data from the other PC.</summary>
public sealed record Plain(byte[] Bytes) : SecureEvent;

/// <summary>
/// The private conversation between two PCs inside a session: first the password check, then
/// encrypted data. It does not trust the server that carries the bytes.
/// </summary>
/// <remarks>Call <see cref="ReceiveAsync"/> for one message at a time, in the order of arrival.</remarks>
public sealed class SecureSession
{
    // The first byte of every message. Documented in docs/protocol.md.
    private const byte First = 1;
    private const byte Second = 2;
    private const byte Third = 3;
    private const byte Fourth = 4;
    private const byte Refused = 5;
    private const byte Secret = 6;

    public const int MaxPlain = Data.MaxBytes - 1 - SessionCipher.TagSize;

    private readonly SessionContext _context;
    private readonly PasswordGuard? _guard; // only on the host
    private readonly Func<byte[], ValueTask<bool>> _send;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private volatile PasswordHandshake? _handshake;
    private volatile SessionCipher? _cipher;
    private volatile bool _over;

    private SecureSession(SessionContext context, PasswordGuard? guard, Func<byte[], ValueTask<bool>> send)
    {
        _context = context;
        _guard = guard;
        _send = send;
    }

    public static SecureSession ForController(SessionContext context, Func<byte[], ValueTask<bool>> send) => new(context, null, send);

    public static SecureSession ForHost(SessionContext context, PasswordGuard guard, Func<byte[], ValueTask<bool>> send) => new(context, guard, send);

    public bool IsOpen => _cipher is not null && !_over;

    /// <summary>Controller only. The answer comes as <see cref="Opened"/> or <see cref="WrongPassword"/>.</summary>
    public async Task TryPasswordAsync(string password)
    {
        if (_over)
            return;
        if (_guard is not null || _handshake is not null || _cipher is not null)
            throw new InvalidOperationException("Not waiting for a password.");
        var handshake = new PasswordHandshake(SessionRole.Controller, _context, password);
        var first = handshake.First();
        _handshake = handshake;
        await SendAsync(First, first);
    }

    /// <summary>Returns false if the session is not open or the link is gone.</summary>
    /// <param name="then">Runs after this message and before the next one, if it was sent.</param>
    public async ValueTask<bool> SendAsync(byte[] plain, Action? then = null)
    {
        if (plain.Length > MaxPlain)
            throw new ArgumentException($"At most {MaxPlain} bytes fit into one message.", nameof(plain));
        await _sending.WaitAsync(); // the order of encrypting must be the order of sending
        try
        {
            if (!IsOpen || !await SendAsync(Secret, _cipher!.Encrypt(plain)))
                return false;
            then?.Invoke();
            return true;
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <exception cref="TamperedException">The session is no longer safe. Nothing more is accepted or sent.</exception>
    public async Task<SecureEvent?> ReceiveAsync(byte[] message)
    {
        try
        {
            if (_over || message.Length == 0)
                throw new TamperedException("Not a valid message.");
            var body = message[1..];
            return (message[0], IsHost: _guard is not null, IsOpen, Checking: _handshake is not null) switch
            {
                (Secret, _, IsOpen: true, _) => new Plain(_cipher!.Decrypt(body)),
                (First, IsHost: true, IsOpen: false, Checking: false) => await AnswerFirstAsync(body),
                (Third, IsHost: true, IsOpen: false, Checking: true) => await AnswerThirdAsync(body),
                (Second, IsHost: false, IsOpen: false, Checking: true) => await AnswerSecondAsync(body),
                (Fourth, IsHost: false, IsOpen: false, Checking: true) => Open(_handshake!.Finish(body)),
                (Refused, IsHost: false, IsOpen: false, Checking: true) when body.Length == 1 => GiveUp(body[0]),
                _ => throw new TamperedException("This message does not belong here."),
            };
        }
        catch (TamperedException)
        {
            _over = true;
            throw;
        }
    }

    /// <summary>Nothing more is accepted or sent.</summary>
    public void Close() => _over = true;

    private async Task<SecureEvent?> AnswerFirstAsync(byte[] first)
    {
        if (_guard!.IsBlocked)
        {
            await SendAsync(Refused, [0]);
            return new WrongPassword(0);
        }

        var handshake = new PasswordHandshake(SessionRole.Host, _context, _guard.Password);
        var second = handshake.Second(first);
        _handshake = handshake;
        await SendAsync(Second, second);
        return null;
    }

    private async Task<SecureEvent?> AnswerSecondAsync(byte[] second)
    {
        await SendAsync(Third, _handshake!.Third(second));
        return null;
    }

    private async Task<SecureEvent?> AnswerThirdAsync(byte[] third)
    {
        if (_handshake!.Fourth(third) is not var (fourth, cipher))
        {
            _guard!.Wrong();
            var left = _guard.TriesLeft;
            _handshake = null;
            await SendAsync(Refused, [(byte)left]);
            return new WrongPassword(left);
        }

        _guard!.Right();
        await SendAsync(Fourth, fourth);
        return Open(cipher);
    }

    private Opened Open(SessionCipher cipher)
    {
        _handshake = null;
        _cipher = cipher;
        return new Opened();
    }

    private WrongPassword GiveUp(byte triesLeft)
    {
        _handshake = null;
        return new WrongPassword(triesLeft);
    }

    private ValueTask<bool> SendAsync(byte kind, byte[] body) => _send([kind, .. body]);
}
