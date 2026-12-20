using System.Diagnostics;
using System.Text.Json;
using HexCasa.Mobile.Models;

namespace HexCasa.Mobile.Services;

/// <summary>
/// Resolves the best active URL for a HexCasa server profile:
/// probes Local LAN /health first (fast 1.8s timeout) and seamlessly falls back
/// to the configured Remote Access URL when away from home.
/// </summary>
public class ConnectionResolver
{
    private readonly HttpClient _http;

    public ConnectionResolver()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true
        };
        _http = new HttpClient(handler);
    }

    public async Task<ProbeResult> ProbeEndpointAsync(string baseUrl, TimeSpan timeout, CancellationToken ct = default)
    {
        var normalized = ServerProfile.NormalizeUrl(baseUrl);
        if (string.IsNullOrWhiteSpace(normalized))
            return new ProbeResult(false, false, null, 0, "No URL configured");

        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            using var resp = await _http.GetAsync($"{normalized}/health", cts.Token);
            sw.Stop();

            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var app = doc.RootElement.TryGetProperty("app", out var a) ? a.GetString() : null;
                    var ver = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
                    var isHexCasa = string.Equals(app, "HexCasa", StringComparison.OrdinalIgnoreCase);
                    return new ProbeResult(true, isHexCasa, ver, (int)sw.ElapsedMilliseconds, null);
                }
                catch
                {
                    // Reverse proxy / auth gate (e.g. Cloudflare Access) returned 200 HTML
                    return new ProbeResult(true, false, null, (int)sw.ElapsedMilliseconds, null);
                }
            }

            // 401/403/302 on remote proxy still means the endpoint is reachable (e.g. Cloudflare Access / Nginx Basic Auth)
            if ((int)resp.StatusCode is 401 or 403)
                return new ProbeResult(true, false, null, (int)sw.ElapsedMilliseconds, null);

            return new ProbeResult(false, false, null, (int)sw.ElapsedMilliseconds, $"HTTP {(int)resp.StatusCode}");
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new ProbeResult(false, false, null, (int)sw.ElapsedMilliseconds, "Timed out");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProbeResult(false, false, null, (int)sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<ResolvedConnection> ResolveAsync(ServerProfile profile, CancellationToken ct = default)
    {
        var local = ServerProfile.NormalizeUrl(profile.LocalUrl);
        var remote = ServerProfile.NormalizeUrl(profile.RemoteUrl);

        if (string.IsNullOrWhiteSpace(local) && string.IsNullOrWhiteSpace(remote))
            return new ResolvedConnection(false, "", ConnectionMode.None, null, 0, "Add a Local LAN or Remote URL first.");

        var tryLocalFirst = profile.PreferLocalLan && !string.IsNullOrWhiteSpace(local);

        if (tryLocalFirst)
        {
            var localProbe = await ProbeEndpointAsync(local, TimeSpan.FromMilliseconds(1800), ct);
            if (localProbe.IsReachable)
            {
                return new ResolvedConnection(
                    true, local, ConnectionMode.LocalLan, localProbe.Version, localProbe.LatencyMs,
                    $"Connected via Local LAN ({localProbe.LatencyMs} ms)");
            }

            if (!string.IsNullOrWhiteSpace(remote))
            {
                var remoteProbe = await ProbeEndpointAsync(remote, TimeSpan.FromSeconds(5), ct);
                if (remoteProbe.IsReachable)
                {
                    return new ResolvedConnection(
                        true, remote, ConnectionMode.Remote, remoteProbe.Version, remoteProbe.LatencyMs,
                        $"Local LAN unreachable — fell back to Remote ({remoteProbe.LatencyMs} ms)");
                }

                // Still allow loading remote URL in WebView if user has custom TLS/auth
                return new ResolvedConnection(
                    true, remote, ConnectionMode.Remote, null, remoteProbe.LatencyMs,
                    $"Fallback to Remote (probe: {remoteProbe.Error})");
            }

            return new ResolvedConnection(false, local, ConnectionMode.None, null, localProbe.LatencyMs,
                $"Local LAN unreachable ({localProbe.Error}) and no Remote URL configured.");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(remote))
            {
                var remoteProbe = await ProbeEndpointAsync(remote, TimeSpan.FromSeconds(5), ct);
                if (remoteProbe.IsReachable)
                {
                    return new ResolvedConnection(
                        true, remote, ConnectionMode.Remote, remoteProbe.Version, remoteProbe.LatencyMs,
                        $"Connected via Remote ({remoteProbe.LatencyMs} ms)");
                }
            }

            if (!string.IsNullOrWhiteSpace(local))
            {
                var localProbe = await ProbeEndpointAsync(local, TimeSpan.FromMilliseconds(2000), ct);
                if (localProbe.IsReachable)
                {
                    return new ResolvedConnection(
                        true, local, ConnectionMode.LocalLan, localProbe.Version, localProbe.LatencyMs,
                        $"Remote unreachable — connected via Local LAN ({localProbe.LatencyMs} ms)");
                }
            }

            var fallbackUrl = !string.IsNullOrWhiteSpace(remote) ? remote : local;
            return new ResolvedConnection(false, fallbackUrl, ConnectionMode.None, null, 0,
                "Neither Remote nor Local LAN server responded.");
        }
    }
}
