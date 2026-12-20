using System.Text.Json;

namespace HexCasa.Services;

public class WebBookmark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string Category { get; set; } = "External";
}

/// <summary>
/// Persists user-pinned Custom Web Link tiles (Router, Proxmox, Pi-hole, Switch, etc.)
/// shown alongside installed Docker apps on the Dashboard and Apps pages.
/// </summary>
public class WebBookmarkStore
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<WebBookmark> _items = new();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public WebBookmarkStore(IWebHostEnvironment env)
    {
        var dataDir = Directory.Exists("/app/data")
            ? "/app/data"
            : Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _filePath = Path.Combine(dataDir, "bookmarks.json");
        Load();
    }

    public List<WebBookmark> GetAll()
    {
        lock (_lock)
        {
            return _items.Select(b => new WebBookmark
            {
                Id = b.Id,
                Title = b.Title,
                Url = b.Url,
                IconUrl = b.IconUrl,
                Category = b.Category
            }).ToList();
        }
    }

    public (bool Ok, string Message) Add(CasaOsSessionState session, string title, string url, string? iconUrl = null, string? category = null)
    {
        SessionGuard.RequirePermission(session, p => p.CanManageApps, "add web bookmarks");
        title = title.Trim();
        url = url.Trim();
        if (string.IsNullOrWhiteSpace(title)) return (false, "Title is required.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return (false, "URL must start with http:// or https://");

        var cleanIconUrl = iconUrl?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(cleanIconUrl) &&
            (!Uri.TryCreate(cleanIconUrl, UriKind.Absolute, out var iconUri) ||
             (iconUri.Scheme != Uri.UriSchemeHttp && iconUri.Scheme != Uri.UriSchemeHttps)))
        {
            return (false, "Icon URL must start with http:// or https://");
        }

        lock (_lock)
        {
            _items.Add(new WebBookmark
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                Title = title,
                Url = url,
                IconUrl = cleanIconUrl,
                Category = string.IsNullOrWhiteSpace(category) ? "External" : category.Trim()
            });
            Save();
        }
        return (true, $"Pinned web link '{title}'.");
    }

    public void Remove(CasaOsSessionState session, string id)
    {
        SessionGuard.RequirePermission(session, p => p.CanManageApps, "remove web bookmarks");
        lock (_lock)
        {
            if (_items.RemoveAll(b => b.Id == id) > 0)
                Save();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            _items = JsonSerializer.Deserialize<List<WebBookmark>>(json) ?? new();
        }
        catch
        {
            _items = new();
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_items, JsonOpts));
        }
        catch { }
    }
}
