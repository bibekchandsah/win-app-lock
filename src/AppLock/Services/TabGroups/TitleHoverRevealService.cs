using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using AppLock.Models.TabGroups;
using AppLock.Views.TabGroups;
using Microsoft.UI.Dispatching;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Shows a small tab strip above an ungrouped window when the mouse rests on its
/// title bar for about 1-2 seconds. The "+" button on the strip lets the user
/// pick another window and start a Tab Group with the hovered window.
/// </summary>
public sealed class TitleHoverRevealService : IDisposable
{
    private const int DwellMs = 1200;
    private const int PollMs = 50;
    private const int HideDelayMs = 600;
    private const int StripKeepPadding = 56;
    private const int VK_LBUTTON = 0x01;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const uint GA_ROOT = 2;

    private readonly Func<TabGroupsSettings> _getSettings;
    private readonly Func<IntPtr, bool> _isGroupHost;
    private readonly Func<IntPtr, bool> _isGrouped;

    private readonly object _lock = new();
    private DispatcherQueue? _dispatcher;
    private Timer? _timer;
    private HoverTabStripWindow? _strip;
    private IntPtr _hoverHwnd;
    private DateTime _hoverStartUtc;
    private DateTime _lastNearUtc = DateTime.MinValue;
    private IntPtr _suppressedHwnd;
    private IntPtr _stripTarget;
    private bool _stripVisible;
    private bool _menuOpen;
    private bool _running;
    private bool _disposed;

    public event EventHandler<(IntPtr TargetHwnd, IntPtr StripHwnd)>? AddWindowRequested;

    public TitleHoverRevealService(
        Func<TabGroupsSettings> getSettings,
        Func<IntPtr, bool> isGroupHost,
        Func<IntPtr, bool> isGrouped)
    {
        _getSettings = getSettings;
        _isGroupHost = isGroupHost;
        _isGrouped = isGrouped;
    }

    public bool IsRunning => _running;

    public void Start()
    {
        if (_disposed || _running) return;
        var dq = DispatcherQueue.GetForCurrentThread();
        if (dq == null) return; // Needs the UI thread so the popup strip can paint and receive clicks.

        _dispatcher = dq;
        _running = true;
        lock (_lock)
        {
            _hoverHwnd = IntPtr.Zero;
            _hoverStartUtc = DateTime.MinValue;
            _suppressedHwnd = IntPtr.Zero;
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
        }
        _timer = new Timer(_ => Poll(), null, PollMs, PollMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _timer?.Dispose();
        _timer = null;
        lock (_lock)
        {
            _hoverHwnd = IntPtr.Zero;
            _suppressedHwnd = IntPtr.Zero;
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
        }
        var dq = _dispatcher;
        _dispatcher = null;
        if (dq != null)
            dq.TryEnqueue(DisposeStripOnUi);
        else
            DisposeStripOnUi();
    }

    private void DisposeStripOnUi()
    {
        _strip?.Dispose();
        _strip = null;
    }

    private void Poll()
    {
        if (!_running || _disposed) return;
        // Keep the strip on screen while the user picks a window from the "+" list.
        if (_menuOpen) return;
        var settings = _getSettings();
        if (!settings.Enabled || !settings.ShowHoverBar)
        {
            bool visibleNow;
            lock (_lock)
            {
                visibleNow = _stripVisible;
                _stripVisible = false;
                _stripTarget = IntPtr.Zero;
                _hoverHwnd = IntPtr.Zero;
                _hoverStartUtc = DateTime.MinValue;
            }
            if (visibleNow && !_menuOpen)
            {
                var hideQueue = _dispatcher;
                if (hideQueue != null) hideQueue.TryEnqueue(() => _strip?.Hide());
            }
            return;
        }

        bool buttonDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
        if (!GetCursorPos(out var pt)) return;

        IntPtr under = WindowFromPoint(pt);
        IntPtr root = under != IntPtr.Zero ? GetAncestor(under, GA_ROOT) : IntPtr.Zero;
        bool overStrip = root != IntPtr.Zero &&
            WindowReparentingService.GetWindowClassName(root) == HoverTabStripWindow.WindowClassName;

        bool visible;
        IntPtr stripTarget;
        IntPtr suppressed;
        lock (_lock)
        {
            visible = _stripVisible;
            stripTarget = _stripTarget;
            suppressed = _suppressedHwnd;
        }

        if (visible)
        {
            if (!WindowReparentingService.IsWindowAlive(stripTarget) ||
                !IsWindowVisible(stripTarget) || IsIconic(stripTarget))
            {
                HideStripNow();
                return;
            }

            // Follow the target window every tick. This keeps the strip attached
            // while the window is moved, and also while the cursor is on the strip.
            var dq = _dispatcher;
            if (dq != null) dq.TryEnqueue(() => _strip?.SyncPosition());

            bool keep = overStrip || buttonDown ||
                (root == stripTarget && SafeInTitleBar(stripTarget, pt)) ||
                IsNearStrip(pt);
            if (keep)
            {
                lock (_lock) _lastNearUtc = DateTime.UtcNow;
                return;
            }

            // Small grace time so the cursor can travel from the title bar to the strip.
            if ((DateTime.UtcNow - _lastNearUtc).TotalMilliseconds < HideDelayMs)
                return;

            HideStripNow();
        }

        if (buttonDown)
        {
            ResetHover();
            return;
        }

        if (suppressed != IntPtr.Zero && (root != suppressed || !SafeInTitleBar(suppressed, pt)))
        {
            lock (_lock)
            {
                if (_suppressedHwnd == suppressed) _suppressedHwnd = IntPtr.Zero;
            }
            suppressed = IntPtr.Zero;
        }

        if (overStrip) return;

        if (root == IntPtr.Zero || root == suppressed || !IsEligible(root, pt))
        {
            ResetHover();
            return;
        }

        lock (_lock)
        {
            if (_hoverHwnd != root)
            {
                _hoverHwnd = root;
                _hoverStartUtc = DateTime.UtcNow;
                return;
            }

            if ((DateTime.UtcNow - _hoverStartUtc).TotalMilliseconds < DwellMs)
                return;

            _hoverHwnd = IntPtr.Zero;
            _stripVisible = true;
            _stripTarget = root;
            _lastNearUtc = DateTime.UtcNow;
        }

        var queue = _dispatcher;
        if (queue == null || !queue.TryEnqueue(() => ShowStripOnUi(root, pt.X)))
        {
            lock (_lock)
            {
                _stripVisible = false;
                _stripTarget = IntPtr.Zero;
            }
        }
    }

    private void HideStripNow()
    {
        lock (_lock)
        {
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
            _hoverHwnd = IntPtr.Zero;
        }
        var hideQueue = _dispatcher;
        if (hideQueue != null) hideQueue.TryEnqueue(() => _strip?.Hide());
        else _strip?.Hide();
    }

    private bool IsNearStrip(POINT pt)
    {
        var strip = _strip;
        if (strip == null || !strip.TryGetScreenRect(out int left, out int top, out int right, out int bottom))
            return false;
        return pt.X >= left - StripKeepPadding && pt.X <= right + StripKeepPadding &&
            pt.Y >= top - StripKeepPadding && pt.Y <= bottom + StripKeepPadding;
    }

    private void ResetHover()
    {
        lock (_lock)
        {
            _hoverHwnd = IntPtr.Zero;
            _hoverStartUtc = DateTime.MinValue;
        }
    }

    private void ShowStripOnUi(IntPtr target, int cursorX)
    {
        if (!_running) { ResetStripState(); return; }
        if (!WindowReparentingService.IsWindowAlive(target) || !IsWindowVisible(target) || IsIconic(target) ||
            _isGroupHost(target) || _isGrouped(target))
        {
            ResetStripState();
            return;
        }

        _strip ??= new HoverTabStripWindow(OnStripAddClicked, OnStripCloseClicked);
        _strip.ShowFor(target, cursorX);
    }

    private void ResetStripState()
    {
        lock (_lock)
        {
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
        }
        _strip?.Hide();
    }

    private void OnStripAddClicked(IntPtr target, IntPtr stripHwnd)
    {
        lock (_lock)
        {
            // Keep the hovered title strip visible until the "+" list closes.
            _menuOpen = true;
            _stripVisible = true;
            _stripTarget = target;
            _hoverHwnd = IntPtr.Zero;
        }

        void RunMenu()
        {
            try
            {
                if (_running) AddWindowRequested?.Invoke(this, (target, stripHwnd));
            }
            finally
            {
                FinishAddMenu(target);
            }
        }

        var queue = _dispatcher;
        if (!_running)
        {
            FinishAddMenu(target);
            return;
        }
        if (queue != null)
            queue.TryEnqueue(RunMenu);
        else
            RunMenu();
    }

    private void FinishAddMenu(IntPtr target)
    {
        lock (_lock)
        {
            _menuOpen = false;
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
            _suppressedHwnd = target;
            _hoverHwnd = IntPtr.Zero;
        }
        var queue = _dispatcher;
        if (queue != null)
            queue.TryEnqueue(() =>
            {
                if (!_menuOpen) _strip?.Hide();
            });
        else
            _strip?.Hide();
    }

    private void OnStripCloseClicked(IntPtr target)
    {
        lock (_lock)
        {
            _stripVisible = false;
            _stripTarget = IntPtr.Zero;
            _suppressedHwnd = target;
            _hoverHwnd = IntPtr.Zero;
        }
        _strip?.Hide();
    }

    private bool IsEligible(IntPtr hwnd, POINT pt)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        if (_isGroupHost(hwnd) || _isGrouped(hwnd)) return false;
        if (!InTitleBar(hwnd, pt)) return false;
        if (GetWindowTextLengthW(hwnd) <= 0) return false;

        string cls = WindowReparentingService.GetWindowClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or HoverTabStripWindow.WindowClassName)
            return false;
        if (cls.StartsWith("AppLock_TabGroups_", StringComparison.OrdinalIgnoreCase))
            return false;
        if (WindowReparentingService.IsTransientPopupWindow(hwnd, cls))
            return false;

        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        if ((exStyle & WS_EX_TOOLWINDOW) != 0) return false;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        if (pid == (uint)Environment.ProcessId &&
            string.Equals(WindowReparentingService.GetWindowTitle(hwnd), "Window Island", StringComparison.OrdinalIgnoreCase))
            return false;

        string procName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch { }
        if (string.IsNullOrEmpty(procName)) return false;

        if (!TabGroupRulesEngine.CanGroupWindow(_getSettings(), procName, cls, out _))
            return false;

        return true;
    }

    private static bool SafeInTitleBar(IntPtr hwnd, POINT pt)
    {
        if (!WindowReparentingService.IsWindowAlive(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
            return false;
        return InTitleBar(hwnd, pt);
    }

    private static bool InTitleBar(IntPtr hwnd, POINT pt)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        int dpi = GetDpiSafe(hwnd);
        int top = r.Top + Scale(3, dpi);
        int bottom = r.Top + Scale(40, dpi);
        int left = r.Left + Scale(6, dpi);
        int right = r.Right - Scale(140, dpi); // Skip min / max / close caption buttons.
        if (right < left + Scale(30, dpi))
            right = r.Right - Scale(16, dpi);
        return pt.X >= left && pt.X <= right && pt.Y >= top && pt.Y <= bottom;
    }

    private static int GetDpiSafe(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? (int)dpi : 96;
        }
        catch
        {
            return 96;
        }
    }

    private static int Scale(int value, int dpi) => (value * dpi + 48) / 96;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
}
