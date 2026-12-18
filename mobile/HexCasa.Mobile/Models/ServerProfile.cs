namespace HexCasa.Mobile.Models;

public class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Home Server";
    public string LocalUrl { get; set; } = string.Empty;
    public string RemoteUrl { get; set; } = string.Empty;
    public bool PreferLocalLan { get; set; } = true;
    public DateTime? LastConnectedUtc { get; set; }

    public static string NormalizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim().TrimEnd('/');
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            s = "http://" + s;
        }
        return s;
    }

    public string SummaryLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(LocalUrl)) parts.Add($"LAN: {LocalUrl}");
            if (!string.IsNullOrWhiteSpace(RemoteUrl)) parts.Add($"Remote: {RemoteUrl}");
            return parts.Count > 0 ? string.Join("  •  ", parts) : "No URLs configured";
        }
    }
}

public enum ConnectionMode
{
    None,
    LocalLan,
    Remote
}

public record ProbeResult(
    bool IsReachable,
    bool IsHexCasa,
    string? Version,
    int LatencyMs,
    string? Error);

public record ResolvedConnection(
    bool Success,
    string Url,
    ConnectionMode Mode,
    string? Version,
    int LatencyMs,
    string StatusMessage);
