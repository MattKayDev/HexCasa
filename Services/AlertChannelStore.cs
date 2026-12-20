using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace HexCasa.Services;

public class AlertChannel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    /// <summary>discord | pushover | ntfy | webhook</summary>
    public string Provider { get; set; } = "discord";
    public bool Enabled { get; set; } = true;

    // Discord / Custom Webhook / ntfy server URL
    public string EndpointUrl { get; set; } = string.Empty;
    // ntfy topic or Pushover App Token
    public string TokenOrTopic { get; set; } = string.Empty;
    // Pushover User Key or optional ntfy Bearer token
    public string UserKeyOrSecret { get; set; } = string.Empty;

    public string ProviderDisplayName => Provider.ToLowerInvariant() switch
    {
        "discord" => "Discord",
        "pushover" => "Pushover",
        "ntfy" => "ntfy",
        _ => "Custom Webhook"
    };
}

public class AlertRulesConfig
{
    public bool Enabled { get; set; } = true;
    public int CheckIntervalMinutes { get; set; } = 5;
    public int CooldownMinutes { get; set; } = 30;

    public bool CpuAlertEnabled { get; set; } = true;
    public int CpuThresholdPercent { get; set; } = 90;

    public bool MemAlertEnabled { get; set; } = true;
    public int MemThresholdPercent { get; set; } = 90;

    public bool DiskAlertEnabled { get; set; } = true;
    public int DiskThresholdPercent { get; set; } = 85;

    public bool TempAlertEnabled { get; set; } = true;
    public int TempThresholdCelsius { get; set; } = 50;

    public bool StoppedAppAlertEnabled { get; set; } = true;

    public bool QuietHoursEnabled { get; set; }
    public int QuietStartHour { get; set; } = 23;
    public int QuietEndHour { get; set; } = 7;
}

public class AlertHistoryEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    /// <summary>info | warning | critical</summary>
    public string Severity { get; set; } = "info";
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string DeliverySummary { get; set; } = string.Empty;
}

public class AlertConfigDocument
{
    public AlertRulesConfig Rules { get; set; } = new();
    public List<AlertChannel> Channels { get; set; } = new();
    public List<AlertHistoryEntry> History { get; set; } = new();
}

/// <summary>
/// Persists Smart Alert rules, notification channels (Discord, Pushover, ntfy, Custom Webhook),
/// and recent alert delivery history to /app/data/alerts.json.
/// </summary>
public class AlertChannelStore
{
    private const string ProtectedPrefix = "dp:";
    private readonly string _filePath;
    private readonly IDataProtector _protector;
    private readonly object _lock = new();
    private AlertConfigDocument _doc = new();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public AlertChannelStore(IWebHostEnvironment env, IDataProtectionProvider dpProvider)
    {
        _protector = dpProvider.CreateProtector("HexCasa.AlertChannelStore.Secrets.v1");
        var dataDir = Directory.Exists("/app/data")
            ? "/app/data"
            : Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _filePath = Path.Combine(dataDir, "alerts.json");
        Load();
    }

    public AlertConfigDocument GetSnapshot(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "view alert configuration");
        return GetSnapshotInternal();
    }

    internal AlertConfigDocument GetSnapshotInternal()
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(_doc);
            return JsonSerializer.Deserialize<AlertConfigDocument>(json) ?? new();
        }
    }

    public void SaveRules(CasaOsSessionState session, AlertRulesConfig rules)
    {
        SessionGuard.RequireAdmin(session, "save alert rules");
        lock (_lock)
        {
            _doc.Rules = rules;
            Save();
        }
    }

    public (bool Ok, string Message) UpsertChannel(CasaOsSessionState session, AlertChannel ch)
    {
        SessionGuard.RequireAdmin(session, "manage alert channels");
        ch.Name = ch.Name.Trim();
        ch.Provider = ch.Provider.Trim().ToLowerInvariant();
        ch.EndpointUrl = ch.EndpointUrl.Trim();
        ch.TokenOrTopic = ch.TokenOrTopic.Trim();
        ch.UserKeyOrSecret = ch.UserKeyOrSecret.Trim();

        if (string.IsNullOrWhiteSpace(ch.Name))
            return (false, "Channel name is required.");

        switch (ch.Provider)
        {
            case "discord":
            case "webhook":
            {
                var (okUrl, errUrl) = SsrfGuard.ValidateUrlSyntax(ch.EndpointUrl, SsrfGuard.AllowPrivateWebhooks);
                if (!okUrl) return (false, errUrl ?? "Invalid webhook URL.");
                break;
            }
            case "pushover":
                if (string.IsNullOrWhiteSpace(ch.TokenOrTopic) || string.IsNullOrWhiteSpace(ch.UserKeyOrSecret))
                    return (false, "Pushover requires both an App API Token and a User Key.");
                break;
            case "ntfy":
            {
                if (string.IsNullOrWhiteSpace(ch.EndpointUrl)) ch.EndpointUrl = "https://ntfy.sh";
                var (okUrl, errUrl) = SsrfGuard.ValidateUrlSyntax(ch.EndpointUrl, SsrfGuard.AllowPrivateWebhooks);
                if (!okUrl) return (false, errUrl ?? "Invalid ntfy server URL.");
                if (string.IsNullOrWhiteSpace(ch.TokenOrTopic))
                    return (false, "ntfy requires a Topic name.");
                break;
            }
        }

        lock (_lock)
        {
            var idx = _doc.Channels.FindIndex(c => c.Id == ch.Id);
            if (idx >= 0) _doc.Channels[idx] = ch;
            else _doc.Channels.Add(ch);
            Save();
        }
        return (true, $"Saved {ch.ProviderDisplayName} channel '{ch.Name}'.");
    }

    public void ToggleChannel(CasaOsSessionState session, string id, bool enabled)
    {
        SessionGuard.RequireAdmin(session, "toggle alert channels");
        lock (_lock)
        {
            var ch = _doc.Channels.FirstOrDefault(c => c.Id == id);
            if (ch is not null)
            {
                ch.Enabled = enabled;
                Save();
            }
        }
    }

    public void DeleteChannel(CasaOsSessionState session, string id)
    {
        SessionGuard.RequireAdmin(session, "delete alert channels");
        lock (_lock)
        {
            if (_doc.Channels.RemoveAll(c => c.Id == id) > 0)
                Save();
        }
    }

    public void AddHistory(CasaOsSessionState session, AlertHistoryEntry entry)
    {
        SessionGuard.RequireAdmin(session, "record alert history");
        AddHistoryInternal(entry);
    }

    internal void AddHistoryInternal(AlertHistoryEntry entry)
    {
        lock (_lock)
        {
            _doc.History.Insert(0, entry);
            if (_doc.History.Count > 50)
                _doc.History.RemoveRange(50, _doc.History.Count - 50);
            Save();
        }
    }

    public void ClearHistory(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "clear alert history");
        lock (_lock)
        {
            _doc.History.Clear();
            Save();
        }
    }

    private string ProtectSecret(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.StartsWith(ProtectedPrefix, StringComparison.Ordinal)) return value;
        return ProtectedPrefix + _protector.Protect(value);
    }

    private string UnprotectSecret(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (!value.StartsWith(ProtectedPrefix, StringComparison.Ordinal)) return value;
        try
        {
            return _protector.Unprotect(value[ProtectedPrefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<AlertConfigDocument>(json) ?? new();
            foreach (var ch in loaded.Channels)
            {
                ch.EndpointUrl = UnprotectSecret(ch.EndpointUrl);
                ch.TokenOrTopic = UnprotectSecret(ch.TokenOrTopic);
                ch.UserKeyOrSecret = UnprotectSecret(ch.UserKeyOrSecret);
            }
            _doc = loaded;
        }
        catch
        {
            _doc = new();
        }
    }

    private void Save()
    {
        try
        {
            var toPersist = new AlertConfigDocument
            {
                Rules = _doc.Rules,
                History = _doc.History,
                Channels = _doc.Channels.Select(c => new AlertChannel
                {
                    Id = c.Id,
                    Name = c.Name,
                    Provider = c.Provider,
                    Enabled = c.Enabled,
                    EndpointUrl = ProtectSecret(c.EndpointUrl),
                    TokenOrTopic = ProtectSecret(c.TokenOrTopic),
                    UserKeyOrSecret = ProtectSecret(c.UserKeyOrSecret)
                }).ToList()
            };
            File.WriteAllText(_filePath, JsonSerializer.Serialize(toPersist, JsonOpts));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch { }
    }
}
