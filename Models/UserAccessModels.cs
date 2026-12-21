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

    public static string CanonicalizePosixPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return "/";
        var normalized = rawPath.Replace('\\', '/');
        var stack = new List<string>();
        foreach (var seg in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(seg);
        }
        return stack.Count == 0 ? "/" : "/" + string.Join('/', stack);
    }

    public bool IsPathAllowed(string path)
    {
        if (IsAdmin) return true;
        if (!CanAccessShares) return false;
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Any(c => c < 0x20 || c == 0x7f)) return false;

        var norm = CanonicalizePosixPath(path);
        if (AllowedSharePaths.Count == 0) return true;

        return AllowedSharePaths.Any(allowed =>
        {
            if (string.IsNullOrWhiteSpace(allowed)) return false;
            var a = CanonicalizePosixPath(allowed.Trim());
            if (a == "/") return true;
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
