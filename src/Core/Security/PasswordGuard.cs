namespace DeskFerry.Core.Security;

/// <summary>
/// Belongs to the host. Holds the current one-time password and counts wrong tries, also across
/// sessions, because the server or the other PC could not be trusted to count.
/// </summary>
/// <param name="access">
/// The stretched access password, see <see cref="AccessPassword"/>. It stays the same, so after each
/// block the next one is longer.
/// </param>
public sealed class PasswordGuard(TimeProvider time, string? access = null)
{
    public const int MaxTries = 5;
    public static readonly TimeSpan BlockTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LongestBlock = TimeSpan.FromHours(4);

    private readonly Lock _lock = new();
    private string _password = access ?? OneTimePassword.Create();
    private TimeSpan _blockTime = BlockTime;
    private int _wrong;
    private long _blockedAt;

    /// <summary>The password or the block changed. Can come from any thread.</summary>
    public event Action? Changed;

    public string Password { get { lock (_lock) return _password; } }

    public int TriesLeft
    {
        get
        {
            lock (_lock)
            {
                EndBlockIfOver();
                return MaxTries - _wrong;
            }
        }
    }

    /// <summary>While this is true, no request and no password is accepted.</summary>
    public bool IsBlocked => TriesLeft == 0;

    public void Wrong()
    {
        lock (_lock)
        {
            EndBlockIfOver();
            if (_wrong == MaxTries || ++_wrong < MaxTries)
                return;
            _blockedAt = time.GetTimestamp();
            if (access is null)
                _password = OneTimePassword.Create();
        }

        Changed?.Invoke();
    }

    /// <summary>The password was used. A one-time password will not work again.</summary>
    public void Right() => Renew();

    /// <summary>New password, all tries back, no block. Also for the "new password" button.</summary>
    public void Renew()
    {
        lock (_lock)
        {
            _wrong = 0;
            _blockTime = BlockTime;
            if (access is null)
                _password = OneTimePassword.Create();
        }

        Changed?.Invoke();
    }

    private void EndBlockIfOver()
    {
        if (_wrong != MaxTries || time.GetElapsedTime(_blockedAt) < _blockTime)
            return;
        _wrong = 0;
        if (access is not null)
            _blockTime = _blockTime * 3 < LongestBlock ? _blockTime * 3 : LongestBlock;
    }
}
