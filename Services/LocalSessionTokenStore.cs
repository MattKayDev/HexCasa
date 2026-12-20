using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace HexCasa.Services;

/// <summary>
/// Issues and validates cryptographically random, server-tracked opaque session tokens
/// for HexCasa-local users, replacing raw local user IDs in browser storage.
/// </summary>
public class LocalSessionTokenStore
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(7);

    private sealed record LocalSessionEntry(string UserId, DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, LocalSessionEntry> _sessions = new(StringComparer.Ordinal);

    public string Issue(string userId, TimeSpan? ttl = null)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User ID is required.", nameof(userId));

        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _sessions[token] = new LocalSessionEntry(userId, DateTime.UtcNow.Add(ttl ?? DefaultTtl));
        return token;
    }

    public bool TryValidate(string? token, out string userId)
    {
        userId = string.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!_sessions.TryGetValue(token, out var entry)) return false;

        if (entry.ExpiresAtUtc < DateTime.UtcNow)
        {
            _sessions.TryRemove(token, out _);
            return false;
        }

        userId = entry.UserId;
        return true;
    }

    public void RevokeToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        _sessions.TryRemove(token, out _);
    }

    public void RevokeUser(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;
        foreach (var kv in _sessions)
        {
            if (string.Equals(kv.Value.UserId, userId, StringComparison.Ordinal))
                _sessions.TryRemove(kv.Key, out _);
        }
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _sessions)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _sessions.TryRemove(kv.Key, out _);
        }
    }
}
