using System.Net;
using System.Text;
using System.Text.Json;
using HexCasa.Models;
using Microsoft.JSInterop;

namespace HexCasa.Services;

public class CasaOsSessionState
{
    private readonly IJSRuntime _js;
    private readonly HexCasaUserStore _userStore;
    private readonly LocalSessionTokenStore _localSessions;
    private readonly ServerSessionStore _serverSessions;
    private readonly FileDownloadTokenStore _fileDownloadTokens;
    private readonly LogDownloadTokenStore _logDownloadTokens;
    private readonly IHttpContextAccessor _httpAccessor;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string? _cookieSessionId;
    private bool _hydrated;
    private string? _localSessionToken;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string ConfiguredServerUrl { get; }
    public bool AllowCustomServerUrl { get; }
    public string? SessionId { get; private set; }
    public string? PendingCookieTicket { get; private set; }
    public string ServerUrl { get; set; }
    public string AccessToken { get; private set; } = string.Empty;
    public string RefreshToken { get; private set; } = string.Empty;
    public long ExpiresAt { get; private set; }
    public string Username { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public bool IsHexCasaLocalUser { get; private set; }
    public string? HexCasaUserId { get; private set; }
    public HexCasaPermissions Permissions { get; private set; } = HexCasaPermissions.None();
    public bool IsRemoteConnection { get; private set; }
    public string CasaOsVersion { get; set; } = "0.4.15";
    public bool IsDarkMode { get; private set; } = true;
    public int PollingIntervalSeconds { get; set; } = 3;
    public bool HideSelfInAppsList { get; private set; } = true;
    public string SelfContainerName { get; private set; } = "hexcasa";
    public string DefaultAppsFilter { get; private set; } = "All"; // "All" or "Running"
    public bool HideTbdFeatures { get; private set; }
    public DashboardLayoutPrefs DashboardPrefs { get; private set; } = DashboardLayoutPrefs.Default();

    public bool IsAuthenticated => !string.IsNullOrWhiteSpace(AccessToken) || IsHexCasaLocalUser;
    public bool IsAdmin => IsAuthenticated && Permissions.IsAdmin;

    public List<ActivityNotification> Notifications { get; } = new();
    public int UnreadNotifications => Notifications.Count(n => !n.IsRead);

    public event Action? OnChange;

    public CasaOsSessionState(
        IConfiguration config,
        IJSRuntime js,
        HexCasaUserStore userStore,
        LocalSessionTokenStore localSessions,
        ServerSessionStore serverSessions,
        FileDownloadTokenStore fileDownloadTokens,
        LogDownloadTokenStore logDownloadTokens,
        IHttpContextAccessor httpAccessor,
        IHttpClientFactory httpClientFactory)
    {
        _js = js;
        _userStore = userStore;
        _localSessions = localSessions;
        _serverSessions = serverSessions;
        _fileDownloadTokens = fileDownloadTokens;
        _logDownloadTokens = logDownloadTokens;
        _httpAccessor = httpAccessor;
        _httpClientFactory = httpClientFactory;
        _cookieSessionId = httpAccessor.HttpContext?.User?.FindFirst("hexcasa_sid")?.Value;
        IsRemoteConnection = HexCasaUserStore.IsRemoteRequest(httpAccessor.HttpContext);
        var envUrl = Environment.GetEnvironmentVariable("CASAOS_URL");
        var defaultUrl = !string.IsNullOrWhiteSpace(envUrl)
            ? envUrl
            : (config["CasaOs:DefaultServerUrl"] ?? "http://192.168.0.102");
        ConfiguredServerUrl = NormalizeUrl(defaultUrl);
        ServerUrl = ConfiguredServerUrl;

        var envAllowCustom = Environment.GetEnvironmentVariable("HEXCASA_ALLOW_CUSTOM_SERVER_URL");
        AllowCustomServerUrl = !string.IsNullOrWhiteSpace(envAllowCustom)
            ? envAllowCustom.Equals("true", StringComparison.OrdinalIgnoreCase) || envAllowCustom == "1"
            : config.GetValue<bool>("CasaOs:AllowCustomServerUrl", false);
    }

    public string ResolveTargetServerUrl(string? requestedUrl) =>
        AllowCustomServerUrl && !string.IsNullOrWhiteSpace(requestedUrl)
            ? NormalizeUrl(requestedUrl)
            : ConfiguredServerUrl;

    public static string NormalizeUrl(string url)
    {
        var trimmed = (url ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed)) return "http://192.168.0.102";
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }
        return trimmed;
    }

    public async Task HydrateAsync()
    {
        if (_hydrated) return;
        _hydrated = true;

        try
        {
            if (AllowCustomServerUrl)
            {
                var savedUrl = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_server_url");
                if (!string.IsNullOrWhiteSpace(savedUrl)) ServerUrl = NormalizeUrl(savedUrl);
            }
            else
            {
                ServerUrl = ConfiguredServerUrl;
            }

            // Proactively purge legacy browser-stored tokens & Demo Mode keys;
            // sessions are now backed strictly by HttpOnly encrypted cookies + ServerSessionStore.
            await SafeRemoveStorageAsync("hexcasa_demo");
            await SafeRemoveStorageAsync("hexcasa_local_user_id");
            await SafeRemoveStorageAsync("hexcasa_local_session");
            await SafeRemoveStorageAsync("hexcasa_access_token");
            await SafeRemoveStorageAsync("hexcasa_refresh_token");
            await SafeRemoveStorageAsync("hexcasa_username");

            var savedTheme = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_theme");

            if (!string.IsNullOrWhiteSpace(_cookieSessionId) &&
                _serverSessions.TryGet(_cookieSessionId, out var rec) &&
                rec is not null)
            {
                if (rec.IsLocalUser && !string.IsNullOrWhiteSpace(rec.LocalUserId))
                {
                    var localUser = _userStore.GetById(rec.LocalUserId);
                    if (localUser is not null && localUser.IsEnabled &&
                        (!IsRemoteConnection || localUser.Permissions.IsAdmin || localUser.Permissions.CanAccessRemote))
                    {
                        SessionId = rec.SessionId;
                        ServerUrl = ResolveTargetServerUrl(rec.ServerUrl);
                        IsHexCasaLocalUser = true;
                        HexCasaUserId = localUser.Id;
                        Username = localUser.Username;
                        DisplayName = localUser.DisplayName;
                        Permissions = localUser.Permissions;
                        AccessToken = _userStore.BackendServiceAccessToken;
                        RefreshToken = _userStore.BackendServiceRefreshToken;
                    }
                    else
                    {
                        _serverSessions.RevokeSession(rec.SessionId);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(rec.AccessToken))
                {
                    var targetUrl = ResolveTargetServerUrl(rec.ServerUrl);
                    var validation = await ValidateTokenAsync(targetUrl, rec.AccessToken, rec.RefreshToken);
                    if (validation.Valid)
                    {
                        SessionId = rec.SessionId;
                        ServerUrl = targetUrl;
                        AccessToken = validation.AccessToken;
                        RefreshToken = validation.RefreshToken;
                        ExpiresAt = validation.ExpiresAt;
                        Username = string.IsNullOrWhiteSpace(validation.Username)
                            ? (string.IsNullOrWhiteSpace(rec.Username) ? "admin" : rec.Username)
                            : validation.Username;
                        DisplayName = Username;
                        Permissions = HexCasaPermissions.FullAdmin();
                        IsHexCasaLocalUser = false;
                        _userStore.RegisterBackendServiceSession(ServerUrl, AccessToken, RefreshToken);

                        if (validation.WasRefreshed)
                        {
                            _serverSessions.UpdateTokens(rec.SessionId, AccessToken, RefreshToken, ExpiresAt);
                        }
                    }
                    else
                    {
                        _serverSessions.RevokeSession(rec.SessionId);
                        AccessToken = string.Empty;
                        RefreshToken = string.Empty;
                        Permissions = HexCasaPermissions.None();
                    }
                }
            }

            if (savedTheme == "light")
            {
                IsDarkMode = false;
            }

            var savedHideSelf = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_hide_self");
            if (savedHideSelf == "false") HideSelfInAppsList = false;
            else if (savedHideSelf == "true") HideSelfInAppsList = true;

            var savedSelfName = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_self_name");
            if (!string.IsNullOrWhiteSpace(savedSelfName)) SelfContainerName = savedSelfName.Trim();

            var savedPoll = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_poll_sec");
            if (int.TryParse(savedPoll, out var pollSec) && pollSec >= 0 && pollSec <= 60)
                PollingIntervalSeconds = pollSec;

            var savedAppsFilter = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_default_apps_filter");
            if (savedAppsFilter is "All" or "Running")
                DefaultAppsFilter = savedAppsFilter;

            var savedHideTbd = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_hide_tbd");
            if (savedHideTbd == "true") HideTbdFeatures = true;

            var savedPrefs = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_dashboard_prefs");
            if (!string.IsNullOrWhiteSpace(savedPrefs))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<DashboardLayoutPrefs>(savedPrefs);
                    if (parsed is not null)
                    {
                        if (parsed.SectionOrder is null || parsed.SectionOrder.Count == 0)
                            parsed.SectionOrder = DashboardLayoutPrefs.Default().SectionOrder;
                        DashboardPrefs = parsed;
                    }
                }
                catch { }
            }

            NotifyStateChanged();
        }
        catch
        {
            // Ignore JS interop failures during early lifecycle
        }
    }

    public async Task SetAuthenticatedAsync(string serverUrl, string username, string accessToken, string refreshToken, long expiresAt)
    {
        if (!string.IsNullOrWhiteSpace(_localSessionToken))
        {
            _localSessions.RevokeToken(_localSessionToken);
            _localSessionToken = null;
        }
        if (!string.IsNullOrWhiteSpace(SessionId))
            _serverSessions.RevokeSession(SessionId);

        ServerUrl = ResolveTargetServerUrl(serverUrl);
        Username = username;
        DisplayName = username;
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        ExpiresAt = expiresAt;
        IsHexCasaLocalUser = false;
        HexCasaUserId = null;
        Permissions = HexCasaPermissions.FullAdmin();

        SessionId = _serverSessions.CreateCasaOsSession(ServerUrl, Username, AccessToken, RefreshToken, ExpiresAt);
        PendingCookieTicket = _serverSessions.MintExchangeTicket(SessionId);

        _userStore.RegisterBackendServiceSession(ServerUrl, AccessToken, RefreshToken);

        if (AllowCustomServerUrl)
            await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        await SafeRemoveStorageAsync("hexcasa_access_token");
        await SafeRemoveStorageAsync("hexcasa_refresh_token");
        await SafeRemoveStorageAsync("hexcasa_username");
        await SafeRemoveStorageAsync("hexcasa_local_session");
        await SafeRemoveStorageAsync("hexcasa_local_user_id");
        await SafeRemoveStorageAsync("hexcasa_demo");

        AddNotification("Connected to CasaOS", $"Signed in as {username} (Admin) on {ServerUrl}", "success");
        NotifyStateChanged();
    }

    public async Task SetHexCasaUserAuthenticatedAsync(string serverUrl, HexCasaUser user)
    {
        if (!string.IsNullOrWhiteSpace(_localSessionToken))
        {
            _localSessions.RevokeToken(_localSessionToken);
            _localSessionToken = null;
        }
        if (!string.IsNullOrWhiteSpace(SessionId))
            _serverSessions.RevokeSession(SessionId);

        ServerUrl = ResolveTargetServerUrl(serverUrl);
        Username = user.Username;
        DisplayName = user.DisplayName;
        IsHexCasaLocalUser = true;
        HexCasaUserId = user.Id;
        Permissions = user.Permissions;
        AccessToken = _userStore.BackendServiceAccessToken;
        RefreshToken = _userStore.BackendServiceRefreshToken;

        SessionId = _serverSessions.CreateLocalUserSession(ServerUrl, user);
        PendingCookieTicket = _serverSessions.MintExchangeTicket(SessionId);

        if (AllowCustomServerUrl)
            await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        await SafeRemoveStorageAsync("hexcasa_local_session");
        await SafeRemoveStorageAsync("hexcasa_local_user_id");
        await SafeRemoveStorageAsync("hexcasa_access_token");
        await SafeRemoveStorageAsync("hexcasa_refresh_token");
        await SafeRemoveStorageAsync("hexcasa_username");
        await SafeRemoveStorageAsync("hexcasa_demo");

        AddNotification("Signed In", $"Welcome back, {user.DisplayName}!", "success");
        NotifyStateChanged();
    }

    public Task UpdateTokensAsync(string accessToken, string refreshToken, long expiresAt)
    {
        AccessToken = accessToken;
        if (!string.IsNullOrWhiteSpace(refreshToken)) RefreshToken = refreshToken;
        ExpiresAt = expiresAt;
        _serverSessions.UpdateTokens(SessionId, AccessToken, RefreshToken, ExpiresAt);
        NotifyStateChanged();
        return Task.CompletedTask;
    }

    public async Task SignOutAsync()
    {
        if (!string.IsNullOrWhiteSpace(SessionId))
        {
            _fileDownloadTokens.RevokeSession(SessionId);
            _logDownloadTokens.RevokeSession(SessionId);
            _serverSessions.RevokeSession(SessionId);
            SessionId = null;
        }
        PendingCookieTicket = null;
        if (!string.IsNullOrWhiteSpace(HexCasaUserId))
        {
            _localSessions.RevokeUser(HexCasaUserId);
            _serverSessions.RevokeLocalUser(HexCasaUserId);
        }
        if (!string.IsNullOrWhiteSpace(_localSessionToken))
        {
            _localSessions.RevokeToken(_localSessionToken);
            _localSessionToken = null;
        }

        AccessToken = string.Empty;
        RefreshToken = string.Empty;
        ExpiresAt = 0;
        Username = string.Empty;
        DisplayName = string.Empty;
        IsHexCasaLocalUser = false;
        HexCasaUserId = null;
        Permissions = HexCasaPermissions.None();

        await SafeRemoveStorageAsync("hexcasa_access_token");
        await SafeRemoveStorageAsync("hexcasa_refresh_token");
        await SafeRemoveStorageAsync("hexcasa_username");
        await SafeRemoveStorageAsync("hexcasa_local_session");
        await SafeRemoveStorageAsync("hexcasa_local_user_id");
        await SafeRemoveStorageAsync("hexcasa_demo");

        NotifyStateChanged();
    }

    public async Task SetServerUrlAsync(string url)
    {
        if (!AllowCustomServerUrl)
        {
            ServerUrl = ConfiguredServerUrl;
            NotifyStateChanged();
            return;
        }
        ServerUrl = NormalizeUrl(url);
        await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        NotifyStateChanged();
    }

    private sealed record TokenValidationResult(
        bool Valid,
        string AccessToken,
        string RefreshToken,
        long ExpiresAt,
        string Username,
        bool WasRefreshed);

    private async Task<TokenValidationResult> ValidateTokenAsync(string serverUrl, string accessToken, string? refreshToken)
    {
        var baseUrl = ResolveTargetServerUrl(serverUrl);
        var (ok, unauthorized, username) = await ProbeCurrentUserAsync(baseUrl, accessToken);
        if (ok)
        {
            return new TokenValidationResult(true, accessToken, refreshToken ?? string.Empty, ExpiresAt, username, false);
        }

        if (unauthorized && !string.IsNullOrWhiteSpace(refreshToken))
        {
            var refreshed = await TryRefreshAgainstServerAsync(baseUrl, refreshToken);
            if (refreshed.Ok && !string.IsNullOrWhiteSpace(refreshed.AccessToken))
            {
                var (ok2, _, username2) = await ProbeCurrentUserAsync(baseUrl, refreshed.AccessToken);
                if (ok2)
                {
                    return new TokenValidationResult(
                        true,
                        refreshed.AccessToken,
                        string.IsNullOrWhiteSpace(refreshed.RefreshToken) ? refreshToken : refreshed.RefreshToken,
                        refreshed.ExpiresAt,
                        username2,
                        true);
                }
            }
        }

        return new TokenValidationResult(false, string.Empty, string.Empty, 0, string.Empty, false);
    }

    private async Task<(bool Ok, bool Unauthorized, string Username)> ProbeCurrentUserAsync(string baseUrl, string accessToken)
    {
        try
        {
            using var client = _httpClientFactory.CreateClient("CasaOs");
            client.Timeout = TimeSpan.FromSeconds(8);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1/users/current");
            req.Headers.TryAddWithoutValidation("Authorization", accessToken);
            using var resp = await client.SendAsync(req);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return (false, true, string.Empty);

            if (!resp.IsSuccessStatusCode)
                return (false, false, string.Empty);

            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var succ) && succ.ValueKind == JsonValueKind.Number && succ.GetInt32() != 200)
                return (false, false, string.Empty);

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return (false, false, string.Empty);

            var username = data.TryGetProperty("username", out var uProp) && uProp.ValueKind == JsonValueKind.String
                ? (uProp.GetString() ?? string.Empty)
                : string.Empty;

            return (true, false, username);
        }
        catch
        {
            return (false, false, string.Empty);
        }
    }

    private async Task<(bool Ok, string AccessToken, string RefreshToken, long ExpiresAt)> TryRefreshAgainstServerAsync(string baseUrl, string refreshToken)
    {
        try
        {
            using var client = _httpClientFactory.CreateClient("CasaOs");
            client.Timeout = TimeSpan.FromSeconds(8);
            var payload = JsonSerializer.Serialize(new { refresh_token = refreshToken });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{baseUrl}/v1/users/refresh", content);
            if (!resp.IsSuccessStatusCode)
                return (false, string.Empty, string.Empty, 0);

            var body = await resp.Content.ReadAsStringAsync();
            var env = JsonSerializer.Deserialize<CasaOsEnvelope<TokenPayload>>(body, JsonOptions);
            if (env?.IsOk == true && !string.IsNullOrWhiteSpace(env.Data?.AccessToken))
            {
                return (true, env.Data.AccessToken, env.Data.RefreshToken ?? refreshToken, env.Data.ExpiresAt);
            }
        }
        catch { }

        return (false, string.Empty, string.Empty, 0);
    }

    public async Task ToggleThemeAsync()
    {
        IsDarkMode = !IsDarkMode;
        await SafeSetStorageAsync("hexcasa_theme", IsDarkMode ? "dark" : "light");
        NotifyStateChanged();
    }

    public async Task SaveDashboardPrefsAsync(DashboardLayoutPrefs prefs)
    {
        DashboardPrefs = prefs;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(prefs);
            await SafeSetStorageAsync("hexcasa_dashboard_prefs", json);
        }
        catch { }
        NotifyStateChanged();
    }

    public async Task ResetDashboardPrefsAsync()
    {
        DashboardPrefs = DashboardLayoutPrefs.Default();
        await SafeRemoveStorageAsync("hexcasa_dashboard_prefs");
        NotifyStateChanged();
    }

    public async Task SetPollingIntervalAsync(int seconds)
    {
        PollingIntervalSeconds = Math.Clamp(seconds, 0, 60);
        await SafeSetStorageAsync("hexcasa_poll_sec", PollingIntervalSeconds.ToString());
        NotifyStateChanged();
    }

    public async Task SetDefaultAppsFilterAsync(string filter)
    {
        DefaultAppsFilter = filter == "Running" ? "Running" : "All";
        await SafeSetStorageAsync("hexcasa_default_apps_filter", DefaultAppsFilter);
        NotifyStateChanged();
    }

    public async Task SetHideTbdFeaturesAsync(bool hide)
    {
        HideTbdFeatures = hide;
        await SafeSetStorageAsync("hexcasa_hide_tbd", HideTbdFeatures ? "true" : "false");
        NotifyStateChanged();
    }

    public async Task SetHideSelfAsync(bool hide, string? containerName = null)
    {
        HideSelfInAppsList = hide;
        if (!string.IsNullOrWhiteSpace(containerName))
            SelfContainerName = containerName.Trim();

        await SafeSetStorageAsync("hexcasa_hide_self", HideSelfInAppsList ? "true" : "false");
        await SafeSetStorageAsync("hexcasa_self_name", SelfContainerName);
        NotifyStateChanged();
    }

    public bool ShouldHideApp(InstalledApp app)
    {
        if (!HideSelfInAppsList) return false;
        var target = string.IsNullOrWhiteSpace(SelfContainerName) ? "hexcasa" : SelfContainerName.Trim();
        return app.Name.Equals(target, StringComparison.OrdinalIgnoreCase) ||
               app.StoreAppId.Equals(target, StringComparison.OrdinalIgnoreCase) ||
               app.Title.Equals(target, StringComparison.OrdinalIgnoreCase);
    }

    public void AddNotification(string title, string message, string severity = "info")
    {
        Notifications.Insert(0, new ActivityNotification
        {
            Title = title,
            Message = message,
            Severity = severity,
            Timestamp = DateTime.Now
        });

        if (Notifications.Count > 50)
            Notifications.RemoveRange(50, Notifications.Count - 50);

        NotifyStateChanged();
    }

    public void MarkAllNotificationsRead()
    {
        foreach (var n in Notifications) n.IsRead = true;
        NotifyStateChanged();
    }

    public void ClearNotifications()
    {
        Notifications.Clear();
        NotifyStateChanged();
    }

    private async Task SafeSetStorageAsync(string key, string value)
    {
        try { await _js.InvokeVoidAsync("localStorage.setItem", key, value); } catch { }
    }

    private async Task SafeRemoveStorageAsync(string key)
    {
        try { await _js.InvokeVoidAsync("localStorage.removeItem", key); } catch { }
    }

    private void NotifyStateChanged() => OnChange?.Invoke();
}
