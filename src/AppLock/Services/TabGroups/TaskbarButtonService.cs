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
        // In the other modes the real app windows show their own buttons.
        if (hostHwnd != IntPtr.Zero && WindowReparentingService.IsWindowAlive(hostHwnd))
            SetTabVisible(tbl, hostHwnd, mode == TaskbarButtonMode.ShowCombined);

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
                bool wasHidden;
                lock (_lock) wasHidden = _hiddenTabs.Remove(hwnd);
                if (wasHidden) tbl.AddTab(hwnd);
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
