using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Manages grouped windows' taskbar buttons via ITaskbarList / ITaskbarList3:
/// ShowAll (default), ShowActiveOnly, or ShowCombined (only host window button shown).
/// </summary>
public sealed class TaskbarButtonService
{
    public static TaskbarButtonService Shared { get; } = new();

    private readonly object _lock = new();
    private readonly HashSet<IntPtr> _hiddenTabs = new();
    private ITaskbarList3? _taskbarList;
    private bool _initAttempted;

    private ITaskbarList3? GetTaskbarList()
    {
        if (_initAttempted) return _taskbarList;
        _initAttempted = true;
        try
        {
            var clsid = new Guid("56FDF344-FD6D-11D0-958A-006097C9A090");
            var type = Type.GetTypeFromCLSID(clsid);
            if (type != null)
            {
                var obj = Activator.CreateInstance(type) as ITaskbarList3;
                obj?.HrInit();
                _taskbarList = obj;
            }
        }
        catch
        {
            _taskbarList = null;
        }
        return _taskbarList;
    }

    public void ApplyGroupButtons(
        IntPtr hostHwnd,
        IReadOnlyList<ReparentedWindowSnapshot> tabs,
        int activeIndex,
        TaskbarButtonMode mode)
    {
        var tbl = GetTaskbarList();
        if (tbl == null) return;

        // Only the combined mode uses the group window's own taskbar button.
        // In the other modes the host is a tool window, so it never gets a
        // taskbar button or an Alt+Tab entry, even while it is active.
        bool combined = mode == TaskbarButtonMode.ShowCombined;
        if (hostHwnd != IntPtr.Zero && WindowReparentingService.IsWindowAlive(hostHwnd))
        {
            SetHostToolWindow(hostHwnd, !combined);
            SetTabVisible(tbl, hostHwnd, combined);
        }

        for (int i = 0; i < tabs.Count; i++)
        {
            var hwnd = new IntPtr(tabs[i].Handle);
            if (hwnd == IntPtr.Zero || !WindowReparentingService.IsWindowAlive(hwnd)) continue;

            bool shouldShow = mode switch
            {
                TaskbarButtonMode.ShowAll => true,
                TaskbarButtonMode.ShowActiveOnly => i == activeIndex,
                TaskbarButtonMode.ShowCombined => false,
                _ => true
            };

            SetTabVisible(tbl, hwnd, shouldShow);
        }
    }

    private static void SetHostToolWindow(IntPtr hostHwnd, bool toolWindow)
    {
        try
        {
            const int GWL_EXSTYLE = -20;
            const long WS_EX_TOOLWINDOW = 0x00000080L;
            const long WS_EX_APPWINDOW = 0x00040000L;
            long ex = GetWindowLongPtr(hostHwnd, GWL_EXSTYLE).ToInt64();
            bool isTool = (ex & WS_EX_TOOLWINDOW) != 0;
            if (isTool == toolWindow) return;

            if (toolWindow)
                ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            else
                ex &= ~WS_EX_TOOLWINDOW;

            bool visible = IsWindowVisible(hostHwnd);
            SetWindowLongPtr(hostHwnd, GWL_EXSTYLE, new IntPtr(ex));
            SetWindowPos(hostHwnd, IntPtr.Zero, 0, 0, 0, 0,
                0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020); // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
            // The taskbar only reads the style again after a hide/show cycle.
            if (visible)
            {
                ShowWindow(hostHwnd, 0 /* SW_HIDE */);
                ShowWindow(hostHwnd, 4 /* SW_SHOWNOACTIVATE */);
            }
        }
        catch { }
    }

    public void RestoreTab(IntPtr hwnd)
    {
        var tbl = GetTaskbarList();
        if (tbl == null || hwnd == IntPtr.Zero) return;
        SetTabVisible(tbl, hwnd, true);
    }

    public void RestoreAllHidden()
    {
        var tbl = GetTaskbarList();
        if (tbl == null) return;

        List<IntPtr> copy;
        lock (_lock)
        {
            copy = new List<IntPtr>(_hiddenTabs);
            _hiddenTabs.Clear();
        }

        foreach (var hwnd in copy)
        {
            try
            {
                if (WindowReparentingService.IsWindowAlive(hwnd))
                    tbl.AddTab(hwnd);
            }
            catch { }
        }
    }

    private void SetTabVisible(ITaskbarList3 tbl, IntPtr hwnd, bool visible)
    {
        try
        {
            if (visible)
            {
                lock (_lock) _hiddenTabs.Remove(hwnd);
                // Always call AddTab: a window can lose its button without us hiding it,
                // for example when it changes to a child window.
                tbl.AddTab(hwnd);
            }
            else
            {
                bool newlyHidden;
                lock (_lock) newlyHidden = _hiddenTabs.Add(hwnd);
                if (newlyHidden) tbl.DeleteTab(hwnd);
            }
        }
        catch { }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [ComImport]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        // ITaskbarList2
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        // ITaskbarList3 (minimal prefix needed for vtable layout)
        [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        [PreserveSig] int SetProgressState(IntPtr hwnd, int tbpFlags);
    }
}
