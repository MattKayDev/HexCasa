namespace HexCasa.Models;

public class RemoteAccessConfig
{
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "none"; // none, tailscale, cloudflare, nginx, custom
    public string PublicUrl { get; set; } = string.Empty; // e.g. https://nas.example.com or https://casaos.tail1234.ts.net
    public string CustomDomain { get; set; } = string.Empty;
    public int HexCasaInternalPort { get; set; } = 80;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string ProviderDisplayName => Provider switch
    {
        "tailscale" => "Tailscale",
        "cloudflare" => "Cloudflare Tunnel",
        "nginx" => "Nginx / Reverse Proxy",
        "custom" => "WireGuard / Custom",
        _ => "LAN Direct Only"
    };
}

public class TailscaleStatusInfo
{
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public string TailscaleIp { get; set; } = string.Empty;
    public string DnsName { get; set; } = string.Empty;
    public string RawStatus { get; set; } = string.Empty;
}

public class RemoteReachabilityResult
{
    public bool Reachable { get; set; }
    public int StatusCode { get; set; }
    public long LatencyMs { get; set; }
    public string Message { get; set; } = string.Empty;
}
