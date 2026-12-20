using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using HexCasa.Models;

namespace HexCasa.Services;

public class RemoteAccessService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _configPath;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly object _lock = new();

    public RemoteAccessConfig Current { get; private set; }
    public event Action? OnChange;

    public RemoteAccessService(IWebHostEnvironment env, IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
        var dataDir = Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _configPath = Path.Combine(dataDir, "remote-access.json");
        Current = Load();
    }

    private RemoteAccessConfig Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<RemoteAccessConfig>(json);
                if (cfg is not null) return cfg;
            }
        }
        catch { }
        return new RemoteAccessConfig();
    }

    public void Save(CasaOsSessionState session, RemoteAccessConfig config)
    {
        SessionGuard.RequireAdmin(session, "save remote access settings");
        config.UpdatedAt = DateTime.UtcNow;
        config.PublicUrl = (config.PublicUrl ?? string.Empty).Trim().TrimEnd('/');
        config.CustomDomain = (config.CustomDomain ?? string.Empty).Trim();
        lock (_lock)
        {
            Current = config;
            File.WriteAllText(_configPath, JsonSerializer.Serialize(config, JsonOpts));
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(_configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
        }
        OnChange?.Invoke();
    }

    public async Task<RemoteReachabilityResult> TestPublicUrlAsync(CasaOsSessionState session, string url)
    {
        SessionGuard.RequireAdmin(session, "test remote access URL");
        var result = new RemoteReachabilityResult();
        var clean = (url ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(clean))
        {
            result.Message = "Enter a remote URL to test.";
            return result;
        }
        if (!clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            clean = "https://" + clean;
        }

        var targetUrl = $"{clean}/health";
        var (urlOk, validUri, urlErr) = await SsrfGuard.ValidateOutboundUrlAsync(targetUrl, allowPrivate: false);
        if (!urlOk || validUri is null)
        {
            result.Reachable = false;
            result.Message = urlErr ?? "URL is blocked by SSRF policy.";
            return result;
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("OutboundSafe");
            client.Timeout = TimeSpan.FromSeconds(8);
            var sw = Stopwatch.StartNew();
            using var resp = await client.GetAsync(validUri);
            sw.Stop();
            result.LatencyMs = sw.ElapsedMilliseconds;
            result.StatusCode = (int)resp.StatusCode;
            result.Reachable = resp.IsSuccessStatusCode;
            result.Message = resp.IsSuccessStatusCode
                ? $"Reachable! HTTP {result.StatusCode} in {result.LatencyMs} ms"
                : $"Responded with HTTP {result.StatusCode} ({sw.ElapsedMilliseconds} ms)";
        }
        catch (Exception ex)
        {
            result.Reachable = false;
            result.Message = $"Could not reach {clean}: {ex.Message}";
        }
        return result;
    }

    private static readonly Regex SafeTunnelTokenRegex = new(@"^[A-Za-z0-9._=-]+$", RegexOptions.Compiled);

    public static string BuildCloudflaredCompose(string tunnelToken)
    {
        var safeToken = (tunnelToken ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(safeToken) || !SafeTunnelTokenRegex.IsMatch(safeToken))
            throw new ArgumentException("Invalid Cloudflare tunnel token. Only base64/URL-safe token characters are allowed.", nameof(tunnelToken));

        return $"""
                name: cloudflared-hexcasa
                services:
                  cloudflared:
                    image: cloudflare/cloudflared:2025.2.1
                    container_name: cloudflared-hexcasa
                    restart: unless-stopped
                    network_mode: host
                    command: tunnel --no-autoupdate run --token {safeToken}
                x-casaos:
                  main: cloudflared
                  title:
                    en_us: Cloudflare Tunnel
                """;
    }

    public static string BuildNginxProxyManagerCompose() =>
        """
        name: nginx-proxy-manager
        services:
          npm:
            image: jc21/nginx-proxy-manager:2.12.3
            container_name: nginx-proxy-manager
            restart: unless-stopped
            ports:
              - target: 80
                published: "8081"
                protocol: tcp
              - target: 443
                published: "8443"
                protocol: tcp
              - target: 81
                published: "81"
                protocol: tcp
            volumes:
              - type: bind
                source: /DATA/AppData/nginx-proxy-manager/data
                target: /data
              - type: bind
                source: /DATA/AppData/nginx-proxy-manager/letsencrypt
                target: /etc/letsencrypt
        x-casaos:
          main: npm
          port_map: "81"
          index: /
          title:
            en_us: Nginx Proxy Manager
        """;

    public static string BuildNginxConfigSnippet(string domain, string backendHost, int backendPort)
    {
        var dom = string.IsNullOrWhiteSpace(domain) ? "nas.yourdomain.com" : domain.Trim();
        var host = string.IsNullOrWhiteSpace(backendHost) ? "127.0.0.1" : backendHost.Trim();
        return $$"""
                 server {
                     listen 80;
                     listen 443 ssl http2;
                     server_name {{dom}};

                     # SSL certs (managed by Certbot / Let's Encrypt)
                     # ssl_certificate     /etc/letsencrypt/live/{{dom}}/fullchain.pem;
                     # ssl_certificate_key /etc/letsencrypt/live/{{dom}}/privkey.pem;

                     location / {
                         proxy_pass http://{{host}}:{{backendPort}};
                         proxy_http_version 1.1;

                         # Required for Blazor Server SignalR WebSockets
                         proxy_set_header Upgrade $http_upgrade;
                         proxy_set_header Connection "upgrade";
                         proxy_set_header Host $host;
                         proxy_set_header X-Real-IP $remote_addr;
                         proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
                         proxy_set_header X-Forwarded-Proto $scheme;
                         proxy_cache_bypass $http_upgrade;
                         proxy_read_timeout 3600s;
                     }
                 }
                 """;
    }

    public static string BuildCaddyConfigSnippet(string domain, string backendHost, int backendPort)
    {
        var dom = string.IsNullOrWhiteSpace(domain) ? "nas.yourdomain.com" : domain.Trim();
        var host = string.IsNullOrWhiteSpace(backendHost) ? "127.0.0.1" : backendHost.Trim();
        return $$"""
                 {{dom}} {
                     reverse_proxy {{host}}:{{backendPort}}
                 }
                 """;
    }
}
