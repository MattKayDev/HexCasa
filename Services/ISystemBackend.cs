using HexCasa.Models;

namespace HexCasa.Services;

/// <summary>
/// Describes the active system backend driving the HexCasa / OctoHome UI.
/// </summary>
public record BackendDescriptor(
    string Id,
    string DisplayName,
    string Description,
    bool SupportsNativeHardware,
    bool SupportsExpertModeUrl);

/// <summary>
/// Platform-agnostic backend contract for HexCasa and future OctoHome OS.
/// Decouples all Blazor UI pages from CasaOS so native Linux / Docker / systemd
/// implementations can replace CasaOS module-by-module without rewriting the UI.
/// </summary>
public interface ISystemBackend
{
    BackendDescriptor Backend { get; }

    // Connection & Authentication
    Task<ServerConnectionInfo> CheckConnectionAsync(string? serverUrl = null);
    Task<(bool Success, string? Error)> LoginAsync(string serverUrl, string username, string password);
    Task<(bool Ok, string Message)> ChangePasswordAsync(string oldPassword, string newPassword);

    // System Telemetry, Logs & Power
    Task<SystemUtilization> GetUtilizationAsync();
    Task<DiskUtilization> GetSystemDiskAsync();
    Task<HardwareInfo> GetHardwareInfoAsync();
    Task<string> GetSystemLogsAsync();
    Task<(bool Ok, string Message)> PowerActionAsync(string action);

    // Apps, Compose & App Store
    Task<List<InstalledApp>> GetInstalledAppsAsync();
    Task<(bool Ok, string Message)> SetAppStatusAsync(string appName, string action);
    Task<(bool Ok, string Message)> UninstallAppAsync(string appName);
    Task<string> GetAppLogsAsync(string appName);
    Task<(bool Ok, string Yaml, string? Error)> GetComposeYamlAsync(string appName);
    Task<(bool Ok, string Message)> SaveComposeYamlAsync(string appName, string yaml, bool dryRun = false, bool checkPortConflict = false);
    Task<(bool Ok, string Message)> UpdateAppImageAsync(string appName);
    Task<Dictionary<string, string>> GetUpgradableAppsAsync();
    Task<List<AppResourceUsage>> GetContainerUsageAsync();
    Task<List<StoreApp>> GetAppStoreAsync();
    Task<(bool Ok, string Message)> SyncAppStoresAsync();
    Task<(bool Ok, string Message)> InstallStoreAppAsync(StoreApp app);
    Task<(bool Ok, string Yaml, string? Error)> GetStoreAppComposeAsync(string storeAppId);
    Task<(bool Ok, string Message)> InstallCustomComposeAsync(string appName, string yaml, bool dryRun = false);
    Task<List<AppStoreSource>> GetAppStoreSourcesAsync();
    Task<(bool Ok, string Message)> AddAppStoreSourceAsync(string url);

    // Storage, Disks & Mounts
    Task<List<DiskDrive>> GetDisksAsync();
    Task<List<StorageVolume>> GetStorageVolumesAsync();
    Task<List<MountEntry>> GetMountsWithStorageAsync();
    Task<ulong> GetFolderSizeAsync(string path);
    Task<List<SambaConnection>> GetSambaConnectionsAsync();
    Task<(bool Ok, string Message)> MountShareAsync(MountRequest req);
    Task<(bool Ok, string Message)> UnmountShareAsync(string mountPoint);
    Task<(bool Ok, string Message)> UnmountDiskAsync(string devicePath);
    Task<bool> GetUsbAutoMountAsync();
    Task<(bool Ok, string Message)> SetUsbAutoMountAsync(bool enabled);

    // File Manager & Samba Shares
    Task<List<FileSystemEntry>> GetFoldersAsync(string path);
    Task<(bool Ok, string Message)> CreateFolderAsync(string path);
    Task<(bool Ok, string Message)> CreateFileAsync(string path);
    Task<(bool Ok, string Content, string? Error)> GetFileContentAsync(string path);
    Task<(bool Ok, string Message)> SaveFileContentAsync(string path, string textContent);
    Task<(bool Ok, string Message)> RenamePathAsync(string oldPath, string newPath);
    Task<(bool Ok, string Message)> DeletePathsAsync(IEnumerable<string> paths);
    Task<(bool Ok, string Message)> OperateFilesAsync(string operation, IEnumerable<string> sourcePaths, string destinationDir, string style = "overwrite");
    Task<(bool Ok, string Message)> UploadFileAsync(string targetDir, string fileName, Stream fileStream, long size);
    Task<List<SambaShare>> GetSambaSharesAsync();
    Task<(bool Ok, string Message)> CreateSambaShareAsync(string path, bool anonymous);
    Task<(bool Ok, string Message)> DeleteSambaShareAsync(string id);

    // Gateway / Host Configuration
    Task<int> GetGatewayPortAsync();
    Task<(bool Ok, string Message)> SetGatewayPortAsync(int newPort);
}
