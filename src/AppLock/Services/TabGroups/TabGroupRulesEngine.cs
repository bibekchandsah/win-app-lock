using System;
using System.Collections.Generic;
using System.Linq;
using AppLock.Models.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Evaluates block/allow lists, custom grouping rules, and default exclusions
/// (Explorer, Windows 11 Notepad, UWP frames, AppLock itself, known games/overlays).
/// </summary>
public sealed class TabGroupRulesEngine
{
    public static readonly string[] DefaultBlockedApps =
    {
        "AppLock",
        "ApplicationFrameHost",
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

        if (string.Equals(className, "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"{processName} is a UWP packaged frame and is excluded by default.";
            return false;
        }

        if (settings.AllowListModeEnabled)
        {
            bool allowed = settings.AllowedAppIdsOnly.Any(a =>
                !string.IsNullOrWhiteSpace(a) &&
                string.Equals(a.Trim(), processName, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                reason = $"{processName} is not in the allowed-apps list.";
                return false;
            }
        }
        else
        {
            bool blocked = settings.BlockedAppIds.Any(b =>
                !string.IsNullOrWhiteSpace(b) &&
                string.Equals(b.Trim(), processName, StringComparison.OrdinalIgnoreCase));
            if (blocked)
            {
                reason = $"{processName} is excluded by the Tab Groups block list.";
                return false;
            }
        }

        foreach (var rule in settings.CustomRules)
        {
            if (!rule.NeverGroup) continue;
            if (rule.AppIds.Count == 0 && !settings.AllowBlankCatchAllRules) continue;
            if (rule.AppIds.Count == 0 ||
                rule.AppIds.Any(a => string.Equals(a.Trim(), processName, StringComparison.OrdinalIgnoreCase)))
            {
                reason = $"Blocked by custom rule '{rule.Name}'.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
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

            bool hasA = rule.AppIds.Any(a => string.Equals(a.Trim(), processA, StringComparison.OrdinalIgnoreCase));
            bool hasB = rule.AppIds.Any(a => string.Equals(a.Trim(), processB, StringComparison.OrdinalIgnoreCase));
            if (hasA && hasB) return true;
        }

        return false;
    }
}
