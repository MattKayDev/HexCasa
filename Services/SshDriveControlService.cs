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
    private static readonly Regex SafeByIdRegex = new(@"^[a-zA-Z0-9._:@+-]{1,255}$", RegexOptions.Compiled);
    private static readonly HashSet<string> AllowedFstabFsTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cifs", "nfs", "ext4", "xfs", "btrfs", "ntfs", "exfat", "auto"
    };

    internal static bool IsSafeMountPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!SafeMountRegex.IsMatch(path)) return false;
        return !path.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("..");
    }

    internal static bool ContainsControlChars(string? value) =>
        !string.IsNullOrEmpty(value) && value.Any(c => c < 0x20 || c == 0x7f);

    internal static string ShellQuote(string value) =>
        "'" + value.Replace("'", "'\\''") + "'";

    private readonly CasaOsSessionState _session;
    private readonly SshKnownHostsStore _knownHosts;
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

    public SshDriveControlService(
        CasaOsSessionState session,
        SshKnownHostsStore knownHosts,
        ILogger<SshDriveControlService> logger)
    {
        _session = session;
        _knownHosts = knownHosts;
        _logger = logger;
    }

    public async Task<(bool Ok, string Message)> ConnectAsync(string host, int port, string username, string password)
    {
        if (!_session.IsAuthenticated || (!_session.IsAdmin && !_session.Permissions.CanAccessStorage && !_session.Permissions.CanAccessTerminal))
            return (false, "Insufficient permissions to connect the SSH Bridge.");

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            return (false, "Host, username, and password are required.");

        string? hostKeyError = null;
        try
        {
            return await Task.Run(() =>
            {
                var trimmedHost = host.Trim();
                using var client = new SshClient(trimmedHost, port, username.Trim(), password);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(8);
                client.HostKeyReceived += (_, e) =>
                {
                    var (trusted, firstUse, fp, errMsg) = _knownHosts.VerifyOrTrustOnFirstUse(trimmedHost, port, e);
                    if (!trusted)
                    {
                        hostKeyError = errMsg;
                    }
                    else if (firstUse)
                    {
                        _session.AddNotification("SSH Host Key Pinned", $"Pinned {e.HostKeyName} key ({fp}) for {trimmedHost}:{port}.", "info");
                    }
                };
                client.Connect();
                if (!client.IsConnected)
                    return (false, hostKeyError ?? "SSH handshake failed.");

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
            if (!string.IsNullOrWhiteSpace(hostKeyError))
            {
                _logger.LogWarning("SSH host key verification failed: {Error}", hostKeyError);
                return (false, hostKeyError);
            }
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
        if (!_session.IsAuthenticated || (!_session.IsAdmin && !_session.Permissions.CanAccessStorage && !_session.Permissions.CanAccessTerminal))
            return (false, string.Empty, "Insufficient permissions to run host SSH commands.");

        if (!IsConnected)
            return (false, string.Empty, "SSH Drive Bridge is not connected.");

        string? hostKeyError = null;
        try
        {
            return await Task.Run(async () =>
            {
                using var client = new SshClient(_host, _port, _username, _password);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
                client.HostKeyReceived += (_, e) =>
                {
                    var (trusted, _, _, errMsg) = _knownHosts.VerifyOrTrustOnFirstUse(_host, _port, e);
                    if (!trusted) hostKeyError = errMsg;
                };
                client.Connect();

                // Pass sudo password strictly over stdin stream (never in command line / ps)
                using var cmd = client.CreateCommand($"sudo -S -p '' {command}");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var execTask = cmd.ExecuteAsync(cts.Token);
                using (var inputStream = cmd.CreateInputStream())
                {
                    var passBytes = Encoding.UTF8.GetBytes(_password + "\n");
                    await inputStream.WriteAsync(passBytes, cts.Token);
                    await inputStream.FlushAsync(cts.Token);
                }
                await execTask;

                var stdout = cmd.Result;
                var stderr = cmd.Error;
                var exit = cmd.ExitStatus;
                client.Disconnect();

                return (exit == 0, stdout?.Trim() ?? string.Empty, stderr?.Trim() ?? string.Empty);
            });
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(hostKeyError))
                return (false, string.Empty, hostKeyError);
            return (false, string.Empty, ex.Message);
        }
    }

    internal Task<(bool Ok, string Output, string Error)> RunSudoScriptAsync(string bashScript)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(bashScript));
        return RunSudoCommandAsync($"bash -c 'printf %s {b64} | base64 -d | bash'");
    }

    public async Task<(bool Ok, string Message)> InstallHdparmAsync()
    {
        var (ok, _, err) = await RunSudoScriptAsync("DEBIAN_FRONTEND=noninteractive apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq hdparm\n");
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

        var sb = new StringBuilder();

        // 1. Check ext4lazyinit
        var (_, lazyOut, _) = await RunSudoCommandAsync("ps aux | grep '[e]xt4lazyinit' || true");
        report.LazyInitRunning = !string.IsNullOrWhiteSpace(lazyOut);
        sb.AppendLine(report.LazyInitRunning
            ? $"[!] ext4lazyinit IS RUNNING (newly formatted ext4 drives thrash until this finishes):\n{lazyOut}"
            : "[OK] ext4lazyinit is not running.");

        // 2. Check open processes on mount point
        if (IsSafeMountPath(mountPoint))
        {
            var (_, fuserOut, fuserErr) = await RunSudoCommandAsync($"fuser -vm {ShellQuote(mountPoint!)} 2>&1 || true");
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

    public async Task<(bool Ok, string Message)> PersistHdparmConfigAsync(string devicePath, int? spindownCode, int? apmLevel)
    {
        if (!ValidateDevice(devicePath)) return (false, "Invalid block device path.");
        if (devicePath.Contains("nvme", StringComparison.OrdinalIgnoreCase))
            return (false, "NVMe SSDs do not use /etc/hdparm.conf.");

        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        // Resolve stable /dev/disk/by-id/... path so rebooting doesn't break if /dev/sda <-> /dev/sdb swaps
        var devName = Path.GetFileName(devicePath.Trim());
        var (_, byIdOut, _) = await RunSudoCommandAsync($"ls -l /dev/disk/by-id/ 2>/dev/null | grep -E '/{devName}$' | grep -v 'wwn-' | head -n 1 | awk '{{print $9}}' || true");
        var byIdCandidate = byIdOut.Trim();
        var targetDev = SafeByIdRegex.IsMatch(byIdCandidate) ? $"/dev/disk/by-id/{byIdCandidate}" : devicePath.Trim();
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
        var script =
            "[ -f /etc/hdparm.conf ] && cp -n /etc/hdparm.conf /etc/hdparm.conf.hexcasa.bak || touch /etc/hdparm.conf\n" +
            $"sed -i '/# HEXCASA-START-{markerKey}/,/# HEXCASA-END-{markerKey}/d' /etc/hdparm.conf\n" +
            $"printf '%s' '{b64}' | base64 -d >> /etc/hdparm.conf\n";

        var (ok, _, err) = await RunSudoScriptAsync(script);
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
        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        var devName = Regex.Replace(Path.GetFileName(devicePath.Trim()), @"[^a-zA-Z0-9_-]", "");
        var (ok, _, err) = await RunSudoScriptAsync($"[ -f /etc/hdparm.conf ] && sed -i '/# HEXCASA-START-{devName}/,/# HEXCASA-END-{devName}/d' /etc/hdparm.conf || true\n");
        return ok ? (true, $"Removed persisted hdparm rule for {devicePath}.") : (false, err);
    }

    public async Task<HashSet<string>> GetPersistedHdparmDrivesAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

        if (ContainsControlChars(req.MountName) || ContainsControlChars(req.Source) ||
            ContainsControlChars(req.MountType) || ContainsControlChars(req.ExtraOptions) ||
            ContainsControlChars(req.Username) || ContainsControlChars(req.Password))
        {
            return (false, "Mount parameters must not contain newline or control characters.");
        }

        var cleanName = req.MountName.Trim().Trim('/');
        var mountPoint = cleanName.StartsWith("mnt/", StringComparison.OrdinalIgnoreCase)
            ? "/" + cleanName
            : $"/mnt/{cleanName}";

        if (!IsSafeMountPath(mountPoint))
            return (false, "Mount point contains unsupported characters.");

        if (!IsConnected) return (false, "Connect the SSH Bridge first to write /etc/fstab.");

        var slug = Regex.Replace(Path.GetFileName(mountPoint), @"[^a-zA-Z0-9_-]", "_");
        if (string.IsNullOrWhiteSpace(slug)) slug = "share";

        var fsType = string.IsNullOrWhiteSpace(req.MountType) ? "cifs" : req.MountType.Trim().ToLowerInvariant();
        if (!AllowedFstabFsTypes.Contains(fsType))
            return (false, $"Unsupported filesystem type '{fsType}'. Allowed: {string.Join(", ", AllowedFstabFsTypes)}.");

        var options = new List<string>();

        if (fsType == "cifs")
        {
            if (!string.IsNullOrWhiteSpace(req.Username))
            {
                var credFile = $"/etc/hexcasa-creds/{slug}.cred";
                var credBody = $"username={req.Username.Trim()}\npassword={req.Password ?? ""}\n";
                var credB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(credBody));
                var credScript =
                    "mkdir -p /etc/hexcasa-creds && chmod 700 /etc/hexcasa-creds\n" +
                    $"printf '%s' '{credB64}' | base64 -d > {ShellQuote(credFile)}\n" +
                    $"chmod 600 {ShellQuote(credFile)}\n";
                var (cOk, _, cErr) = await RunSudoScriptAsync(credScript);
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
        {
            var extra = req.ExtraOptions.Trim();
            if (extra.Any(char.IsWhiteSpace))
                return (false, "Extra mount options must be comma-separated without whitespace.");
            options.Add(extra);
        }

        var fstabSource = req.Source.Trim().Replace(" ", "\\040");
        var fstabMp = mountPoint.Replace(" ", "\\040");
        var fstabLine = $"{fstabSource} {fstabMp} {fsType} {string.Join(",", options)} 0 0 # HEXCASA-MOUNT-{slug}";
        var lineB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(fstabLine + "\n"));

        var fstabScript =
            $"mkdir -p {ShellQuote(mountPoint)}\n" +
            "cp -n /etc/fstab /etc/fstab.hexcasa.bak 2>/dev/null || true\n" +
            $"sed -i '\\|# HEXCASA-MOUNT-{slug}$|d' /etc/fstab\n" +
            $"printf '%s' '{lineB64}' | base64 -d >> /etc/fstab\n" +
            "systemctl daemon-reload\n" +
            $"mountpoint -q {ShellQuote(mountPoint)} || mount {ShellQuote(mountPoint)}\n";

        var (ok, _, err) = await RunSudoScriptAsync(fstabScript);
        if (ok)
        {
            _session.AddNotification("Persistent Mount Saved", $"{mountPoint} added to /etc/fstab (survives reboot).", "success");
            return (true, $"Saved {mountPoint} to /etc/fstab with nofail + _netdev (will auto-mount after reboot).");
        }
        return (false, $"Failed to persist mount in /etc/fstab: {err}");
    }

    public async Task<(bool Ok, string Message)> RemoveMountFromFstabAsync(string mountPoint)
    {
        if (!IsSafeMountPath(mountPoint)) return (false, "Invalid mount point.");
        if (!IsConnected) return (false, "Connect the SSH Bridge first.");

        var slug = Regex.Replace(Path.GetFileName(mountPoint.TrimEnd('/')), @"[^a-zA-Z0-9_-]", "_");
        var escapedMp = mountPoint.Replace(" ", "\\040").Replace("/", "\\/");
        var credFile = $"/etc/hexcasa-creds/{slug}.cred";
        var script =
            $"sed -i '\\|# HEXCASA-MOUNT-{slug}$|d' /etc/fstab\n" +
            $"sed -i '/[[:space:]]{escapedMp}[[:space:]]/d' /etc/fstab\n" +
            $"rm -f {ShellQuote(credFile)}\n" +
            "systemctl daemon-reload\n";

        var (ok, _, err) = await RunSudoScriptAsync(script);
        return ok
            ? (true, $"Removed {mountPoint} from /etc/fstab (it will no longer auto-mount on reboot).")
            : (false, $"Failed to update /etc/fstab: {err}");
    }

    // Tailscale status & install helpers for Remote Access
    public async Task<HexCasa.Models.TailscaleStatusInfo> CheckTailscaleStatusAsync()
    {
        var info = new HexCasa.Models.TailscaleStatusInfo();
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
        if (!_session.IsAdmin)
            return (false, "Administrator privileges are required to install Tailscale.");

        // Install via Tailscale's official signed apt repository instead of piping curl to sh
        var script =
            "set -euo pipefail\n" +
            ". /etc/os-release\n" +
            "DISTRO=\"${ID:-debian}\"\n" +
            "CODENAME=\"${VERSION_CODENAME:-bookworm}\"\n" +
            "mkdir -p --mode=0755 /usr/share/keyrings\n" +
            "curl -fsSL --proto '=https' --tlsv1.2 \"https://pkgs.tailscale.com/stable/${DISTRO}/${CODENAME}.noarmor.gpg\" -o /usr/share/keyrings/tailscale-archive-keyring.gpg\n" +
            "curl -fsSL --proto '=https' --tlsv1.2 \"https://pkgs.tailscale.com/stable/${DISTRO}/${CODENAME}.tailscale-keyring.list\" -o /etc/apt/sources.list.d/tailscale.list\n" +
            "DEBIAN_FRONTEND=noninteractive apt-get update -qq\n" +
            "DEBIAN_FRONTEND=noninteractive apt-get install -y -qq tailscale\n";

        var (ok, _, err) = await RunSudoScriptAsync(script);
        return ok
            ? (true, "Tailscale installed via official apt repository! Open the Terminal tab and run 'sudo tailscale up' to authenticate.")
            : (false, $"Install failed: {err}");
    }

    public void Dispose()
    {
        Disconnect();
    }
}
