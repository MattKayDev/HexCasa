using System.Collections.Concurrent;
using System.Security.Cryptography;
using HexCasa.Models;

namespace HexCasa.Services;

public sealed class ServerSessionRecord
{
    public string SessionId { get; init; } = string.Empty;
    public bool IsLocalUser { get; init; }
    public string? LocalUserId { get; init; }
    public string ServerUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public long ExpiresAt { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

/// <summary>
/// Server-side session store backed by HttpOnly encrypted authentication cookies.
/// Keeps CasaOS JWTs and local session state strictly server-side so browser storage
/// and JavaScript never hold backend credentials.
/// </summary>
public class ServerSessionStore
{
    private static readonly TimeSpan DefaultSessionTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan ExchangeTicketTtl = TimeSpan.FromSeconds(30);

    private sealed record ExchangeTicketEntry(string SessionId, DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, ServerSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ExchangeTicketEntry> _tickets = new(StringComparer.Ordinal);

    public string CreateCasaOsSession(
        string serverUrl,
        string username,
        string accessToken,
        string refreshToken,
        long expiresAt,
        TimeSpan? ttl = null)
    {
        PruneExpired();
        var sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _sessions[sessionId] = new ServerSessionRecord
        {
            SessionId = sessionId,
            IsLocalUser = false,
            ServerUrl = serverUrl,
            Username = username,
            DisplayName = username,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = expiresAt,
            ExpiresAtUtc = DateTime.UtcNow.Add(ttl ?? DefaultSessionTtl)
        };
        return sessionId;
    }

    public string CreateLocalUserSession(string serverUrl, HexCasaUser user, TimeSpan? ttl = null)
    {
        PruneExpired();
        var sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _sessions[sessionId] = new ServerSessionRecord
        {
            SessionId = sessionId,
            IsLocalUser = true,
            LocalUserId = user.Id,
            ServerUrl = serverUrl,
            Username = user.Username,
            DisplayName = user.DisplayName,
            ExpiresAtUtc = DateTime.UtcNow.Add(ttl ?? DefaultSessionTtl)
        };
        return sessionId;
    }

    public bool TryGet(string? sessionId, out ServerSessionRecord? record)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        if (!_sessions.TryGetValue(sessionId, out var found)) return false;
        if (found.ExpiresAtUtc < DateTime.UtcNow)
        {
            _sessions.TryRemove(sessionId, out _);
            return false;
        }
        record = found;
        return true;
    }

    public void UpdateTokens(string? sessionId, string accessToken, string refreshToken, long expiresAt)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        if (_sessions.TryGetValue(sessionId, out var rec))
        {
            rec.AccessToken = accessToken;
            if (!string.IsNullOrWhiteSpace(refreshToken))
                rec.RefreshToken = refreshToken;
            rec.ExpiresAt = expiresAt;
        }
    }

    public void RevokeSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        _sessions.TryRemove(sessionId, out _);
    }

    public void RevokeLocalUser(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;
        foreach (var kv in _sessions)
        {
            if (kv.Value.IsLocalUser && string.Equals(kv.Value.LocalUserId, userId, StringComparison.Ordinal))
                _sessions.TryRemove(kv.Key, out _);
        }
    }

    public string MintExchangeTicket(string sessionId)
    {
        PruneExpired();
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _tickets[ticket] = new ExchangeTicketEntry(sessionId, DateTime.UtcNow.Add(ExchangeTicketTtl));
        return ticket;
    }

    public bool TryConsumeExchangeTicket(string? ticket, out string sessionId)
    {
        sessionId = string.Empty;
        if (string.IsNullOrWhiteSpace(ticket)) return false;
        if (!_tickets.TryRemove(ticket, out var entry)) return false;
        if (entry.ExpiresAtUtc < DateTime.UtcNow) return false;
        sessionId = entry.SessionId;
        return true;
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _sessions)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _sessions.TryRemove(kv.Key, out _);
        }
        foreach (var kv in _tickets)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _tickets.TryRemove(kv.Key, out _);
        }
    }
}
