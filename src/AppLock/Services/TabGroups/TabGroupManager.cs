using System;
using System.Collections.Generic;
using System.Linq;
using AppLock.Models.TabGroups;
using AppLock.Views.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Central coordinator for active Tab Groups in Milestone 2 (Foundation).
/// Horizontal "Place tabs above" mode only; manual grouping via command (no drag yet).
/// </summary>
public sealed class TabGroupManager
{
    public static TabGroupManager Shared { get; } = new();

    private readonly object _lock = new();
    private readonly List<GroupHostWindow> _groups = new();
    private readonly WindowTrackingService _tracking = new();

    public event EventHandler? GroupsChanged;

    public int ActiveGroupCount
    {
        get
        {
            lock (_lock) return _groups.Count;
        }
    }

    public bool IsEnabled
    {
        get => ServiceContainer.Settings.TabGroups.Enabled;
        set
        {
            if (ServiceContainer.Settings.TabGroups.Enabled == value) return;
            ServiceContainer.Settings.TabGroups.Enabled = value;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            if (value)
            {
                _tracking.Start();
            }
            else
            {
                RestoreAllAndStop();
            }

            GroupsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string GetOthersCardSubtitle()
    {
        if (!IsEnabled) return "Off";
        int count = ActiveGroupCount;
        return count == 0 ? "On — No groups open" : $"On — {count} group{(count == 1 ? "" : "s")} open";
    }

    public IReadOnlyList<GroupHostWindow> GetActiveGroups()
    {
        lock (_lock) return _groups.ToList();
    }

    /// <summary>
    /// Creates a new horizontal "Place tabs above" group from the supplied window handles.
    /// </summary>
    public (GroupHostWindow? Host, List<string> Logs) CreateGroup(IEnumerable<CandidateWindowInfo> windows)
    {
        var logs = new List<string>();
        var list = windows.Where(w => w.Handle != IntPtr.Zero).ToList();
        if (list.Count == 0)
        {
            logs.Add("No valid windows selected.");
            return (null, logs);
        }

        if (!IsEnabled)
            IsEnabled = true;

        _tracking.Start();

        var host = new GroupHostWindow(_tracking, TabPlacement.Above);
        host.GroupClosed += (_, _) =>
        {
            lock (_lock) _groups.Remove(host);
            GroupsChanged?.Invoke(this, EventArgs.Empty);
        };

        logs.Add($"Created group host 0x{host.Handle.ToInt64():X} (Place tabs above).");

        foreach (var w in list)
        {
            var res = host.AddWindow(w.Handle);
            logs.Add($"{w.ProcessName}: {res.Message}");
        }

        if (host.TabCount == 0)
        {
            logs.Add("No windows could be reparented; closing empty group.");
            host.Dispose();
            return (null, logs);
        }

        lock (_lock) _groups.Add(host);
        GroupsChanged?.Invoke(this, EventArgs.Empty);
        return (host, logs);
    }

    public int RestoreAllAndStop()
    {
        int restored = PanicRestoreService.Shared.RestoreAllWindows();
        lock (_lock) _groups.Clear();
        _tracking.Stop();
        GroupsChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    public int DisableAndRestoreAll()
    {
        int restored = RestoreAllAndStop();
        ServiceContainer.Settings.TabGroups.Enabled = false;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        GroupsChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }
}
