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

    private async Task<(bool Ok, string Output, string Error)> RunSudoCommandAsync(string command)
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
