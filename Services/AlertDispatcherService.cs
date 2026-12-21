using System.Text;
using System.Text.Json;

namespace HexCasa.Services;

/// <summary>
/// Dispatches HexCasa alert payloads to Discord, Pushover, ntfy, and custom JSON webhooks.
/// </summary>
public class AlertDispatcherService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly AlertChannelStore _store;
    private readonly ILogger<AlertDispatcherService> _logger;

    public AlertDispatcherService(
        IHttpClientFactory httpFactory,
        AlertChannelStore store,
        ILogger<AlertDispatcherService> logger)
    {
        _httpFactory = httpFactory;
        _store = store;
        _logger = logger;
    }

    public async Task<(bool Ok, string Message)> SendToChannelAsync(
        AlertChannel ch,
        string title,
        string message,
        string severity = "info")
    {
        try
        {
            var client = _httpFactory.CreateClient("OutboundWebhooks");
            var allowPrivate = SsrfGuard.AllowPrivateWebhooks;
            HttpResponseMessage resp;

            switch (ch.Provider.ToLowerInvariant())
            {
                case "discord":
                {
                    var (okUrl, validUri, errUrl) = await SsrfGuard.ValidateOutboundUrlAsync(ch.EndpointUrl, allowPrivate);
                    if (!okUrl || validUri is null)
                        return (false, $"{ch.Name} blocked: {errUrl}");

                    var color = severity switch
                    {
                        "critical" => 0xEF4444,
                        "warning" => 0xF59E0B,
                        _ => 0x9333EA
                    };
                    var payload = JsonSerializer.Serialize(new
                    {
                        username = "HexCasa Alerts",
                        embeds = new[]
                        {
                            new
                            {
                                title,
                                description = message,
                                color,
                                timestamp = DateTime.UtcNow.ToString("O"),
                                footer = new { text = $"HexCasa • {severity.ToUpperInvariant()}" }
                            }
                        }
                    });
                    using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                    resp = await client.PostAsync(validUri, content);
                    break;
                }
                case "pushover":
                {
                    var priority = severity == "critical" ? "1" : "0";
                    using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = ch.TokenOrTopic,
                        ["user"] = ch.UserKeyOrSecret,
                        ["title"] = title,
                        ["message"] = message,
                        ["priority"] = priority
                    });
                    resp = await client.PostAsync("https://api.pushover.net/1/messages.json", form);
                    break;
                }
                case "ntfy":
                {
                    var baseUrl = string.IsNullOrWhiteSpace(ch.EndpointUrl) ? "https://ntfy.sh" : ch.EndpointUrl.TrimEnd('/');
                    var url = $"{baseUrl}/{Uri.EscapeDataString(ch.TokenOrTopic)}";
                    var (okUrl, validUri, errUrl) = await SsrfGuard.ValidateOutboundUrlAsync(url, allowPrivate);
                    if (!okUrl || validUri is null)
                        return (false, $"{ch.Name} blocked: {errUrl}");

                    using var req = new HttpRequestMessage(HttpMethod.Post, validUri)
                    {
                        Content = new StringContent(message, Encoding.UTF8, "text/plain")
                    };
                    req.Headers.TryAddWithoutValidation("Title", title);
                    req.Headers.TryAddWithoutValidation("Priority", severity == "critical" ? "urgent" : severity == "warning" ? "high" : "default");
                    req.Headers.TryAddWithoutValidation("Tags", severity == "critical" ? "rotating_light" : severity == "warning" ? "warning" : "white_check_mark");
                    if (!string.IsNullOrWhiteSpace(ch.UserKeyOrSecret))
                        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {ch.UserKeyOrSecret}");
                    resp = await client.SendAsync(req);
                    break;
                }
                default:
                {
                    var (okUrl, validUri, errUrl) = await SsrfGuard.ValidateOutboundUrlAsync(ch.EndpointUrl, allowPrivate);
                    if (!okUrl || validUri is null)
                        return (false, $"{ch.Name} blocked: {errUrl}");

                    var payload = JsonSerializer.Serialize(new
                    {
                        app = "HexCasa",
                        severity,
                        title,
                        message,
                        timestampUtc = DateTime.UtcNow.ToString("O")
                    });
                    using var req = new HttpRequestMessage(HttpMethod.Post, validUri)
                    {
                        Content = new StringContent(payload, Encoding.UTF8, "application/json")
                    };
                    if (!string.IsNullOrWhiteSpace(ch.UserKeyOrSecret))
                        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {ch.UserKeyOrSecret}");
                    resp = await client.SendAsync(req);
                    break;
                }
            }

            using (resp)
            {
                if (resp.IsSuccessStatusCode)
                    return (true, $"Delivered to {ch.Name} ({ch.ProviderDisplayName}).");

                _logger.LogWarning("Alert channel {Channel} returned HTTP {StatusCode}", ch.Name, (int)resp.StatusCode);
                return (false, $"{ch.Name} failed (HTTP {(int)resp.StatusCode}).");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Alert delivery failed for channel {Channel}", ch.Name);
            return (false, $"{ch.Name} error: {ex.Message}");
        }
    }

    public async Task<(int Sent, int Failed, string Summary)> BroadcastAsync(
        string title,
        string message,
        string severity = "warning",
        bool respectQuietHours = true)
    {
        var snap = _store.GetSnapshotInternal();
        var rules = snap.Rules;

        if (respectQuietHours && rules.QuietHoursEnabled && IsInQuietHours(rules.QuietStartHour, rules.QuietEndHour) && severity != "critical")
        {
            _store.AddHistoryInternal(new AlertHistoryEntry
            {
                Severity = severity,
                Title = title,
                Message = message,
                DeliverySummary = "Suppressed (Quiet Hours)"
            });
            return (0, 0, "Suppressed during Quiet Hours");
        }

        var enabledChannels = snap.Channels.Where(c => c.Enabled).ToList();
        if (enabledChannels.Count == 0)
        {
            _store.AddHistoryInternal(new AlertHistoryEntry
            {
                Severity = severity,
                Title = title,
                Message = message,
                DeliverySummary = "Logged locally (no enabled channels)"
            });
            return (0, 0, "Logged locally (no enabled channels)");
        }

        int sent = 0, failed = 0;
        var results = new List<string>();
        foreach (var ch in enabledChannels)
        {
            var (ok, msg) = await SendToChannelAsync(ch, title, message, severity);
            if (ok) sent++;
            else failed++;
            results.Add(ok ? $"✓ {ch.Name}" : $"✗ {ch.Name}");
        }

        var summary = string.Join(", ", results);
        _store.AddHistoryInternal(new AlertHistoryEntry
        {
            Severity = severity,
            Title = title,
            Message = message,
            DeliverySummary = summary
        });
        return (sent, failed, summary);
    }

    private static bool IsInQuietHours(int startHour, int endHour)
    {
        var h = DateTime.Now.Hour;
        if (startHour == endHour) return false;
        return startHour < endHour
            ? (h >= startHour && h < endHour)
            : (h >= startHour || h < endHour);
    }
}
