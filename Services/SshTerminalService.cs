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
    private readonly SshKnownHostsStore _knownHosts;

    private SshClient? _client;
    private ShellStream? _shell;
    private CancellationTokenSource? _readCts;
    private readonly StringBuilder _buffer = new();
    private readonly object _lock = new();

    public bool IsOpen => _client?.IsConnected == true && _shell is not null;
    public string Output
    {
        get { lock (_lock) return _buffer.ToString(); }
    }

    public event Action? OnOutputChanged;

    public SshTerminalService(
        SshDriveControlService sshBridge,
        CasaOsSessionState session,
        SshKnownHostsStore knownHosts)
    {
        _sshBridge = sshBridge;
        _session = session;
        _knownHosts = knownHosts;
    }

    public async Task<(bool Ok, string Message)> OpenShellAsync()
    {
        CloseShell();

        if (!_session.IsAuthenticated || (!_session.IsAdmin && !_session.Permissions.CanAccessTerminal))
            return (false, "Insufficient permissions to open the host terminal.");

        if (!_sshBridge.IsConnected)
            return (false, "Connect the SSH Bridge first.");

        string? hostKeyError = null;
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
                client.HostKeyReceived += (_, e) =>
                {
                    var (trusted, _, _, errMsg) = _knownHosts.VerifyOrTrustOnFirstUse(
                        _sshBridge.ConnectedHost,
                        _sshBridge.ConnectedPort,
                        e);
                    if (!trusted) hostKeyError = errMsg;
                };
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
            if (!string.IsNullOrWhiteSpace(hostKeyError))
                return (false, hostKeyError);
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
        SessionGuard.RequirePermission(_session, p => p.CanAccessTerminal, "send commands to the host terminal");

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
        SessionGuard.RequirePermission(_session, p => p.CanAccessTerminal, "send signals to the host terminal");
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
