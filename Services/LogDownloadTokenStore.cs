using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace HexCasa.Services;

/// <summary>
/// Issues short-lived (60s), single-use, admin-only tokens for downloading diagnostic logs
/// via /api/logs/download/{token}.
/// </summary>
public class LogDownloadTokenStore
{
    private static readonly TimeSpan TokenTtl = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, DateTime> _tokens = new(StringComparer.Ordinal);

    public string Issue(CasaOsSessionState session)
    {
        if (session is null || !session.IsAdmin)
            throw new UnauthorizedAccessException("Administrator privileges are required to download diagnostic logs.");

        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _tokens[token] = DateTime.UtcNow.Add(TokenTtl);
        return token;
    }

    public bool TryConsume(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!_tokens.TryRemove(token, out var expiresAtUtc)) return false;
        return expiresAtUtc >= DateTime.UtcNow;
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _tokens)
        {
            if (kv.Value < now)
                _tokens.TryRemove(kv.Key, out _);
        }
    }
}
