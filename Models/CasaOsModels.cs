using System.Text.Json;
using System.Text.Json.Serialization;

namespace HexCasa.Models;

public class CasaOsEnvelope<T>
{
    [JsonPropertyName("success")]
    public int Success { get; set; }

    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("data")]
    public T? Data { get; set; }

    public bool IsOk => Success == 200 || Status == 200;
}

public class UserStatusData
{
    [JsonPropertyName("initialized")]
    public bool Initialized { get; set; }

    [JsonPropertyName("gpus")]
    public int Gpus { get; set; }

    [JsonPropertyName("key")]
    public string? Key { get; set; }
}

public class LoginRequest
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string Password { get; set; } = string.Empty;
}

public class LoginResponseData
{
    [JsonPropertyName("token")]
    public TokenPayload? Token { get; set; }

    [JsonPropertyName("user")]
    public UserInfo? User { get; set; }

    // Some CasaOS versions put tokens directly at top level of data
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; set; }

    [JsonPropertyName("expires_at")]
    public long ExpiresAt { get; set; }

    public string ResolvedAccessToken => Token?.AccessToken ?? AccessToken ?? string.Empty;
    public string ResolvedRefreshToken => Token?.RefreshToken ?? RefreshToken ?? string.Empty;
    public long ResolvedExpiresAt => Token?.ExpiresAt > 0 ? Token.ExpiresAt : ExpiresAt;
}

public class TokenPayload
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; set; }

    [JsonPropertyName("expires_at")]
    public long ExpiresAt { get; set; }
}

public class UserInfo
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("role")]
    public string? Role { get; set; }

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("nickname")]
    public string? Nickname { get; set; }

    [JsonPropertyName("avatar")]
    public string? Avatar { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

public class ServerConnectionInfo
{
    public bool IsReachable { get; set; }
    public string Version { get; set; } = "Unknown";
    public bool Initialized { get; set; }
    public int Gpus { get; set; }
    public string? ErrorMessage { get; set; }
}

// System Utilization
public class SystemUtilization
{
    public CpuUtilization Cpu { get; set; } = new();
    public MemoryUtilization Mem { get; set; } = new();
    public DiskUtilization SysDisk { get; set; } = new();
    public List<NetworkStat> Net { get; set; } = new();
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public class CpuUtilization
{
    public double Percent { get; set; }
    public int Cores { get; set; }
    public double Temperature { get; set; }
    public string Model { get; set; } = string.Empty;
    public string Power { get; set; } = string.Empty;
}

public class MemoryUtilization
{
    public ulong Total { get; set; }
    public ulong Available { get; set; }
    public ulong Used { get; set; }
    public ulong Free { get; set; }
    public double UsedPercent { get; set; }
}

public class DiskUtilization
{
    public ulong Total { get; set; }
    public ulong Used { get; set; }
    public ulong Avail { get; set; }
    public double UsedPercent { get; set; }
    public int Health { get; set; } = 1;
}

public class NetworkStat
{
    public string Name { get; set; } = string.Empty;
    public ulong BytesSent { get; set; }
    public ulong BytesRecv { get; set; }
    public string State { get; set; } = "up";
    public double SpeedUpBps { get; set; }
    public double SpeedDownBps { get; set; }
}

public class HardwareInfo
{
    public string DriveType { get; set; } = string.Empty;
    public string Arch { get; set; } = string.Empty;
    public string Os { get; set; } = string.Empty;
    public string Hostname { get; set; } = string.Empty;
    public string CpuModel { get; set; } = string.Empty;
    public int CpuCores { get; set; }
    public ulong TotalMemory { get; set; }
}

// Apps
public class InstalledApp
{
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string StoreAppId { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public string Status { get; set; } = "unknown";
    public string AppType { get; set; } = "v2app";
    public string Scheme { get; set; } = "http";
    public string Hostname { get; set; } = string.Empty;
    public string Port { get; set; } = string.Empty;
    public string Index { get; set; } = "/";
    public string AuthorType { get; set; } = string.Empty;

    public bool IsRunning => Status.Equals("running", StringComparison.OrdinalIgnoreCase);

    public string GetLaunchUrl(string serverUrl)
    {
        if (string.IsNullOrWhiteSpace(Port) && string.IsNullOrWhiteSpace(Hostname))
            return string.Empty;

        var uri = Uri.TryCreate(serverUrl, UriKind.Absolute, out var parsed) ? parsed : null;
        var host = !string.IsNullOrWhiteSpace(Hostname) ? Hostname : (uri?.Host ?? "192.168.0.102");
        var scheme = string.IsNullOrWhiteSpace(Scheme) ? "http" : Scheme;
        var portPart = string.IsNullOrWhiteSpace(Port) ? string.Empty : $":{Port}";
        var indexPart = string.IsNullOrWhiteSpace(Index) ? "/" : (Index.StartsWith('/') ? Index : "/" + Index);
        return $"{scheme}://{host}{portPart}{indexPart}";
    }
}

public class StoreApp
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Tagline { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "Utilities";
    public string Developer { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public List<string> Screenshots { get; set; } = new();
    public string PortMap { get; set; } = string.Empty;
    public bool IsInstalled { get; set; }
    public bool Featured { get; set; }
}

// Storage & Disks
public class DiskDrive
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Serial { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public ulong Size { get; set; }
    public int Temperature { get; set; }
    public string Health { get; set; } = "Healthy";
    public string Tran { get; set; } = "sata";
    public bool NeedFormat { get; set; }
    public List<DiskPartition> Children { get; set; } = new();
}

public class DiskPartition
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string MountPoint { get; set; } = string.Empty;
    public string FsType { get; set; } = string.Empty;
    public ulong Size { get; set; }
    public ulong Used { get; set; }
    public ulong Avail { get; set; }
    public double UsedPercent => Size > 0 ? Math.Round((double)Used / Size * 100, 1) : 0;
}

public class StorageVolume
{
    public string Name { get; set; } = string.Empty;
    public string MountPoint { get; set; } = string.Empty;
    public string FsType { get; set; } = "ext4";
    public string DriveName { get; set; } = string.Empty;
    public ulong Size { get; set; }
    public ulong Used { get; set; }
    public ulong Avail { get; set; }
    public string Type { get; set; } = "Volume";
    public bool PersistedInFstab { get; set; }
    public bool IsBootPartition { get; set; }
    public double UsedPercent => Size > 0 ? Math.Round((double)Used / Size * 100, 1) : 0;
}

// Folders & Samba
public class FileSystemEntry
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public bool IsDir { get; set; }
    public ulong Size { get; set; }
    public DateTime Modified { get; set; }
    public string Extensions { get; set; } = string.Empty;
}

public class SambaShare
{
    public string Id { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Anonymous { get; set; }
}

public class SambaConnection
{
    public string Id { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Port { get; set; } = "445";
    public string Username { get; set; } = string.Empty;
    public string MountPoint { get; set; } = string.Empty;
    public List<string> Directories { get; set; } = new();
}

public class MountEntry
{
    public int Id { get; set; }
    public string MountPoint { get; set; } = string.Empty;
    public string FsType { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Options { get; set; } = string.Empty;

    // Enriched storage telemetry (matched from /v1/storage, /v1/disks, or /v1/folder/size)
    public ulong TotalBytes { get; set; }
    public ulong UsedBytes { get; set; }
    public ulong AvailBytes { get; set; }
    public string Health { get; set; } = "Healthy";
    public int Temperature { get; set; }
    public bool HasCapacityStats => TotalBytes > 0;
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes * 100, 1) : 0;
    public bool IsMntFolder => MountPoint.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase) || MountPoint == "/mnt";
}

public class MountRequest
{
    public string MountType { get; set; } = "cifs"; // cifs, nfs, local
    public string MountName { get; set; } = string.Empty; // becomes /mnt/<MountName>
    public string Source { get; set; } = string.Empty; // //192.168.0.50/Media or 192.168.0.50:/export or /dev/sdb1
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string ExtraOptions { get; set; } = string.Empty;
    public bool PersistAcrossReboot { get; set; }
}

public class AppStoreSource
{
    public int Id { get; set; }
    public string Url { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
}

public class AppResourceUsage
{
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public double CpuPercent { get; set; }
    public ulong MemoryUsedBytes { get; set; }
    public ulong MemoryLimitBytes { get; set; }
    public ulong StorageBytes { get; set; }
    public bool StorageMeasured { get; set; }
    public ulong NetRxBytes { get; set; }
    public ulong NetTxBytes { get; set; }
    public double MemoryPercent => MemoryLimitBytes > 0 ? Math.Round((double)MemoryUsedBytes / MemoryLimitBytes * 100, 1) : 0;
}

public class DashboardLayoutPrefs
{
    public bool ShowServerBanner { get; set; } = true;
    public bool ShowHealthStrip { get; set; } = true;
    public bool ShowCpuKpi { get; set; } = true;
    public bool ShowMemoryKpi { get; set; } = true;
    public bool ShowStorageKpi { get; set; } = true;
    public bool ShowNetworkKpi { get; set; } = true;

    public bool ShowStoragePools { get; set; } = true;
    public bool ShowDeckModules { get; set; } = true;
    public bool ShowInstalledApps { get; set; } = true;
    public int MaxDashboardApps { get; set; } = 6;

    // Order of the main sections on the dashboard
    public List<string> SectionOrder { get; set; } =
    [
        "health",
        "storage_and_modules",
        "apps"
    ];

    public static DashboardLayoutPrefs Default() => new();
}

// UI Activity / Notifications
public class ActivityNotification
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Severity { get; set; } = "info"; // info, success, warning, error
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public bool IsRead { get; set; }
}

public static class FormatHelpers
{
    public static string FormatBytes(ulong bytes)
    {
        string[] sizes = ["B", "KB", "MB", "GB", "TB", "PB"];
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return order >= 3 ? $"{len:0.00} {sizes[order]}" : $"{len:0.#} {sizes[order]}";
    }

    public static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024:0.1} KB/s";
        return $"{bytesPerSec / (1024 * 1024):0.2} MB/s";
    }

    public static string PickLocalized(JsonElement elem, string fallback = "")
    {
        if (elem.ValueKind == JsonValueKind.String)
            return elem.GetString() ?? fallback;

        if (elem.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "en_us", "en_US", "en", "EN_US" })
            {
                if (elem.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    var s = val.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
            foreach (var prop in elem.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    var s = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
        }
        return fallback;
    }
}
