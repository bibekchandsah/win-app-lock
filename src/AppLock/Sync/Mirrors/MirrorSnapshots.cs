using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AppLock.Models;
using AppLock.Models.PcChecker;
using AppLock.Services.Firewall;
using AppLock.Services.SpeedMeter;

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
                ["process"] = Truncate(ProcessName(app.Name, app.Exe), 120),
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

    /// <summary>
    /// The scanned device list plus whether the background scanner is running. A device counts as
    /// online while its last sighting is inside two scan intervals, the same rule the local scanner uses.
    /// </summary>
    public static IReadOnlyDictionary<string, object> LanDevices(
        IEnumerable<NetworkDeviceEntry> devices, bool scannerEnabled, int scanIntervalSeconds = 120)
    {
        var now = DateTime.Now;
        var offlineAfter = TimeSpan.FromSeconds(Math.Max(60, scanIntervalSeconds * 2));

        var list = devices
            .OrderByDescending(device => now - device.LastSeen < offlineAfter)
            .ThenByDescending(device => device.LastSeen)
            .Take(MaxRows)
            .Select(device => (object)new Dictionary<string, object>
            {
                ["name"] = Truncate(
                    string.IsNullOrWhiteSpace(device.FriendlyName) ? device.Hostname : device.FriendlyName, 80),
                ["ip"] = Truncate(device.IpAddress, 45),
                ["mac"] = Truncate(device.MacAddress, 17),
                ["type"] = device.DeviceType.ToString(),
                ["online"] = now - device.LastSeen < offlineAfter,
                ["firstSeen"] = ToMillis(device.FirstSeen),
                ["lastSeen"] = ToMillis(device.LastSeen),
                ["trusted"] = device.IsTrusted,
            })
            .ToList();

        return new Dictionary<string, object> { ["enabled"] = scannerEnabled, ["devices"] = list };
    }

    /// <summary>A compact PC Checker summary: one list of labelled values per provider section.</summary>
    public static IReadOnlyDictionary<string, object> PcInfo(
        IReadOnlyDictionary<string, InfoSection> sections)
    {
        var list = new List<object>();

        foreach (var (id, section) in sections.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!string.IsNullOrEmpty(section.Error)) continue;

            var items = new List<object>();

            foreach (var item in section.AllItems())
            {
                if (item.Missing != MissingReason.None) continue;
                if (string.IsNullOrWhiteSpace(item.Value)) continue;

                items.Add(new Dictionary<string, object>
                {
                    ["label"] = Truncate(item.Label, 80),
                    ["value"] = Truncate(item.Value, 300),
                });

                if (items.Count >= 40) break;
            }

            if (items.Count == 0) continue;

            list.Add(new Dictionary<string, object>
            {
                ["id"] = Truncate(id, 40),
                ["title"] = Truncate(section.Title, 80),
                ["items"] = items,
            });

            if (list.Count >= 12) break;
        }

        return new Dictionary<string, object>
        {
            ["sections"] = list,
            ["collectedAt"] = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>Daily traffic totals and the busiest apps today, from the speed meter's own sources.</summary>
    public static IReadOnlyDictionary<string, object> Bandwidth(
        IEnumerable<(DateOnly Day, long Down, long Up)> days,
        IEnumerable<AppBandwidthUsage> apps)
    {
        var dayList = days
            .OrderBy(day => day.Day)
            .Take(31)
            .Select(day => (object)new Dictionary<string, object>
            {
                ["day"] = day.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["down"] = Math.Max(0, day.Down),
                ["up"] = Math.Max(0, day.Up),
            })
            .ToList();

        var appList = apps
            .Where(app => app.TotalBytes > 0)
            .OrderByDescending(app => app.TotalBytes)
            .Take(30)
            .Select(app => (object)new Dictionary<string, object>
            {
                ["app"] = Truncate(app.AppName, 120),
                ["down"] = app.BytesReceived,
                ["up"] = app.BytesSent,
            })
            .ToList();

        return new Dictionary<string, object>
        {
            ["days"] = dayList,
            ["apps"] = appList,
            ["capturedAt"] = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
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
    public static IReadOnlyDictionary<string, object> Controls(
        bool keyboardEnabled, bool micLocked, int clipboardItems = 50, bool remoteDnd = false)
    {
        return new Dictionary<string, object>
        {
            ["keyboardEnabled"] = keyboardEnabled,
            ["micLocked"] = micLocked,
            ["clipboardItems"] = Math.Clamp(clipboardItems, 1, 200),
            ["remoteDnd"] = remoteDnd,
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

    /// <summary>One notification entry projected for the encrypted remote mirror.</summary>
    public sealed record NotificationRow(
        string Id,
        string AppName,
        string Title,
        string Detail,
        DateTime ReceivedAt,
        bool IsPinned,
        bool IsRead);

    /// <summary>Recent Window Island notifications for viewing remotely (end-to-end encrypted).</summary>
    public static List<object> Notifications(IEnumerable<NotificationRow> items)
    {
        return items
            .OrderByDescending(n => n.ReceivedAt)
            .Take(MaxRows)
            .Select(n => (object)new Dictionary<string, object>
            {
                ["id"] = Truncate(n.Id, 64),
                ["app"] = Truncate(n.AppName, 64),
                ["title"] = Truncate(n.Title, 160),
                ["detail"] = Truncate(n.Detail, 400),
                ["ts"] = ToMillis(n.ReceivedAt),
                ["pinned"] = n.IsPinned,
                ["read"] = n.IsRead,
            })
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

    /// <summary>The process name the window commands match on; never a window title.</summary>
    private static string ProcessName(string name, string exe)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();

        try
        {
            return Path.GetFileNameWithoutExtension(exe) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static long ToMillis(DateTime value) =>
        new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local)).ToUnixTimeMilliseconds();
}
