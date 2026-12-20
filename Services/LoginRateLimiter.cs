using System.Collections.Concurrent;

namespace HexCasa.Services;

/// <summary>
/// Per-IP and per-username login rate limiter with exponential backoff lockout
/// to protect CasaOS and HexCasa-local login flows against brute-force attacks.
/// </summary>
public class LoginRateLimiter
{
    private const int FreeAttempts = 5;
    private const int MaxBuckets = 4096;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(15);

    private sealed class Bucket
    {
        public int Failures;
        public DateTime WindowStartUtc = DateTime.UtcNow;
        public DateTime LockedUntilUtc = DateTime.MinValue;
    }

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    public (bool Allowed, TimeSpan RetryAfter) CheckAllowed(string? clientIp, string? username)
    {
        var now = DateTime.UtcNow;
        TimeSpan maxWait = TimeSpan.Zero;

        foreach (var key in GetKeys(clientIp, username))
        {
            if (!_buckets.TryGetValue(key, out var bucket)) continue;
            lock (bucket)
            {
                if (bucket.LockedUntilUtc > now)
                {
                    var wait = bucket.LockedUntilUtc - now;
                    if (wait > maxWait) maxWait = wait;
                }
                else if (now - bucket.WindowStartUtc > Window)
                {
                    bucket.Failures = 0;
                    bucket.WindowStartUtc = now;
                }
            }
        }

        return maxWait > TimeSpan.Zero ? (false, maxWait) : (true, TimeSpan.Zero);
    }

    public void RecordFailure(string? clientIp, string? username)
    {
        var now = DateTime.UtcNow;
        PruneExpired(now);

        foreach (var key in GetKeys(clientIp, username))
        {
            var bucket = _buckets.GetOrAdd(key, _ => new Bucket { WindowStartUtc = now });
            lock (bucket)
            {
                if (now - bucket.WindowStartUtc > Window && bucket.LockedUntilUtc <= now)
                {
                    bucket.Failures = 0;
                    bucket.WindowStartUtc = now;
                }

                bucket.Failures++;
                if (bucket.Failures >= FreeAttempts)
                {
                    var exponent = Math.Min(bucket.Failures - FreeAttempts, 5);
                    var lockSeconds = 30 * (1 << exponent); // 30s, 60s, 120s, 240s, 480s, 960s (capped at 15m)
                    var duration = TimeSpan.FromSeconds(lockSeconds);
                    if (duration > MaxLockout) duration = MaxLockout;
                    bucket.LockedUntilUtc = now.Add(duration);
                }
            }
        }
    }

    public void RecordSuccess(string? clientIp, string? username)
    {
        foreach (var key in GetKeys(clientIp, username))
        {
            _buckets.TryRemove(key, out _);
        }
    }

    private void PruneExpired(DateTime now)
    {
        if (_buckets.Count < 128) return;

        foreach (var kv in _buckets)
        {
            bool expired;
            lock (kv.Value)
            {
                expired = kv.Value.LockedUntilUtc <= now && (now - kv.Value.WindowStartUtc) > Window;
            }
            if (expired)
                _buckets.TryRemove(kv.Key, out _);
        }

        // Hard safety cap against memory exhaustion from high-cardinality sprays
        if (_buckets.Count > MaxBuckets)
        {
            var toDrop = _buckets.Count - MaxBuckets;
            foreach (var kv in _buckets)
            {
                if (toDrop-- <= 0) break;
                _buckets.TryRemove(kv.Key, out _);
            }
        }
    }

    private static IEnumerable<string> GetKeys(string? clientIp, string? username)
    {
        var hasIp = !string.IsNullOrWhiteSpace(clientIp);
        var hasUser = !string.IsNullOrWhiteSpace(username);
        var normIp = hasIp ? clientIp!.Trim() : string.Empty;
        var normUser = hasUser ? username!.Trim().ToLowerInvariant() : string.Empty;

        if (hasIp)
        {
            // Throttle overall IP and (IP, username) pair so a remote attacker cannot lock out
            // local LAN logins for a known username like "admin".
            yield return $"ip:{normIp}";
            if (hasUser)
                yield return $"ipuser:{normIp}:{normUser}";
        }
        else if (hasUser)
        {
            yield return $"user:{normUser}";
        }
    }
}
