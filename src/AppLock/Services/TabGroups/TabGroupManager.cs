using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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
    private readonly TitleHoverRevealService _hoverReveal;

    public event EventHandler? GroupsChanged;
    public event EventHandler<string>? LogMessage;

    public TabGroupManager()
    {
        _dragDetection = new DragGroupDetectionService(
            _tracking,
            () => ServiceContainer.Settings.TabGroups,
            IsGroupHostWindow,
            GetHostInfo);
        _dragDetection.DropGroupRequested += OnDropGroupRequested;
        _hoverReveal = new TitleHoverRevealService(
            () => ServiceContainer.Settings.TabGroups,
            IsGroupHostWindow,
            IsWindowGrouped);
        _hoverReveal.AddWindowRequested += OnHoverAddWindowRequested;
    }

    public bool IsWindowGrouped(IntPtr hWnd)
    {
        long handle = hWnd.ToInt64();
        lock (_lock) return _groups.Any(g => g.Tabs.Any(t => t.Handle == handle));
    }

    private void OnHoverAddWindowRequested(object? sender, (IntPtr TargetHwnd, IntPtr StripHwnd) e)
    {
        try
        {
            var candidates = new WindowReparentingService().EnumerateCandidateWindows();
            CandidateWindowInfo? target = null;
            foreach (var c in candidates)
            {
                if (c.Handle == e.TargetHwnd)
                {
                    target = c;
                    break;
                }
            }
            if (target == null) return;

            var settings = ServiceContainer.Settings.TabGroups;
            var available = new List<CandidateWindowInfo>();
            foreach (var c in candidates)
            {
                if (c.Handle == e.TargetHwnd) continue;
                if (IsWindowGrouped(c.Handle)) continue;
                if (!TabGroupRulesEngine.CanGroupWindow(settings, c.ProcessName, c.ClassName, out _)) continue;
                available.Add(c);
            }

            GetCursorPos(out var pt);
            var chosen = AddWindowMenu.Show(e.StripHwnd, pt.X, pt.Y, available);
            if (chosen == null) return;
            if (!WindowReparentingService.IsWindowAlive(e.TargetHwnd)) return;
            if (IsWindowGrouped(e.TargetHwnd)) return;

            var (host, logs) = CreateGroup(new[] { target, chosen });
            LogMessage?.Invoke(this, host == null
                ? $"Hover add failed: {string.Join(" | ", logs)}"
                : $"Hover add created group {host.Id}: {string.Join(" | ", logs)}");
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke(this, $"Hover add error: {ex.Message}");
        }
    }

    private bool IsGroupHostWindow(IntPtr hWnd)
    {
        lock (_lock) return _groups.Exists(g => g.Handle == hWnd);
    }

    private (TabPlacement Placement, TabOrientation Orientation)? GetHostInfo(IntPtr hWnd)
    {
        lock (_lock)
        {
            var group = _groups.Find(g => g.Handle == hWnd);
            return group == null ? null : (group.Placement, group.Orientation);
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out RECT pvParam, uint fWinIni);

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
            bool wasEnabled = ServiceContainer.Settings.TabGroups.Enabled;
            if (wasEnabled != value)
            {
                ServiceContainer.Settings.TabGroups.Enabled = value;
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            }

            if (value)
            {
                // Always start the services, even when the saved setting is already on.
                EnsureStarted();
            }
            else if (wasEnabled)
            {
                RestoreAllAndStop();
            }

            if (wasEnabled != value)
                GroupsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Starts window tracking, drag detection and hover reveal when Tab Groups is on.
    /// Call at app startup so a saved "on" setting works without toggling it again.
    /// </summary>
    public void EnsureStarted()
    {
        if (!ServiceContainer.Settings.TabGroups.Enabled) return;
        _tracking.Start();
        _dragDetection.Start();
        _hoverReveal.Start();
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
        _hoverReveal.Start();

        // Open the group where the first window already sits, so the window stays in place
        // and only the tab strip is added above it.
        int hostX = 140, hostY = 120, hostW = 1080, hostH = 700;
        if (GetWindowRect(list[0].Handle, out var wr) && wr.Right > wr.Left && wr.Bottom > wr.Top)
        {
            hostW = Math.Max(520, wr.Right - wr.Left);
            hostH = Math.Max(360, wr.Bottom - wr.Top);
            hostX = wr.Left;
            hostY = wr.Top;
            if (SystemParametersInfoW(0x0030 /* SPI_GETWORKAREA */, 0, out var wa, 0) &&
                wa.Right > wa.Left && wa.Bottom > wa.Top)
            {
                hostW = Math.Min(hostW, wa.Right - wa.Left);
                hostH = Math.Min(hostH, wa.Bottom - wa.Top);
                hostX = Math.Clamp(hostX, wa.Left, Math.Max(wa.Left, wa.Right - hostW));
                hostY = Math.Clamp(hostY, wa.Top, Math.Max(wa.Top, wa.Bottom - hostH));
            }
        }

        var host = new GroupHostWindow(_tracking, ServiceContainer.Settings.TabGroups.DefaultPlacement, hostX, hostY, hostW, hostH);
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
        _hoverReveal.Stop();
        _dragDetection.Stop();
        _tracking.Stop();
        GroupsChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    /// <summary>
    /// Restores every grouped window but keeps Tab Groups enabled and its services running.
    /// </summary>
    public int RestoreAllGroupsOnly()
    {
        int restored = PanicRestoreService.Shared.RestoreAllWindows();
        lock (_lock) _groups.Clear();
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
