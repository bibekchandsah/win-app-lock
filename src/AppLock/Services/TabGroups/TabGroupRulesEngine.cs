using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AppLock.Models.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Evaluates block/allow lists, custom grouping rules, and default exclusions
/// (AppLock itself, system shells, known games/overlays). UWP frames are supported
/// and use the real app process name for rules and lists.
/// </summary>
public sealed class TabGroupRulesEngine
{
    public static readonly string[] DefaultBlockedApps =
    {
        "AppLock",
        "SystemSettings",
        "TextInputHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost"
    };

    public static void EnsureDefaultBlockList(TabGroupsSettings settings)
    {
        // Explorer and Notepad are no longer blocked by default, so the native-tab options
        // in Tab appearance can group them (tabs above or integrated). Remove the old defaults once.
        if (!settings.NativeTabsBlockListMigrated)
        {
            settings.NativeTabsBlockListMigrated = true;
            settings.BlockedAppIds.RemoveAll(b =>
                string.Equals(b?.Trim(), "explorer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(b?.Trim(), "notepad", StringComparison.OrdinalIgnoreCase));
        }

        // UWP frames used to be blocked as ApplicationFrameHost. They now group by
        // their real app process name, so remove the old host entry once.
        if (!settings.UwpBlockListMigrated)
        {
            settings.UwpBlockListMigrated = true;
            settings.BlockedAppIds.RemoveAll(b =>
                string.Equals(b?.Trim(), "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase));
        }

        if (settings.DefaultBlockListInitialized) return;
        settings.DefaultBlockListInitialized = true;
        if (settings.BlockedAppIds.Count > 0) return;
        settings.BlockedAppIds.AddRange(DefaultBlockedApps);
    }

    public static bool CanGroupWindow(
        TabGroupsSettings settings,
        string processName,
        string className,
        out string reason)
    {
        EnsureDefaultBlockList(settings);

        if (settings.AllowListModeEnabled)
        {
            if (!MatchesAppList(settings.AllowedAppIdsOnly, processName))
            {
                reason = $"{processName} is not in the allowed-apps list.";
                return false;
            }
        }
        else
        {
            if (MatchesAppList(settings.BlockedAppIds, processName))
            {
                reason = $"{processName} is excluded by the Tab Groups block list.";
                return false;
            }
        }

        foreach (var rule in settings.CustomRules)
        {
            if (!rule.NeverGroup) continue;
            if (rule.AppIds.Count == 0 && !settings.AllowBlankCatchAllRules) continue;
            if (rule.AppIds.Count == 0 || MatchesAppList(rule.AppIds, processName))
            {
                reason = $"Blocked by custom rule '{rule.Name}'.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// Matches a process name against list entries. Accepts names with or without
    /// ".exe", full paths, and class names such as CabinetWClass.
    /// </summary>
    public static bool MatchesAppList(IEnumerable<string> entries, string processName)
    {
        string proc = NormalizeAppName(processName);
        foreach (var raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string entry = NormalizeAppName(raw);
            if (entry.Length == 0) continue;
            if (string.Equals(entry, proc, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string NormalizeAppName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string text = value.Trim().Trim('"');
        try
        {
            string fileName = Path.GetFileName(text);
            if (!string.IsNullOrEmpty(fileName)) text = fileName;
        }
        catch { }
        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            text = text[..^4];
        return text.Trim();
    }

    public static bool ShouldGroupTogether(TabGroupsSettings settings, string processA, string processB)
    {
        foreach (var rule in settings.CustomRules)
        {
            if (!rule.AlwaysGroupTogether) continue;
            if (rule.AppIds.Count == 0)
            {
                if (settings.AllowBlankCatchAllRules) return true;
                continue;
            }

            bool hasA = MatchesAppList(rule.AppIds, processA);
            bool hasB = MatchesAppList(rule.AppIds, processB);
            if (hasA && hasB) return true;
        }

        return false;
    }
}
