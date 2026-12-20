namespace HexCasa.Models;

public class HexCasaPermissions
{
    public bool IsAdmin { get; set; }
    public bool CanAccessApps { get; set; } = true;
    public bool CanManageApps { get; set; }
    public bool CanAccessStorage { get; set; }
    public bool CanAccessShares { get; set; } = true;
    public bool CanAccessTerminal { get; set; }
    public bool CanAccessRemote { get; set; } = true;
    public List<string> AllowedSharePaths { get; set; } = new();

    public static HexCasaPermissions None() => new()
    {
        IsAdmin = false,
        CanAccessApps = false,
        CanManageApps = false,
        CanAccessStorage = false,
        CanAccessShares = false,
        CanAccessTerminal = false,
        CanAccessRemote = false
    };

    public static HexCasaPermissions FullAdmin() => new()
    {
        IsAdmin = true,
        CanAccessApps = true,
        CanManageApps = true,
        CanAccessStorage = true,
        CanAccessShares = true,
        CanAccessTerminal = true,
        CanAccessRemote = true
    };

    public bool IsPathAllowed(string path)
    {
        if (IsAdmin || AllowedSharePaths.Count == 0) return true;
        var norm = (path ?? "/").TrimEnd('/');
        if (string.IsNullOrEmpty(norm)) norm = "/";
        return AllowedSharePaths.Any(allowed =>
        {
            var a = allowed.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(a)) return false;
            return norm.Equals(a, StringComparison.OrdinalIgnoreCase) ||
                   norm.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase);
        });
    }
}

public class HexCasaUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string PasswordSalt { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public HexCasaPermissions Permissions { get; set; } = new();
}
