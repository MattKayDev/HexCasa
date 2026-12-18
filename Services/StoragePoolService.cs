using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HexCasa.Services;

public class MergerFsPoolInfo
{
    public string Name { get; set; } = string.Empty;
    public string MountPoint { get; set; } = string.Empty;
    public List<string> SourceBranches { get; set; } = new();
    public ulong TotalBytes { get; set; }
    public ulong UsedBytes { get; set; }
    public ulong AvailBytes { get; set; }
    public bool PersistedInFstab { get; set; }
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes * 100, 1) : 0;
}

public class ZfsPoolInfo
{
    public string Name { get; set; } = string.Empty;
    public string Health { get; set; } = "ONLINE";
    public ulong SizeBytes { get; set; }
    public ulong AllocBytes { get; set; }
    public ulong FreeBytes { get; set; }
    public double CapacityPercent { get; set; }
    public string MountPoint { get; set; } = string.Empty;
}

public class ImportableDiskPartition
{
    public string DevicePath { get; set; } = string.Empty;
    public string DiskModel { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string FsType { get; set; } = string.Empty;
    public string Uuid { get; set; } = string.Empty;
    public ulong SizeBytes { get; set; }
    public string SuggestedMountPoint { get; set; } = string.Empty;
}

public class ImportableZfsPool
{
    public string PoolName { get; set; } = string.Empty;
    public string PoolId { get; set; } = string.Empty;
    public string State { get; set; } = "ONLINE";
    public string RawStatus { get; set; } = string.Empty;
}

public class StoragePoolOverview
{
    public bool MergerFsInstalled { get; set; }
    public bool ZfsInstalled { get; set; }
    public List<MergerFsPoolInfo> MergerFsPools { get; set; } = new();
    public List<ZfsPoolInfo> ZfsPools { get; set; } = new();
    public List<ImportableDiskPartition> ImportablePartitions { get; set; } = new();
    public List<ImportableZfsPool> ImportableZfsPools { get; set; } = new();
}

/// <summary>
/// Manages non-destructive MergerFS pools, ZFS pools (Mirror/Stripe/RAIDZ/Scrub/Export),
/// and zero-wipe importing of existing disks and foreign ZFS pools from other machines.
/// </summary>
public class StoragePoolService
{
    private static readonly Regex SafeNameRegex = new(@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,31}$", RegexOptions.Compiled);
    private static readonly Regex SafePathRegex = new(@"^/[a-zA-Z0-9._/\- ]+$", RegexOptions.Compiled);
    private static readonly Regex SafeDevRegex = new(@"^/dev/[a-zA-Z0-9._/\-]+$", RegexOptions.Compiled);

    private readonly SshDriveControlService _ssh;
    private readonly CasaOsSessionState _session;

    // Demo Mode in-memory state
    private static readonly List<MergerFsPoolInfo> DemoMergerPools =
    [
        new()
        {
            Name = "MediaPool",
            MountPoint = "/mnt/MediaPool",
            SourceBranches = ["/mnt/Disk1-16TB", "/mnt/Disk2-16TB"],
            TotalBytes = 32UL * 1024 * 1024 * 1024 * 1024,
            UsedBytes = 9_800UL * 1024 * 1024 * 1024,
            AvailBytes = 22_968UL * 1024 * 1024 * 1024,
            PersistedInFstab = true
        }
    ];

    private static readonly List<ZfsPoolInfo> DemoZfsPools =
    [
        new()
        {
            Name = "vault",
            Health = "ONLINE",
            SizeBytes = 16UL * 1024 * 1024 * 1024 * 1024,
            AllocBytes = 4_200UL * 1024 * 1024 * 1024,
            FreeBytes = 12_184UL * 1024 * 1024 * 1024,
            CapacityPercent = 25.6,
            MountPoint = "/mnt/vault"
        }
    ];

    private static readonly List<ImportableDiskPartition> DemoImportPartitions =
    [
        new()
        {
            DevicePath = "/dev/sdc1",
            DiskModel = "ST16000VN001-2RV103 (Seagate IronWolf 16TB)",
            Label = "Archive16TB",
            FsType = "ext4",
            Uuid = "a4f9c210-81d3-4b92-9f44-1c2d3e4f5a6b",
            SizeBytes = 16UL * 1024 * 1024 * 1024 * 1024,
            SuggestedMountPoint = "/mnt/Archive16TB"
        }
    ];

    private static readonly List<ImportableZfsPool> DemoImportZfs =
    [
        new()
        {
            PoolName = "truenas-tank",
            PoolId = "1482930184729104821",
            State = "ONLINE",
            RawStatus = "  pool: truenas-tank\n    id: 1482930184729104821\n state: ONLINE\nconfig:\n\ttruenas-tank  ONLINE\n\t  mirror-0    ONLINE\n\t    sdd       ONLINE\n\t    sde       ONLINE"
        }
    ];

    public StoragePoolService(SshDriveControlService ssh, CasaOsSessionState session)
    {
        _ssh = ssh;
        _session = session;
    }

    public async Task<StoragePoolOverview> GetOverviewAsync()
    {
        if (_session.IsDemoMode)
        {
            return new StoragePoolOverview
            {
                MergerFsInstalled = true,
                ZfsInstalled = true,
                MergerFsPools = DemoMergerPools.ToList(),
                ZfsPools = DemoZfsPools.ToList(),
                ImportablePartitions = DemoImportPartitions.ToList(),
                ImportableZfsPools = DemoImportZfs.ToList()
            };
        }

        var overview = new StoragePoolOverview();
        if (!_ssh.IsConnected) return overview;

        var (_, toolsOut, _) = await _ssh.RunSudoCommandAsync(
            "echo \"MFS:$(command -v mergerfs >/dev/null 2>&1 && echo 1 || echo 0)\"; " +
            "echo \"ZFS:$(command -v zpool >/dev/null 2>&1 && echo 1 || echo 0)\"");
        overview.MergerFsInstalled = toolsOut.Contains("MFS:1");
        overview.ZfsInstalled = toolsOut.Contains("ZFS:1");

        var fstabMounts = await _ssh.GetFstabMountPointsAsync();

        // 1. Active MergerFS pools
        var (_, mfsOut, _) = await _ssh.RunSudoCommandAsync("findmnt -t fuse.mergerfs -n -o SOURCE,TARGET 2>/dev/null || true");
        foreach (var rawLine in mfsOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = rawLine.LastIndexOf(' ');
            if (idx <= 0) continue;
            var source = rawLine[..idx].Trim();
            var target = rawLine[(idx + 1)..].Trim();
            var branches = source.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var (total, used, avail) = await GetDfBytesAsync(target);
            overview.MergerFsPools.Add(new MergerFsPoolInfo
            {
                Name = Path.GetFileName(target.TrimEnd('/')) is { Length: > 0 } n ? n : target,
                MountPoint = target,
                SourceBranches = branches,
                TotalBytes = total,
                UsedBytes = used,
                AvailBytes = avail,
                PersistedInFstab = fstabMounts.Contains(target)
            });
        }

        // 2. Active ZFS pools + importable foreign ZFS pools
        if (overview.ZfsInstalled)
        {
            var (_, zOut, _) = await _ssh.RunSudoCommandAsync("zpool list -H -p -o name,size,alloc,free,cap,health 2>/dev/null || true");
            foreach (var line in zOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var cols = line.Split('\t');
                if (cols.Length < 6) continue;
                var poolName = cols[0].Trim();
                ulong.TryParse(cols[1], out var sz);
                ulong.TryParse(cols[2], out var alloc);
                ulong.TryParse(cols[3], out var free);
                double.TryParse(cols[4].TrimEnd('%'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var cap);
                var (_, mpOut, _) = await _ssh.RunSudoCommandAsync($"zfs get -H -o value mountpoint '{poolName}' 2>/dev/null || true");
                overview.ZfsPools.Add(new ZfsPoolInfo
                {
                    Name = poolName,
                    SizeBytes = sz,
                    AllocBytes = alloc,
                    FreeBytes = free,
                    CapacityPercent = cap,
                    Health = cols[5].Trim(),
                    MountPoint = mpOut.Trim()
                });
            }

            // Read-only scan for foreign / exported ZFS pools on plugged-in drives
            var (_, impOut, _) = await _ssh.RunSudoCommandAsync("zpool import 2>/dev/null || true");
            overview.ImportableZfsPools = ParseImportableZfsPools(impOut);
        }

        // 3. Unmounted partitions with existing filesystems (zero-wipe importable drives from other machines)
        var (_, lsblkOut, _) = await _ssh.RunSudoCommandAsync("lsblk -J -b -f -o NAME,PATH,TYPE,FSTYPE,LABEL,UUID,SIZE,MOUNTPOINT,MODEL 2>/dev/null || true");
        overview.ImportablePartitions = ParseImportablePartitions(lsblkOut);

        return overview;
    }

    public async Task<(bool Ok, string Message)> InstallPackageAsync(string packageName)
    {
        if (packageName != "mergerfs" && packageName != "zfsutils-linux")
            return (false, "Unsupported package.");

        if (_session.IsDemoMode)
            return (true, $"Installed {packageName} (Demo).");

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        var (ok, _, err) = await _ssh.RunSudoCommandAsync(
            $"DEBIAN_FRONTEND=noninteractive apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq {packageName}");
        return ok
            ? (true, $"Installed {packageName} on host.")
            : (false, $"Failed to install {packageName}: {err}");
    }

    public async Task<(bool Ok, string Message)> CreateMergerFsPoolAsync(
        string poolName,
        List<string> sourceDirs,
        string createPolicy = "mfs",
        bool persistInFstab = true)
    {
        poolName = poolName.Trim();
        if (!SafeNameRegex.IsMatch(poolName))
            return (false, "Pool name must be 1–32 letters, numbers, hyphens, or underscores.");

        var cleanSources = sourceDirs
            .Select(s => s.Trim().TrimEnd('/'))
            .Where(s => !string.IsNullOrWhiteSpace(s) && SafePathRegex.IsMatch(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (cleanSources.Count < 2)
            return (false, "Select at least 2 mounted directories to pool with MergerFS.");

        var mountPoint = $"/mnt/{poolName}";

        if (_session.IsDemoMode)
        {
            DemoMergerPools.RemoveAll(p => p.Name.Equals(poolName, StringComparison.OrdinalIgnoreCase));
            DemoMergerPools.Add(new MergerFsPoolInfo
            {
                Name = poolName,
                MountPoint = mountPoint,
                SourceBranches = cleanSources,
                TotalBytes = (ulong)cleanSources.Count * 16UL * 1024 * 1024 * 1024 * 1024,
                UsedBytes = 1200UL * 1024 * 1024 * 1024,
                AvailBytes = (ulong)cleanSources.Count * 15UL * 1024 * 1024 * 1024 * 1024,
                PersistedInFstab = persistInFstab
            });
            _session.AddNotification("MergerFS Pool Created", $"Pooled {cleanSources.Count} paths into {mountPoint} (Demo).", "success");
            return (true, $"Created MergerFS pool at {mountPoint} (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        var validPolicy = createPolicy is "mfs" or "epmfs" or "lfs" or "ff" ? createPolicy : "mfs";
        var branchesSpec = string.Join(":", cleanSources);
        var opts = $"defaults,allow_other,use_ino,category.create={validPolicy},minfreespace=4G,fsname=hexcasa-{poolName}";

        var (okMount, _, errMount) = await _ssh.RunSudoCommandAsync(
            $"mkdir -p '{mountPoint}' && mergerfs -o '{opts}' '{branchesSpec}' '{mountPoint}'");
        if (!okMount)
            return (false, $"MergerFS mount failed: {errMount}");

        if (persistInFstab)
        {
            var marker = $"HEXCASA-MERGERFS-{poolName}";
            var fstabLine = $"{branchesSpec} {mountPoint} fuse.mergerfs {opts},nofail 0 0";
            var block = $"# {marker}-START\n{fstabLine}\n# {marker}-END\n";
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(block));
            var (okFstab, _, errFstab) = await _ssh.RunSudoCommandAsync(
                $"bash -c \"cp -n /etc/fstab /etc/fstab.hexcasa.bak 2>/dev/null || true; " +
                $"sed -i '/# {marker}-START/,/# {marker}-END/d' /etc/fstab; " +
                $"echo '{b64}' | base64 -d >> /etc/fstab\"");
            if (!okFstab)
                return (true, $"Pool mounted at {mountPoint}, but /etc/fstab update failed: {errFstab}");
        }

        _session.AddNotification("MergerFS Pool Created", $"Pooled {cleanSources.Count} drives into {mountPoint}.", "success");
        return (true, $"MergerFS pool mounted at {mountPoint}" + (persistInFstab ? " and persisted in /etc/fstab." : "."));
    }

    public async Task<(bool Ok, string Message)> RemoveMergerFsPoolAsync(string mountPoint)
    {
        if (!SafePathRegex.IsMatch(mountPoint)) return (false, "Invalid mount point.");
        var poolName = Path.GetFileName(mountPoint.TrimEnd('/'));

        if (_session.IsDemoMode)
        {
            DemoMergerPools.RemoveAll(p => p.MountPoint.Equals(mountPoint, StringComparison.OrdinalIgnoreCase));
            return (true, $"Removed MergerFS pool {mountPoint} (Demo). Underlying drive data is untouched.");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        var marker = $"HEXCASA-MERGERFS-{Regex.Replace(poolName, @"[^a-zA-Z0-9_-]", "")}";
        var (ok, _, err) = await _ssh.RunSudoCommandAsync(
            $"bash -c \"umount '{mountPoint}' || umount -l '{mountPoint}'; " +
            $"sed -i '/# {marker}-START/,/# {marker}-END/d' /etc/fstab || true\"");
        return ok
            ? (true, $"Unmounted MergerFS pool {mountPoint} and removed from /etc/fstab. Underlying drives remain untouched.")
            : (false, $"Failed to remove MergerFS pool: {err}");
    }

    public async Task<(bool Ok, string Message)> CreateZfsPoolAsync(
        string poolName,
        string layout,
        List<string> devicePaths,
        string compression = "lz4",
        bool atimeOff = true)
    {
        poolName = poolName.Trim().ToLowerInvariant();
        if (!SafeNameRegex.IsMatch(poolName))
            return (false, "ZFS pool name must be 1–32 letters, numbers, hyphens, or underscores.");

        var cleanDevs = devicePaths.Where(d => SafeDevRegex.IsMatch(d.Trim())).Distinct().ToList();
        var minRequired = layout switch
        {
            "mirror" => 2,
            "raidz" => 3,
            "raidz2" => 4,
            _ => 1
        };
        if (cleanDevs.Count < minRequired)
            return (false, $"{layout.ToUpperInvariant()} requires at least {minRequired} drive(s).");

        var mountPoint = $"/mnt/{poolName}";
        if (_session.IsDemoMode)
        {
            DemoZfsPools.RemoveAll(p => p.Name.Equals(poolName, StringComparison.OrdinalIgnoreCase));
            var usableCount = layout switch
            {
                "mirror" => 1,
                "raidz" => Math.Max(1, cleanDevs.Count - 1),
                "raidz2" => Math.Max(1, cleanDevs.Count - 2),
                _ => cleanDevs.Count
            };
            var sz = (ulong)usableCount * 16UL * 1024 * 1024 * 1024 * 1024;
            DemoZfsPools.Add(new ZfsPoolInfo
            {
                Name = poolName,
                Health = "ONLINE",
                SizeBytes = sz,
                AllocBytes = 1024UL * 1024 * 16,
                FreeBytes = sz,
                CapacityPercent = 0.1,
                MountPoint = mountPoint
            });
            _session.AddNotification("ZFS Pool Created", $"Created ZFS {layout} pool '{poolName}' at {mountPoint} (Demo).", "success");
            return (true, $"Created ZFS {layout} pool '{poolName}' mounted at {mountPoint} (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        // Resolve stable /dev/disk/by-id paths so ZFS never loses drives if /dev/sdX letters shift
        var resolvedDevs = new List<string>();
        foreach (var dev in cleanDevs)
        {
            var devName = Path.GetFileName(dev.Trim());
            var (_, byIdOut, _) = await _ssh.RunSudoCommandAsync(
                $"ls -l /dev/disk/by-id/ 2>/dev/null | grep -E '/{devName}$' | grep -v 'wwn-' | head -n 1 | awk '{{print $9}}' || true");
            resolvedDevs.Add(!string.IsNullOrWhiteSpace(byIdOut) ? $"/dev/disk/by-id/{byIdOut.Trim()}" : dev.Trim());
        }

        var vdevType = layout is "mirror" or "raidz" or "raidz2" ? layout + " " : "";
        var comp = compression is "lz4" or "zstd" or "off" ? compression : "lz4";
        var atime = atimeOff ? "off" : "on";
        var devArgs = string.Join(" ", resolvedDevs.Select(d => $"'{d}'"));

        var cmd = $"zpool create -f -o ashift=12 -O compression={comp} -O atime={atime} -m '{mountPoint}' '{poolName}' {vdevType}{devArgs}";
        var (ok, _, err) = await _ssh.RunSudoCommandAsync(cmd);
        if (ok)
        {
            _session.AddNotification("ZFS Pool Created", $"Created ZFS {layout} pool '{poolName}' at {mountPoint}.", "success");
            return (true, $"Created ZFS {layout} pool '{poolName}' mounted at {mountPoint}.");
        }
        return (false, $"zpool create failed: {err}");
    }

    public async Task<string> GetZfsPoolStatusAsync(string poolName)
    {
        if (!SafeNameRegex.IsMatch(poolName)) return "Invalid pool name.";
        if (_session.IsDemoMode)
        {
            return $"  pool: {poolName}\n state: ONLINE\n  scan: scrub repaired 0B in 00:42:18 with 0 errors\nconfig:\n\n\tNAME        STATE     READ WRITE CKSUM\n\t{poolName}       ONLINE       0     0     0\n\t  mirror-0  ONLINE       0     0     0\n\t    sda     ONLINE       0     0     0\n\t    sdb     ONLINE       0     0     0\n\nerrors: No known data errors";
        }
        if (!_ssh.IsConnected) return "Connect the SSH Bridge first.";
        var (_, stdout, stderr) = await _ssh.RunSudoCommandAsync($"zpool status '{poolName}'");
        return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
    }

    public async Task<(bool Ok, string Message)> ScrubZfsPoolAsync(string poolName)
    {
        if (!SafeNameRegex.IsMatch(poolName)) return (false, "Invalid pool name.");
        if (_session.IsDemoMode) return (true, $"Started ZFS scrub on '{poolName}' (Demo).");
        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");
        var (ok, _, err) = await _ssh.RunSudoCommandAsync($"zpool scrub '{poolName}'");
        return ok ? (true, $"Started ZFS scrub on '{poolName}'.") : (false, $"Scrub failed: {err}");
    }

    public async Task<(bool Ok, string Message)> ExportZfsPoolAsync(string poolName)
    {
        if (!SafeNameRegex.IsMatch(poolName)) return (false, "Invalid pool name.");
        if (_session.IsDemoMode)
        {
            var removed = DemoZfsPools.FirstOrDefault(p => p.Name.Equals(poolName, StringComparison.OrdinalIgnoreCase));
            if (removed is not null)
            {
                DemoZfsPools.Remove(removed);
                DemoImportZfs.Add(new ImportableZfsPool { PoolName = poolName, PoolId = "999999", State = "ONLINE", RawStatus = $"Exported pool {poolName}" });
            }
            return (true, $"Safely exported ZFS pool '{poolName}' (Demo). Drives can now be moved to another machine.");
        }
        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");
        var (ok, _, err) = await _ssh.RunSudoCommandAsync($"zpool export '{poolName}'");
        return ok ? (true, $"Safely exported ZFS pool '{poolName}'. You can now safely disconnect the drives.") : (false, $"Export failed: {err}");
    }

    public async Task<(bool Ok, string Message)> ImportDiskPartitionAsync(
        ImportableDiskPartition part,
        string mountPoint,
        bool persistInFstab = true)
    {
        mountPoint = mountPoint.Trim().TrimEnd('/');
        if (!SafePathRegex.IsMatch(mountPoint)) return (false, "Invalid mount point path.");
        if (!SafeDevRegex.IsMatch(part.DevicePath)) return (false, "Invalid device path.");

        if (_session.IsDemoMode)
        {
            DemoImportPartitions.RemoveAll(p => p.DevicePath.Equals(part.DevicePath, StringComparison.OrdinalIgnoreCase));
            _session.AddNotification("Disk Imported", $"Imported {part.DevicePath} ({part.FsType}) at {mountPoint} without wiping (Demo).", "success");
            return (true, $"Imported {part.DevicePath} at {mountPoint} with existing data intact (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        var sourceSpec = !string.IsNullOrWhiteSpace(part.Uuid) ? $"UUID={part.Uuid}" : part.DevicePath;
        var fsType = string.IsNullOrWhiteSpace(part.FsType) ? "auto" : part.FsType;
        var (okMount, _, errMount) = await _ssh.RunSudoCommandAsync($"mkdir -p '{mountPoint}' && mount '{part.DevicePath}' '{mountPoint}'");
        if (!okMount)
            return (false, $"Could not mount {part.DevicePath}: {errMount}");

        if (persistInFstab)
        {
            var marker = $"HEXCASA-IMPORT-{Regex.Replace(Path.GetFileName(mountPoint), @"[^a-zA-Z0-9_-]", "")}";
            var fstabLine = $"{sourceSpec} {mountPoint} {fsType} defaults,nofail 0 2";
            var block = $"# {marker}-START\n{fstabLine}\n# {marker}-END\n";
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(block));
            await _ssh.RunSudoCommandAsync(
                $"bash -c \"cp -n /etc/fstab /etc/fstab.hexcasa.bak 2>/dev/null || true; " +
                $"sed -i '/# {marker}-START/,/# {marker}-END/d' /etc/fstab; " +
                $"echo '{b64}' | base64 -d >> /etc/fstab\"");
        }

        _session.AddNotification("Disk Imported", $"Imported {part.DevicePath} ({fsType}) to {mountPoint}.", "success");
        return (true, $"Imported {part.DevicePath} to {mountPoint} (existing data preserved)" + (persistInFstab ? " and persisted in /etc/fstab." : "."));
    }

    public async Task<(bool Ok, string Message)> ImportZfsPoolAsync(string poolName, string? mountRoot = null)
    {
        if (!SafeNameRegex.IsMatch(poolName)) return (false, "Invalid ZFS pool name.");

        if (_session.IsDemoMode)
        {
            DemoImportZfs.RemoveAll(p => p.PoolName.Equals(poolName, StringComparison.OrdinalIgnoreCase));
            var mp = string.IsNullOrWhiteSpace(mountRoot) ? $"/mnt/{poolName}" : mountRoot.Trim();
            DemoZfsPools.Add(new ZfsPoolInfo
            {
                Name = poolName,
                Health = "ONLINE",
                SizeBytes = 16UL * 1024 * 1024 * 1024 * 1024,
                AllocBytes = 6_400UL * 1024 * 1024 * 1024,
                FreeBytes = 9_984UL * 1024 * 1024 * 1024,
                CapacityPercent = 39.1,
                MountPoint = mp
            });
            _session.AddNotification("ZFS Pool Imported", $"Imported foreign ZFS pool '{poolName}' at {mp} (Demo).", "success");
            return (true, $"Imported ZFS pool '{poolName}' at {mp} without data loss (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        var altArg = !string.IsNullOrWhiteSpace(mountRoot) && SafePathRegex.IsMatch(mountRoot.Trim())
            ? $"-R '{mountRoot.Trim()}' "
            : "";
        var (ok, _, err) = await _ssh.RunSudoCommandAsync($"zpool import -f {altArg}'{poolName}'");
        if (ok)
        {
            _session.AddNotification("ZFS Pool Imported", $"Imported ZFS pool '{poolName}'.", "success");
            return (true, $"Imported ZFS pool '{poolName}' successfully.");
        }
        return (false, $"zpool import failed: {err}");
    }

    /// <summary>
    /// Formats a single blank/unmounted block device as ext4 or xfs (GPT single partition)
    /// and optionally mounts it at /mnt/&lt;label&gt; with persistent /etc/fstab (UUID + nofail).
    /// </summary>
    public async Task<(bool Ok, string Message)> FormatSingleDiskAsync(
        string devicePath,
        string fsType,
        string label,
        bool mountAndPersist = true)
    {
        devicePath = devicePath.Trim();
        if (!SafeDevRegex.IsMatch(devicePath)) return (false, "Invalid block device path.");
        var cleanFs = fsType.Equals("xfs", StringComparison.OrdinalIgnoreCase) ? "xfs" : "ext4";
        var cleanLabel = Regex.Replace(label.Trim(), @"[^a-zA-Z0-9_-]", "");
        if (string.IsNullOrWhiteSpace(cleanLabel)) cleanLabel = "DataDrive";
        if (cleanLabel.Length > 16) cleanLabel = cleanLabel[..16];

        var mountPoint = $"/mnt/{cleanLabel}";

        if (_session.IsDemoMode)
        {
            _session.AddNotification("Disk Formatted", $"Formatted {devicePath} as {cleanFs} ({cleanLabel}) and mounted at {mountPoint} (Demo).", "success");
            return (true, $"Formatted {devicePath} as {cleanFs} ({cleanLabel})" + (mountAndPersist ? $" and mounted at {mountPoint} (Demo)." : " (Demo)."));
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge first.");

        // Safety check: refuse if any partition on this disk is currently mounted
        var (_, mntCheck, _) = await _ssh.RunSudoCommandAsync($"lsblk -n -o MOUNTPOINT '{devicePath}' 2>/dev/null | grep -v '^$' || true");
        if (!string.IsNullOrWhiteSpace(mntCheck))
            return (false, $"Refusing to format {devicePath}: one or more partitions are currently mounted ({mntCheck.Trim()}). Unmount them first.");

        var partPath = devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase)
            ? $"{devicePath}p1"
            : $"{devicePath}1";

        var mkfsCmd = cleanFs == "xfs"
            ? $"mkfs.xfs -f -L '{cleanLabel}' '{partPath}'"
            : $"mkfs.ext4 -F -L '{cleanLabel}' '{partPath}'";

        var script =
            $"wipefs -a '{devicePath}' && " +
            $"parted -s '{devicePath}' mklabel gpt mkpart primary 0% 100% && " +
            $"partprobe '{devicePath}' && sleep 2 && " +
            $"{mkfsCmd}";

        var (okFmt, _, errFmt) = await _ssh.RunSudoCommandAsync($"bash -c \"{script}\"");
        if (!okFmt)
            return (false, $"Format failed: {errFmt}");

        if (!mountAndPersist)
            return (true, $"Formatted {partPath} as {cleanFs} (label: {cleanLabel}).");

        var (_, uuidOut, _) = await _ssh.RunSudoCommandAsync($"blkid -s UUID -o value '{partPath}' 2>/dev/null || true");
        var uuid = uuidOut.Trim();
        var (okMnt, _, errMnt) = await _ssh.RunSudoCommandAsync($"mkdir -p '{mountPoint}' && mount '{partPath}' '{mountPoint}'");
        if (!okMnt)
            return (true, $"Formatted {partPath} as {cleanFs}, but mount failed: {errMnt}");

        var sourceSpec = !string.IsNullOrWhiteSpace(uuid) ? $"UUID={uuid}" : partPath;
        var marker = $"HEXCASA-DISK-{cleanLabel}";
        var block = $"# {marker}-START\n{sourceSpec} {mountPoint} {cleanFs} defaults,nofail 0 2\n# {marker}-END\n";
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(block));
        await _ssh.RunSudoCommandAsync(
            $"bash -c \"cp -n /etc/fstab /etc/fstab.hexcasa.bak 2>/dev/null || true; " +
            $"sed -i '/# {marker}-START/,/# {marker}-END/d' /etc/fstab; " +
            $"echo '{b64}' | base64 -d >> /etc/fstab\"");

        _session.AddNotification("Disk Formatted", $"Formatted {partPath} ({cleanFs}) and mounted at {mountPoint}.", "success");
        return (true, $"Formatted {partPath} as {cleanFs}, mounted at {mountPoint}, and persisted in /etc/fstab.");
    }

    public async Task<(bool Ok, string Message)> CompressPathsAsync(string baseDir, IEnumerable<string> fullPaths, string archiveName)
    {
        var list = fullPaths.Where(p => SafePathRegex.IsMatch(p)).Distinct().ToList();
        if (list.Count == 0) return (false, "No items selected to compress.");
        var cleanName = Regex.Replace(archiveName.Trim(), @"[^a-zA-Z0-9._-]", "_");
        if (!cleanName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) cleanName += ".zip";
        var targetZip = $"{baseDir.TrimEnd('/')}/{cleanName}";

        if (_session.IsDemoMode)
        {
            DemoDataProvider.CreateDemoFile(targetZip, $"Demo ZIP archive containing {list.Count} item(s)", 4096);
            return (true, $"Created {cleanName} (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge (Storage → Enable Drive Control) to compress archives on the host.");

        var relNames = list.Select(p => Path.GetFileName(p.TrimEnd('/'))).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var args = string.Join(" ", relNames.Select(n => $"'{n.Replace("'", "'\\''")}'"));
        var safeDir = baseDir.Replace("'", "'\\''");
        var safeZip = cleanName.Replace("'", "'\\''");

        var cmd = $"bash -c \"command -v zip >/dev/null 2>&1 || (DEBIAN_FRONTEND=noninteractive apt-get update -qq && apt-get install -y -qq zip); cd '{safeDir}' && zip -r '{safeZip}' {args}\"";
        var (ok, _, err) = await _ssh.RunSudoCommandAsync(cmd);
        return ok ? (true, $"Created {cleanName}.") : (false, $"Compress failed: {err}");
    }

    public async Task<(bool Ok, string Message)> ExtractArchiveAsync(string archivePath, string destDir)
    {
        if (!SafePathRegex.IsMatch(archivePath) || !SafePathRegex.IsMatch(destDir))
            return (false, "Invalid archive or destination path.");

        var fileName = Path.GetFileName(archivePath);
        if (_session.IsDemoMode)
        {
            var folderName = Path.GetFileNameWithoutExtension(fileName);
            DemoDataProvider.CreateDemoFolder($"{destDir.TrimEnd('/')}/{folderName}");
            return (true, $"Extracted {fileName} into {destDir} (Demo).");
        }

        if (!_ssh.IsConnected) return (false, "Connect the SSH Bridge (Storage → Enable Drive Control) to extract archives on the host.");

        var safeArc = archivePath.Replace("'", "'\\''");
        var safeDest = destDir.Replace("'", "'\\''");
        string cmd;
        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            cmd = $"bash -c \"command -v unzip >/dev/null 2>&1 || (DEBIAN_FRONTEND=noninteractive apt-get update -qq && apt-get install -y -qq unzip); unzip -o '{safeArc}' -d '{safeDest}'\"";
        }
        else if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
        {
            cmd = $"tar -xzf '{safeArc}' -C '{safeDest}'";
        }
        else if (fileName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
        {
            cmd = $"tar -xf '{safeArc}' -C '{safeDest}'";
        }
        else
        {
            return (false, "Supported archive formats: .zip, .tar.gz, .tgz, .tar");
        }

        var (ok, _, err) = await _ssh.RunSudoCommandAsync(cmd);
        return ok ? (true, $"Extracted {fileName} to {destDir}.") : (false, $"Extract failed: {err}");
    }

    private async Task<(ulong Total, ulong Used, ulong Avail)> GetDfBytesAsync(string mountPoint)
    {
        var (ok, outStr, _) = await _ssh.RunSudoCommandAsync($"df -B1 --output=size,used,avail '{mountPoint}' 2>/dev/null | tail -n 1 || true");
        if (!ok || string.IsNullOrWhiteSpace(outStr)) return (0, 0, 0);
        var parts = outStr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return (0, 0, 0);
        ulong.TryParse(parts[0], out var t);
        ulong.TryParse(parts[1], out var u);
        ulong.TryParse(parts[2], out var a);
        return (t, u, a);
    }

    private static List<ImportableZfsPool> ParseImportableZfsPools(string raw)
    {
        var list = new List<ImportableZfsPool>();
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains("no pools available", StringComparison.OrdinalIgnoreCase))
            return list;

        ImportableZfsPool? current = null;
        var sb = new StringBuilder();
        foreach (var line in raw.Split('\n'))
        {
            var trim = line.Trim();
            if (trim.StartsWith("pool:", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null)
                {
                    current.RawStatus = sb.ToString().Trim();
                    list.Add(current);
                }
                sb.Clear();
                current = new ImportableZfsPool { PoolName = trim[5..].Trim() };
            }
            else if (current is not null)
            {
                if (trim.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
                    current.PoolId = trim[3..].Trim();
                else if (trim.StartsWith("state:", StringComparison.OrdinalIgnoreCase))
                    current.State = trim[6..].Trim();
            }
            if (current is not null) sb.AppendLine(line);
        }
        if (current is not null)
        {
            current.RawStatus = sb.ToString().Trim();
            list.Add(current);
        }
        return list;
    }

    private static List<ImportableDiskPartition> ParseImportablePartitions(string lsblkJson)
    {
        var result = new List<ImportableDiskPartition>();
        if (string.IsNullOrWhiteSpace(lsblkJson)) return result;

        try
        {
            using var doc = JsonDocument.Parse(lsblkJson);
            if (!doc.RootElement.TryGetProperty("blockdevices", out var devs) || devs.ValueKind != JsonValueKind.Array)
                return result;

            void Walk(JsonElement node, string parentModel)
            {
                var model = node.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString())
                    ? m.GetString()!.Trim()
                    : parentModel;
                var type = node.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                var fstype = node.TryGetProperty("fstype", out var fs) && fs.ValueKind == JsonValueKind.String ? fs.GetString() ?? "" : "";
                var mp = node.TryGetProperty("mountpoint", out var mpEl) && mpEl.ValueKind == JsonValueKind.String ? mpEl.GetString() ?? "" : "";
                var path = node.TryGetProperty("path", out var pEl) && pEl.ValueKind == JsonValueKind.String ? pEl.GetString() ?? "" : "";
                var label = node.TryGetProperty("label", out var lEl) && lEl.ValueKind == JsonValueKind.String ? lEl.GetString() ?? "" : "";
                var uuid = node.TryGetProperty("uuid", out var uEl) && uEl.ValueKind == JsonValueKind.String ? uEl.GetString() ?? "" : "";
                ulong size = 0;
                if (node.TryGetProperty("size", out var sEl))
                {
                    if (sEl.ValueKind == JsonValueKind.Number) sEl.TryGetUInt64(out size);
                    else if (sEl.ValueKind == JsonValueKind.String) ulong.TryParse(sEl.GetString(), out size);
                }

                var ignoredFs = fstype is "" or "swap" or "zfs_member" or "LVM2_member" or "linux_raid_member" or "squashfs" or "iso9660";
                var isTinyEfi = fstype.Equals("vfat", StringComparison.OrdinalIgnoreCase) && size < 2UL * 1024 * 1024 * 1024;

                if (type == "part" && !ignoredFs && !isTinyEfi && string.IsNullOrWhiteSpace(mp) && !string.IsNullOrWhiteSpace(path))
                {
                    var name = !string.IsNullOrWhiteSpace(label)
                        ? Regex.Replace(label, @"[^a-zA-Z0-9_-]", "")
                        : Path.GetFileName(path);
                    result.Add(new ImportableDiskPartition
                    {
                        DevicePath = path,
                        DiskModel = model,
                        Label = string.IsNullOrWhiteSpace(label) ? Path.GetFileName(path) : label,
                        FsType = fstype,
                        Uuid = uuid,
                        SizeBytes = size,
                        SuggestedMountPoint = $"/mnt/{name}"
                    });
                }

                if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ch in children.EnumerateArray())
                        Walk(ch, model);
                }
            }

            foreach (var d in devs.EnumerateArray())
                Walk(d, "");
        }
        catch { }

        return result;
    }
}
