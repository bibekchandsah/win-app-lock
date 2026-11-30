using System;
using System.Collections.Generic;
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

    public static IReadOnlyList<object> ProtectedApps(IEnumerable<LockRule> rules)
    {
        return rules
            .OrderBy(rule => Display(rule), StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .Select(rule => (object)new Dictionary<string, object>
            {
                ["id"] = rule.Id.ToString("N"),
                ["name"] = Truncate(Display(rule), 120),
                ["mode"] = rule.Mode == LockRuleMode.LimitOnly ? "limit" : "locked",
                ["process"] = Truncate(rule.ProcessName, 120),
            })
            .ToList();
    }

    public static IReadOnlyList<object> LanDevices(IEnumerable<NetworkDeviceEntry> devices)
    {
        return devices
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
