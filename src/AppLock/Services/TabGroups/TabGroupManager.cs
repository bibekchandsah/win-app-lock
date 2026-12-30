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
    private readonly DragGroupDetectionService _dragDetection;

    public event EventHandler? GroupsChanged;
    public event EventHandler<string>? LogMessage;

    public TabGroupManager()
    {
        _dragDetection = new DragGroupDetectionService(
            _tracking,
            () => ServiceContainer.Settings.TabGroups,
            IsGroupHostWindow);
        _dragDetection.DropGroupRequested += OnDropGroupRequested;
    }

    private bool IsGroupHostWindow(IntPtr hWnd)
    {
        lock (_lock) return _groups.Exists(g => g.Handle == hWnd);
    }

    private void OnDropGroupRequested(object? sender, (IntPtr SourceHwnd, IntPtr TargetHwnd) e)
    {
        string sourceProc = GetProcessName(e.SourceHwnd);
        string sourceClass = WindowReparentingService.GetWindowClassName(e.SourceHwnd);
        if (!TabGroupRulesEngine.CanGroupWindow(ServiceContainer.Settings.TabGroups, sourceProc, sourceClass, out string sourceReason))
        {
            LogMessage?.Invoke(this, $"Drag-to-group skipped: {sourceReason}");
            return;
        }

        GroupHostWindow? targetHost;
        lock (_lock) targetHost = _groups.FirstOrDefault(g => g.Handle == e.TargetHwnd);

        if (targetHost != null)
        {
            var res = targetHost.AddWindow(e.SourceHwnd);
            LogMessage?.Invoke(this, $"Drag-to-group into {targetHost.Id}: {res.Message}");
            GroupsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        string targetProc = GetProcessName(e.TargetHwnd);
        string targetClass = WindowReparentingService.GetWindowClassName(e.TargetHwnd);
        if (!TabGroupRulesEngine.CanGroupWindow(ServiceContainer.Settings.TabGroups, targetProc, targetClass, out string targetReason))
        {
            LogMessage?.Invoke(this, $"Drag-to-group skipped: {targetReason}");
            return;
        }

        // Neither is a group host yet — create a new group hosting both.
        var host = new GroupHostWindow(_tracking, ServiceContainer.Settings.TabGroups.DefaultPlacement);
        host.GroupClosed += (_, _) =>
        {
            lock (_lock) _groups.Remove(host);
            GroupsChanged?.Invoke(this, EventArgs.Empty);
        };

        var r1 = host.AddWindow(e.TargetHwnd);
        var r2 = host.AddWindow(e.SourceHwnd);
        if (host.TabCount == 0)
        {
            host.Dispose();
            LogMessage?.Invoke(this, $"Drag-to-group failed: {r1.Message} | {r2.Message}");
            return;
        }

        lock (_lock) _groups.Add(host);
        LogMessage?.Invoke(this, $"Drag-to-group created {host.Id}: {r1.Message} | {r2.Message}");
        GroupsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string GetProcessName(IntPtr hWnd)
    {
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return string.Empty;
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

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
                _dragDetection.Start();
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
        _dragDetection.Start();

        var host = new GroupHostWindow(_tracking, ServiceContainer.Settings.TabGroups.DefaultPlacement);
        host.GroupClosed += (_, _) =>
        {
            lock (_lock) _groups.Remove(host);
            GroupsChanged?.Invoke(this, EventArgs.Empty);
        };

        logs.Add($"Created group host 0x{host.Handle.ToInt64():X} ({host.Placement}).");

        foreach (var w in list)
        {
            if (!TabGroupRulesEngine.CanGroupWindow(ServiceContainer.Settings.TabGroups, w.ProcessName, w.ClassName, out string blockedReason))
            {
                logs.Add($"{w.ProcessName}: skipped ({blockedReason})");
                continue;
            }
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
        _dragDetection.Stop();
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

    public void RefreshAllAppearances()
    {
        List<GroupHostWindow> hosts;
        lock (_lock) hosts = _groups.ToList();
        foreach (var h in hosts)
            h.RefreshAppearance();
    }
}
