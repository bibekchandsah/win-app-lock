using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using AppLock.Models.TabGroups;
using AppLock.Views.TabGroups;
using Microsoft.UI.Dispatching;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Detects native title-bar drag-and-drop onto another window's title bar (or whole window)
/// without intercepting the OS drag. Enforces DragGroupMode, DragDelay threshold,
/// UseWholeWindowAsDropTarget, and SameAppOnlyUnlessShift.
/// </summary>
public sealed class DragGroupDetectionService : IDisposable
{
    private const int VK_LBUTTON = 0x01;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int TitleBarHeightFallback = 42;
    private const int PollIntervalMs = 50;

    private readonly object _lock = new();
    private readonly WindowTrackingService _tracking;
    private readonly Func<TabGroupsSettings> _getSettings;
    private readonly Func<IntPtr, bool> _isGroupHost;
    private readonly Func<IntPtr, (TabPlacement Placement, TabOrientation Orientation)?>? _getHostInfo;
    private Timer? _pollTimer;
    private DispatcherQueue? _dispatcher;
    private DragDropIndicator? _indicator;
    private bool _indicatorVisible;
    private bool _sourceAllowed = true;
    private IntPtr _draggedHwnd;
    private IntPtr _hoveredTargetHwnd;
    private DateTime _hoverStartUtc;
    private bool _running;
    private bool _disposed;

    public event EventHandler<(IntPtr SourceHwnd, IntPtr TargetHwnd)>? DropGroupRequested;

    public DragGroupDetectionService(
        WindowTrackingService tracking,
        Func<TabGroupsSettings> getSettings,
        Func<IntPtr, bool> isGroupHost,
        Func<IntPtr, (TabPlacement Placement, TabOrientation Orientation)?>? getHostInfo = null)
    {
        _tracking = tracking;
        _getSettings = getSettings;
        _isGroupHost = isGroupHost;
        _getHostInfo = getHostInfo;
    }

    public void Start()
    {
        if (_disposed || _running) return;
        _running = true;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _tracking.MoveSizeStarted += OnMoveSizeStarted;
        _tracking.MoveSizeEnded += OnMoveSizeEnded;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _tracking.MoveSizeStarted -= OnMoveSizeStarted;
        _tracking.MoveSizeEnded -= OnMoveSizeEnded;
        StopPolling();
        StopIndicator();
    }

    private void OnMoveSizeStarted(object? sender, IntPtr hwnd)
    {
        var settings = _getSettings();
        if (!settings.Enabled || settings.DragGroupMode == DragGroupMode.Off) return;
        if (hwnd == IntPtr.Zero || _isGroupHost(hwnd)) return;
        StopIndicator();

        // Ensure it is a top-level visible window (not a Tab Groups host/overlay).
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return;

        string sourceProc = GetProcessName(hwnd);
        string sourceClass = WindowReparentingService.GetWindowClassName(hwnd);
        if (sourceClass.StartsWith("AppLock_TabGroups_", StringComparison.OrdinalIgnoreCase)) return;
        _sourceAllowed = TabGroupRulesEngine.CanGroupWindow(settings, sourceProc, sourceClass, out _);
        if (!_sourceAllowed) return;

        lock (_lock)
        {
            _draggedHwnd = hwnd;
            _hoveredTargetHwnd = IntPtr.Zero;
            _hoverStartUtc = DateTime.MinValue;
            _pollTimer?.Dispose();
            _pollTimer = new Timer(PollCallback, null, PollIntervalMs, PollIntervalMs);
        }
    }

    private void OnMoveSizeEnded(object? sender, IntPtr hwnd)
    {
        IntPtr source;
        IntPtr target;
        DateTime hoverStart;

        lock (_lock)
        {
            if (_draggedHwnd == IntPtr.Zero || _draggedHwnd != hwnd)
            {
                StopPollingLocked();
                return;
            }
            source = _draggedHwnd;
            target = _hoveredTargetHwnd;
            hoverStart = _hoverStartUtc;
            StopPollingLocked();
        }
        StopIndicator();

        if (source == IntPtr.Zero || target == IntPtr.Zero || source == target) return;

        var settings = _getSettings();
        if (!settings.Enabled || settings.DragGroupMode == DragGroupMode.Off) return;

        // In Always mode, Ctrl, Shift, or Alt cancels grouping so the user can
        // drag a window without the grouping effect. This works for both the
        // title-bar target and the whole-window target.
        if (settings.DragCancelWithModifier &&
            settings.DragGroupMode == DragGroupMode.Always &&
            (IsShiftPressed() || IsCtrlPressed() || IsAltPressed()))
            return;

        if (settings.DragGroupMode == DragGroupMode.ModifierKey && !IsShiftPressed() && !IsCtrlPressed())
            return;

        if (settings.SameAppOnlyUnlessShift && !IsShiftPressed() && !AreSameProcess(source, target))
            return;

        double requiredMs = settings.DragDelayThreshold switch
        {
            DragDelay.Instant => 0,
            DragDelay.ThirdSecond => 333,
            DragDelay.OneSecond => 1000,
            _ => 333
        };

        if (requiredMs > 0 && (DateTime.UtcNow - hoverStart).TotalMilliseconds < requiredMs)
            return;

        DropGroupRequested?.Invoke(this, (source, target));
    }

    private void PollCallback(object? state)
    {
        IntPtr dragged;
        lock (_lock)
        {
            dragged = _draggedHwnd;
            if (dragged == IntPtr.Zero) return;
        }

        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            StopIndicator();
            return;
        }

        if (!GetCursorPos(out var pt)) return;

        var settings = _getSettings();
        IntPtr hit = FindDropTargetUnderCursor(pt, dragged, settings.UseWholeWindowAsDropTarget);

        lock (_lock)
        {
            if (hit != _hoveredTargetHwnd)
            {
                _hoveredTargetHwnd = hit;
                _hoverStartUtc = hit != IntPtr.Zero ? DateTime.UtcNow : DateTime.MinValue;
            }
        }

        UpdateIndicator(dragged, hit, settings);
    }

    private static double RequiredDelayMs(TabGroupsSettings settings) => settings.DragDelayThreshold switch
    {
        DragDelay.Instant => 0,
        DragDelay.ThirdSecond => 333,
        DragDelay.OneSecond => 1000,
        _ => 333
    };

    private static string GetProcessName(IntPtr hWnd)
    {
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return string.Empty;
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private void UpdateIndicator(IntPtr source, IntPtr target, TabGroupsSettings settings)
    {
        if (target == IntPtr.Zero || source == IntPtr.Zero || source == target || !_sourceAllowed)
        {
            StopIndicator();
            return;
        }

        if (settings.DragCancelWithModifier &&
            settings.DragGroupMode == DragGroupMode.Always &&
            (IsShiftPressed() || IsCtrlPressed() || IsAltPressed()))
        {
            StopIndicator();
            return;
        }

        if (settings.DragGroupMode == DragGroupMode.ModifierKey && !IsShiftPressed() && !IsCtrlPressed())
        {
            StopIndicator();
            return;
        }

        if (settings.SameAppOnlyUnlessShift && !IsShiftPressed() && !AreSameProcess(source, target))
        {
            StopIndicator();
            return;
        }

        double requiredMs = RequiredDelayMs(settings);
        bool ready;
        lock (_lock)
        {
            ready = _hoverStartUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _hoverStartUtc).TotalMilliseconds >= requiredMs;
        }
        if (!ready)
        {
            StopIndicator();
            return;
        }

        bool isHost = _isGroupHost(target);
        if (!isHost)
        {
            string targetProc = GetProcessName(target);
            string targetClass = WindowReparentingService.GetWindowClassName(target);
            if (!TabGroupRulesEngine.CanGroupWindow(settings, targetProc, targetClass, out _))
            {
                StopIndicator();
                return;
            }
        }

        if (!GetWindowRect(target, out var r)) { StopIndicator(); return; }
        int x = r.Left;
        int y = r.Top;
        int w = Math.Max(1, r.Right - r.Left);
        int h = Math.Max(1, r.Bottom - r.Top);

        // Always use the accent overlay and label while dragging. The small tab preview
        // looked clickable during a drag, so it is not used for drop hints.
        bool integrated = false;

        string title = integrated ? WindowReparentingService.GetWindowTitle(source) : string.Empty;
        if (integrated && string.IsNullOrWhiteSpace(title))
            title = GetProcessName(source);

        void Apply()
        {
            if (_draggedHwnd != source) return;
            _indicator ??= new DragDropIndicator();
            if (integrated)
                _indicator.ShowIntegratedPreview(x, y, w, h, source, title, isHost);
            else
                _indicator.ShowInsertOverlay(x, y, w, h);
            _indicatorVisible = true;
        }

        var dq = _dispatcher;
        if (dq != null) dq.TryEnqueue(Apply);
        else Apply();
    }

    private void StopIndicator()
    {
        if (!_indicatorVisible && _indicator == null) return;
        void Apply()
        {
            _indicator?.Hide();
            _indicatorVisible = false;
        }
        var dq = _dispatcher;
        if (dq != null) dq.TryEnqueue(Apply);
        else Apply();
    }

    private IntPtr FindDropTargetUnderCursor(POINT pt, IntPtr draggedHwnd, bool wholeWindow)
    {
        var settings = _getSettings();
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (hWnd == draggedHwnd || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return true;

            bool isHost = _isGroupHost(hWnd);
            // Ignore our own non-host windows (like the AppLock settings UI).
            if (pid == Environment.ProcessId && !isHost) return true;

            if (!isHost)
            {
                // Skip DWM-cloaked background/UWP/other-desktop windows.
                if (DwmGetWindowAttribute(hWnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                // Skip tool windows (floating helper/overlay windows) and owned popup windows of the dragged window.
                long exStyle = GetWindowLongPtrW(hWnd, -20 /* GWL_EXSTYLE */).ToInt64();
                if ((exStyle & 0x00000080L /* WS_EX_TOOLWINDOW */) != 0) return true;
                if (GetWindow(hWnd, 4 /* GW_OWNER */) == draggedHwnd) return true;

                // Skip untitled invisible helper windows.
                if (GetWindowTextLengthW(hWnd) == 0) return true;
            }

            string className = WindowReparentingService.GetWindowClassName(hWnd);
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
                "Windows.UI.Core.CoreWindow" or "ApplicationFrameWindow")
                return true;

            if (!isHost)
            {
                string procName = GetProcessName(hWnd);
                if (!TabGroupRulesEngine.CanGroupWindow(settings, procName, className, out string _))
                    return true;
            }

            if (!GetWindowRect(hWnd, out var rect)) return true;
            if (rect.Right - rect.Left < 120 || rect.Bottom - rect.Top < 80) return true;
            if (pt.X < rect.Left || pt.X > rect.Right || pt.Y < rect.Top || pt.Y > rect.Bottom)
                return true;

            // Unless the whole-window option is on, only the title bar (or the
            // merged caption row of a group host) accepts a drop.
            if (!wholeWindow)
            {
                int titleBottom = rect.Top + TitleBarHeightFallback;
                if (pt.Y > titleBottom) return true;
            }

            found = hWnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    private bool AreSameProcess(IntPtr a, IntPtr b)
    {
        if (_isGroupHost(b)) return false;
        GetWindowThreadProcessId(a, out uint pidA);
        GetWindowThreadProcessId(b, out uint pidB);
        if (pidA == 0 || pidB == 0) return false;
        if (pidA == pidB) return true;

        try
        {
            using var pA = Process.GetProcessById((int)pidA);
            using var pB = Process.GetProcessById((int)pidB);
            return string.Equals(pA.ProcessName, pB.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsShiftPressed() => (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
    public static bool IsCtrlPressed() => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    public static bool IsAltPressed() => (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

    private void StopPolling()
    {
        lock (_lock) StopPollingLocked();
    }

    private void StopPollingLocked()
    {
        _pollTimer?.Dispose();
        _pollTimer = null;
        _draggedHwnd = IntPtr.Zero;
        _hoveredTargetHwnd = IntPtr.Zero;
        _hoverStartUtc = DateTime.MinValue;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
