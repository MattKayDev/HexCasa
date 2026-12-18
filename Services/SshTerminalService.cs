using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace HexCasa.Services;

public class SshTerminalService : IDisposable
{
    // Strips common ANSI/VT100 escape sequences so output renders cleanly in the web terminal
    private static readonly Regex AnsiRegex = new(
        @"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.Compiled);

    private readonly SshDriveControlService _sshBridge;
    private readonly CasaOsSessionState _session;

    private SshClient? _client;
    private ShellStream? _shell;
    private CancellationTokenSource? _readCts;
    private readonly StringBuilder _buffer = new();
    private readonly object _lock = new();

    public bool IsOpen => _session.IsDemoMode ? _demoOpen : (_client?.IsConnected == true && _shell is not null);
    public string Output
    {
        get { lock (_lock) return _buffer.ToString(); }
    }

    private bool _demoOpen;
    private string _demoCwd = "/DATA";

    public event Action? OnOutputChanged;

    public SshTerminalService(SshDriveControlService sshBridge, CasaOsSessionState session)
    {
        _sshBridge = sshBridge;
        _session = session;
    }

    public async Task<(bool Ok, string Message)> OpenShellAsync()
    {
        CloseShell();

        if (!_sshBridge.IsConnected)
            return (false, "Connect the SSH Bridge first.");

        if (_session.IsDemoMode)
        {
            _demoOpen = true;
            _demoCwd = "/DATA";
            AppendText($"HexCasa Interactive Terminal (Demo Mode)\nConnected to {_sshBridge.ConnectedUser}@{_sshBridge.ConnectedHost}\n{_sshBridge.ConnectedUser}@casaos:{_demoCwd}$ ");
            return (true, "Terminal opened (Demo).");
        }

        try
        {
            await Task.Run(() =>
            {
                var client = new SshClient(
                    _sshBridge.ConnectedHost,
                    _sshBridge.ConnectedPort,
                    _sshBridge.ConnectedUser,
                    _sshBridge.ConnectedPassword);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
                client.Connect();

                var shell = client.CreateShellStream("xterm", 120, 32, 800, 600, 4096);
                _client = client;
                _shell = shell;
            });

            _readCts = new CancellationTokenSource();
            _ = ReadLoopAsync(_readCts.Token);
            return (true, $"Shell opened on {_sshBridge.ConnectedHost}.");
        }
        catch (Exception ex)
        {
            CloseShell();
            return (false, $"Failed to open shell: {ex.Message}");
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var bytes = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested && _shell is not null && _client?.IsConnected == true)
            {
                if (_shell.DataAvailable)
                {
                    var read = await _shell.ReadAsync(bytes, 0, bytes.Length, ct);
                    if (read > 0)
                    {
                        var text = Encoding.UTF8.GetString(bytes, 0, read);
                        text = AnsiRegex.Replace(text, string.Empty).Replace("\r\n", "\n").Replace("\r", "");
                        AppendText(text);
                    }
                }
                else
                {
                    await Task.Delay(50, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppendText($"\n[Connection closed: {ex.Message}]\n");
        }
    }

    public async Task SendLineAsync(string command)
    {
        if (!IsOpen) return;

        if (_session.IsDemoMode)
        {
            var trimmed = (command ?? string.Empty).Trim();
            AppendText($"{trimmed}\n");
            var reply = trimmed switch
            {
                "lsblk" => "NAME        MAJ:MIN RM   SIZE RO TYPE MOUNTPOINTS\nnvme0n1     259:0    0 238.5G  0 disk\n├─nvme0n1p2 259:2    0   1.9G  0 part /boot\n└─nvme0n1p3 259:3    0 236.1G  0 part /\nsda           8:0    0  14.6T  0 disk /mnt/Media\n",
                "df -h" => "Filesystem      Size  Used Avail Use% Mounted on\n/dev/nvme0n1p3  236G   88G  136G  40% /\n/dev/sda1        15T  4.1T   11T  28% /mnt/Media\n",
                "docker ps" => "CONTAINER ID   IMAGE                    STATUS          NAMES\na1b2c3d4e5f6   plexinc/pms-docker       Up 4 days       plex\nf6e5d4c3b2a1   ghcr.io/immich-app/immich Up 4 days      immich\n",
                "uptime" => $" {DateTime.Now:HH:mm:ss} up 12 days,  4:21,  1 user,  load average: 0.24, 0.31, 0.28\n",
                "clear" => "",
                _ when trimmed.StartsWith("cd ") => "",
                "" => "",
                _ => $"demo: executed '{trimmed}'\n"
            };
            if (trimmed == "clear") ClearOutput();
            if (trimmed.StartsWith("cd ")) _demoCwd = trimmed[3..].Trim();
            AppendText($"{reply}{_sshBridge.ConnectedUser}@casaos:{_demoCwd}$ ");
            return;
        }

        try
        {
            if (_shell is not null)
            {
                _shell.WriteLine(command ?? string.Empty);
                _shell.Flush();
            }
        }
        catch (Exception ex)
        {
            AppendText($"\n[Send error: {ex.Message}]\n");
        }
        await Task.CompletedTask;
    }

    public void SendCtrlC()
    {
        if (!IsOpen) return;
        if (_session.IsDemoMode)
        {
            AppendText($"^C\n{_sshBridge.ConnectedUser}@casaos:{_demoCwd}$ ");
            return;
        }
        try
        {
            _shell?.Write("\x03");
            _shell?.Flush();
        }
        catch { }
    }

    public void ClearOutput()
    {
        lock (_lock) _buffer.Clear();
        OnOutputChanged?.Invoke();
    }

    private void AppendText(string text)
    {
        lock (_lock)
        {
            _buffer.Append(text);
            // Keep terminal scrollback capped at ~60 KB so browser DOM stays snappy on iPhone
            if (_buffer.Length > 60_000)
                _buffer.Remove(0, _buffer.Length - 45_000);
        }
        OnOutputChanged?.Invoke();
    }

    public void CloseShell()
    {
        _demoOpen = false;
        try { _readCts?.Cancel(); } catch { }
        try { _readCts?.Dispose(); } catch { }
        _readCts = null;

        try { _shell?.Dispose(); } catch { }
        _shell = null;

        try
        {
            if (_client?.IsConnected == true) _client.Disconnect();
            _client?.Dispose();
        }
        catch { }
        _client = null;
        OnOutputChanged?.Invoke();
    }

    public void Dispose()
    {
        CloseShell();
    }
}
