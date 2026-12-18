using HexCasa.Models;

namespace HexCasa.Services;

/// <summary>
/// Standalone native Linux backend scaffold for future OctoHome OS
/// (direct /proc telemetry, System.IO file manager, Docker socket + compose,
/// native GitHub App Store sync, and direct hdparm/SMART/fstab/smbd control).
/// Activated via HexCasa:BackendMode=OctoHome or HEXCASA_BACKEND=OctoHome.
/// </summary>
public class OctoHomeNativeBackend : ISystemBackend
{
    private readonly CasaOsSessionState _session;

    public OctoHomeNativeBackend(CasaOsSessionState session)
    {
        _session = session;
    }

    public BackendDescriptor Backend { get; } = new(
        Id: "octohome",
        DisplayName: "OctoHome OS (Native)",
        Description: "Standalone native Linux / Docker backend (staged for OctoHome OS).",
        SupportsNativeHardware: true,
        SupportsExpertModeUrl: false);

    private static (bool Ok, string Message) Staged(string feature) =>
        (false, $"OctoHome Native backend for '{feature}' is staged for a future release. Set HEXCASA_BACKEND=CasaOs to use CasaOS.");

    public Task<ServerConnectionInfo> CheckConnectionAsync(string? serverUrl = null) =>
        Task.FromResult(new ServerConnectionInfo
        {
            IsReachable = true,
            Version = "OctoHome-Dev"
        });

    public Task<(bool Success, string? Error)> LoginAsync(string serverUrl, string username, string password) =>
        Task.FromResult<(bool, string?)>((false, "OctoHome native authentication is staged for a future release."));

    public Task<(bool Ok, string Message)> ChangePasswordAsync(string oldPassword, string newPassword) =>
        Task.FromResult(Staged("auth:change-password"));

    public Task<SystemUtilization> GetUtilizationAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetUtilization() : new SystemUtilization());

    public Task<DiskUtilization> GetSystemDiskAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetUtilization().SysDisk : new DiskUtilization());

    public Task<HardwareInfo> GetHardwareInfoAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetHardwareInfo() : new HardwareInfo { Os = "OctoHome OS" });

    public Task<string> GetSystemLogsAsync() =>
        Task.FromResult("[OctoHome Native] journalctl log streaming staged for native backend.");

    public Task<(bool Ok, string Message)> PowerActionAsync(string action) =>
        Task.FromResult(Staged($"power:{action}"));

    public Task<List<InstalledApp>> GetInstalledAppsAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetInstalledApps() : new List<InstalledApp>());

    public Task<(bool Ok, string Message)> SetAppStatusAsync(string appName, string action) =>
        Task.FromResult(Staged($"docker:{action}"));

    public Task<(bool Ok, string Message)> UninstallAppAsync(string appName) =>
        Task.FromResult(Staged("docker:uninstall"));

    public Task<string> GetAppLogsAsync(string appName) =>
        Task.FromResult("[OctoHome Native] Docker socket log streaming staged.");

    public Task<(bool Ok, string Yaml, string? Error)> GetComposeYamlAsync(string appName) =>
        Task.FromResult(_session.IsDemoMode
            ? (true, DemoDataProvider.GetDemoComposeYaml(appName), (string?)null)
            : (false, "", "OctoHome native compose storage staged."));

    public Task<(bool Ok, string Message)> SaveComposeYamlAsync(string appName, string yaml, bool dryRun = false, bool checkPortConflict = false) =>
        Task.FromResult(Staged("docker:compose-save"));

    public Task<(bool Ok, string Message)> UpdateAppImageAsync(string appName) =>
        Task.FromResult(Staged("docker:pull-update"));

    public Task<Dictionary<string, string>> GetUpgradableAppsAsync() =>
        Task.FromResult(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    public Task<List<AppResourceUsage>> GetContainerUsageAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetDemoContainerUsage() : new List<AppResourceUsage>());

    public Task<List<StoreApp>> GetAppStoreAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetStoreApps() : new List<StoreApp>());

    public Task<(bool Ok, string Message)> SyncAppStoresAsync() =>
        Task.FromResult(Staged("appstore:sync"));

    public Task<(bool Ok, string Message)> InstallStoreAppAsync(StoreApp app) =>
        Task.FromResult(Staged("appstore:install"));

    public Task<(bool Ok, string Yaml, string? Error)> GetStoreAppComposeAsync(string storeAppId) =>
        Task.FromResult<(bool, string, string?)>((false, "", "OctoHome native App Store catalog staged."));

    public Task<(bool Ok, string Message)> InstallCustomComposeAsync(string appName, string yaml, bool dryRun = false) =>
        Task.FromResult(Staged("docker:custom-compose"));

    public Task<List<AppStoreSource>> GetAppStoreSourcesAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetDemoAppStores() : new List<AppStoreSource>());

    public Task<(bool Ok, string Message)> AddAppStoreSourceAsync(string url) =>
        Task.FromResult(Staged("appstore:add-source"));

    public Task<List<DiskDrive>> GetDisksAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetDisks() : new List<DiskDrive>());

    public Task<List<StorageVolume>> GetStorageVolumesAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetStorageVolumes() : new List<StorageVolume>());

    public Task<List<MountEntry>> GetMountsWithStorageAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetDemoMounts() : new List<MountEntry>());

    public Task<ulong> GetFolderSizeAsync(string path) => Task.FromResult(0UL);

    public Task<List<SambaConnection>> GetSambaConnectionsAsync() =>
        Task.FromResult(new List<SambaConnection>());

    public Task<(bool Ok, string Message)> MountShareAsync(MountRequest req) =>
        Task.FromResult(Staged("storage:mount"));

    public Task<(bool Ok, string Message)> UnmountShareAsync(string mountPoint) =>
        Task.FromResult(Staged("storage:unmount"));

    public Task<(bool Ok, string Message)> UnmountDiskAsync(string devicePath) =>
        Task.FromResult(Staged("storage:unmount-disk"));

    public Task<bool> GetUsbAutoMountAsync() => Task.FromResult(false);

    public Task<(bool Ok, string Message)> SetUsbAutoMountAsync(bool enabled) =>
        Task.FromResult(Staged("storage:usb-automount"));

    public Task<List<FileSystemEntry>> GetFoldersAsync(string path) =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetFolders(path) : new List<FileSystemEntry>());

    public Task<(bool Ok, string Message)> CreateFolderAsync(string path) =>
        Task.FromResult(Staged("files:mkdir"));

    public Task<(bool Ok, string Message)> CreateFileAsync(string path) =>
        Task.FromResult(Staged("files:create"));

    public Task<(bool Ok, string Content, string? Error)> GetFileContentAsync(string path) =>
        Task.FromResult<(bool, string, string?)>((false, "", "OctoHome native file read staged."));

    public Task<(bool Ok, string Message)> SaveFileContentAsync(string path, string textContent) =>
        Task.FromResult(Staged("files:save"));

    public Task<(bool Ok, string Message)> RenamePathAsync(string oldPath, string newPath) =>
        Task.FromResult(Staged("files:rename"));

    public Task<(bool Ok, string Message)> DeletePathsAsync(IEnumerable<string> paths) =>
        Task.FromResult(Staged("files:delete"));

    public Task<(bool Ok, string Message)> OperateFilesAsync(string operation, IEnumerable<string> sourcePaths, string destinationDir, string style = "overwrite") =>
        Task.FromResult(Staged($"files:{operation}"));

    public Task<(bool Ok, string Message)> UploadFileAsync(string targetDir, string fileName, Stream fileStream, long size) =>
        Task.FromResult(Staged("files:upload"));

    public Task<List<SambaShare>> GetSambaSharesAsync() =>
        Task.FromResult(_session.IsDemoMode ? DemoDataProvider.GetSambaShares() : new List<SambaShare>());

    public Task<(bool Ok, string Message)> CreateSambaShareAsync(string path, bool anonymous) =>
        Task.FromResult(Staged("samba:create-share"));

    public Task<(bool Ok, string Message)> DeleteSambaShareAsync(string id) =>
        Task.FromResult(Staged("samba:delete-share"));

    public Task<int> GetGatewayPortAsync() => Task.FromResult(80);

    public Task<(bool Ok, string Message)> SetGatewayPortAsync(int newPort) =>
        Task.FromResult(Staged("gateway:port"));
}
