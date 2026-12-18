using HexCasa.Models;

namespace HexCasa.Services;

public static class DemoDataProvider
{
    private static readonly Random Rng = new();
    private static readonly List<InstalledApp> DemoApps =
    [
        new()
        {
            Name = "plex",
            Title = "Plex Media Server",
            StoreAppId = "plex",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Plex/icon.png",
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = "32400",
            Index = "/web",
            AuthorType = "official"
        },
        new()
        {
            Name = "immich",
            Title = "Immich",
            StoreAppId = "immich",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Immich/icon.png",
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = "2283",
            Index = "/",
            AuthorType = "official"
        },
        new()
        {
            Name = "jellyfin",
            Title = "Jellyfin",
            StoreAppId = "jellyfin",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Jellyfin/icon.png",
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = "8096",
            Index = "/",
            AuthorType = "official"
        },
        new()
        {
            Name = "home-assistant",
            Title = "Home Assistant",
            StoreAppId = "home-assistant",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/HomeAssistant/icon.png",
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = "8123",
            Index = "/",
            AuthorType = "official"
        },
        new()
        {
            Name = "adguard-home",
            Title = "AdGuard Home",
            StoreAppId = "adguard-home",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/AdGuardHome/icon.png",
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = "3000",
            Index = "/",
            AuthorType = "official"
        },
        new()
        {
            Name = "syncthing",
            Title = "Syncthing",
            StoreAppId = "syncthing",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Syncthing/icon.png",
            Status = "exited",
            AppType = "v2app",
            Scheme = "http",
            Port = "8384",
            Index = "/",
            AuthorType = "official"
        }
    ];

    private static readonly List<SambaShare> DemoShares =
    [
        new() { Id = "1", Name = "Media", Path = "/DATA/Media", Anonymous = false },
        new() { Id = "2", Name = "Backups", Path = "/DATA/Backups", Anonymous = false },
        new() { Id = "3", Name = "Public", Path = "/DATA/Shared", Anonymous = true }
    ];

    public static SystemUtilization GetUtilization()
    {
        var cpuPct = Math.Round(11.0 + Rng.NextDouble() * 14.0, 1);
        var memTotal = 16UL * 1024 * 1024 * 1024;
        var memUsed = (ulong)(memTotal * (0.34 + Rng.NextDouble() * 0.04));
        var diskTotal = 4UL * 1024 * 1024 * 1024 * 1024;
        var diskUsed = (ulong)(diskTotal * 0.37);

        return new SystemUtilization
        {
            Cpu = new CpuUtilization
            {
                Percent = cpuPct,
                Cores = 8,
                Temperature = Math.Round(41.0 + Rng.NextDouble() * 4.5, 1),
                Model = "Intel Core i5-12400T",
                Power = "14.2 W"
            },
            Mem = new MemoryUtilization
            {
                Total = memTotal,
                Used = memUsed,
                Available = memTotal - memUsed,
                Free = memTotal - memUsed,
                UsedPercent = Math.Round((double)memUsed / memTotal * 100, 1)
            },
            SysDisk = new DiskUtilization
            {
                Total = diskTotal,
                Used = diskUsed,
                Avail = diskTotal - diskUsed,
                UsedPercent = 37.0,
                Health = 1
            },
            Net =
            [
                new NetworkStat
                {
                    Name = "eth0",
                    State = "up",
                    SpeedDownBps = 2_400_000 + Rng.Next(0, 6_000_000),
                    SpeedUpBps = 450_000 + Rng.Next(0, 1_800_000)
                }
            ],
            UpdatedAt = DateTime.Now
        };
    }

    public static HardwareInfo GetHardwareInfo() => new()
    {
        Hostname = "casaos-nas",
        Os = "Debian GNU/Linux 12 (bookworm)",
        Arch = "x86_64",
        CpuModel = "Intel(R) Core(TM) i5-12400T @ 1.80GHz",
        CpuCores = 8,
        TotalMemory = 16UL * 1024 * 1024 * 1024,
        DriveType = "NVMe + SATA"
    };

    public static List<InstalledApp> GetInstalledApps() => DemoApps.ToList();

    public static void SetDemoAppStatus(string name, string action)
    {
        var app = DemoApps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (app is null) return;
        app.Status = action.Equals("stop", StringComparison.OrdinalIgnoreCase) ? "exited" : "running";
    }

    public static void UninstallDemoApp(string name)
    {
        DemoApps.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static List<StoreApp> GetStoreApps() =>
    [
        new()
        {
            Id = "plex",
            Title = "Plex Media Server",
            Tagline = "Stream your personal movies, TV, and music anywhere.",
            Description = "Organize and stream your personal media library across every device with hardware transcoding support.",
            Category = "Media",
            Developer = "Plex Inc.",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Plex/icon.png",
            PortMap = "32400",
            Featured = true,
            IsInstalled = DemoApps.Any(a => a.Name == "plex")
        },
        new()
        {
            Id = "immich",
            Title = "Immich",
            Tagline = "Self-hosted photo and video backup solution.",
            Description = "High-performance self-hosted photo and video management with mobile auto-backup and AI search.",
            Category = "Photos",
            Developer = "Immich Team",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Immich/icon.png",
            PortMap = "2283",
            Featured = true,
            IsInstalled = DemoApps.Any(a => a.Name == "immich")
        },
        new()
        {
            Id = "jellyfin",
            Title = "Jellyfin",
            Tagline = "Free and open-source media system.",
            Description = "Put you in control of managing and streaming your media with zero licensing fees or tracking.",
            Category = "Media",
            Developer = "Jellyfin Contributors",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Jellyfin/icon.png",
            PortMap = "8096",
            Featured = true,
            IsInstalled = DemoApps.Any(a => a.Name == "jellyfin")
        },
        new()
        {
            Id = "nextcloud",
            Title = "Nextcloud",
            Tagline = "Private cloud storage, calendar, and collaboration.",
            Description = "Safe home for all your data. Access & share your files, calendars, contacts, mail & more.",
            Category = "Cloud",
            Developer = "Nextcloud GmbH",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Nextcloud/icon.png",
            PortMap = "8080",
            Featured = true,
            IsInstalled = DemoApps.Any(a => a.Name == "nextcloud")
        },
        new()
        {
            Id = "pihole",
            Title = "Pi-hole",
            Tagline = "Network-wide ad & tracker blocking DNS sinkhole.",
            Description = "Protect every device on your LAN from unwanted ads and telemetry at the DNS level.",
            Category = "Network",
            Developer = "Pi-hole LLC",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Pi-hole/icon.png",
            PortMap = "8053",
            Featured = false,
            IsInstalled = DemoApps.Any(a => a.Name == "pihole")
        },
        new()
        {
            Id = "uptime-kuma",
            Title = "Uptime Kuma",
            Tagline = "Self-hosted uptime monitoring and status pages.",
            Description = "Monitor HTTP(s), TCP, ping, DNS, and Docker containers with instant alerts.",
            Category = "Utilities",
            Developer = "Louis Lam",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/UptimeKuma/icon.png",
            PortMap = "3001",
            Featured = false,
            IsInstalled = DemoApps.Any(a => a.Name == "uptime-kuma")
        },
        new()
        {
            Id = "vaultwarden",
            Title = "Vaultwarden",
            Tagline = "Lightweight Bitwarden-compatible password vault.",
            Description = "Self-hosted password manager compatible with official Bitwarden clients.",
            Category = "Security",
            Developer = "Dani Garcia",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Vaultwarden/icon.png",
            PortMap = "8222",
            Featured = false,
            IsInstalled = DemoApps.Any(a => a.Name == "vaultwarden")
        },
        new()
        {
            Id = "audiobookshelf",
            Title = "Audiobookshelf",
            Tagline = "Self-hosted audiobook and podcast server.",
            Description = "Stream audiobooks and podcasts with progress sync across mobile and web.",
            Category = "Media",
            Developer = "advplyr",
            Icon = "https://cdn.jsdelivr.net/gh/IceWhaleTech/CasaOS-AppStore@main/Apps/Audiobookshelf/icon.png",
            PortMap = "13378",
            Featured = false,
            IsInstalled = DemoApps.Any(a => a.Name == "audiobookshelf")
        }
    ];

    public static void InstallDemoStoreApp(StoreApp app)
    {
        if (DemoApps.Any(a => a.Name.Equals(app.Id, StringComparison.OrdinalIgnoreCase))) return;
        DemoApps.Add(new InstalledApp
        {
            Name = app.Id,
            Title = app.Title,
            StoreAppId = app.Id,
            Icon = app.Icon,
            Status = "running",
            AppType = "v2app",
            Scheme = "http",
            Port = app.PortMap,
            Index = "/",
            AuthorType = "official"
        });
    }

    private static readonly Dictionary<string, string> DemoComposeYamls = new(StringComparer.OrdinalIgnoreCase);

    public static string GetDemoComposeYaml(string appName)
    {
        if (DemoComposeYamls.TryGetValue(appName, out var existing)) return existing;
        var app = DemoApps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase));
        var port = string.IsNullOrWhiteSpace(app?.Port) ? "8080" : app.Port;
        var index = string.IsNullOrWhiteSpace(app?.Index) ? "/" : app.Index;
        return $"""
                name: {appName}
                services:
                  {appName}:
                    image: lscr.io/linuxserver/{appName}:latest
                    restart: unless-stopped
                    environment:
                      - PUID=1000
                      - PGID=1000
                      - TZ=UTC
                    ports:
                      - target: {port}
                        published: "{port}"
                        protocol: tcp
                    volumes:
                      - type: bind
                        source: /DATA/AppData/{appName}/config
                        target: /config
                x-casaos:
                  main: {appName}
                  port_map: "{port}"
                  index: {index}
                """;
    }

    public static void SaveDemoComposeYaml(string appName, string yaml)
    {
        DemoComposeYamls[appName] = yaml;
        var parsed = ComposeYamlHelper.Parse(yaml);
        var app = DemoApps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase));
        if (app is not null)
        {
            if (!string.IsNullOrWhiteSpace(parsed.WebUiPort)) app.Port = parsed.WebUiPort;
            if (!string.IsNullOrWhiteSpace(parsed.WebUiIndex)) app.Index = parsed.WebUiIndex;
        }
    }

    public static List<DiskDrive> GetDisks() =>
    [
        new()
        {
            Name = "nvme0n1",
            Path = "/dev/nvme0n1",
            Model = "Samsung SSD 980 PRO 1TB",
            Serial = "S5GXNX0R804211",
            Vendor = "Samsung",
            Size = 1000UL * 1024 * 1024 * 1024,
            Temperature = 38,
            Health = "Healthy",
            Tran = "nvme",
            Children =
            [
                new DiskPartition
                {
                    Name = "nvme0n1p2",
                    Path = "/dev/nvme0n1p2",
                    MountPoint = "/",
                    FsType = "ext4",
                    Size = 998UL * 1024 * 1024 * 1024,
                    Used = 186UL * 1024 * 1024 * 1024,
                    Avail = 812UL * 1024 * 1024 * 1024
                }
            ]
        },
        new()
        {
            Name = "sda",
            Path = "/dev/sda",
            Model = "WDC WD40EFZX-68AWUN0",
            Serial = "WD-WX22D8104821",
            Vendor = "Western Digital",
            Size = 4000UL * 1024 * 1024 * 1024,
            Temperature = 33,
            Health = "Healthy",
            Tran = "sata",
            Children =
            [
                new DiskPartition
                {
                    Name = "sda1",
                    Path = "/dev/sda1",
                    MountPoint = "/DATA",
                    FsType = "ext4",
                    Size = 3998UL * 1024 * 1024 * 1024,
                    Used = 1480UL * 1024 * 1024 * 1024,
                    Avail = 2518UL * 1024 * 1024 * 1024
                }
            ]
        }
    ];

    public static List<StorageVolume> GetStorageVolumes() =>
    [
        new()
        {
            Name = "Primary Pool (DATA)",
            MountPoint = "/DATA",
            FsType = "ext4",
            DriveName = "/dev/sda1",
            Size = 3998UL * 1024 * 1024 * 1024,
            Used = 1480UL * 1024 * 1024 * 1024,
            Avail = 2518UL * 1024 * 1024 * 1024,
            Type = "Data Pool",
            PersistedInFstab = true
        },
        new()
        {
            Name = "System NVMe",
            MountPoint = "/",
            FsType = "ext4",
            DriveName = "/dev/nvme0n1p2",
            Size = 998UL * 1024 * 1024 * 1024,
            Used = 186UL * 1024 * 1024 * 1024,
            Avail = 812UL * 1024 * 1024 * 1024,
            Type = "System",
            PersistedInFstab = true
        }
    ];

    public static List<SambaShare> GetSambaShares() => DemoShares.ToList();

    public static void AddDemoShare(string path, bool anonymous)
    {
        var name = Path.GetFileName(path.TrimEnd('/'));
        if (string.IsNullOrWhiteSpace(name)) name = "Share";
        DemoShares.Add(new SambaShare
        {
            Id = (DemoShares.Count + 1).ToString(),
            Name = name,
            Path = path,
            Anonymous = anonymous
        });
    }

    public static void DeleteDemoShare(string id) => DemoShares.RemoveAll(s => s.Id == id);

    private static readonly List<MountEntry> DemoMounts =
    [
        new()
        {
            Id = 1,
            MountPoint = "/mnt/NAS-Media",
            FsType = "cifs",
            Source = "//192.168.0.50/Media",
            Options = "vers=3.0,iocharset=utf8",
            TotalBytes = 8UL * 1024 * 1024 * 1024 * 1024,
            UsedBytes = 3_420UL * 1024 * 1024 * 1024,
            AvailBytes = 4_772UL * 1024 * 1024 * 1024,
            Health = "Healthy"
        },
        new()
        {
            Id = 2,
            MountPoint = "/mnt/Backups-NFS",
            FsType = "nfs",
            Source = "192.168.0.50:/export/backups",
            Options = "defaults,_netdev",
            TotalBytes = 4UL * 1024 * 1024 * 1024 * 1024,
            UsedBytes = 1_120UL * 1024 * 1024 * 1024,
            AvailBytes = 2_976UL * 1024 * 1024 * 1024,
            Health = "Healthy"
        },
        new()
        {
            Id = 3,
            MountPoint = "/DATA",
            FsType = "ext4",
            Source = "/dev/sda1",
            Options = "rw,relatime",
            TotalBytes = 3998UL * 1024 * 1024 * 1024,
            UsedBytes = 1480UL * 1024 * 1024 * 1024,
            AvailBytes = 2518UL * 1024 * 1024 * 1024,
            Health = "Healthy",
            Temperature = 33
        }
    ];

    public static List<MountEntry> GetDemoMounts() => DemoMounts.ToList();

    public static void AddDemoMount(MountRequest req)
    {
        var mp = req.MountName.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase)
            ? req.MountName.TrimEnd('/')
            : $"/mnt/{req.MountName.Trim().Trim('/')}";
        DemoMounts.RemoveAll(m => m.MountPoint.Equals(mp, StringComparison.OrdinalIgnoreCase));
        DemoMounts.Add(new MountEntry
        {
            Id = DemoMounts.Count + 1,
            MountPoint = mp,
            FsType = req.MountType,
            Source = req.Source,
            Options = string.IsNullOrWhiteSpace(req.ExtraOptions) ? "defaults" : req.ExtraOptions,
            TotalBytes = 2UL * 1024 * 1024 * 1024 * 1024,
            UsedBytes = 240UL * 1024 * 1024 * 1024,
            AvailBytes = 1808UL * 1024 * 1024 * 1024,
            Health = "Healthy"
        });
    }

    public static void RemoveDemoMount(string mountPoint) =>
        DemoMounts.RemoveAll(m => m.MountPoint.Equals(mountPoint, StringComparison.OrdinalIgnoreCase));

    private static readonly List<AppStoreSource> DemoAppStores =
    [
        new() { Id = 1, Url = "https://github.com/IceWhaleTech/CasaOS-AppStore/archive/refs/heads/main.zip", Author = "CasaOS Official" }
    ];

    public static List<AppStoreSource> GetDemoAppStores() => DemoAppStores.ToList();

    public static void AddDemoAppStore(string url)
    {
        DemoAppStores.Add(new AppStoreSource { Id = DemoAppStores.Count + 1, Url = url, Author = "Community Store" });
    }

    public static void InstallDemoCustomApp(string appName, string yaml)
    {
        var parsed = ComposeYamlHelper.Parse(yaml);
        var name = string.IsNullOrWhiteSpace(appName) ? (string.IsNullOrWhiteSpace(parsed.AppName) ? "custom-app" : parsed.AppName) : appName;
        DemoComposeYamls[name] = yaml;
        if (!DemoApps.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            DemoApps.Add(new InstalledApp
            {
                Name = name,
                Title = name,
                StoreAppId = name,
                Status = "running",
                AppType = "v2app",
                Scheme = "http",
                Port = parsed.WebUiPort,
                Index = string.IsNullOrWhiteSpace(parsed.WebUiIndex) ? "/" : parsed.WebUiIndex,
                AuthorType = "by_user"
            });
        }
    }

    public static List<AppResourceUsage> GetDemoContainerUsage()
    {
        const ulong hostMem = 16UL * 1024 * 1024 * 1024;
        var baseProfiles = new Dictionary<string, (double cpu, ulong ramMb, ulong storageMb)>(StringComparer.OrdinalIgnoreCase)
        {
            ["plex"] = (6.4, 1840, 24_600),
            ["immich"] = (4.2, 2310, 86_400),
            ["jellyfin"] = (2.1, 920, 11_200),
            ["home-assistant"] = (1.5, 640, 3_400),
            ["adguard-home"] = (0.4, 145, 420),
            ["syncthing"] = (0.0, 0, 1_850)
        };

        var list = new List<AppResourceUsage>();
        foreach (var app in DemoApps)
        {
            (double cpu, ulong ramMb, ulong storageMb) prof = baseProfiles.TryGetValue(app.Name, out var p) ? p : (0.8, 256UL, 512UL);
            var running = app.IsRunning;
            var cpu = running ? Math.Max(0.1, Math.Round(prof.cpu + (Rng.NextDouble() - 0.5) * 2.2, 1)) : 0;
            var ram = running ? (ulong)(Math.Max(16L, (long)prof.ramMb + Rng.Next(-35, 45)) * 1024L * 1024L) : 0UL;
            list.Add(new AppResourceUsage
            {
                Name = app.Name,
                Title = app.Title,
                Icon = app.Icon,
                CpuPercent = cpu,
                MemoryUsedBytes = ram,
                MemoryLimitBytes = hostMem,
                StorageBytes = prof.storageMb * 1024UL * 1024UL,
                StorageMeasured = true
            });
        }
        return list;
    }

    private static readonly Dictionary<string, List<FileSystemEntry>> DemoFs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/DATA"] =
        [
            new() { Name = "AppData", Path = "/DATA/AppData", IsDir = true, Modified = DateTime.Now.AddHours(-2) },
            new() { Name = "Backups", Path = "/DATA/Backups", IsDir = true, Modified = DateTime.Now.AddDays(-1) },
            new() { Name = "Downloads", Path = "/DATA/Downloads", IsDir = true, Modified = DateTime.Now.AddHours(-6) },
            new() { Name = "Media", Path = "/DATA/Media", IsDir = true, Modified = DateTime.Now.AddHours(-1) },
            new() { Name = "Shared", Path = "/DATA/Shared", IsDir = true, Modified = DateTime.Now.AddDays(-3) },
            new() { Name = "README.md", Path = "/DATA/README.md", IsDir = false, Size = 312, Modified = DateTime.Now.AddHours(-4) }
        ],
        ["/DATA/Media"] =
        [
            new() { Name = "Movies", Path = "/DATA/Media/Movies", IsDir = true, Modified = DateTime.Now.AddDays(-2) },
            new() { Name = "TV Shows", Path = "/DATA/Media/TV Shows", IsDir = true, Modified = DateTime.Now.AddHours(-5) },
            new() { Name = "Photos", Path = "/DATA/Media/Photos", IsDir = true, Modified = DateTime.Now.AddHours(-12) },
            new() { Name = "notes.txt", Path = "/DATA/Media/notes.txt", IsDir = false, Size = 128, Modified = DateTime.Now.AddDays(-1) }
        ],
        ["/mnt"] =
        [
            new() { Name = "NAS-Media", Path = "/mnt/NAS-Media", IsDir = true, Modified = DateTime.Now.AddHours(-3) },
            new() { Name = "Backups-NFS", Path = "/mnt/Backups-NFS", IsDir = true, Modified = DateTime.Now.AddDays(-2) }
        ]
    };

    private static readonly Dictionary<string, string> DemoFileContents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/DATA/README.md"] = "# HexCasa Server Storage\n\nWelcome to your HexCasa File Manager.\nUse this panel to upload, download, edit, rename, copy, move, and share files over SMB.\n",
        ["/DATA/Media/notes.txt"] = "Media library notes (Demo Mode).\nYou can edit and save text/config files directly in HexCasa.\n"
    };

    private static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "/") return "/";
        return path.TrimEnd('/');
    }

    private static string ParentDir(string path)
    {
        var norm = NormalizeDir(path);
        var idx = norm.LastIndexOf('/');
        return idx <= 0 ? "/" : norm[..idx];
    }

    public static List<FileSystemEntry> GetFolders(string path)
    {
        var key = NormalizeDir(path);
        if (key == "/")
        {
            return
            [
                new() { Name = "DATA", Path = "/DATA", IsDir = true, Modified = DateTime.Now.AddHours(-1) },
                new() { Name = "mnt", Path = "/mnt", IsDir = true, Modified = DateTime.Now.AddHours(-3) }
            ];
        }
        if (DemoFs.TryGetValue(key, out var list))
            return list.OrderByDescending(e => e.IsDir).ThenBy(e => e.Name).ToList();

        return [];
    }

    public static void CreateDemoFolder(string fullPath)
    {
        var norm = NormalizeDir(fullPath);
        var parent = ParentDir(norm);
        var name = Path.GetFileName(norm);
        if (!DemoFs.TryGetValue(parent, out var list))
        {
            list = [];
            DemoFs[parent] = list;
        }
        if (!list.Any(e => e.Path.Equals(norm, StringComparison.OrdinalIgnoreCase)))
            list.Add(new FileSystemEntry { Name = name, Path = norm, IsDir = true, Modified = DateTime.Now });
        DemoFs.TryAdd(norm, []);
    }

    public static void CreateDemoFile(string fullPath, string content = "", ulong? size = null)
    {
        var norm = NormalizeDir(fullPath);
        var parent = ParentDir(norm);
        var name = Path.GetFileName(norm);
        if (!DemoFs.TryGetValue(parent, out var list))
        {
            list = [];
            DemoFs[parent] = list;
        }
        list.RemoveAll(e => e.Path.Equals(norm, StringComparison.OrdinalIgnoreCase));
        var bytes = size ?? (ulong)System.Text.Encoding.UTF8.GetByteCount(content);
        list.Add(new FileSystemEntry { Name = name, Path = norm, IsDir = false, Size = bytes, Modified = DateTime.Now });
        DemoFileContents[norm] = content;
    }

    public static string GetDemoFileContent(string fullPath) =>
        DemoFileContents.TryGetValue(NormalizeDir(fullPath), out var txt)
            ? txt
            : $"# Demo preview for {Path.GetFileName(fullPath)}\n";

    public static byte[] GetDemoFileBytes(string fullPath) =>
        System.Text.Encoding.UTF8.GetBytes(GetDemoFileContent(fullPath));

    public static void SaveDemoFileContent(string fullPath, string content) =>
        CreateDemoFile(fullPath, content);

    public static void RenameDemoPath(string oldPath, string newPath)
    {
        var oldNorm = NormalizeDir(oldPath);
        var newNorm = NormalizeDir(newPath);
        var parent = ParentDir(oldNorm);
        if (DemoFs.TryGetValue(parent, out var list))
        {
            var entry = list.FirstOrDefault(e => e.Path.Equals(oldNorm, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                entry.Name = Path.GetFileName(newNorm);
                entry.Path = newNorm;
                entry.Modified = DateTime.Now;
            }
        }
        if (DemoFileContents.Remove(oldNorm, out var txt))
            DemoFileContents[newNorm] = txt;
        if (DemoFs.Remove(oldNorm, out var children))
            DemoFs[newNorm] = children;
    }

    public static void DeleteDemoPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            var norm = NormalizeDir(p);
            var parent = ParentDir(norm);
            if (DemoFs.TryGetValue(parent, out var list))
                list.RemoveAll(e => e.Path.Equals(norm, StringComparison.OrdinalIgnoreCase));
            DemoFs.Remove(norm);
            DemoFileContents.Remove(norm);
        }
    }

    public static void OperateDemoFiles(string op, IEnumerable<string> sources, string destDir)
    {
        var destNorm = NormalizeDir(destDir);
        if (!DemoFs.TryGetValue(destNorm, out var destList))
        {
            destList = [];
            DemoFs[destNorm] = destList;
        }
        foreach (var src in sources)
        {
            var srcNorm = NormalizeDir(src);
            var srcParent = ParentDir(srcNorm);
            if (!DemoFs.TryGetValue(srcParent, out var srcList)) continue;
            var entry = srcList.FirstOrDefault(e => e.Path.Equals(srcNorm, StringComparison.OrdinalIgnoreCase));
            if (entry is null) continue;

            var newPath = $"{destNorm}/{entry.Name}";
            destList.RemoveAll(e => e.Path.Equals(newPath, StringComparison.OrdinalIgnoreCase));
            destList.Add(new FileSystemEntry
            {
                Name = entry.Name,
                Path = newPath,
                IsDir = entry.IsDir,
                Size = entry.Size,
                Modified = DateTime.Now
            });
            if (DemoFileContents.TryGetValue(srcNorm, out var txt))
                DemoFileContents[newPath] = txt;

            if (op.Equals("move", StringComparison.OrdinalIgnoreCase))
            {
                srcList.Remove(entry);
                DemoFileContents.Remove(srcNorm);
            }
        }
    }
}
