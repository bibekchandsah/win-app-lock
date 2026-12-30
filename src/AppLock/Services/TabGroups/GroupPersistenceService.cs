using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AppLock.Models.TabGroups;
using AppLock.Views.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Saves active Tab Group compositions (executable paths + tab order) and relaunches their apps.
/// Honest limitation: relaunches apps only; does NOT restore unsaved documents or session state.
/// </summary>
public sealed class GroupPersistenceService
{
    public static SavedGroup? SaveGroup(GroupHostWindow host, string name)
    {
        var members = new List<SavedGroupMember>();
        for (int i = 0; i < host.Tabs.Count; i++)
        {
            var tab = host.Tabs[i];
            string path = TryGetProcessPath(tab.ProcessId);
            if (string.IsNullOrWhiteSpace(path)) continue;

            members.Add(new SavedGroupMember
            {
                ProcessPath = path,
                Arguments = string.Empty,
                TabOrder = i
            });
        }

        if (members.Count == 0) return null;

        var saved = new SavedGroup
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? $"Group {DateTime.Now:HH:mm}" : name.Trim(),
            Members = members,
            Orientation = TabOrientation.Horizontal
        };

        var settings = ServiceContainer.Settings.TabGroups;
        settings.SavedGroups.Add(saved);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        return saved;
    }

    public static List<string> RelaunchSavedGroup(SavedGroup group)
    {
        var logs = new List<string>();
        foreach (var member in group.Members.OrderBy(m => m.TabOrder))
        {
            if (string.IsNullOrWhiteSpace(member.ProcessPath) || !File.Exists(member.ProcessPath))
            {
                logs.Add($"Skipped missing executable: {member.ProcessPath}");
                continue;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = member.ProcessPath,
                    Arguments = member.Arguments ?? string.Empty,
                    UseShellExecute = true
                });
                logs.Add($"Launched {Path.GetFileName(member.ProcessPath)}.");
            }
            catch (Exception ex)
            {
                logs.Add($"Failed to launch {Path.GetFileName(member.ProcessPath)}: {ex.Message}");
            }
        }

        logs.Add("Note: AppLock relaunches the apps only — unsaved documents/session state are not restored.");
        return logs;
    }

    private static string TryGetProcessPath(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainModule?.FileName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
