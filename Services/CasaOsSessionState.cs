using HexCasa.Models;
using Microsoft.JSInterop;

namespace HexCasa.Services;

public class CasaOsSessionState
{
    private readonly IJSRuntime _js;
    private bool _hydrated;

    public string ServerUrl { get; set; }
    public string AccessToken { get; private set; } = string.Empty;
    public string RefreshToken { get; private set; } = string.Empty;
    public long ExpiresAt { get; private set; }
    public string Username { get; private set; } = string.Empty;
    public string CasaOsVersion { get; set; } = "0.4.15";
    public bool IsDemoMode { get; private set; }
    public bool IsDarkMode { get; private set; } = true;
    public int PollingIntervalSeconds { get; set; } = 3;
    public bool HideSelfInAppsList { get; private set; } = true;
    public string SelfContainerName { get; private set; } = "hexcasa";
    public DashboardLayoutPrefs DashboardPrefs { get; private set; } = DashboardLayoutPrefs.Default();

    public bool IsAuthenticated => IsDemoMode || !string.IsNullOrWhiteSpace(AccessToken);

    public List<ActivityNotification> Notifications { get; } = new();
    public int UnreadNotifications => Notifications.Count(n => !n.IsRead);

    public event Action? OnChange;

    public CasaOsSessionState(IConfiguration config, IJSRuntime js)
    {
        _js = js;
        var envUrl = Environment.GetEnvironmentVariable("CASAOS_URL");
        var defaultUrl = !string.IsNullOrWhiteSpace(envUrl)
            ? envUrl
            : (config["CasaOs:DefaultServerUrl"] ?? "http://192.168.0.102");
        ServerUrl = NormalizeUrl(defaultUrl);
    }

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
            var savedUrl = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_server_url");
            if (!string.IsNullOrWhiteSpace(savedUrl)) ServerUrl = NormalizeUrl(savedUrl);

            var savedToken = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_access_token");
            var savedRefresh = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_refresh_token");
            var savedUser = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_username");
            var savedDemo = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_demo");
            var savedTheme = await _js.InvokeAsync<string?>("localStorage.getItem", "hexcasa_theme");

            if (!string.IsNullOrWhiteSpace(savedToken))
            {
                AccessToken = savedToken;
                RefreshToken = savedRefresh ?? string.Empty;
                Username = savedUser ?? "admin";
                IsDemoMode = false;
            }
            else if (savedDemo == "true")
            {
                IsDemoMode = true;
                Username = "demo";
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
        ServerUrl = NormalizeUrl(serverUrl);
        Username = username;
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        ExpiresAt = expiresAt;
        IsDemoMode = false;

        await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        await SafeSetStorageAsync("hexcasa_access_token", AccessToken);
        await SafeSetStorageAsync("hexcasa_refresh_token", RefreshToken);
        await SafeSetStorageAsync("hexcasa_username", Username);
        await SafeRemoveStorageAsync("hexcasa_demo");

        AddNotification("Connected to CasaOS", $"Signed in as {username} on {ServerUrl}", "success");
        NotifyStateChanged();
    }

    public async Task UpdateTokensAsync(string accessToken, string refreshToken, long expiresAt)
    {
        AccessToken = accessToken;
        if (!string.IsNullOrWhiteSpace(refreshToken)) RefreshToken = refreshToken;
        ExpiresAt = expiresAt;
        await SafeSetStorageAsync("hexcasa_access_token", AccessToken);
        await SafeSetStorageAsync("hexcasa_refresh_token", RefreshToken);
        NotifyStateChanged();
    }

    public async Task EnterDemoModeAsync(string? serverUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(serverUrl))
            ServerUrl = NormalizeUrl(serverUrl);

        IsDemoMode = true;
        Username = "demo";
        AccessToken = string.Empty;
        RefreshToken = string.Empty;

        await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        await SafeSetStorageAsync("hexcasa_demo", "true");
        await SafeRemoveStorageAsync("hexcasa_access_token");

        AddNotification("Demo Mode Active", $"Previewing HexCasa UI. Sign in anytime to control {ServerUrl} live.", "info");
        NotifyStateChanged();
    }

    public async Task SignOutAsync()
    {
        AccessToken = string.Empty;
        RefreshToken = string.Empty;
        ExpiresAt = 0;
        Username = string.Empty;
        IsDemoMode = false;

        await SafeRemoveStorageAsync("hexcasa_access_token");
        await SafeRemoveStorageAsync("hexcasa_refresh_token");
        await SafeRemoveStorageAsync("hexcasa_username");
        await SafeRemoveStorageAsync("hexcasa_demo");

        NotifyStateChanged();
    }

    public async Task SetServerUrlAsync(string url)
    {
        ServerUrl = NormalizeUrl(url);
        await SafeSetStorageAsync("hexcasa_server_url", ServerUrl);
        NotifyStateChanged();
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
