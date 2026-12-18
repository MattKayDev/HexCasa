using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace HexCasa.Services;

public class DrivePowerStatus
{
    public string DevicePath { get; set; } = string.Empty;
    public string State { get; set; } = "Unknown"; // Active/Idle, Standby (Sleeping), Unknown, Unsupported
    public string RawOutput { get; set; } = string.Empty;
    public DateTime CheckedAt { get; set; } = DateTime.Now;
}

public class DriveWakeReport
{
    public string DevicePath { get; set; } = string.Empty;
    public bool LazyInitRunning { get; set; }
    public string ActiveProcesses { get; set; } = string.Empty;
    public string SmartSummary { get; set; } = string.Empty;
    public string RawDiagnostics { get; set; } = string.Empty;
}

public class SmartHealthDetails
{
    public string DevicePath { get; set; } = string.Empty;
    public string Health { get; set; } = "Unknown";
    public bool DriveInStandby { get; set; }
    public string Temperature { get; set; } = "—";
    public string PowerOnHours { get; set; } = "—";
    public string LoadCycleCount { get; set; } = "—";
    public string ReallocatedSectors { get; set; } = "—";
    public string RawOutput { get; set; } = string.Empty;
}

public class SshDriveControlService : IDisposable
{
    private static readonly Regex SafeDeviceRegex = new(@"^/dev/(sd[a-z]{1,3}|nvme\d+n\d+|hd[a-z])$", RegexOptions.Compiled);
    private static readonly Regex SafeMountRegex = new(@"^/[a-zA-Z0-9_.\-/ ]+$", RegexOptions.Compiled);

    private readonly CasaOsSessionState _session;
    private readonly ILogger<SshDriveControlService> _logger;

    // Kept strictly in memory for this Blazor circuit — never persisted to localStorage or disk.
    private string _host = string.Empty;
    private int _port = 22;
    private string _username = string.Empty;
    private string _password = string.Empty;

    public bool IsConnected { get; private set; }
    public string ConnectedHost => _host;
    public int ConnectedPort => _port;
    public string ConnectedUser => _username;
    internal string ConnectedPassword => _password;
    public bool HdparmInstalled { get; private set; }
    public bool SmartctlInstalled { get; private set; }

    public event Action? OnChange;

    public SshDriveControlService(CasaOsSessionState session, ILogger<SshDriveControlService> logger)
    {
        _session = session;
        _logger = logger;
    }

    public async Task<(bool Ok, string Message)> ConnectAsync(string host, int port, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            return (false, "Host, username, and password are required.");

        if (_session.IsDemoMode)
        {
            _host = host.Trim();
            _port = port;
            _username = username.Trim();
            _password = password;
            IsConnected = true;
            HdparmInstalled = true;
            SmartctlInstalled = true;
            OnChange?.Invoke();
            return (true, "Connected to SSH Drive Bridge (Demo Mode).");
        }

        try
        {
            return await Task.Run(() =>
            {
                using var client = new SshClient(host.Trim(), port, username.Trim(), password);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(8);
                client.Connect();
                if (!client.IsConnected)
                    return (false, "SSH handshake failed.");

                var hdCheck = client.RunCommand("which hdparm || command -v hdparm");
                var smCheck = client.RunCommand("which smartctl || command -v smartctl");

                _host = host.Trim();
                _port = port;
                _username = username.Trim();
                _password = password;
                IsConnected = true;
                HdparmInstalled = !string.IsNullOrWhiteSpace(hdCheck.Result);
                SmartctlInstalled = !string.IsNullOrWhiteSpace(smCheck.Result);

                client.Disconnect();
                _session.AddNotification("SSH Drive Bridge Connected", $"Connected as {_username}@{_host} (in-memory session).", "warning");
                OnChange?.Invoke();

                var note = HdparmInstalled
                    ? "Connected! hdparm is ready for drive power & spindown control."
                    : "Connected, but 'hdparm' is not installed on the host yet (you can install it with one click below).";
                return (true, note);
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SSH connection failed");
            return (false, $"SSH connection failed: {ex.Message}");
        }
    }

    public void Disconnect()
    {
        _host = string.Empty;
        _username = string.Empty;
        _password = string.Empty;
        IsConnected = false;
        HdparmInstalled = false;
        SmartctlInstalled = false;
        OnChange?.Invoke();
    }

    internal async Task<(bool Ok, string Output, string Error)> RunSudoCommandAsync(string command)
    {
        if (!IsConnected)
            return (false, string.Empty, "SSH Drive Bridge is not connected.");

        try
        {
            return await Task.Run(() =>
            {
                using var client = new SshClient(_host, _port, _username, _password);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
                client.Connect();

                // Pass password safely via stdin to sudo -S -p ''
                var escapedPass = _password.Replace("'", "'\\''");
                var fullCmd = $"printf '%s\\n' '{escapedPass}' | sudo -S -p '' {command}";
                using var cmd = client.CreateCommand(fullCmd);
                cmd.CommandTimeout = TimeSpan.FromSeconds(20);
                var stdout = cmd.Execute();
                var stderr = cmd.Error;
                var exit = cmd.ExitStatus;
                client.Disconnect();

                return (exit == 0, stdout?.Trim() ?? string.Empty, stderr?.Trim() ?? string.Empty);
            });
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> InstallHdparmAsync()
    {
        if (_session.IsDemoMode)
        {
            HdparmInstalled = true;
            OnChange?.Invoke();
            return (true, "Installed hdparm (Demo).");
        }

        var (ok, _, err) = await RunSudoCommandAsync("apt-get update -qq && apt-get install -y -qq hdparm");
        if (ok)
        {
            HdparmInstalled = true;
            OnChange?.Invoke();
            return (true, "hdparm installed successfully on host.");
        }
        return (false, $"Could not install hdparm: {err}");
    }

    // Non-waking power state check (hdparm -C)
    public async Task<DrivePowerStatus> CheckPowerStateAsync(string devicePath)
    {
        var status = new DrivePowerStatus { DevicePath = devicePath };
        if (!ValidateDevice(devicePath))
        {
            status.State = "Invalid Device";
            return status;
        }

        if (_session.IsDemoMode)
        {
            status.State = devicePath.Contains("nvme") ? "NVMe (Always On)" : "Active / Idle";
            status.RawOutput = $"{devicePath}:\n drive state is: active/idle";
            return status;
        }

        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
        {
            status.State = "NVMe SSD";
            status.RawOutput = "NVMe drives manage power states automatically via APST.";
            return status;
        }

        var (ok, output, err) = await RunSudoCommandAsync($"hdparm -C {devicePath}");
        status.RawOutput = string.IsNullOrWhiteSpace(output) ? err : output;

        if (!ok)
        {
            status.State = "Unavailable";
            return status;
        }

        var lower = output.ToLowerInvariant();
        if (lower.Contains("standby")) status.State = "Standby (Sleeping)";
        else if (lower.Contains("sleeping")) status.State = "Sleeping";
        else if (lower.Contains("active/idle")) status.State = "Active / Idle";
        else status.State = "Unknown";

        return status;
    }

    // Spin down immediately (hdparm -y)
    public async Task<(bool Ok, string Message)> SpinDownNowAsync(string devicePath)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
            return (false, "Spin down only applies to mechanical SATA/USB HDDs (not NVMe SSDs).");

        if (_session.IsDemoMode)
        {
            _session.AddNotification("Drive Spun Down", $"Sent standby command to {devicePath} (Demo).", "success");
            return (true, $"{devicePath} put into standby (Demo).");
        }

        var (ok, output, err) = await RunSudoCommandAsync($"hdparm -y {devicePath}");
        if (ok)
        {
            _session.AddNotification("Drive Spun Down", $"{devicePath} entered standby mode.", "success");
            return (true, $"Standby command sent to {devicePath}.");
        }
        return (false, string.IsNullOrWhiteSpace(err) ? output : err);
    }

    // Set idle spindown timer (hdparm -S <code>)
    // Common codes: 0 = Off, 60 = 5 min, 120 = 10 min, 180 = 15 min, 241 = 30 min, 242 = 1 hr, 244 = 2 hr
    public async Task<(bool Ok, string Message)> SetSpindownTimerAsync(string devicePath, int hdparmCode, string label)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (hdparmCode < 0 || hdparmCode > 251) return (false, "Invalid hdparm -S value.");

        if (_session.IsDemoMode)
        {
            _session.AddNotification("Spindown Timer Updated", $"{devicePath}: {label} (Demo).", "success");
            return (true, $"Set spindown timer on {devicePath} to {label} (Demo).");
        }

        var (ok, output, err) = await RunSudoCommandAsync($"hdparm -S {hdparmCode} {devicePath}");
        if (ok)
        {
            _session.AddNotification("Spindown Timer Set", $"{devicePath}: idle spindown set to {label}.", "success");
            return (true, $"Applied spindown timer ({label}) to {devicePath}.");
        }
        return (false, string.IsNullOrWhiteSpace(err) ? output : err);
    }

    // Set APM level (hdparm -B <1-255>): 1-127 allows spindown (127 = balanced quiet/spindown), 128-254 no spindown, 255 = off
    public async Task<(bool Ok, string Message)> SetApmLevelAsync(string devicePath, int apmLevel, string label)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (apmLevel < 1 || apmLevel > 255) return (false, "APM level must be 1–255.");

        if (_session.IsDemoMode)
        {
            _session.AddNotification("APM Updated", $"{devicePath}: {label} (Demo).", "success");
            return (true, $"Set APM on {devicePath} to {label} (Demo).");
        }

        var (ok, output, err) = await RunSudoCommandAsync($"hdparm -B {apmLevel} {devicePath}");
        if (ok)
        {
            _session.AddNotification("Drive APM Updated", $"{devicePath}: {label} (-B {apmLevel}).", "success");
            return (true, $"Applied APM {label} (-B {apmLevel}) to {devicePath}.");
        }
        return (false, string.IsNullOrWhiteSpace(err) ? output : err);
    }

    // Diagnostic: What is keeping this drive awake?
    public async Task<DriveWakeReport> InspectDriveActivityAsync(string devicePath, string? mountPoint)
    {
        var report = new DriveWakeReport { DevicePath = devicePath };
        if (!ValidateDevice(devicePath)) return report;

        if (_session.IsDemoMode)
        {
            report.LazyInitRunning = false;
            report.ActiveProcesses = "No active file handles found on mount point (Demo).";
            report.SmartSummary = "SMART Health: PASSED (checked with -n standby)";
            report.RawDiagnostics = "ext4lazyinit: not running\nOpen handles: none\nTip: CasaOS LocalStorage polls disks periodically; setting APM=127 + 15m spindown helps keep idle 16TB drives quiet.";
            return report;
        }

        var sb = new StringBuilder();

        // 1. Check ext4lazyinit
        var (_, lazyOut, _) = await RunSudoCommandAsync("ps aux | grep '[e]xt4lazyinit' || true");
        report.LazyInitRunning = !string.IsNullOrWhiteSpace(lazyOut);
        sb.AppendLine(report.LazyInitRunning
            ? $"[!] ext4lazyinit IS RUNNING (newly formatted ext4 drives thrash until this finishes):\n{lazyOut}"
            : "[OK] ext4lazyinit is not running.");

        // 2. Check open processes on mount point
        if (!string.IsNullOrWhiteSpace(mountPoint) && SafeMountRegex.IsMatch(mountPoint))
        {
            var safeMp = mountPoint.Replace("'", "'\\''");
            var (_, fuserOut, fuserErr) = await RunSudoCommandAsync($"fuser -vm '{safeMp}' 2>&1 || true");
            report.ActiveProcesses = string.IsNullOrWhiteSpace(fuserOut) ? fuserErr : fuserOut;
            sb.AppendLine($"\n--- Processes accessing {mountPoint} ---\n{report.ActiveProcesses}");
        }
        else
        {
            sb.AppendLine("\n--- Mount point not mounted or not provided ---");
        }

        // 3. Safe non-waking SMART check
        if (SmartctlInstalled)
        {
            var (_, smOut, _) = await RunSudoCommandAsync($"smartctl -n standby -H {devicePath} || true");
            report.SmartSummary = smOut;
            sb.AppendLine($"\n--- SMART (non-waking -n standby) ---\n{smOut}");
        }

        report.RawDiagnostics = sb.ToString();
        return report;
    }

    private static bool ValidateDevice(string path) =>
        !string.IsNullOrWhiteSpace(path) && SafeDeviceRegex.IsMatch(path.Trim());

    // =========================================================================
    // Persistent /etc/hdparm.conf & Full Non-Waking SMART Details
    // =========================================================================

    private static readonly HashSet<string> DemoPersistedDrives = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> DemoFstabMounts = new(StringComparer.OrdinalIgnoreCase) { "/DATA", "/" };

    public async Task<(bool Ok, string Message)> PersistHdparmConfigAsync(string devicePath, int? spindownCode, int? apmLevel)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
            return (false, "NVMe SSDs do not use /etc/hdparm.conf.");

        if (_session.IsDemoMode)
        {
            DemoPersistedDrives.Add(devicePath);
            _session.AddNotification("hdparm Persisted", $"Saved /etc/hdparm.conf rule for {devicePath} (Demo).", "success");
            return (true, $"Persisted hdparm settings for {devicePath} in /etc/hdparm.conf (Demo).");
        }

        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        // Resolve stable /dev/disk/by-id/... path so rebooting doesn't break if /dev/sda <-> /dev/sdb swaps
        var devName = Path.GetFileName(devicePath.Trim());
        var (_, byIdOut, _) = await RunSudoCommandAsync($"ls -l /dev/disk/by-id/ 2>/dev/null | grep -E '/{devName}$' | grep -v 'wwn-' | head -n 1 | awk '{{print $9}}' || true");
        var targetDev = !string.IsNullOrWhiteSpace(byIdOut) ? $"/dev/disk/by-id/{byIdOut.Trim()}" : devicePath.Trim();
        var markerKey = Regex.Replace(devName, @"[^a-zA-Z0-9_-]", "");

        var lines = new List<string>
        {
            $"# HEXCASA-START-{markerKey}",
            $"{targetDev} {{"
        };
        if (spindownCode.HasValue && spindownCode.Value >= 0 && spindownCode.Value <= 251)
            lines.Add($"    spindown_time = {spindownCode.Value}");
        if (apmLevel.HasValue && apmLevel.Value >= 1 && apmLevel.Value <= 255)
            lines.Add($"    apm = {apmLevel.Value}");
        lines.Add("}");
        lines.Add($"# HEXCASA-END-{markerKey}");

        var block = string.Join("\n", lines);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(block + "\n"));

        // Backup existing /etc/hdparm.conf once, remove any previous HexCasa block for this drive, append updated block
        var cmd = $"bash -c \"[ -f /etc/hdparm.conf ] && cp -n /etc/hdparm.conf /etc/hdparm.conf.hexcasa.bak || touch /etc/hdparm.conf; " +
                  $"sed -i '/# HEXCASA-START-{markerKey}/,/# HEXCASA-END-{markerKey}/d' /etc/hdparm.conf; " +
                  $"echo '{b64}' | base64 -d >> /etc/hdparm.conf\"";

        var (ok, _, err) = await RunSudoCommandAsync(cmd);
        if (ok)
        {
            _session.AddNotification("hdparm Persisted", $"Saved reboot-persistent power rule for {targetDev} in /etc/hdparm.conf.", "success");
            return (true, $"Persisted to /etc/hdparm.conf using stable ID: {targetDev}");
        }
        return (false, $"Failed to write /etc/hdparm.conf: {err}");
    }

    public async Task<(bool Ok, string Message)> RemovePersistedHdparmAsync(string devicePath)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (_session.IsDemoMode)
        {
            DemoPersistedDrives.Remove(devicePath);
            return (true, $"Removed /etc/hdparm.conf rule for {devicePath} (Demo).");
        }
        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        var devName = Regex.Replace(Path.GetFileName(devicePath.Trim()), @"[^a-zA-Z0-9_-]", "");
        var (ok, _, err) = await RunSudoCommandAsync($"bash -c \"[ -f /etc/hdparm.conf ] && sed -i '/# HEXCASA-START-{devName}/,/# HEXCASA-END-{devName}/d' /etc/hdparm.conf || true\"");
        return ok ? (true, $"Removed persisted hdparm rule for {devicePath}.") : (false, err);
    }

    public async Task<HashSet<string>> GetPersistedHdparmDrivesAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_session.IsDemoMode) return new HashSet<string>(DemoPersistedDrives, StringComparer.OrdinalIgnoreCase);
        if (!IsConnected) return set;

        var (ok, outText, _) = await RunSudoCommandAsync("grep -oE '# HEXCASA-START-[a-zA-Z0-9_-]+' /etc/hdparm.conf 2>/dev/null || true");
        if (!ok || string.IsNullOrWhiteSpace(outText)) return set;

        foreach (var line in outText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dev = line.Replace("# HEXCASA-START-", "").Trim();
            if (!string.IsNullOrWhiteSpace(dev)) set.Add($"/dev/{dev}");
        }
        return set;
    }

    public async Task<SmartHealthDetails> GetFullSmartDetailsAsync(string devicePath)
    {
        var details = new SmartHealthDetails { DevicePath = devicePath };
        if (!ValidateDevice(devicePath)) return details;

        if (_session.IsDemoMode)
        {
            return new SmartHealthDetails
            {
                DevicePath = devicePath,
                Health = "PASSED",
                Temperature = "33 °C",
                PowerOnHours = "4,128 hrs",
                LoadCycleCount = "1,420",
                ReallocatedSectors = "0",
                RawOutput = $"smartctl -n standby -H -A {devicePath}\nSMART overall-health self-assessment test result: PASSED\n  5 Reallocated_Sector_Ct   0\n  9 Power_On_Hours          4128\n193 Load_Cycle_Count        1420\n194 Temperature_Celsius     33 (Demo)"
            };
        }

        if (!IsConnected)
        {
            details.RawOutput = "Connect the SSH Bridge first.";
            return details;
        }
        if (!SmartctlInstalled)
        {
            details.RawOutput = "smartctl (smartmontools) is not installed on the host. Install via Terminal: sudo apt install -y smartmontools";
            return details;
        }

        // -n standby guarantees we NEVER wake a sleeping HDD!
        var (_, outText, errText) = await RunSudoCommandAsync($"smartctl -n standby -H -A {devicePath} || true");
        var combined = string.IsNullOrWhiteSpace(outText) ? errText : outText;
        details.RawOutput = combined;

        if (combined.Contains("STANDBY", StringComparison.OrdinalIgnoreCase) && combined.Contains("exit", StringComparison.OrdinalIgnoreCase))
        {
            details.DriveInStandby = true;
            details.Health = "Standby (Sleeping)";
            return details;
        }

        if (combined.Contains("PASSED", StringComparison.OrdinalIgnoreCase)) details.Health = "PASSED";
        else if (combined.Contains("FAILED", StringComparison.OrdinalIgnoreCase)) details.Health = "FAILED";

        foreach (var line in combined.Split('\n'))
        {
            var t = line.Trim();
            if (t.Contains("Power_On_Hours", StringComparison.OrdinalIgnoreCase))
                details.PowerOnHours = LastToken(t) + " hrs";
            else if (t.Contains("Load_Cycle_Count", StringComparison.OrdinalIgnoreCase))
                details.LoadCycleCount = LastToken(t);
            else if (t.Contains("Reallocated_Sector", StringComparison.OrdinalIgnoreCase))
                details.ReallocatedSectors = LastToken(t);
            else if (t.Contains("Temperature_Celsius", StringComparison.OrdinalIgnoreCase) || t.Contains("Airflow_Temperature", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(t, @"\b(\d{2})\s*(\(|$)");
                details.Temperature = m.Success ? $"{m.Groups[1].Value} °C" : LastToken(t) + " °C";
            }
            else if (t.StartsWith("Temperature:", StringComparison.OrdinalIgnoreCase))
                details.Temperature = t.Split(':', 2)[1].Trim();
            else if (t.StartsWith("Power On Hours:", StringComparison.OrdinalIgnoreCase))
                details.PowerOnHours = t.Split(':', 2)[1].Trim() + " hrs";
        }

        return details;
    }

    private static string LastToken(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : "—";
    }

    // =========================================================================
    // Persistent /etc/fstab Mounts (SMB/CIFS with 0600 cred file, NFS, Local)
    // =========================================================================

    public async Task<HashSet<string>> GetFstabMountPointsAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_session.IsDemoMode) return new HashSet<string>(DemoFstabMounts, StringComparer.OrdinalIgnoreCase);
        if (!IsConnected) return set;

        var (ok, outText, _) = await RunSudoCommandAsync("awk '!/^#/ && NF>=2 {print $2}' /etc/fstab 2>/dev/null || true");
        if (!ok || string.IsNullOrWhiteSpace(outText)) return set;

        foreach (var line in outText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(line.Replace("\\040", " "));
        return set;
    }

    public async Task<(bool Ok, string Message)> PersistMountInFstabAsync(HexCasa.Models.MountRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.MountName) || string.IsNullOrWhiteSpace(req.Source))
            return (false, "Mount folder name and source are required.");

        var cleanName = req.MountName.Trim().Trim('/');
        var mountPoint = cleanName.StartsWith("mnt/", StringComparison.OrdinalIgnoreCase)
            ? "/" + cleanName
            : $"/mnt/{cleanName}";

        if (!SafeMountRegex.IsMatch(mountPoint))
            return (false, "Mount point contains unsupported characters.");

        if (_session.IsDemoMode)
        {
            DemoFstabMounts.Add(mountPoint);
            _session.AddNotification("Mount Persisted", $"{mountPoint} added to /etc/fstab (Demo).", "success");
            return (true, $"{mountPoint} is now persistent across reboots (/etc/fstab, Demo).");
        }

        if (!IsConnected) return (false, "Connect the SSH Bridge first to write /etc/fstab.");

        var slug = Regex.Replace(Path.GetFileName(mountPoint), @"[^a-zA-Z0-9_-]", "_");
        if (string.IsNullOrWhiteSpace(slug)) slug = "share";

        var fsType = string.IsNullOrWhiteSpace(req.MountType) ? "cifs" : req.MountType.Trim().ToLowerInvariant();
        var options = new List<string>();

        if (fsType == "cifs")
        {
            if (!string.IsNullOrWhiteSpace(req.Username))
            {
                var credFile = $"/etc/hexcasa-creds/{slug}.cred";
                var credBody = $"username={req.Username.Trim()}\npassword={req.Password ?? ""}\n";
                var credB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(credBody));
                var credCmd = $"bash -c \"mkdir -p /etc/hexcasa-creds && chmod 700 /etc/hexcasa-creds && echo '{credB64}' | base64 -d > '{credFile}' && chmod 600 '{credFile}'\"";
                var (cOk, _, cErr) = await RunSudoCommandAsync(credCmd);
                if (!cOk) return (false, $"Failed to save SMB credentials file: {cErr}");
                options.Add($"credentials={credFile}");
            }
            else
            {
                options.Add("guest");
            }
            options.Add("vers=3.0");
            options.Add("iocharset=utf8");
            options.Add("_netdev");
            options.Add("nofail");
            options.Add("x-systemd.automount");
        }
        else if (fsType == "nfs")
        {
            options.Add("defaults");
            options.Add("_netdev");
            options.Add("nofail");
            options.Add("x-systemd.automount");
        }
        else
        {
            options.Add("defaults");
            options.Add("nofail");
        }

        if (!string.IsNullOrWhiteSpace(req.ExtraOptions))
            options.Add(req.ExtraOptions.Trim());

        var fstabSource = req.Source.Trim().Replace(" ", "\\040");
        var fstabMp = mountPoint.Replace(" ", "\\040");
        var fstabLine = $"{fstabSource} {fstabMp} {fsType} {string.Join(",", options)} 0 0 # HEXCASA-MOUNT-{slug}";
        var lineB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(fstabLine + "\n"));

        var cmd = $"bash -c \"mkdir -p '{mountPoint}' && cp -n /etc/fstab /etc/fstab.hexcasa.bak || true; " +
                  $"sed -i '\\|# HEXCASA-MOUNT-{slug}$|d' /etc/fstab; " +
                  $"echo '{lineB64}' | base64 -d >> /etc/fstab && systemctl daemon-reload && (mountpoint -q '{mountPoint}' || mount '{mountPoint}')\"";

        var (ok, _, err) = await RunSudoCommandAsync(cmd);
        if (ok)
        {
            _session.AddNotification("Persistent Mount Saved", $"{mountPoint} added to /etc/fstab (survives reboot).", "success");
            return (true, $"Saved {mountPoint} to /etc/fstab with nofail + _netdev (will auto-mount after reboot).");
        }
        return (false, $"Failed to persist mount in /etc/fstab: {err}");
    }

    public async Task<(bool Ok, string Message)> RemoveMountFromFstabAsync(string mountPoint)
    {
        if (!SafeMountRegex.IsMatch(mountPoint)) return (false, "Invalid mount point.");

        if (_session.IsDemoMode)
        {
            DemoFstabMounts.Remove(mountPoint);
            return (true, $"Removed {mountPoint} from /etc/fstab (Demo).");
        }
        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        var slug = Regex.Replace(Path.GetFileName(mountPoint.TrimEnd('/')), @"[^a-zA-Z0-9_-]", "_");
        var escapedMp = mountPoint.Replace(" ", "\\040").Replace("/", "\\/");
        var cmd = $"bash -c \"sed -i '\\|# HEXCASA-MOUNT-{slug}$|d' /etc/fstab; " +
                  $"sed -i '/[[:space:]]{escapedMp}[[:space:]]/d' /etc/fstab; " +
                  $"rm -f '/etc/hexcasa-creds/{slug}.cred'; systemctl daemon-reload\"";

        var (ok, _, err) = await RunSudoCommandAsync(cmd);
        return ok
            ? (true, $"Removed {mountPoint} from /etc/fstab (it will no longer auto-mount on reboot).")
            : (false, $"Failed to update /etc/fstab: {err}");
    }

    // Tailscale status & install helpers for Remote Access
    public async Task<HexCasa.Models.TailscaleStatusInfo> CheckTailscaleStatusAsync()
    {
        var info = new HexCasa.Models.TailscaleStatusInfo();
        if (_session.IsDemoMode)
        {
            return new HexCasa.Models.TailscaleStatusInfo
            {
                Installed = true,
                Running = true,
                TailscaleIp = "100.104.22.18",
                DnsName = "casaos-nas.tail8f2a1.ts.net",
                RawStatus = "100.104.22.18  casaos-nas  linux  active (Demo)"
            };
        }

        if (!IsConnected)
        {
            info.RawStatus = "Connect the SSH Bridge first to inspect Tailscale on the host.";
            return info;
        }

        var (whichOk, whichOut, _) = await RunSudoCommandAsync("which tailscale || command -v tailscale || true");
        info.Installed = whichOk && !string.IsNullOrWhiteSpace(whichOut);
        if (!info.Installed)
        {
            info.RawStatus = "Tailscale is not installed on this host yet.";
            return info;
        }

        var (ipOk, ipOut, _) = await RunSudoCommandAsync("tailscale ip -4 2>/dev/null | head -n 1 || true");
        var (stOk, stOut, stErr) = await RunSudoCommandAsync("tailscale status 2>&1 || true");
        info.TailscaleIp = ipOk ? ipOut.Trim() : string.Empty;
        info.Running = !string.IsNullOrWhiteSpace(info.TailscaleIp);
        info.RawStatus = string.IsNullOrWhiteSpace(stOut) ? stErr : stOut;

        var (_, dnsOut, _) = await RunSudoCommandAsync("tailscale status --json 2>/dev/null | grep -o '\"DNSName\":\"[^\"]*\"' | head -n 1 | cut -d'\"' -f4 || true");
        info.DnsName = dnsOut.Trim().TrimEnd('.');
        return info;
    }

    public async Task<(bool Ok, string Message)> InstallTailscaleAsync()
    {
        if (_session.IsDemoMode)
            return (true, "Tailscale installed (Demo).");

        var (ok, _, err) = await RunSudoCommandAsync("curl -fsSL https://tailscale.com/install.sh | sh");
        return ok
            ? (true, "Tailscale installed! Open the Terminal tab and run 'sudo tailscale up' to authenticate.")
            : (false, $"Install failed: {err}");
    }

    public void Dispose()
    {
        Disconnect();
    }
}
