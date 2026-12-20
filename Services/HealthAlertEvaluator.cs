using System.Collections.Concurrent;
using HexCasa.Models;

namespace HexCasa.Services;

/// <summary>
/// Evaluates system telemetry, storage capacity, drive temperatures, and app states
/// against user-configured Smart Alert rules with per-key cooldown anti-spam protection.
/// </summary>
public class HealthAlertEvaluator
{
    private readonly AlertChannelStore _store;
    private readonly AlertDispatcherService _dispatcher;
    private readonly ConcurrentDictionary<string, DateTime> _lastFiredUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownRunningApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _appLock = new();
    private DateTime _lastAutoCheckUtc = DateTime.MinValue;

    public HealthAlertEvaluator(AlertChannelStore store, AlertDispatcherService dispatcher)
    {
        _store = store;
        _dispatcher = dispatcher;
    }

    public async Task<List<string>> EvaluateAsync(
        SystemUtilization util,
        List<StorageVolume>? volumes,
        List<DiskDrive>? disks,
        List<InstalledApp>? apps,
        bool manualRun = false)
    {
        var triggered = new List<string>();
        var snap = _store.GetSnapshotInternal();
        var rules = snap.Rules;

        if (!rules.Enabled && !manualRun) return triggered;

        var now = DateTime.UtcNow;
        if (!manualRun && (now - _lastAutoCheckUtc).TotalMinutes < Math.Max(1, rules.CheckIntervalMinutes))
            return triggered;

        _lastAutoCheckUtc = now;
        var cooldown = TimeSpan.FromMinutes(Math.Max(1, rules.CooldownMinutes));

        async Task FireIfReadyAsync(string key, string title, string msg, string severity)
        {
            if (!manualRun && _lastFiredUtc.TryGetValue(key, out var prev) && (now - prev) < cooldown)
                return;

            _lastFiredUtc[key] = now;
            triggered.Add($"{title}: {msg}");
            await _dispatcher.BroadcastAsync(title, msg, severity, respectQuietHours: !manualRun);
        }

        // 1. High CPU
        if (rules.CpuAlertEnabled && util.Cpu.Percent >= rules.CpuThresholdPercent)
        {
            await FireIfReadyAsync(
                "cpu-high",
                "High CPU Usage",
                $"CPU utilization reached {util.Cpu.Percent:0.0}% (threshold: {rules.CpuThresholdPercent}%).",
                util.Cpu.Percent >= 95 ? "critical" : "warning");
        }

        // 2. High Memory
        if (rules.MemAlertEnabled && util.Mem.UsedPercent >= rules.MemThresholdPercent)
        {
            await FireIfReadyAsync(
                "mem-high",
                "High Memory Usage",
                $"Memory usage reached {util.Mem.UsedPercent:0.0}% ({FormatHelpers.FormatBytes(util.Mem.Used)} / {FormatHelpers.FormatBytes(util.Mem.Total)}).",
                util.Mem.UsedPercent >= 95 ? "critical" : "warning");
        }

        // 3. Low Disk Space
        if (rules.DiskAlertEnabled)
        {
            if (volumes is { Count: > 0 })
            {
                foreach (var v in volumes.Where(x => !x.IsBootPartition && x.Size > 0))
                {
                    if (v.UsedPercent >= rules.DiskThresholdPercent)
                    {
                        await FireIfReadyAsync(
                            $"disk-{v.MountPoint}",
                            $"Low Disk Space: {v.MountPoint}",
                            $"Volume {v.Name} ({v.MountPoint}) is {v.UsedPercent:0.0}% full ({FormatHelpers.FormatBytes(v.Avail)} free).",
                            v.UsedPercent >= 95 ? "critical" : "warning");
                    }
                }
            }
            else if (util.SysDisk.Total > 0 && util.SysDisk.UsedPercent >= rules.DiskThresholdPercent)
            {
                await FireIfReadyAsync(
                    "disk-root",
                    "Low Disk Space: /",
                    $"Root filesystem is {util.SysDisk.UsedPercent:0.0}% full ({FormatHelpers.FormatBytes(util.SysDisk.Avail)} free).",
                    util.SysDisk.UsedPercent >= 95 ? "critical" : "warning");
            }
        }

        // 4. High Drive Temperature
        if (rules.TempAlertEnabled && disks is { Count: > 0 })
        {
            foreach (var d in disks.Where(x => x.Temperature > 0))
            {
                if (d.Temperature >= rules.TempThresholdCelsius)
                {
                    var label = string.IsNullOrWhiteSpace(d.Model) ? d.Path : $"{d.Path} ({d.Model})";
                    await FireIfReadyAsync(
                        $"temp-{d.Path}",
                        $"High Drive Temp: {d.Temperature}°C",
                        $"Drive {label} reached {d.Temperature}°C (threshold: {rules.TempThresholdCelsius}°C).",
                        d.Temperature >= rules.TempThresholdCelsius + 8 ? "critical" : "warning");
                }
            }
        }

        // 5. Unexpectedly Stopped Apps
        if (rules.StoppedAppAlertEnabled && apps is { Count: > 0 })
        {
            var newlyStopped = new List<InstalledApp>();
            lock (_appLock)
            {
                foreach (var app in apps)
                {
                    if (app.IsRunning)
                    {
                        _knownRunningApps.Add(app.Name);
                    }
                    else if (_knownRunningApps.Contains(app.Name))
                    {
                        _knownRunningApps.Remove(app.Name);
                        newlyStopped.Add(app);
                    }
                }
            }

            foreach (var stopped in newlyStopped)
            {
                await FireIfReadyAsync(
                    $"app-stopped-{stopped.Name}",
                    $"App Stopped: {stopped.Title}",
                    $"Container '{stopped.Title}' ({stopped.Name}) is no longer running (status: {stopped.Status}).",
                    "warning");
            }
        }

        return triggered;
    }
}
