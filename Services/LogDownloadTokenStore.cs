using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace HexCasa.Services;

/// <summary>
/// Issues short-lived (60s), single-use, session-bound, admin-only tokens for downloading
/// diagnostic logs via /api/logs/download/{token}.
/// </summary>
public class LogDownloadTokenStore
{
    private static readonly TimeSpan TokenTtl = TimeSpan.FromSeconds(60);

    private sealed record LogDownloadGrant(string SessionId, DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, LogDownloadGrant> _tokens = new(StringComparer.Ordinal);

    public string Issue(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "download diagnostic logs");
        if (string.IsNullOrWhiteSpace(session.SessionId))
            throw new UnauthorizedAccessException("An active authenticated session is required to download diagnostic logs.");

        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _tokens[token] = new LogDownloadGrant(session.SessionId, DateTime.UtcNow.Add(TokenTtl));
        return token;
    }

    public bool TryConsumeForSession(string? token, string? activeSessionId)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(activeSessionId))
            return false;
        if (!_tokens.TryGetValue(token, out var grant))
            return false;

        if (grant.ExpiresAtUtc < DateTime.UtcNow)
        {
            _tokens.TryRemove(token, out _);
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(grant.SessionId);
        var actualBytes = Encoding.UTF8.GetBytes(activeSessionId);
        if (expectedBytes.Length != actualBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            return false;
        }

        return _tokens.TryRemove(token, out _);
    }

    public void RevokeSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        foreach (var kv in _tokens)
        {
            if (string.Equals(kv.Value.SessionId, sessionId, StringComparison.Ordinal))
                _tokens.TryRemove(kv.Key, out _);
        }
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _tokens)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _tokens.TryRemove(kv.Key, out _);
        }
    }
}
