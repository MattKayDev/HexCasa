using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace HexCasa.Services;

public record FileTransferGrant(
    string ServerUrl,
    string AccessToken,
    string FilePath,
    bool IsDemoMode,
    DateTime ExpiresAtUtc);

/// <summary>
/// Issues short-lived, cryptographically random tokens so the browser can stream
/// file downloads and image previews through HexCasa's /api/files/download/{token}
/// proxy without exposing CasaOS JWTs in URLs or buffering large files over SignalR.
/// </summary>
public class FileDownloadTokenStore
{
    private readonly ConcurrentDictionary<string, FileTransferGrant> _grants = new();

    public string Issue(CasaOsSessionState session, string filePath, TimeSpan? ttl = null)
    {
        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _grants[token] = new FileTransferGrant(
            session.ServerUrl.TrimEnd('/'),
            session.AccessToken,
            filePath,
            session.IsDemoMode,
            DateTime.UtcNow.Add(ttl ?? TimeSpan.FromMinutes(3)));
        return token;
    }

    public bool TryGet(string token, out FileTransferGrant? grant)
    {
        grant = null;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!_grants.TryGetValue(token, out var found)) return false;
        if (found.ExpiresAtUtc < DateTime.UtcNow)
        {
            _grants.TryRemove(token, out _);
            return false;
        }
        grant = found;
        return true;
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
