using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HexCasa.Services;

public class DiagnosticLogConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>errors | default | verbose</summary>
    public string Level { get; set; } = "default";
    public int RetentionDays { get; set; } = 3;
}

public class DiagnosticLogEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Level { get; set; } = "INFO"; // ACTION | INFO | WARN | ERROR
    public string Category { get; set; } = "App";
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Privacy-safe diagnostic logger for HexCasa.
/// Persists daily rotating logs to /app/data/logs/hexcasa-YYYY-MM-DD.log,
/// automatically prunes logs older than RetentionDays (default: 3 days),
/// and redacts credentials/tokens before writing.
/// </summary>
public class DiagnosticLogService
{
    private static readonly Regex JsonSecretRegex = new(
        @"""(password|passwd|token|access_token|refresh_token|authorization|secret|api[_-]?key)""\s*:\s*""[^""]*""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BearerRegex = new(
        @"\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SecretRegex = new(
        @"(password|passwd|token|access_token|refresh_token|authorization|secret|api[_-]?key|bearer)\s*[:=]\s*[^\s,;""']+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string RedactSecrets(string input)
    {
        var s = JsonSecretRegex.Replace(input, "\"$1\":\"[REDACTED]\"");
        s = BearerRegex.Replace(s, "Bearer [REDACTED]");
        s = SecretRegex.Replace(s, "$1=[REDACTED]");
        return s;
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _configPath;
    private readonly string _logsDir;
    private readonly object _lock = new();
    private DiagnosticLogConfig _config = new();
    private readonly List<DiagnosticLogEntry> _recent = new();
    private DateTime _lastPruneUtc = DateTime.MinValue;

    public DiagnosticLogService(IWebHostEnvironment env)
    {
        var dataDir = Directory.Exists("/app/data")
            ? "/app/data"
            : Path.Combine(env.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _configPath = Path.Combine(dataDir, "logging-config.json");
        _logsDir = Path.Combine(dataDir, "logs");
        Directory.CreateDirectory(_logsDir);

        LoadConfig();
        PruneOldLogsInternal();
        LoadRecentFromDisk();
    }

    public DiagnosticLogConfig GetConfig()
    {
        lock (_lock)
        {
            return new DiagnosticLogConfig
            {
                Enabled = _config.Enabled,
                Level = _config.Level,
                RetentionDays = _config.RetentionDays
            };
        }
    }

    public void SaveConfig(CasaOsSessionState session, DiagnosticLogConfig cfg)
    {
        SessionGuard.RequireAdmin(session, "update diagnostic log settings");
        lock (_lock)
        {
            _config.Enabled = cfg.Enabled;
            _config.Level = cfg.Level is "errors" or "default" or "verbose" ? cfg.Level : "default";
            _config.RetentionDays = Math.Clamp(cfg.RetentionDays, 1, 30);
            try
            {
                File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOpts));
            }
            catch { }
            PruneOldLogsInternal();
        }
    }

    public void LogAction(string category, string message) => Write("ACTION", category, message);
    public void LogInfo(string category, string message) => Write("INFO", category, message);
    public void LogWarning(string category, string message) => Write("WARN", category, message);
    public void LogError(string category, string message) => Write("ERROR", category, message);

    public void Write(string level, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        lock (_lock)
        {
            if (!_config.Enabled) return;

            var normLevel = level.ToUpperInvariant();
            if (!ShouldRecord(normLevel, _config.Level)) return;

            var sanitized = RedactSecrets(message.Trim());
            var entry = new DiagnosticLogEntry
            {
                TimestampUtc = DateTime.UtcNow,
                Level = normLevel,
                Category = ShortCategory(category),
                Message = sanitized
            };

            _recent.Insert(0, entry);
            if (_recent.Count > 300)
                _recent.RemoveRange(300, _recent.Count - 300);

            try
            {
                if ((DateTime.UtcNow - _lastPruneUtc).TotalHours >= 6)
                    PruneOldLogsInternal();

                var file = Path.Combine(_logsDir, $"hexcasa-{DateTime.UtcNow:yyyy-MM-dd}.log");
                var line = $"[{entry.TimestampUtc:yyyy-MM-dd HH:mm:ss}Z] [{entry.Level,-6}] [{entry.Category}] {entry.Message}{Environment.NewLine}";
                File.AppendAllText(file, line, Encoding.UTF8);
            }
            catch { }
        }
    }

    public List<DiagnosticLogEntry> GetRecent(string? filter = null, int limit = 25)
    {
        lock (_lock)
        {
            var max = Math.Clamp(limit, 1, 300);
            IEnumerable<DiagnosticLogEntry> q = _recent;
            if (filter == "errors")
                q = q.Where(e => e.Level is "ERROR" or "WARN");
            else if (filter == "actions")
                q = q.Where(e => e.Level == "ACTION");
            return q.Take(max).ToList();
        }
    }

    public string ExportAllLogsText(string appVersion)
    {
        lock (_lock)
        {
            PruneOldLogsInternal();
            var sb = new StringBuilder();
            sb.AppendLine("=== HexCasa Diagnostic Logs ===");
            sb.AppendLine($"Exported (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
            sb.AppendLine($"HexCasa Version: {appVersion}");
            sb.AppendLine($"Log Level: {_config.Level} | Retention: {_config.RetentionDays} day(s)");
            sb.AppendLine("Note: Credentials & tokens are automatically redacted.");
            sb.AppendLine("Please attach this file when opening an issue at https://github.com/MattKayDev/HexCasa/issues");
            sb.AppendLine("============================================================");
            sb.AppendLine();

            try
            {
                var files = Directory.GetFiles(_logsDir, "hexcasa-*.log")
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (files.Count == 0)
                {
                    sb.AppendLine("(No log entries recorded yet.)");
                }
                else
                {
                    foreach (var f in files)
                    {
                        sb.AppendLine($"--- {Path.GetFileName(f)} ---");
                        sb.AppendLine(File.ReadAllText(f, Encoding.UTF8));
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Error reading log files: {ex.Message}");
            }

            return sb.ToString();
        }
    }

    public (int FileCount, long TotalBytes) GetDiskStats()
    {
        lock (_lock)
        {
            try
            {
                var files = Directory.GetFiles(_logsDir, "hexcasa-*.log");
                long total = files.Sum(f => new FileInfo(f).Length);
                return (files.Length, total);
            }
            catch
            {
                return (0, 0);
            }
        }
    }

    public void ClearAllLogs(CasaOsSessionState session)
    {
        SessionGuard.RequireAdmin(session, "clear diagnostic logs");
        lock (_lock)
        {
            _recent.Clear();
            try
            {
                foreach (var f in Directory.GetFiles(_logsDir, "hexcasa-*.log"))
                    File.Delete(f);
            }
            catch { }
        }
    }

    private static bool ShouldRecord(string entryLevel, string configuredLevel) => configuredLevel switch
    {
        "errors" => entryLevel is "ERROR" or "WARN",
        "verbose" => true,
        _ => entryLevel is "ERROR" or "WARN" or "ACTION" // "default"
    };

    private static string ShortCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category)) return "App";
        var idx = category.LastIndexOf('.');
        return idx >= 0 && idx < category.Length - 1 ? category[(idx + 1)..] : category;
    }

    private void LoadConfig()
    {
        try
        {
            if (!File.Exists(_configPath)) return;
            var json = File.ReadAllText(_configPath);
            _config = JsonSerializer.Deserialize<DiagnosticLogConfig>(json) ?? new();
        }
        catch
        {
            _config = new();
        }
    }

    private void PruneOldLogsInternal()
    {
        _lastPruneUtc = DateTime.UtcNow;
        try
        {
            var cutoff = DateTime.UtcNow.Date.AddDays(-Math.Clamp(_config.RetentionDays, 1, 30));
            foreach (var f in Directory.GetFiles(_logsDir, "hexcasa-*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(f); // hexcasa-YYYY-MM-DD
                if (name.Length >= 18 && DateTime.TryParse(name[8..], out var fileDate))
                {
                    if (fileDate.Date < cutoff)
                        File.Delete(f);
                }
            }
        }
        catch { }
    }

    private void LoadRecentFromDisk()
    {
        try
        {
            var latest = Directory.GetFiles(_logsDir, "hexcasa-*.log")
                .OrderByDescending(f => f)
                .FirstOrDefault();
            if (latest is null) return;

            var lines = File.ReadLines(latest).TakeLast(150).Reverse();
            foreach (var line in lines)
            {
                var m = Regex.Match(line, @"^\[(?<ts>[^\]]+)\]\s+\[(?<lvl>[^\]]+)\]\s+\[(?<cat>[^\]]+)\]\s+(?<msg>.*)$");
                if (!m.Success) continue;
                DateTime.TryParse(m.Groups["ts"].Value, out var ts);
                _recent.Add(new DiagnosticLogEntry
                {
                    TimestampUtc = ts == default ? DateTime.UtcNow : ts.ToUniversalTime(),
                    Level = m.Groups["lvl"].Value.Trim(),
                    Category = m.Groups["cat"].Value.Trim(),
                    Message = m.Groups["msg"].Value.Trim()
                });
            }
        }
        catch { }
    }
}

/// <summary>
/// Captures ASP.NET Core / HexCasa ILogger Warning, Error, Critical (and Info in Verbose mode)
/// entries automatically into DiagnosticLogService.
/// </summary>
public sealed class DiagnosticLoggerProvider : ILoggerProvider
{
    private readonly DiagnosticLogService _svc;

    public DiagnosticLoggerProvider(DiagnosticLogService svc) => _svc = svc;

    public ILogger CreateLogger(string categoryName) => new DiagnosticLogger(categoryName, _svc);

    public void Dispose() { }

    private sealed class DiagnosticLogger : ILogger
    {
        private readonly string _category;
        private readonly DiagnosticLogService _svc;

        public DiagnosticLogger(string category, DiagnosticLogService svc)
        {
            _category = category;
            _svc = svc;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            // Ignore noisy framework HTTP client chatter unless warning/error
            if (logLevel < LogLevel.Warning && !_category.StartsWith("HexCasa", StringComparison.Ordinal))
                return;

            var levelStr = logLevel switch
            {
                LogLevel.Critical or LogLevel.Error => "ERROR",
                LogLevel.Warning => "WARN",
                _ => "INFO"
            };

            var msg = formatter(state, exception);
            if (exception is not null)
                msg = $"{msg} | {exception.GetType().Name}: {exception.Message}";

            _svc.Write(levelStr, _category, msg);
        }
    }
}
