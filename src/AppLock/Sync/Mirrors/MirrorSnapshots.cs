using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AppLock.Models;
using AppLock.Services.Firewall;

namespace AppLock.Sync.Mirrors;

/// <summary>
/// The read-only mirrors from spec features 22, 23, 27, 28 and 29. These are pure projections of data the
/// PC already owns, so the shapes stay in one place and every list is trimmed before it is encrypted.
/// Window titles are never included (feature 22): only the app name and its executable.
/// </summary>
public static class MirrorSnapshots
{
    public const int MaxRows = 200;

    public static IReadOnlyList<object> RunningApps(IEnumerable<(string Name, string Exe)> apps)
    {
        return apps
            .Where(app => !string.IsNullOrWhiteSpace(app.Name))
            .DistinctBy(app => app.Exe, StringComparer.OrdinalIgnoreCase)
            .OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .Take(120)
            .Select(app => (object)new Dictionary<string, object>
            {
                ["name"] = Truncate(app.Name, 80),
                ["exe"] = Truncate(app.Exe, 200),
            })
            .ToList();
    }

    /// <summary>
    /// The protected rules and whether app protection is switched on, so the dashboard can say whether a
    /// rule added from the web will actually lock anything yet (feature 23).
    /// </summary>
    public static IReadOnlyDictionary<string, object> ProtectedApps(IEnumerable<LockRule> rules, bool enabled)
    {
        return new Dictionary<string, object>
        {
            ["enabled"] = enabled,
            ["apps"] = rules
                .OrderBy(rule => Display(rule), StringComparer.OrdinalIgnoreCase)
                .Take(MaxRows)
                .Select(rule => (object)new Dictionary<string, object>
                {
                    ["id"] = rule.Id.ToString("N"),
                    ["name"] = Truncate(Display(rule), 120),
                    ["mode"] = rule.Mode == LockRuleMode.LimitOnly ? "limit" : "locked",
                    ["process"] = Truncate(rule.ProcessName, 120),
                })
                .ToList(),
        };
    }

    /// <summary>The scanned device list plus whether the background scanner is running.</summary>
    public static IReadOnlyDictionary<string, object> LanDevices(
        IEnumerable<NetworkDeviceEntry> devices, bool scannerEnabled)
    {
        var list = devices
            .OrderByDescending(device => device.LastSeen)
            .Take(MaxRows)
            .Select(device => (object)new Dictionary<string, object>
            {
                ["name"] = Truncate(
                    string.IsNullOrWhiteSpace(device.FriendlyName) ? device.Hostname : device.FriendlyName, 80),
                ["ip"] = Truncate(device.IpAddress, 45),
                ["mac"] = Truncate(device.MacAddress, 17),
                ["type"] = device.DeviceType.ToString(),
                ["firstSeen"] = ToMillis(device.FirstSeen),
                ["lastSeen"] = ToMillis(device.LastSeen),
                ["trusted"] = device.IsTrusted,
            })
            .ToList();

        return new Dictionary<string, object> { ["enabled"] = scannerEnabled, ["devices"] = list };
    }

    public static IReadOnlyList<object> Ports(IEnumerable<ListeningPort> ports)
    {
        return ports
            .OrderBy(port => port.Port)
            .ThenBy(port => port.Protocol, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .Select(port => (object)new Dictionary<string, object>
            {
                ["proto"] = Truncate(port.Protocol, 8).ToUpperInvariant(),
                ["port"] = port.Port,
                ["app"] = Truncate(port.AppName ?? string.Empty, 120),
                ["scope"] = port.Scope.ToString(),
            })
            .ToList();
    }

    public static IReadOnlyDictionary<string, object> WebLists(WebFilterSettings settings)
    {
        return new Dictionary<string, object>
        {
            ["enabled"] = settings.Enabled,
            ["allow"] = settings.AlwaysAllow
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Domain))
                .Select(entry => entry.Domain.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxRows)
                .ToList(),
            ["block"] = settings.AlwaysBlock
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Domain))
                .Select(entry => entry.Domain.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxRows)
                .ToList(),
            ["categories"] = settings.Categories
                .Where(pair => pair.Value.Enabled)
                .Select(pair => pair.Key)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };
    }

    /// <summary>Per-app totals for the last week (spec feature 24), plus how often the PC was unlocked.</summary>
    public static IReadOnlyDictionary<string, object> ScreenTime(
        IEnumerable<AppUsageRow> rows, DateOnly from, DateOnly to, int unlocks, bool trackingEnabled)
    {
        var apps = rows
            .Where(row => row.Seconds > 0)
            .OrderByDescending(row => row.Seconds)
            .Take(80)
            .Select(row => (object)new Dictionary<string, object>
            {
                ["app"] = Truncate(string.IsNullOrWhiteSpace(row.DisplayName) ? row.AppKey : row.DisplayName, 120),
                ["seconds"] = row.Seconds,
            })
            .ToList();

        return new Dictionary<string, object>
        {
            ["enabled"] = trackingEnabled,
            ["from"] = Day(from),
            ["to"] = Day(to),
            ["unlocks"] = unlocks,
            ["apps"] = apps,
        };
    }

    /// <summary>Foreground seconds per day for the usage mirror.</summary>
    public static IReadOnlyDictionary<string, object> Usage(IEnumerable<DayUsage> days)
    {
        var list = days
            .OrderBy(day => day.Day)
            .Select(day => (object)new Dictionary<string, object>
            {
                ["day"] = Day(day.Day),
                ["seconds"] = day.Seconds,
            })
            .ToList();

        return new Dictionary<string, object> { ["days"] = list };
    }

    /// <summary>The internet block list from the connection firewall (spec feature 26).</summary>
    public static IReadOnlyList<object> NetRules(IEnumerable<NetworkRuleEntry> rules)
    {
        return rules
            .OrderBy(rule => rule.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .Select(rule => (object)new Dictionary<string, object>
            {
                ["id"] = rule.Id.ToString("N"),
                ["app"] = Truncate(
                    string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ExePath : rule.DisplayName, 120),
                ["blocked"] = rule.Blocked,
            })
            .ToList();
    }

    /// <summary>
    /// Whether the keyboard is enabled and whether the microphone lock (the held level) is on, so one
    /// dashboard button can offer the action that applies instead of two that do the same thing in either
    /// direction. The key stays <c>micLocked</c> so an older dashboard keeps reading it.
    /// </summary>
    public static IReadOnlyDictionary<string, object> Controls(bool keyboardEnabled, bool micLocked)
    {
        return new Dictionary<string, object>
        {
            ["keyboardEnabled"] = keyboardEnabled,
            ["micLocked"] = micLocked,
        };
    }

    /// <summary>BitLocker drives (spec feature 25): letter, label, status, protection and percent.</summary>
    public static IReadOnlyList<object> BitLockerDrives(IEnumerable<BitLockerDrive> drives)
    {
        return drives
            .Where(drive => !string.IsNullOrWhiteSpace(drive.DriveLetter))
            .OrderBy(drive => drive.DriveLetter, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .Select(drive => (object)new Dictionary<string, object>
            {
                ["letter"] = Truncate(drive.DriveLetter, 4),
                ["label"] = Truncate(
                    string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.DisplayName : drive.VolumeLabel, 80),
                ["status"] = drive.LockStatus.ToString(),
                ["protection"] = drive.ProtectionStatus.ToString(),
                ["percent"] = Math.Clamp(drive.EncryptionPercent, 0, 100),
            })
            .ToList();
    }

    /// <summary>Saved Wi-Fi profile names only; no key ever rides along (spec feature 30).</summary>
    public static IReadOnlyList<object> WifiSsids(IEnumerable<string> ssids)
    {
        return ssids
            .Where(ssid => !string.IsNullOrWhiteSpace(ssid))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(ssid => ssid, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .Select(ssid => (object)new Dictionary<string, object> { ["ssid"] = Truncate(ssid, 32) })
            .ToList();
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Display(LockRule rule)
    {
        if (!string.IsNullOrWhiteSpace(rule.DisplayName)) return rule.DisplayName;
        if (!string.IsNullOrWhiteSpace(rule.ProcessName)) return rule.ProcessName;

        return "Protected app";
    }

    private static string Truncate(string? value, int max)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length <= max ? text : text[..max];
    }

    private static long ToMillis(DateTime value) =>
        new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local)).ToUnixTimeMilliseconds();
}
