using System.Reflection;
using System.Text.Json;

namespace HexCasa.Services;

public class HexCasaUpdateCheck
{
    public bool Checked { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public bool UpdateAvailable { get; set; }
    public string ReleaseUrl { get; set; } = "https://github.com/MattKayDev/HexCasa/releases";
    public string Message { get; set; } = string.Empty;
}

public class AppVersionService
{
    private readonly IHttpClientFactory _httpClientFactory;

    public string CurrentVersion { get; }
    public string ShortVersion { get; }

    // Process-lifetime lock: once an update is triggered, stays true until HexCasa restarts
    public bool SelfUpdateTriggered { get; private set; }
    public DateTime? SelfUpdateTriggeredAtUtc { get; private set; }
    public string? SelfUpdateStatusMessage { get; private set; }
    public HexCasaUpdateCheck? LastUpdateCheck { get; private set; }

    public void MarkSelfUpdateTriggered(string message)
    {
        SelfUpdateTriggered = true;
        SelfUpdateTriggeredAtUtc = DateTime.UtcNow;
        SelfUpdateStatusMessage = message;
    }

    public AppVersionService(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            CurrentVersion = infoVer.TrimStart('v');
        }
        else
        {
            CurrentVersion = asm.GetName().Version?.ToString(3) ?? "1.1.0";
        }

        ShortVersion = FormatShortVersion(CurrentVersion);
    }

    private static string FormatShortVersion(string version)
    {
        var plusIdx = version.IndexOf('+');
        if (plusIdx > 0 && version.Length > plusIdx + 5)
        {
            return version[..(plusIdx + 5)] + "…";
        }
        return version.Length > 16 ? version[..16] + "…" : version;
    }

    public async Task<HexCasaUpdateCheck> CheckLatestReleaseAsync()
    {
        var result = new HexCasaUpdateCheck
        {
            Checked = true,
            CurrentVersion = CurrentVersion
        };

        try
        {
            using var client = _httpClientFactory.CreateClient("CasaOs");
            client.Timeout = TimeSpan.FromSeconds(8);
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/MattKayDev/HexCasa/releases/latest");
            req.Headers.TryAddWithoutValidation("User-Agent", $"HexCasa/{CurrentVersion}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            var resp = await client.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"GitHub API returned HTTP {(int)resp.StatusCode}.";
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "").TrimStart('v') : "";
            var url = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? result.ReleaseUrl) : result.ReleaseUrl;

            result.LatestVersion = tag;
            result.ReleaseUrl = url;

            if (Version.TryParse(StripSuffix(CurrentVersion), out var curRaw) &&
                Version.TryParse(StripSuffix(tag), out var latRaw))
            {
                var curV = NormalizeVersion(curRaw);
                var latV = NormalizeVersion(latRaw);
                result.UpdateAvailable = latV > curV;
                result.Message = result.UpdateAvailable
                    ? $"New release v{tag} is available (you are running v{CurrentVersion})."
                    : $"You are up to date (v{CurrentVersion}; latest GitHub release is v{tag}).";
            }
            else
            {
                result.UpdateAvailable = !string.Equals(CurrentVersion, tag, StringComparison.OrdinalIgnoreCase);
                result.Message = result.UpdateAvailable
                    ? $"Latest release is v{tag} (running v{CurrentVersion})."
                    : $"Running latest release v{CurrentVersion}.";
            }
        }
        catch (Exception ex)
        {
            result.Message = $"Could not check GitHub releases: {ex.Message}";
        }

        LastUpdateCheck = result;
        return result;
    }

    private static Version NormalizeVersion(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static string StripSuffix(string v)
    {
        var clean = (v ?? "").TrimStart('v');
        var idx = clean.IndexOfAny(['-', '+']);
        return idx > 0 ? clean[..idx] : clean;
    }
}
