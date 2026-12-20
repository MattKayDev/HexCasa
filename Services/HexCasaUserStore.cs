using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HexCasa.Models;

namespace HexCasa.Services;

public class HexCasaUserStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _usersPath;
    private readonly LocalSessionTokenStore _sessionTokens;
    private readonly ServerSessionStore _serverSessions;
    private readonly object _lock = new();
    private List<HexCasaUser> _users;

    // In-memory CasaOS backend service token captured when the CasaOS Admin signs in,
    // allowing HexCasa-specific users to view their permitted apps/shares without sharing CasaOS admin credentials.
    public string BackendServiceAccessToken { get; private set; } = string.Empty;
    public string BackendServiceRefreshToken { get; private set; } = string.Empty;
    public string BackendServiceServerUrl { get; private set; } = string.Empty;

    public bool HasBackendServiceSession => !string.IsNullOrWhiteSpace(BackendServiceAccessToken);

    public event Action? OnChange;

    public HexCasaUserStore(
        IWebHostEnvironment env,
        LocalSessionTokenStore sessionTokens,
        ServerSessionStore serverSessions)
    {
        _sessionTokens = sessionTokens;
        _serverSessions = serverSessions;
        var dataDir = Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _usersPath = Path.Combine(dataDir, "hexcasa-users.json");
        _users = Load();
    }

    internal void RegisterBackendServiceSession(string serverUrl, string accessToken, string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return;
        lock (_lock)
        {
            BackendServiceServerUrl = serverUrl;
            BackendServiceAccessToken = accessToken;
            if (!string.IsNullOrWhiteSpace(refreshToken))
                BackendServiceRefreshToken = refreshToken;
        }
    }

    private List<HexCasaUser> Load()
    {
        try
        {
            if (File.Exists(_usersPath))
            {
                var json = File.ReadAllText(_usersPath);
                var list = JsonSerializer.Deserialize<List<HexCasaUser>>(json);
                if (list is not null) return list;
            }
        }
        catch { }
        return new List<HexCasaUser>();
    }

    private void SaveUnsafe()
    {
        File.WriteAllText(_usersPath, JsonSerializer.Serialize(_users, JsonOpts));
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(_usersPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
    }

    public List<HexCasaUser> GetAllUsers(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "list HexCasa users");
        lock (_lock) return _users.OrderBy(u => u.Username).ToList();
    }

    public HexCasaUser? GetById(string id)
    {
        lock (_lock) return _users.FirstOrDefault(u => u.Id == id);
    }

    public HexCasaUser? GetByUsername(string username)
    {
        lock (_lock) return _users.FirstOrDefault(u => u.Username.Equals(username.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public (bool Ok, string Message) CreateUser(CasaOsSessionState session, string username, string displayName, string password, HexCasaPermissions permissions)
    {
        SessionGuard.RequireAdmin(session, "create HexCasa users");
        var cleanUser = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanUser) || cleanUser.Length < 2)
            return (false, "Username must be at least 2 characters.");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            return (false, "Password must be at least 8 characters.");

        lock (_lock)
        {
            if (_users.Any(u => u.Username.Equals(cleanUser, StringComparison.OrdinalIgnoreCase)))
                return (false, $"User '{cleanUser}' already exists.");

            var (hash, salt) = HashPassword(password);
            _users.Add(new HexCasaUser
            {
                Username = cleanUser,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? cleanUser : displayName.Trim(),
                PasswordHash = hash,
                PasswordSalt = salt,
                IsEnabled = true,
                Permissions = permissions
            });
            SaveUnsafe();
        }
        OnChange?.Invoke();
        return (true, $"Created HexCasa user '{cleanUser}'.");
    }

    public (bool Ok, string Message) UpdateUser(CasaOsSessionState session, string id, string displayName, bool isEnabled, HexCasaPermissions permissions, string? newPassword = null)
    {
        SessionGuard.RequireAdmin(session, "update HexCasa users");
        bool shouldRevokeSessions = false;
        lock (_lock)
        {
            var user = _users.FirstOrDefault(u => u.Id == id);
            if (user is null) return (false, "User not found.");

            var passwordChanged = !string.IsNullOrWhiteSpace(newPassword);
            if (passwordChanged && newPassword!.Length < 8)
                return (false, "New password must be at least 8 characters.");

            user.DisplayName = string.IsNullOrWhiteSpace(displayName) ? user.Username : displayName.Trim();
            user.IsEnabled = isEnabled;
            user.Permissions = permissions;

            if (passwordChanged)
            {
                var (hash, salt) = HashPassword(newPassword!);
                user.PasswordHash = hash;
                user.PasswordSalt = salt;
            }

            shouldRevokeSessions = !isEnabled || passwordChanged;
            SaveUnsafe();
        }

        if (shouldRevokeSessions)
        {
            _sessionTokens.RevokeUser(id);
            _serverSessions.RevokeLocalUser(id);
        }

        OnChange?.Invoke();
        return (true, "User updated.");
    }

    public (bool Ok, string Message) DeleteUser(CasaOsSessionState session, string id)
    {
        SessionGuard.RequireAdmin(session, "delete HexCasa users");
        lock (_lock)
        {
            var removed = _users.RemoveAll(u => u.Id == id);
            if (removed == 0) return (false, "User not found.");
            SaveUnsafe();
        }
        _sessionTokens.RevokeUser(id);
        _serverSessions.RevokeLocalUser(id);
        OnChange?.Invoke();
        return (true, "User deleted.");
    }

    public (bool Ok, HexCasaUser? User, string? Error) Authenticate(string username, string password, bool isRemoteRequest)
    {
        var user = GetByUsername(username);
        if (user is null) return (false, null, null); // Not a HexCasa-local user; caller can try CasaOS login

        if (!user.IsEnabled)
            return (false, null, "This HexCasa account is disabled.");

        if (!VerifyPassword(password, user.PasswordHash, user.PasswordSalt))
            return (false, null, "Invalid username or password.");

        if (isRemoteRequest && !user.Permissions.IsAdmin && !user.Permissions.CanAccessRemote)
            return (false, null, "Remote access is not permitted for this account. Sign in from the local network or ask an admin to enable Remote Access.");

        return (true, user, null);
    }

    public static bool IsRemoteRequest(HttpContext? ctx)
    {
        if (ctx is null) return false;

        // Explicit Cloudflare Tunnel or reverse proxy external header
        if (ctx.Request.Headers.ContainsKey("CF-Connecting-IP"))
            return true;

        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;

        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 4)
        {
            // Private LAN ranges: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
            if (bytes[0] == 10) return false;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
            if (bytes[0] == 192 && bytes[1] == 168) return false;
            // Tailscale CGNAT (100.64.0.0/10) counts as remote!
            return true;
        }
        return true;
    }

    private static (string Hash, string Salt) HashPassword(string password)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var hashBytes = Rfc2898DeriveBytes.Pbkdf2(password, saltBytes, 100_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(hashBytes), Convert.ToBase64String(saltBytes));
    }

    private static bool VerifyPassword(string password, string expectedHashBase64, string saltBase64)
    {
        try
        {
            var saltBytes = Convert.FromBase64String(saltBase64);
            var expectedBytes = Convert.FromBase64String(expectedHashBase64);
            var actualBytes = Rfc2898DeriveBytes.Pbkdf2(password, saltBytes, 100_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }
        catch
        {
            return false;
        }
    }
}
