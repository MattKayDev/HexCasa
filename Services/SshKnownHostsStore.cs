using System.Security.Cryptography;
using System.Text.Json;
using Renci.SshNet.Common;

namespace HexCasa.Services;

public class KnownSshHostEntry
{
    public string HostKeyName { get; set; } = string.Empty;
    public string FingerprintSha256 { get; set; } = string.Empty;
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Persists Trust-On-First-Use (TOFU) SSH host key SHA-256 fingerprints in
/// ssh-known-hosts.json (0600 permissions) and fails closed if a known host's key changes.
/// </summary>
public class SshKnownHostsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly object _lock = new();
    private Dictionary<string, KnownSshHostEntry> _hosts;

    public SshKnownHostsStore(IWebHostEnvironment env)
    {
        var dataDir = Directory.Exists("/app/data")
            ? "/app/data"
            : Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _filePath = Path.Combine(dataDir, "ssh-known-hosts.json");
        _hosts = Load();
    }

    public static string MakeHostId(string host, int port) =>
        $"{(host ?? string.Empty).Trim().ToLowerInvariant()}:{port}";

    public static string ComputeSha256Fingerprint(byte[] hostKeyBytes)
    {
        var hash = SHA256.HashData(hostKeyBytes);
        return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
    }

    public (bool Trusted, bool FirstUse, string Fingerprint, string? ErrorMessage) VerifyOrTrustOnFirstUse(
        string host,
        int port,
        HostKeyEventArgs e)
    {
        if (e.HostKey is null || e.HostKey.Length == 0)
        {
            e.CanTrust = false;
            return (false, false, string.Empty, "SSH server presented an empty host key.");
        }

        var hostId = MakeHostId(host, port);
        var fp = ComputeSha256Fingerprint(e.HostKey);
        var keyName = e.HostKeyName ?? "unknown";

        lock (_lock)
        {
            if (_hosts.TryGetValue(hostId, out var existing))
            {
                if (string.Equals(existing.FingerprintSha256, fp, StringComparison.Ordinal) &&
                    string.Equals(existing.HostKeyName, keyName, StringComparison.Ordinal))
                {
                    existing.LastSeenUtc = DateTime.UtcNow;
                    SaveUnsafe();
                    e.CanTrust = true;
                    return (true, false, fp, null);
                }

                // Host key changed! Fail closed to block potential MITM attacks.
                e.CanTrust = false;
                var msg =
                    $"SSH HOST KEY MISMATCH for {hostId}! " +
                    $"Expected {existing.HostKeyName} ({existing.FingerprintSha256}), " +
                    $"but received {keyName} ({fp}). " +
                    "Connection refused to protect against MITM attacks. " +
                    "If the host was legitimately reinstalled or re-keyed, an admin must reset the pinned host key.";
                return (false, false, fp, msg);
            }

            _hosts[hostId] = new KnownSshHostEntry
            {
                HostKeyName = keyName,
                FingerprintSha256 = fp,
                FirstSeenUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow
            };
            SaveUnsafe();
            e.CanTrust = true;
            return (true, true, fp, null);
        }
    }

    public bool ResetHost(CasaOsSessionState session, string host, int port)
    {
        SessionGuard.RequireAdmin(session, "reset pinned SSH host keys");
        var hostId = MakeHostId(host, port);
        lock (_lock)
        {
            if (_hosts.Remove(hostId))
            {
                SaveUnsafe();
                return true;
            }
            return false;
        }
    }

    public Dictionary<string, KnownSshHostEntry> GetAll(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "view pinned SSH host keys");
        lock (_lock)
        {
            return _hosts.ToDictionary(
                kv => kv.Key,
                kv => new KnownSshHostEntry
                {
                    HostKeyName = kv.Value.HostKeyName,
                    FingerprintSha256 = kv.Value.FingerprintSha256,
                    FirstSeenUtc = kv.Value.FirstSeenUtc,
                    LastSeenUtc = kv.Value.LastSeenUtc
                },
                StringComparer.OrdinalIgnoreCase);
        }
    }

    private Dictionary<string, KnownSshHostEntry> Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, KnownSshHostEntry>>(json);
                if (parsed is not null)
                    return new Dictionary<string, KnownSshHostEntry>(parsed, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new Dictionary<string, KnownSshHostEntry>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveUnsafe()
    {
        try
        {
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_hosts, JsonOpts));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch { }
    }
}
