using System.Net;
using System.Text;
using System.Text.Json;
using HexCasa.Models;

namespace HexCasa.Services;

public class CasaOsApiClient : ISystemBackend
{
    public BackendDescriptor Backend { get; } = new(
        Id: "casaos",
        DisplayName: "CasaOS Gateway",
        Description: "Connects to an existing CasaOS 0.4.x instance over its REST API.",
        SupportsNativeHardware: false,
        SupportsExpertModeUrl: true);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CasaOsSessionState _session;
    private readonly ILogger<CasaOsApiClient> _logger;

    private readonly Dictionary<string, (ulong sent, ulong recv, DateTime time)> _lastNetSamples = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public CasaOsApiClient(
        IHttpClientFactory httpClientFactory,
        CasaOsSessionState session,
        ILogger<CasaOsApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _session = session;
        _logger = logger;
    }

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient("CasaOs");
        client.Timeout = TimeSpan.FromSeconds(25);
        return client;
    }

    private string BuildUrl(string path, string? overrideBaseUrl = null)
    {
        var baseUrl = CasaOsSessionState.NormalizeUrl(overrideBaseUrl ?? _session.ServerUrl);
        return $"{baseUrl}{(path.StartsWith('/') ? path : "/" + path)}";
    }

    // Public unauthenticated check
    public async Task<ServerConnectionInfo> CheckConnectionAsync(string? serverUrl = null)
    {
        var info = new ServerConnectionInfo();
        try
        {
            using var client = CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);

            var statusResp = await client.GetAsync(BuildUrl("/v1/users/status", serverUrl));
            if (!statusResp.IsSuccessStatusCode)
            {
                info.ErrorMessage = $"Server returned HTTP {(int)statusResp.StatusCode}";
                return info;
            }

            var statusJson = await statusResp.Content.ReadAsStringAsync();
            var parsed = JsonSerializer.Deserialize<CasaOsEnvelope<UserStatusData>>(statusJson, JsonOptions);
            info.IsReachable = true;
            info.Initialized = parsed?.Data?.Initialized ?? true;
            info.Gpus = parsed?.Data?.Gpus ?? 0;

            try
            {
                var verResp = await client.GetAsync(BuildUrl("/v1/sys/version/current", serverUrl));
                if (verResp.IsSuccessStatusCode)
                {
                    var verText = (await verResp.Content.ReadAsStringAsync()).Trim();
                    if (!string.IsNullOrWhiteSpace(verText))
                    {
                        info.Version = verText;
                        _session.CasaOsVersion = verText;
                    }
                }
            }
            catch { }
        }
        catch (Exception ex)
        {
            info.IsReachable = false;
            info.ErrorMessage = ex.Message;
        }

        return info;
    }

    // Login against /v1/users/login
    public async Task<(bool Success, string? Error)> LoginAsync(string serverUrl, string username, string password)
    {
        try
        {
            using var client = CreateClient();
            var url = BuildUrl("/v1/users/login", serverUrl);
            var payload = JsonSerializer.Serialize(new LoginRequest { Username = username, Password = password });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var response = await client.PostAsync(url, content);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return (false, ExtractMessage(body) ?? $"Authentication failed (HTTP {(int)response.StatusCode})");
            }

            var envelope = JsonSerializer.Deserialize<CasaOsEnvelope<LoginResponseData>>(body, JsonOptions);
            if (envelope is null || !envelope.IsOk || envelope.Data is null)
            {
                return (false, envelope?.Message ?? "Invalid username or password.");
            }

            var accessToken = envelope.Data.ResolvedAccessToken;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return (false, "CasaOS did not return an access token.");
            }

            await _session.SetAuthenticatedAsync(
                serverUrl,
                envelope.Data.User?.Username ?? username,
                accessToken,
                envelope.Data.ResolvedRefreshToken,
                envelope.Data.ResolvedExpiresAt);

            await CheckConnectionAsync(serverUrl);
            return (true, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Login failed for {ServerUrl}", serverUrl);
            return (false, $"Could not reach CasaOS: {ex.Message}");
        }
    }

    private async Task<bool> TryRefreshTokenAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.RefreshToken)) return false;
        try
        {
            using var client = CreateClient();
            var payload = JsonSerializer.Serialize(new { refresh_token = _session.RefreshToken });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await client.PostAsync(BuildUrl("/v1/users/refresh"), content);
            if (!resp.IsSuccessStatusCode) return false;

            var body = await resp.Content.ReadAsStringAsync();
            var env = JsonSerializer.Deserialize<CasaOsEnvelope<TokenPayload>>(body, JsonOptions);
            if (env?.IsOk == true && !string.IsNullOrWhiteSpace(env.Data?.AccessToken))
            {
                await _session.UpdateTokensAsync(
                    env.Data.AccessToken,
                    env.Data.RefreshToken ?? _session.RefreshToken,
                    env.Data.ExpiresAt);
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Token refresh failed");
        }
        return false;
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpMethod method,
        string path,
        HttpContent? content = null,
        bool retryOnUnauthorized = true,
        string? acceptHeader = null)
    {
        using var client = CreateClient();
        using var req = new HttpRequestMessage(method, BuildUrl(path));
        if (!string.IsNullOrWhiteSpace(_session.AccessToken))
        {
            // CasaOS expects the raw access token in the Authorization header
            req.Headers.TryAddWithoutValidation("Authorization", _session.AccessToken);
        }
        req.Headers.TryAddWithoutValidation("Language", "en_us");
        if (!string.IsNullOrWhiteSpace(acceptHeader))
        {
            req.Headers.TryAddWithoutValidation("Accept", acceptHeader);
        }

        byte[]? cachedBytes = null;
        string? mediaType = null;
        if (content is not null)
        {
            cachedBytes = await content.ReadAsByteArrayAsync();
            mediaType = content.Headers.ContentType?.MediaType ?? "application/json";
            req.Content = new ByteArrayContent(cachedBytes);
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        }

        var response = await client.SendAsync(req);

        if (response.StatusCode == HttpStatusCode.Unauthorized && retryOnUnauthorized)
        {
            if (await TryRefreshTokenAsync())
            {
                HttpContent? retryContent = null;
                if (cachedBytes is not null)
                {
                    retryContent = new ByteArrayContent(cachedBytes);
                    retryContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType ?? "application/json");
                }
                return await SendAuthorizedAsync(method, path, retryContent, retryOnUnauthorized: false, acceptHeader: acceptHeader);
            }
        }

        return response;
    }

    // System Utilization
    public async Task<(bool Ok, string Message)> ChangePasswordAsync(string oldPassword, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(oldPassword) || string.IsNullOrWhiteSpace(newPassword))
            return (false, "Both current and new passwords are required.");
        if (newPassword.Length < 6)
            return (false, "New password must be at least 6 characters.");

        if (_session.IsDemoMode)
            return (true, "CasaOS password updated (Demo).");

        try
        {
            var payload = JsonSerializer.Serialize(new { old_password = oldPassword, password = newPassword });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, "/v1/users/password", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Password Changed", "Updated CasaOS account password.", "success");
                return (true, "CasaOS password updated successfully.");
            }
            return (false, ExtractMessage(body) ?? $"Failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<SystemUtilization> GetUtilizationAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetUtilization();

        var util = new SystemUtilization { UpdatedAt = DateTime.Now };
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/sys/utilization");
            if (!resp.IsSuccessStatusCode) return util;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return util;

            if (data.TryGetProperty("cpu", out var cpu))
            {
                util.Cpu.Percent = GetDouble(cpu, "percent");
                util.Cpu.Cores = GetInt(cpu, "num");
                util.Cpu.Temperature = GetDouble(cpu, "temperature");
                util.Cpu.Model = GetString(cpu, "model");
                util.Cpu.Power = GetString(cpu, "power");
            }

            if (data.TryGetProperty("mem", out var mem))
            {
                util.Mem.Total = GetULong(mem, "total");
                util.Mem.Available = GetULong(mem, "available");
                util.Mem.Used = GetULong(mem, "used");
                util.Mem.Free = GetULong(mem, "free");
                util.Mem.UsedPercent = GetDouble(mem, "usedPercent");
                if (util.Mem.UsedPercent <= 0 && util.Mem.Total > 0)
                    util.Mem.UsedPercent = Math.Round((double)util.Mem.Used / util.Mem.Total * 100, 1);
            }

            if (data.TryGetProperty("sys_disk", out var disk) || data.TryGetProperty("disk", out disk))
            {
                util.SysDisk = ParseDiskUtilization(disk);
            }
            else
            {
                var sysDisk = await GetSystemDiskAsync();
                if (sysDisk.Total > 0) util.SysDisk = sysDisk;
            }

            if (data.TryGetProperty("net", out var net) && net.ValueKind == JsonValueKind.Array)
            {
                var now = DateTime.UtcNow;
                foreach (var item in net.EnumerateArray())
                {
                    var name = GetString(item, "name");
                    var sent = GetULong(item, "bytesSent");
                    var recv = GetULong(item, "bytesRecv");
                    var state = GetString(item, "state");

                    double upSpeed = 0, downSpeed = 0;
                    if (_lastNetSamples.TryGetValue(name, out var prev))
                    {
                        var dt = (now - prev.time).TotalSeconds;
                        if (dt > 0.2)
                        {
                            upSpeed = sent >= prev.sent ? (sent - prev.sent) / dt : 0;
                            downSpeed = recv >= prev.recv ? (recv - prev.recv) / dt : 0;
                        }
                    }
                    _lastNetSamples[name] = (sent, recv, now);

                    util.Net.Add(new NetworkStat
                    {
                        Name = name,
                        BytesSent = sent,
                        BytesRecv = recv,
                        State = string.IsNullOrWhiteSpace(state) ? "up" : state,
                        SpeedUpBps = upSpeed,
                        SpeedDownBps = downSpeed
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load system utilization");
        }

        return util;
    }

    private static DiskUtilization ParseDiskUtilization(JsonElement elem)
    {
        var d = new DiskUtilization();
        JsonElement target = elem;
        JsonDocument? innerDoc = null;
        try
        {
            if (elem.ValueKind == JsonValueKind.String)
            {
                var raw = elem.GetString();
                if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
                {
                    innerDoc = JsonDocument.Parse(raw);
                    target = innerDoc.RootElement;
                }
            }
            if (target.ValueKind != JsonValueKind.Object) return d;

            d.Total = GetULong(target, "size", "total");
            d.Used = GetULong(target, "used");
            d.Avail = GetULong(target, "avail", "available", "free");
            if (d.Avail == 0 && d.Total >= d.Used) d.Avail = d.Total - d.Used;
            d.UsedPercent = GetDouble(target, "usedPercent", "used_percent");
            if (d.UsedPercent <= 0 && d.Total > 0)
                d.UsedPercent = Math.Round((double)d.Used / d.Total * 100, 1);
        }
        catch { }
        finally
        {
            innerDoc?.Dispose();
        }
        return d;
    }

    public async Task<DiskUtilization> GetSystemDiskAsync()
    {
        var d = new DiskUtilization();
        if (_session.IsDemoMode)
            return DemoDataProvider.GetUtilization().SysDisk;

        // Primary: CasaOS 0.4.x reports root (/) disk usage inside /v1/sys/utilization (sys_disk / disk)
        // whereas /v1/sys/disk returns 404 on CasaOS 0.4.15.
        try
        {
            var utilResp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/sys/utilization");
            if (utilResp.IsSuccessStatusCode)
            {
                var json = await utilResp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                    (data.TryGetProperty("sys_disk", out var disk) || data.TryGetProperty("disk", out disk)))
                {
                    d = ParseDiskUtilization(disk);
                    if (d.Total > 0) return d;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read sys_disk from /v1/sys/utilization");
        }

        // Fallback: legacy /v1/sys/disk endpoint
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/sys/disk");
            if (!resp.IsSuccessStatusCode) return d;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return d;

            d = ParseDiskUtilization(data);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load /v1/sys/disk");
        }
        return d;
    }

    public async Task<HardwareInfo> GetHardwareInfoAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetHardwareInfo();

        var hw = new HardwareInfo();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/sys/hardware");
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                {
                    hw.DriveType = GetString(data, "drive_type");
                    hw.Arch = GetString(data, "arch");
                    hw.Os = GetString(data, "os");
                    hw.Hostname = GetString(data, "hostname");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load hardware info");
        }
        return hw;
    }

    public async Task<string> GetSystemLogsAsync()
    {
        if (_session.IsDemoMode)
        {
            return "[INFO] CasaOS Gateway listening on :80\n[INFO] CasaOS-AppManagement healthy (6 compose apps)\n[INFO] CasaOS-LocalStorage healthy (2 volumes mounted)\n[INFO] HexCasa Web UI connected in Demo Mode";
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/sys/logs");
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return $"Could not load logs (HTTP {(int)resp.StatusCode})";
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var data))
                return data.ValueKind == JsonValueKind.String ? data.GetString() ?? "" : data.ToString();
            return body;
        }
        catch (Exception ex)
        {
            return $"Error fetching logs: {ex.Message}";
        }
    }

    public async Task<(bool Ok, string Message)> PowerActionAsync(string action)
    {
        // action: "restart" or "off" (CasaOS uses /v1/sys/state/restart and /v1/sys/state/off)
        if (_session.IsDemoMode)
        {
            _session.AddNotification("Power Action (Demo)", $"Simulated system {action} command.", "warning");
            return (true, $"Demo: simulated system {action}.");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Put, $"/v1/sys/state/{action}");
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Power Action", $"System {action} initiated on {_session.ServerUrl}.", "warning");
                return (true, $"System {action} command sent.");
            }
            return (false, $"CasaOS returned HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Apps
    public async Task<List<InstalledApp>> GetInstalledAppsAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetInstalledApps();

        var apps = new List<InstalledApp>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v2/app_management/web/appgrid");
            if (!resp.IsSuccessStatusCode) return apps;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return apps;

            foreach (var item in data.EnumerateArray())
            {
                var name = GetString(item, "name");
                var title = item.TryGetProperty("title", out var tElem)
                    ? FormatHelpers.PickLocalized(tElem, name)
                    : name;

                apps.Add(new InstalledApp
                {
                    Name = name,
                    Title = string.IsNullOrWhiteSpace(title) ? name : title,
                    StoreAppId = GetString(item, "store_app_id"),
                    Icon = GetString(item, "icon"),
                    Status = GetString(item, "status"),
                    AppType = GetString(item, "app_type"),
                    Scheme = GetString(item, "scheme"),
                    Hostname = GetString(item, "hostname"),
                    Port = GetString(item, "port"),
                    Index = GetString(item, "index"),
                    AuthorType = GetString(item, "author_type")
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load installed apps");
        }
        return apps;
    }

    public async Task<(bool Ok, string Message)> SetAppStatusAsync(string appName, string action)
    {
        // action: "start" | "stop" | "restart"
        if (_session.IsDemoMode)
        {
            DemoDataProvider.SetDemoAppStatus(appName, action);
            _session.AddNotification("App Updated", $"{appName}: {action} completed (Demo)", "success");
            return (true, "OK");
        }

        try
        {
            var payload = JsonSerializer.Serialize(action);
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}/status", content);
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("App Action", $"Sent '{action}' to {appName}.", "success");
                return (true, "OK");
            }
            var body = await resp.Content.ReadAsStringAsync();
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UninstallAppAsync(string appName)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.UninstallDemoApp(appName);
            _session.AddNotification("App Removed", $"Uninstalled {appName} (Demo)", "info");
            return (true, "OK");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Delete, $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}");
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("App Removed", $"Uninstalled {appName}.", "info");
                return (true, "OK");
            }
            var body = await resp.Content.ReadAsStringAsync();
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<string> GetAppLogsAsync(string appName)
    {
        if (_session.IsDemoMode)
        {
            return $"[{DateTime.Now:HH:mm:ss}] {appName} container started\n[{DateTime.Now:HH:mm:ss}] Listening for incoming connections\n[{DateTime.Now:HH:mm:ss}] Health check passed (200 OK)";
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}/logs?lines=120");
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return $"Could not load logs (HTTP {(int)resp.StatusCode})";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("data", out var data))
                    return data.ValueKind == JsonValueKind.String ? data.GetString() ?? "" : data.ToString();
            }
            catch { }
            return body;
        }
        catch (Exception ex)
        {
            return $"Error fetching logs: {ex.Message}";
        }
    }

    public async Task<(bool Ok, string Yaml, string? Error)> GetComposeYamlAsync(string appName)
    {
        if (_session.IsDemoMode)
        {
            return (true, DemoDataProvider.GetDemoComposeYaml(appName), null);
        }

        try
        {
            var resp = await SendAuthorizedAsync(
                HttpMethod.Get,
                $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}",
                acceptHeader: "application/yaml");

            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                return (false, string.Empty, ExtractMessage(body) ?? $"CasaOS returned HTTP {(int)resp.StatusCode}");
            }
            return (true, body, null);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> SaveComposeYamlAsync(string appName, string yaml, bool dryRun = false, bool checkPortConflict = false)
    {
        if (_session.IsDemoMode)
        {
            if (!dryRun)
            {
                DemoDataProvider.SaveDemoComposeYaml(appName, yaml);
                _session.AddNotification("App Settings Saved", $"Updated {appName} configuration (Demo).", "success");
            }
            return (true, dryRun ? "Compose YAML is valid (Demo)." : $"Saved and applied settings for {appName} (Demo).");
        }

        try
        {
            using var content = new StringContent(yaml, Encoding.UTF8, "application/yaml");
            var query = $"dry_run={(dryRun ? "true" : "false")}&check_port_conflict={(checkPortConflict ? "true" : "false")}";
            var resp = await SendAuthorizedAsync(
                HttpMethod.Put,
                $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}?{query}",
                content);

            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                if (!dryRun)
                    _session.AddNotification("App Updated", $"Applied new settings to {appName}.", "success");
                return (true, dryRun ? "Compose YAML validated successfully." : $"Settings applied to {appName}. Container is redeploying.");
            }
            _logger.LogWarning("SaveComposeYamlAsync failed for {App} (HTTP {Status}): {Body}", appName, (int)resp.StatusCode, body);
            return (false, ExtractMessage(body) ?? $"Failed (HTTP {(int)resp.StatusCode}): {body}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static readonly HashSet<string> DemoUpdatedApps = new(StringComparer.OrdinalIgnoreCase);

    public async Task<(bool Ok, string Message)> UpdateAppImageAsync(string appName)
    {
        if (_session.IsDemoMode)
        {
            DemoUpdatedApps.Add(appName);
            _session.AddNotification("App Image Updated", $"{appName} updated to latest image (Demo).", "success");
            return (true, $"{appName} updated to the latest image (Demo).");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Patch, $"/v2/app_management/compose/{Uri.EscapeDataString(appName)}");
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("App Update Triggered", $"CasaOS is pulling the latest image for {appName}.", "info");
                return (true, $"Update started for {appName} — CasaOS is pulling the new image in the background.");
            }
            return (false, ExtractMessage(body) ?? $"Update failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Returns map of appId -> status ("idle" = update ready, "updating" = CasaOS is currently pulling/recreating)
    public async Task<Dictionary<string, string>> GetUpgradableAppsAsync()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_session.IsDemoMode)
        {
            if (!DemoUpdatedApps.Contains("plex")) result["plex"] = "idle";
            if (!DemoUpdatedApps.Contains("immich")) result["immich"] = "idle";
            return result;
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v2/app_management/apps/upgradable");
            if (!resp.IsSuccessStatusCode) return result;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return result;

            if (data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        result[item.GetString()!] = "idle";
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        var id = GetString(item, "store_app_id", "name", "id");
                        var status = GetString(item, "status");
                        if (string.IsNullOrWhiteSpace(status)) status = "idle";
                        if (!string.IsNullOrWhiteSpace(id)) result[id] = status;
                    }
                }
            }
            else if (data.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in data.EnumerateObject())
                {
                    if (!string.IsNullOrWhiteSpace(prop.Name))
                        result[prop.Name] = "idle";
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check /v2/app_management/apps/upgradable");
        }
        return result;
    }

    public async Task<List<StoreApp>> GetAppStoreAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetStoreApps();

        var list = new List<StoreApp>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v2/app_management/apps");
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return list;

            JsonElement appsObj = data;
            if (data.ValueKind == JsonValueKind.Object)
            {
                if (data.TryGetProperty("list", out var listProp) && listProp.ValueKind == JsonValueKind.Object)
                    appsObj = listProp;
                else if (data.TryGetProperty("apps", out var nestedApps) && nestedApps.ValueKind == JsonValueKind.Object)
                    appsObj = nestedApps;
            }

            var installedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("installed", out var inst) && inst.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in inst.EnumerateArray())
                {
                    if (i.ValueKind == JsonValueKind.String && i.GetString() is string s) installedSet.Add(s);
                }
            }

            var recommendSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("recommend", out var rec) && rec.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rec.EnumerateArray())
                {
                    if (r.ValueKind == JsonValueKind.String && r.GetString() is string s) recommendSet.Add(s);
                }
            }

            if (appsObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in appsObj.EnumerateObject())
                {
                    var item = prop.Value;
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var id = GetString(item, "store_app_id");
                    if (string.IsNullOrWhiteSpace(id)) id = prop.Name;

                    var title = item.TryGetProperty("title", out var t) ? FormatHelpers.PickLocalized(t, id) : id;
                    var tagline = item.TryGetProperty("tagline", out var tg) ? FormatHelpers.PickLocalized(tg, "") : "";
                    var desc = item.TryGetProperty("description", out var d) ? FormatHelpers.PickLocalized(d, tagline) : tagline;
                    var cat = GetString(item, "category");
                    var dev = GetString(item, "developer", "author");

                    list.Add(new StoreApp
                    {
                        Id = id,
                        Title = string.IsNullOrWhiteSpace(title) ? id : title,
                        Tagline = tagline,
                        Description = desc,
                        Category = string.IsNullOrWhiteSpace(cat) ? "Utilities" : cat,
                        Developer = dev,
                        Icon = GetString(item, "icon"),
                        PortMap = GetString(item, "port_map"),
                        IsInstalled = installedSet.Contains(id),
                        Featured = recommendSet.Contains(id)
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load App Store");
        }
        return list.OrderByDescending(a => a.Featured).ThenBy(a => a.Title).ToList();
    }

    public async Task<(bool Ok, string Message)> SyncAppStoresAsync()
    {
        if (_session.IsDemoMode) return (true, "App stores synced (Demo).");
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v2/app_management/web/sync/appstore");
            if (resp.IsSuccessStatusCode) return (true, "App stores synced with CasaOS.");
            return (false, $"Sync returned HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> InstallStoreAppAsync(StoreApp app)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.InstallDemoStoreApp(app);
            _session.AddNotification("App Installed", $"{app.Title} is now running (Demo).", "success");
            return (true, $"{app.Title} installed.");
        }

        try
        {
            var composeResp = await SendAuthorizedAsync(HttpMethod.Get, $"/v2/app_management/apps/{Uri.EscapeDataString(app.Id)}/compose");
            if (!composeResp.IsSuccessStatusCode)
                return (false, $"Could not fetch compose manifest (HTTP {(int)composeResp.StatusCode})");

            var yaml = await composeResp.Content.ReadAsStringAsync();
            using var content = new StringContent(yaml, Encoding.UTF8, "application/yaml");
            var installResp = await SendAuthorizedAsync(HttpMethod.Post, "/v2/app_management/compose?dry_run=false&check_port_conflict=true", content);
            if (installResp.IsSuccessStatusCode)
            {
                _session.AddNotification("App Installing", $"Started installation of {app.Title} on CasaOS.", "success");
                return (true, $"Installation of {app.Title} started.");
            }
            var errBody = await installResp.Content.ReadAsStringAsync();
            return (false, ExtractMessage(errBody) ?? $"Install failed (HTTP {(int)installResp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Storage & Disks
    public async Task<List<DiskDrive>> GetDisksAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetDisks();

        var drives = new List<DiskDrive>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/disks");
            if (!resp.IsSuccessStatusCode) return drives;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return drives;

            JsonElement arr = data;
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("disks", out var dArr))
                arr = dArr;

            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var drive = new DiskDrive
                    {
                        Path = GetString(item, "path"),
                        Name = GetString(item, "name"),
                        Model = GetString(item, "model"),
                        Serial = GetString(item, "serial"),
                        Vendor = GetString(item, "vendor"),
                        Size = GetULong(item, "size"),
                        Temperature = GetInt(item, "temperature"),
                        Health = GetString(item, "health") is { Length: > 0 } h ? h : "Healthy",
                        Tran = GetString(item, "tran") is { Length: > 0 } tr ? tr : "sata",
                        NeedFormat = GetBool(item, "need_format")
                    };

                    if (item.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ch in children.EnumerateArray())
                        {
                            drive.Children.Add(new DiskPartition
                            {
                                Name = GetString(ch, "name"),
                                Path = GetString(ch, "path"),
                                MountPoint = GetString(ch, "mountpoint", "mount_point"),
                                FsType = GetString(ch, "fstype", "fs_type"),
                                Size = GetULong(ch, "size"),
                                Used = GetULong(ch, "used"),
                                Avail = GetULong(ch, "avail")
                            });
                        }
                    }

                    drives.Add(drive);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load disks");
        }
        return drives;
    }

    public async Task<List<StorageVolume>> GetStorageVolumesAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetStorageVolumes();

        var vols = new List<StorageVolume>();
        try
        {
            var storageTask = SendAuthorizedAsync(HttpMethod.Get, "/v1/storage");
            var sysDiskTask = GetSystemDiskAsync();
            await Task.WhenAll(storageTask, sysDiskTask);

            var resp = storageTask.Result;
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var group in data.EnumerateArray())
                    {
                        var diskName = GetString(group, "diskName", "disk_name");
                        if (group.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var ch in children.EnumerateArray())
                            {
                                var mp = GetString(ch, "mountpoint", "path");
                                var lbl = GetString(ch, "label", "name");
                                var isBoot = mp.Equals("/boot", StringComparison.OrdinalIgnoreCase) ||
                                             mp.StartsWith("/boot/", StringComparison.OrdinalIgnoreCase) ||
                                             lbl.Equals("boot", StringComparison.OrdinalIgnoreCase) ||
                                             lbl.Equals("efi", StringComparison.OrdinalIgnoreCase);

                                vols.Add(new StorageVolume
                                {
                                    Name = !string.IsNullOrWhiteSpace(lbl) ? lbl : mp,
                                    MountPoint = mp,
                                    FsType = GetString(ch, "type", "fstype"),
                                    DriveName = string.IsNullOrWhiteSpace(diskName) ? GetString(ch, "path") : diskName,
                                    Size = GetULong(ch, "size"),
                                    Used = GetULong(ch, "used"),
                                    Avail = GetULong(ch, "avail"),
                                    Type = isBoot ? "Boot Partition" : (GetString(ch, "type") is { Length: > 0 } t ? t : "Volume"),
                                    PersistedInFstab = GetBool(ch, "persistedIn"),
                                    IsBootPartition = isBoot
                                });
                            }
                        }
                    }
                }
            }

            // Ensure the real root (/) filesystem from /v1/sys/disk is always included
            // (CasaOS /v1/storage often omits LVM/root partitions and only lists /boot!)
            var sysDisk = sysDiskTask.Result;
            if (sysDisk.Total > 0 && !vols.Any(v => v.MountPoint == "/"))
            {
                vols.Insert(0, new StorageVolume
                {
                    Name = "System Root",
                    MountPoint = "/",
                    FsType = "ext4",
                    DriveName = "Root Filesystem (/)",
                    Size = sysDisk.Total,
                    Used = sysDisk.Used,
                    Avail = sysDisk.Avail,
                    Type = "System",
                    PersistedInFstab = true,
                    IsBootPartition = false
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load storage volumes");
        }
        return vols.OrderBy(v => v.IsBootPartition).ThenByDescending(v => v.Size).ToList();
    }

    // Folders & Samba
    public async Task<List<FileSystemEntry>> GetFoldersAsync(string path)
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetFolders(path);

        var list = new List<FileSystemEntry>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, $"/v1/folder?path={Uri.EscapeDataString(path)}");
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return list;

            JsonElement arr = data;
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("content", out var contentArr))
                arr = contentArr;

            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    DateTime.TryParse(GetString(item, "date", "modified"), out var dt);
                    list.Add(new FileSystemEntry
                    {
                        Name = GetString(item, "name"),
                        Path = GetString(item, "path"),
                        IsDir = GetBool(item, "is_dir"),
                        Size = GetULong(item, "size"),
                        Modified = dt == default ? DateTime.Now : dt
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load folder {Path}", path);
        }
        return list.OrderByDescending(e => e.IsDir).ThenBy(e => e.Name).ToList();
    }

    public async Task<(bool Ok, string Message)> CreateFolderAsync(string path)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.CreateDemoFolder(path);
            _session.AddNotification("Folder Created", $"Created {path} (Demo)", "success");
            return (true, "Folder created (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { path });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v1/folder", content);
            if (resp.IsSuccessStatusCode) return (true, "Folder created.");
            var body = await resp.Content.ReadAsStringAsync();
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> CreateFileAsync(string path)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.CreateDemoFile(path, "");
            return (true, "File created (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { path });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v1/file", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, "File created.");
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Content, string? Error)> GetFileContentAsync(string path)
    {
        if (_session.IsDemoMode)
            return (true, DemoDataProvider.GetDemoFileContent(path), null);

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, $"/v1/file/content?path={Uri.EscapeDataString(path)}");
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return (false, "", ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var data))
                return (true, data.ValueKind == JsonValueKind.String ? data.GetString() ?? "" : data.ToString(), null);
            return (true, body, null);
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> SaveFileContentAsync(string path, string textContent)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.SaveDemoFileContent(path, textContent);
            return (true, "File saved (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { path, content = textContent });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, "/v1/file", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, "File saved.");
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> RenamePathAsync(string oldPath, string newPath)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.RenameDemoPath(oldPath, newPath);
            return (true, "Renamed successfully (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { old_path = oldPath, new_path = newPath });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, "/v1/file/name", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, "Renamed successfully.");
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> DeletePathsAsync(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        if (list.Count == 0) return (false, "No items selected.");

        if (_session.IsDemoMode)
        {
            DemoDataProvider.DeleteDemoPaths(list);
            return (true, $"Deleted {list.Count} item(s) (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(list);
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Delete, "/v1/batch", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, $"Deleted {list.Count} item(s).");
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> OperateFilesAsync(string operation, IEnumerable<string> sourcePaths, string destinationDir, string style = "overwrite")
    {
        var sources = sourcePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        if (sources.Count == 0) return (false, "No items selected.");

        if (_session.IsDemoMode)
        {
            DemoDataProvider.OperateDemoFiles(operation, sources, destinationDir);
            return (true, $"{(operation == "move" ? "Moved" : "Copied")} {sources.Count} item(s) to {destinationDir} (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                type = operation,
                to = destinationDir,
                style,
                item = sources.Select(s => new { from = s }).ToArray()
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v1/batch/task", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
                return (true, $"{(operation == "move" ? "Moved" : "Copied")} {sources.Count} item(s) to {destinationDir}.");
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UploadFileAsync(string targetDir, string fileName, Stream fileStream, long size)
    {
        if (_session.IsDemoMode)
        {
            var target = $"{targetDir.TrimEnd('/')}/{fileName}";
            DemoDataProvider.CreateDemoFile(target, $"Uploaded file: {fileName} ({size} bytes)", (ulong)Math.Max(0, size));
            return (true, $"Uploaded {fileName} (Demo).");
        }

        try
        {
            var client = _httpClientFactory.CreateClient("CasaOsFiles");
            using var form = new MultipartFormDataContent();
            var streamContent = new StreamContent(fileStream);
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(streamContent, "file", fileName);
            form.Add(new StringContent(targetDir), "path");
            form.Add(new StringContent(fileName), "filename");
            form.Add(new StringContent(fileName), "relativePath");
            form.Add(new StringContent("1"), "totalChunks");
            form.Add(new StringContent("1"), "chunkNumber");

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_session.ServerUrl.TrimEnd('/')}/v1/file/upload")
            {
                Content = form
            };
            if (!string.IsNullOrWhiteSpace(_session.AccessToken))
                req.Headers.TryAddWithoutValidation("Authorization", _session.AccessToken);

            var resp = await client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return (true, $"Uploaded {fileName}.");
            _logger.LogWarning("UploadFileAsync failed for {File} (HTTP {Status}): {Body}", fileName, (int)resp.StatusCode, body);
            return (false, ExtractMessage(body) ?? $"Upload failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, $"Upload error: {ex.Message}");
        }
    }

    public async Task<List<SambaShare>> GetSambaSharesAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetSambaShares();

        var shares = new List<SambaShare>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/samba/shares");
            if (!resp.IsSuccessStatusCode) return shares;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return shares;

            foreach (var item in data.EnumerateArray())
            {
                var path = GetString(item, "path");
                shares.Add(new SambaShare
                {
                    Id = GetString(item, "id"),
                    Path = path,
                    Name = Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path,
                    Anonymous = GetBool(item, "anonymous")
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load Samba shares");
        }
        return shares;
    }

    public async Task<(bool Ok, string Message)> CreateSambaShareAsync(string path, bool anonymous)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.AddDemoShare(path, anonymous);
            _session.AddNotification("Share Created", $"Shared {path} via SMB (Demo).", "success");
            return (true, "Share created.");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new[] { new { path, anonymous } });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v1/samba/shares", content);
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Share Created", $"Shared {path} via SMB.", "success");
                return (true, "Share created.");
            }
            var body = await resp.Content.ReadAsStringAsync();
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> DeleteSambaShareAsync(string id)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.DeleteDemoShare(id);
            _session.AddNotification("Share Removed", "Removed SMB share (Demo).", "info");
            return (true, "Share removed.");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Delete, $"/v1/samba/shares/{Uri.EscapeDataString(id)}");
            if (resp.IsSuccessStatusCode) return (true, "Share removed.");
            return (false, $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Store Compose Fetch + Custom Compose Install + App Stores
    public async Task<(bool Ok, string Yaml, string? Error)> GetStoreAppComposeAsync(string storeAppId)
    {
        if (_session.IsDemoMode)
            return (true, DemoDataProvider.GetDemoComposeYaml(storeAppId), null);

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, $"/v2/app_management/apps/{Uri.EscapeDataString(storeAppId)}/compose");
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return (false, string.Empty, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
            return (true, body, null);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> InstallCustomComposeAsync(string appName, string yaml, bool dryRun = false)
    {
        if (_session.IsDemoMode)
        {
            if (!dryRun)
            {
                DemoDataProvider.InstallDemoCustomApp(appName, yaml);
                _session.AddNotification("App Installed", $"Installed {appName} (Demo).", "success");
            }
            return (true, dryRun ? "Compose YAML validated (Demo)." : $"Installed {appName} (Demo).");
        }

        try
        {
            using var content = new StringContent(yaml, Encoding.UTF8, "application/yaml");
            var query = $"dry_run={(dryRun ? "true" : "false")}&check_port_conflict=true";
            var resp = await SendAuthorizedAsync(HttpMethod.Post, $"/v2/app_management/compose?{query}", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                if (!dryRun)
                    _session.AddNotification("App Installing", $"Started deployment of {appName} on CasaOS.", "success");
                return (true, dryRun ? "Compose YAML is valid." : $"Deployment of {appName} started on CasaOS.");
            }
            return (false, ExtractMessage(body) ?? $"Install failed (HTTP {(int)resp.StatusCode}): {body}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<List<AppStoreSource>> GetAppStoreSourcesAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetDemoAppStores();

        var list = new List<AppStoreSource>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v2/app_management/appstore");
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in data.EnumerateArray())
            {
                list.Add(new AppStoreSource
                {
                    Id = GetInt(item, "id"),
                    Url = GetString(item, "url"),
                    Author = GetString(item, "author")
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load AppStore sources");
        }
        return list;
    }

    public async Task<(bool Ok, string Message)> AddAppStoreSourceAsync(string url)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.AddDemoAppStore(url);
            _session.AddNotification("App Store Added", $"Added {url} (Demo).", "success");
            return (true, "App Store added (Demo).");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Post, $"/v2/app_management/appstore?url={Uri.EscapeDataString(url)}");
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("App Store Added", "New CasaOS App Store registered and syncing.", "success");
                return (true, "App Store added! Catalog will refresh shortly.");
            }
            return (false, ExtractMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Mounted Shares (/mnt/ & all mounts) + Enriched Storage Telemetry
    public async Task<List<MountEntry>> GetMountsWithStorageAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetDemoMounts();

        var mounts = new List<MountEntry>();
        try
        {
            var mountTask = SendAuthorizedAsync(HttpMethod.Get, "/v2/local_storage/mount");
            var volTask = GetStorageVolumesAsync();
            var diskTask = GetDisksAsync();
            var smbConnTask = GetSambaConnectionsAsync();

            await Task.WhenAll(mountTask, volTask, diskTask, smbConnTask);

            var resp = mountTask.Result;
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in data.EnumerateArray())
                    {
                        var mp = GetString(item, "mount_point");
                        if (string.IsNullOrWhiteSpace(mp)) continue;
                        mounts.Add(new MountEntry
                        {
                            Id = GetInt(item, "id"),
                            MountPoint = mp,
                            FsType = GetString(item, "fstype"),
                            Source = GetString(item, "source"),
                            Options = GetString(item, "options"),
                            Health = "Healthy"
                        });
                    }
                }
            }

            // Also include Samba connections mounted under /mnt/ if not already listed
            foreach (var conn in smbConnTask.Result)
            {
                var mp = string.IsNullOrWhiteSpace(conn.MountPoint) ? $"/mnt/{conn.Host}" : conn.MountPoint;
                if (!mounts.Any(m => m.MountPoint.Equals(mp, StringComparison.OrdinalIgnoreCase)))
                {
                    mounts.Add(new MountEntry
                    {
                        MountPoint = mp,
                        FsType = "cifs",
                        Source = $"//{conn.Host}:{conn.Port}",
                        Options = $"user={conn.Username}",
                        Health = "Healthy"
                    });
                }
            }

            // Enrich with capacity + disk health/temp from /v1/storage & /v1/disks
            var volumes = volTask.Result;
            var disks = diskTask.Result;
            foreach (var m in mounts)
            {
                var vol = volumes.FirstOrDefault(v => v.MountPoint.Equals(m.MountPoint, StringComparison.OrdinalIgnoreCase));
                if (vol is not null)
                {
                    m.TotalBytes = vol.Size;
                    m.UsedBytes = vol.Used;
                    m.AvailBytes = vol.Avail;
                }

                var parentDisk = disks.FirstOrDefault(d =>
                    d.Children.Any(c => c.MountPoint.Equals(m.MountPoint, StringComparison.OrdinalIgnoreCase) ||
                                        c.Path.Equals(m.Source, StringComparison.OrdinalIgnoreCase)));
                if (parentDisk is not null)
                {
                    m.Health = string.IsNullOrWhiteSpace(parentDisk.Health) ? "Healthy" : parentDisk.Health;
                    m.Temperature = parentDisk.Temperature;
                    var part = parentDisk.Children.FirstOrDefault(c => c.MountPoint.Equals(m.MountPoint, StringComparison.OrdinalIgnoreCase));
                    if (part is not null && m.TotalBytes == 0)
                    {
                        m.TotalBytes = part.Size;
                        m.UsedBytes = part.Used;
                        m.AvailBytes = part.Avail;
                    }
                }

                if (m.HasCapacityStats && m.UsedPercent >= 90)
                    m.Health = "Low Space";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load mounts");
        }
        return mounts.OrderByDescending(m => m.IsMntFolder).ThenBy(m => m.MountPoint).ToList();
    }

    public async Task<ulong> GetFolderSizeAsync(string path)
    {
        if (_session.IsDemoMode) return 128UL * 1024 * 1024 * 1024;
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, $"/v1/folder/size?path={Uri.EscapeDataString(path)}");
            if (!resp.IsSuccessStatusCode) return 0;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                if (data.ValueKind == JsonValueKind.Number && data.TryGetUInt64(out var u)) return u;
                if (data.ValueKind == JsonValueKind.Object) return GetULong(data, "size");
            }
        }
        catch { }
        return 0;
    }

    public async Task<List<SambaConnection>> GetSambaConnectionsAsync()
    {
        if (_session.IsDemoMode) return new();

        var list = new List<SambaConnection>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/samba/connections");
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in data.EnumerateArray())
            {
                list.Add(new SambaConnection
                {
                    Id = GetString(item, "id"),
                    Host = GetString(item, "host"),
                    Port = GetString(item, "port"),
                    Username = GetString(item, "username"),
                    MountPoint = GetString(item, "mount_point")
                });
            }
        }
        catch { }
        return list;
    }

    public async Task<(bool Ok, string Message)> MountShareAsync(MountRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.MountName) || string.IsNullOrWhiteSpace(req.Source))
            return (false, "Mount folder name and source are required.");

        var cleanName = req.MountName.Trim().Trim('/');
        var mountPoint = cleanName.StartsWith("mnt/", StringComparison.OrdinalIgnoreCase)
            ? "/" + cleanName
            : $"/mnt/{cleanName}";

        if (_session.IsDemoMode)
        {
            DemoDataProvider.AddDemoMount(req);
            _session.AddNotification("Share Mounted", $"Mounted {req.Source} at {mountPoint} (Demo).", "success");
            return (true, $"Mounted at {mountPoint} (Demo).");
        }

        try
        {
            // Ensure /mnt/<name> directory exists on CasaOS first
            await CreateFolderAsync(mountPoint);

            var optionsList = new List<string>();
            if (req.MountType.Equals("cifs", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(req.Username))
                    optionsList.Add($"username={req.Username.Trim()}");
                else
                    optionsList.Add("guest");

                if (!string.IsNullOrWhiteSpace(req.Password))
                    optionsList.Add($"password={req.Password}");

                optionsList.Add("vers=3.0");
                optionsList.Add("iocharset=utf8");
            }
            else if (req.MountType.Equals("nfs", StringComparison.OrdinalIgnoreCase))
            {
                optionsList.Add("defaults");
                optionsList.Add("_netdev");
            }
            else
            {
                optionsList.Add("defaults");
            }

            if (!string.IsNullOrWhiteSpace(req.ExtraOptions))
                optionsList.Add(req.ExtraOptions.Trim());

            var payload = JsonSerializer.Serialize(new
            {
                mount_point = mountPoint,
                fstype = req.MountType.Trim(),
                source = req.Source.Trim(),
                options = string.Join(",", optionsList)
            });

            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Post, "/v2/local_storage/mount", content);
            var body = await resp.Content.ReadAsStringAsync();

            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Share Mounted", $"Mounted {req.Source} → {mountPoint}.", "success");
                return (true, $"Mounted {req.Source} at {mountPoint}.");
            }

            return (false, ExtractMessage(body) ?? $"Mount failed (HTTP {(int)resp.StatusCode}): {body}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UnmountShareAsync(string mountPoint)
    {
        if (_session.IsDemoMode)
        {
            DemoDataProvider.RemoveDemoMount(mountPoint);
            _session.AddNotification("Share Unmounted", $"Unmounted {mountPoint} (Demo).", "info");
            return (true, $"Unmounted {mountPoint} (Demo).");
        }

        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Delete, $"/v2/local_storage/mount?mount_point={Uri.EscapeDataString(mountPoint)}");
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Share Unmounted", $"Unmounted {mountPoint}.", "info");
                return (true, $"Unmounted {mountPoint}.");
            }
            return (false, ExtractMessage(body) ?? $"Unmount failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UnmountDiskAsync(string devicePath)
    {
        if (_session.IsDemoMode)
        {
            _session.AddNotification("Disk Unmounted", $"Safely unmounted {devicePath} (Demo).", "info");
            return (true, $"Safely unmounted {devicePath} (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { path = devicePath });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Delete, "/v1/disks", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                _session.AddNotification("Disk Unmounted", $"Safely unmounted {devicePath}.", "info");
                return (true, $"Safely unmounted {devicePath}.");
            }
            return (false, ExtractMessage(body) ?? $"Unmount failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<bool> GetUsbAutoMountAsync()
    {
        if (_session.IsDemoMode) return true;
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/usb/usb-auto-mount");
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                if (data.ValueKind == JsonValueKind.String) return data.GetString()?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
                if (data.ValueKind == JsonValueKind.True) return true;
            }
        }
        catch { }
        return false;
    }

    public async Task<(bool Ok, string Message)> SetUsbAutoMountAsync(bool enabled)
    {
        if (_session.IsDemoMode) return (true, $"USB auto-mount {(enabled ? "enabled" : "disabled")} (Demo).");
        try
        {
            var payload = JsonSerializer.Serialize(new { state = enabled ? "on" : "off" });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, "/v1/usb/usb-auto-mount", content);
            if (resp.IsSuccessStatusCode) return (true, $"USB auto-mount turned {(enabled ? "ON" : "OFF")}.");
            return (false, $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // CasaOS Gateway Port (GET/PUT /v1/gateway/port)
    public async Task<int> GetGatewayPortAsync()
    {
        if (_session.IsDemoMode) return 90;
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/gateway/port");
            if (!resp.IsSuccessStatusCode) return 80;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                if (data.ValueKind == JsonValueKind.Number && data.TryGetInt32(out var n)) return n;
                if (data.ValueKind == JsonValueKind.String && int.TryParse(data.GetString(), out var s)) return s;
                if (data.ValueKind == JsonValueKind.Object) return GetInt(data, "port");
            }
        }
        catch { }
        return Uri.TryCreate(_session.ServerUrl, UriKind.Absolute, out var u) ? u.Port : 80;
    }

    public async Task<(bool Ok, string Message)> SetGatewayPortAsync(int newPort)
    {
        if (newPort < 1 || newPort > 65535)
            return (false, "Port must be between 1 and 65535.");

        if (_session.IsDemoMode)
        {
            _session.AddNotification("CasaOS Port Updated", $"Changed CasaOS Gateway port to {newPort} (Demo).", "success");
            return (true, $"CasaOS Gateway port updated to {newPort} (Demo).");
        }

        try
        {
            var payload = JsonSerializer.Serialize(new { port = newPort.ToString() });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await SendAuthorizedAsync(HttpMethod.Put, "/v1/gateway/port", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                if (Uri.TryCreate(_session.ServerUrl, UriKind.Absolute, out var cur))
                {
                    var builder = new UriBuilder(cur) { Port = newPort };
                    await _session.SetServerUrlAsync(builder.Uri.ToString().TrimEnd('/'));
                }
                _session.AddNotification("CasaOS Port Updated", $"CasaOS Gateway moved to port {newPort}.", "warning");
                return (true, $"CasaOS Gateway port changed to {newPort}. HexCasa's backend URL has been updated automatically.");
            }
            return (false, ExtractMessage(body) ?? $"Failed (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // Per-App Real-Time Hardware Usage (GET /v1/container/usage)
    public async Task<List<AppResourceUsage>> GetContainerUsageAsync()
    {
        if (_session.IsDemoMode) return DemoDataProvider.GetDemoContainerUsage();

        var list = new List<AppResourceUsage>();
        try
        {
            var resp = await SendAuthorizedAsync(HttpMethod.Get, "/v1/container/usage");
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in data.EnumerateArray())
            {
                var icon = GetString(item, "icon");
                var title = item.TryGetProperty("title", out var tElem)
                    ? FormatHelpers.PickLocalized(tElem, "")
                    : "";

                // CasaOS DockerStatsModel has { icon, title, data, previous } (no top-level "name")
                JsonElement statsObj = default;
                bool hasStats = false;
                JsonDocument? nestedStatsDoc = null;
                if (item.TryGetProperty("data", out var dElem))
                {
                    if (dElem.ValueKind == JsonValueKind.Object)
                    {
                        statsObj = dElem;
                        hasStats = true;
                    }
                    else if (dElem.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dElem.GetString()))
                    {
                        try
                        {
                            nestedStatsDoc = JsonDocument.Parse(dElem.GetString()!);
                            statsObj = nestedStatsDoc.RootElement;
                            hasStats = statsObj.ValueKind == JsonValueKind.Object;
                        }
                        catch { }
                    }
                }

                var name = GetString(item, "name").TrimStart('/');
                if (string.IsNullOrWhiteSpace(name) && hasStats)
                    name = GetString(statsObj, "name").TrimStart('/');
                if (string.IsNullOrWhiteSpace(name))
                    name = title;
                if (string.IsNullOrWhiteSpace(name))
                {
                    nestedStatsDoc?.Dispose();
                    continue;
                }
                if (string.IsNullOrWhiteSpace(title)) title = name;

                double cpuPct = 0;
                ulong memUsed = 0;
                ulong memLimit = 0;
                ulong netRx = 0;
                ulong netTx = 0;

                if (hasStats)
                {
                    if (statsObj.TryGetProperty("memory_stats", out var memStats) && memStats.ValueKind == JsonValueKind.Object)
                    {
                        var usage = GetULong(memStats, "usage");
                        ulong cache = 0;
                        if (memStats.TryGetProperty("stats", out var innerStats) && innerStats.ValueKind == JsonValueKind.Object)
                        {
                            cache = GetULong(innerStats, "inactive_file", "cache");
                        }
                        memUsed = usage > cache ? usage - cache : usage;
                        memLimit = GetULong(memStats, "limit");
                    }

                    if (statsObj.TryGetProperty("cpu_stats", out var cpuStats) && cpuStats.ValueKind == JsonValueKind.Object)
                    {
                        ulong curTotal = 0;
                        if (cpuStats.TryGetProperty("cpu_usage", out var cu))
                            curTotal = GetULong(cu, "total_usage");
                        ulong curSys = GetULong(cpuStats, "system_cpu_usage");
                        int onlineCpus = GetInt(cpuStats, "online_cpus");
                        if (onlineCpus <= 0) onlineCpus = 1;

                        JsonElement preCpu = default;
                        bool hasPre = false;
                        JsonDocument? nestedPrevDoc = null;

                        if (item.TryGetProperty("previous", out var prevElem) || item.TryGetProperty("pre", out prevElem))
                        {
                            if (prevElem.ValueKind == JsonValueKind.Object && prevElem.TryGetProperty("cpu_stats", out preCpu) && preCpu.ValueKind == JsonValueKind.Object)
                                hasPre = true;
                            else if (prevElem.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prevElem.GetString()))
                            {
                                try
                                {
                                    nestedPrevDoc = JsonDocument.Parse(prevElem.GetString()!);
                                    if (nestedPrevDoc.RootElement.TryGetProperty("cpu_stats", out preCpu) && preCpu.ValueKind == JsonValueKind.Object)
                                        hasPre = true;
                                }
                                catch { }
                            }
                        }

                        if (!hasPre && statsObj.TryGetProperty("precpu_stats", out preCpu) && preCpu.ValueKind == JsonValueKind.Object)
                            hasPre = true;

                        if (hasPre)
                        {
                            ulong preTotal = 0;
                            if (preCpu.TryGetProperty("cpu_usage", out var pcu))
                                preTotal = GetULong(pcu, "total_usage");
                            ulong preSys = GetULong(preCpu, "system_cpu_usage");

                            if (curTotal >= preTotal && curSys > preSys)
                            {
                                var cpuDelta = (double)(curTotal - preTotal);
                                var sysDelta = (double)(curSys - preSys);
                                cpuPct = Math.Round((cpuDelta / sysDelta) * onlineCpus * 100.0, 1);
                            }
                        }
                        nestedPrevDoc?.Dispose();
                    }

                    if (statsObj.TryGetProperty("networks", out var nets) && nets.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var netProp in nets.EnumerateObject())
                        {
                            if (netProp.Value.ValueKind == JsonValueKind.Object)
                            {
                                netRx += GetULong(netProp.Value, "rx_bytes");
                                netTx += GetULong(netProp.Value, "tx_bytes");
                            }
                        }
                    }
                }
                else
                {
                    cpuPct = GetDouble(item, "cpu", "cpu_percent");
                    memUsed = GetULong(item, "memory", "mem", "mem_used");
                    memLimit = GetULong(item, "mem_limit", "limit");
                }

                nestedStatsDoc?.Dispose();

                list.Add(new AppResourceUsage
                {
                    Name = name,
                    Title = title,
                    Icon = icon,
                    CpuPercent = cpuPct,
                    MemoryUsedBytes = memUsed,
                    MemoryLimitBytes = memLimit,
                    NetRxBytes = netRx,
                    NetTxBytes = netTx
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load /v1/container/usage");
        }
        return list;
    }

    // Resilient JSON helpers
    private static string? ExtractMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg)) return msg.GetString();
        }
        catch { }
        return null;
    }

    private static string GetString(JsonElement elem, params string[] names)
    {
        foreach (var n in names)
        {
            if (elem.TryGetProperty(n, out var p))
            {
                return p.ValueKind switch
                {
                    JsonValueKind.String => p.GetString() ?? string.Empty,
                    JsonValueKind.Number => p.ToString(),
                    _ => string.Empty
                };
            }
        }
        return string.Empty;
    }

    private static double GetDouble(JsonElement elem, params string[] names)
    {
        foreach (var n in names)
        {
            if (elem.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d)) return d;
                if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), out var ds)) return ds;
            }
        }
        return 0;
    }

    private static int GetInt(JsonElement elem, params string[] names)
    {
        foreach (var n in names)
        {
            if (elem.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i)) return i;
                if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var isv)) return isv;
            }
        }
        return 0;
    }

    private static ulong GetULong(JsonElement elem, params string[] names)
    {
        foreach (var n in names)
        {
            if (elem.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.Number && p.TryGetUInt64(out var u)) return u;
                if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && d >= 0) return (ulong)d;
                if (p.ValueKind == JsonValueKind.String && ulong.TryParse(p.GetString(), out var us)) return us;
            }
        }
        return 0;
    }

    private static bool GetBool(JsonElement elem, params string[] names)
    {
        foreach (var n in names)
        {
            if (elem.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.True) return true;
                if (p.ValueKind == JsonValueKind.False) return false;
            }
        }
        return false;
    }
}
