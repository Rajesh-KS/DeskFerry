using System.Net;
using System.Net.Sockets;

namespace DeskFerry.Server;

/// <summary>A token bucket per key: short bursts are fine, the average rate is limited.</summary>
public sealed class RateLimiter(double perSecond, double burst, TimeProvider time)
{
    private static readonly TimeSpan CleanUpEvery = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (double Tokens, long At)> _buckets = [];
    private long _cleanedAt = time.GetTimestamp();

    public int Count { get { lock (_lock) return _buckets.Count; } }

    /// <summary>Takes one token, or returns false and takes nothing.</summary>
    public bool TryTake(string key)
    {
        lock (_lock)
        {
            var tokens = Tokens(key);
            if (tokens < 1)
                return false;
            _buckets[key] = (tokens - 1, time.GetTimestamp());
            return true;
        }
    }

    /// <summary>Always takes the tokens and returns how long the caller must pause to keep to the rate.</summary>
    public TimeSpan Reserve(string key, double amount)
    {
        lock (_lock)
        {
            var tokens = Tokens(key) - amount;
            _buckets[key] = (tokens, time.GetTimestamp());
            return tokens >= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(-tokens / perSecond);
        }
    }

    /// <summary>
    /// The key for an address. An IPv6 customer usually controls a whole /64, so those count as one.
    /// </summary>
    public static string GroupOf(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        var bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new IPAddress(bytes).ToString();
    }

    private double Tokens(string key)
    {
        if (time.GetElapsedTime(_cleanedAt) >= CleanUpEvery)
        {
            _cleanedAt = time.GetTimestamp();
            foreach (var (old, bucket) in _buckets)
                if (Refilled(bucket) >= burst)
                    _buckets.Remove(old);
        }

        return _buckets.TryGetValue(key, out var found) ? Refilled(found) : burst;
    }

    private double Refilled((double Tokens, long At) bucket) =>
        Math.Min(burst, bucket.Tokens + time.GetElapsedTime(bucket.At).TotalSeconds * perSecond);
}
