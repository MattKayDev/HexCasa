using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace HexCasa.Services;

public record FileTransferGrant(
    string SessionId,
    string ServerUrl,
    string AccessToken,
    string FilePath,
    DateTime ExpiresAtUtc);

/// <summary>
/// Issues short-lived, session-bound, cryptographically random tokens so the browser can stream
/// file downloads and image previews through HexCasa's /api/files/download/{token}
/// proxy without exposing CasaOS JWTs in URLs or buffering large files over SignalR.
/// </summary>
public class FileDownloadTokenStore
{
    private readonly ConcurrentDictionary<string, FileTransferGrant> _grants = new(StringComparer.Ordinal);

    public string Issue(CasaOsSessionState session, string filePath, TimeSpan? ttl = null)
    {
        SessionGuard.RequirePathAllowed(session, filePath, "download this file");
        if (string.IsNullOrWhiteSpace(session.SessionId))
            throw new UnauthorizedAccessException("An active authenticated session is required to download files.");

        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _grants[token] = new FileTransferGrant(
            session.SessionId,
            session.ServerUrl.TrimEnd('/'),
            session.AccessToken,
            filePath,
            DateTime.UtcNow.Add(ttl ?? TimeSpan.FromMinutes(3)));
        return token;
    }

    public bool TryGetForSession(string token, string? activeSessionId, out FileTransferGrant? grant)
    {
        grant = null;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(activeSessionId))
            return false;
        if (!_grants.TryGetValue(token, out var found))
            return false;
        if (found.ExpiresAtUtc < DateTime.UtcNow)
        {
            _grants.TryRemove(token, out _);
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(found.SessionId);
        var actualBytes = Encoding.UTF8.GetBytes(activeSessionId);
        if (expectedBytes.Length != actualBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            return false;
        }

        grant = found;
        return true;
    }

    public void RevokeSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        foreach (var kv in _grants)
        {
            if (string.Equals(kv.Value.SessionId, sessionId, StringComparison.Ordinal))
                _grants.TryRemove(kv.Key, out _);
        }
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _grants)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _grants.TryRemove(kv.Key, out _);
        }
    }
}
