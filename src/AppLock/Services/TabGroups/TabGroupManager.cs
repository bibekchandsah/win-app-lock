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
    private Microsoft.UI.Dispatching.DispatcherQueue? _uiQueue;
    private readonly HashSet<long> _seenNewWindows = new();
    private long _lastActiveGroupHandle;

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
        _tracking.ForegroundChanged += OnTrackingForegroundChanged;
        _tracking.WindowShown += OnWindowShown;
    }

    private void CaptureUiQueue()
    {
        _uiQueue ??= Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _uiQueue ??= App.MainWindowInstance?.DispatcherQueue;
    }

    private void OnTrackingForegroundChanged(object? sender, IntPtr hwnd)
    {
        try
        {
            lock (_lock)
            {
                var g = _groups.FirstOrDefault(x => x.Handle == hwnd || x.Tabs.Any(t => t.Handle == hwnd.ToInt64()));
                if (g != null) _lastActiveGroupHandle = g.Handle.ToInt64();
            }
        }
        catch { }
    }

    private void OnWindowShown(object? sender, IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return;
            var settings = ServiceContainer.Settings.TabGroups;
            if (!settings.Enabled) return;

            bool ctrlHeld = (GetAsyncKeyState(VK_CONTROL_KEY) & 0x8000) != 0;
            bool hasAutoRules = false;
            foreach (var r in settings.CustomRules)
            {
                if (r.AlwaysGroupTogether && (r.AppIds.Count > 0 || settings.AllowBlankCatchAllRules))
                {
                    hasAutoRules = true;
                    break;
                }
            }
            if (!settings.AutoGroupIdenticalWindows &&
                !(settings.GroupNewWindowsOnModifierKey && ctrlHeld) &&
                !hasAutoRules)
                return;

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return;
            if (GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return;
            string cls = WindowReparentingService.GetWindowClassName(hwnd);
            if (string.IsNullOrEmpty(cls) || cls.StartsWith("AppLock_TabGroups_", StringComparison.OrdinalIgnoreCase)) return;
            if (WindowReparentingService.IsTransientPopupWindow(hwnd, cls)) return;

            long key = hwnd.ToInt64();
            lock (_lock)
            {
                if (!_seenNewWindows.Add(key)) return;
                if (_seenNewWindows.Count > 2000) _seenNewWindows.Clear();
            }

            IntPtr fgAtShow = GetForegroundWindow();
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(650);
                void Run() => HandleNewWindowShown(hwnd, ctrlHeld, fgAtShow);
                var dq = _uiQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread() ?? App.MainWindowInstance?.DispatcherQueue;
                if (dq != null) dq.TryEnqueue(Run);
                else Run();
            });
        }
        catch { }
    }

    private void HandleNewWindowShown(IntPtr hwnd, bool ctrlHeld, IntPtr fgAtShow)
    {
        try
        {
            var settings = ServiceContainer.Settings.TabGroups;
            if (!settings.Enabled || !WindowReparentingService.IsWindowAlive(hwnd)) return;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsWindowGrouped(hwnd)) return;

            var candidates = new WindowReparentingService().EnumerateCandidateWindows();
            CandidateWindowInfo? candidate = null;
            foreach (var c in candidates)
            {
                if (c.Handle == hwnd) { candidate = c; break; }
            }
            if (candidate == null) return;
            if (!TabGroupRulesEngine.CanGroupWindow(settings, candidate.ProcessName, candidate.ClassName, out _)) return;

            // Ctrl held when the window opened: join the active group.
            if (settings.GroupNewWindowsOnModifierKey && ctrlHeld)
            {
                GroupHostWindow? ctrlGroup = null;
                lock (_lock)
                {
                    if (fgAtShow != IntPtr.Zero && fgAtShow != hwnd)
                    {
                        ctrlGroup = _groups.FirstOrDefault(g => g.Handle == fgAtShow ||
                            g.Tabs.Any(t => t.Handle == fgAtShow.ToInt64()));
                    }
                    if (ctrlGroup == null && _lastActiveGroupHandle != 0)
                        ctrlGroup = _groups.FirstOrDefault(g => g.Handle.ToInt64() == _lastActiveGroupHandle);
                }
                if (ctrlGroup != null)
                {
                    var res = ctrlGroup.AddWindow(hwnd);
                    LogMessage?.Invoke(this, $"Ctrl group-new into {ctrlGroup.Id}: {res.Message}");
                    GroupsChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }

                // No group yet: pair the new window with the window that had focus at open time.
                if (fgAtShow != IntPtr.Zero && fgAtShow != hwnd && !IsWindowGrouped(fgAtShow))
                {
                    CandidateWindowInfo? focused = null;
                    foreach (var c in candidates)
                    {
                        if (c.Handle == fgAtShow) { focused = c; break; }
                    }
                    if (focused != null &&
                        TabGroupRulesEngine.CanGroupWindow(settings, focused.ProcessName, focused.ClassName, out _))
                    {
                        var (host, logs) = CreateGroup(new[] { focused, candidate });
                        LogMessage?.Invoke(this, host == null
                            ? $"Ctrl group-new failed: {string.Join(" | ", logs)}"
                            : $"Ctrl group-new created {host.Id}: {string.Join(" | ", logs)}");
                        return;
                    }
                }
            }

            // Match an existing group by identical window or custom rule.
            GroupHostWindow? matchGroup = null;
            string matchReason = string.Empty;
            lock (_lock)
            {
                foreach (var g in _groups)
                {
                    foreach (var tab in g.Tabs)
                    {
                        if (AutoGroupMatch(settings, candidate, tab.ProcessName, tab.ClassName, out matchReason))
                        {
                            matchGroup = g;
                            break;
                        }
                    }
                    if (matchGroup != null) break;
                }
            }
            if (matchGroup != null)
            {
                var res = matchGroup.AddWindow(hwnd);
                LogMessage?.Invoke(this, $"Auto-group ({matchReason}) into {matchGroup.Id}: {res.Message}");
                GroupsChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // No group yet: pair with an ungrouped matching window and create a group.
            CandidateWindowInfo? other = null;
            string otherReason = string.Empty;
            if (fgAtShow != IntPtr.Zero && fgAtShow != hwnd && !IsWindowGrouped(fgAtShow))
            {
                foreach (var c in candidates)
                {
                    if (c.Handle != fgAtShow || IsWindowGrouped(c.Handle)) continue;
                    if (!TabGroupRulesEngine.CanGroupWindow(settings, c.ProcessName, c.ClassName, out _)) continue;
                    if (AutoGroupMatch(settings, candidate, c.ProcessName, c.ClassName, out otherReason))
                    {
                        other = c;
                        break;
                    }
                }
            }
            if (other == null)
            {
                foreach (var c in candidates)
                {
                    if (c.Handle == hwnd || IsWindowGrouped(c.Handle)) continue;
                    if (!TabGroupRulesEngine.CanGroupWindow(settings, c.ProcessName, c.ClassName, out _)) continue;
                    if (AutoGroupMatch(settings, candidate, c.ProcessName, c.ClassName, out otherReason))
                    {
                        other = c;
                        break;
                    }
                }
            }
            if (other != null)
            {
                var (created, logs) = CreateGroup(new[] { other, candidate });
                LogMessage?.Invoke(this, created == null
                    ? $"Auto-group ({otherReason}) failed: {string.Join(" | ", logs)}"
                    : $"Auto-group ({otherReason}) created {created.Id}: {string.Join(" | ", logs)}");
            }
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke(this, $"Auto-group error: {ex.Message}");
        }
    }

    private static bool AutoGroupMatch(
        TabGroupsSettings settings,
        CandidateWindowInfo newWindow,
        string otherProcess,
        string otherClass,
        out string reason)
    {
        if (settings.AutoGroupIdenticalWindows &&
            string.Equals(newWindow.ProcessName, otherProcess, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(newWindow.ClassName, otherClass, StringComparison.OrdinalIgnoreCase))
        {
            reason = "same app + class";
            return true;
        }
        if (TabGroupRulesEngine.ShouldGroupTogether(settings, newWindow.ProcessName, otherProcess))
        {
            reason = "custom rule";
            return true;
        }
        reason = string.Empty;
        return false;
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
        host.TabsChanged += (_, _) => GroupsChanged?.Invoke(this, EventArgs.Empty);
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
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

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
        CaptureUiQueue();
        _tracking.Start();
        _dragDetection.Start();
        _hoverReveal.Start();
        StartHotkeys();
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int VK_TAB_KEY = 0x09;
    private const int VK_CONTROL_KEY = 0x11;
    private const int VK_MENU_KEY = 0x12;
    private const int VK_SHIFT_KEY = 0x10;
    private const int VK_LWIN_KEY = 0x5B;
    private const int VK_RWIN_KEY = 0x5C;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private LowLevelKeyboardProc? _keyboardProc;
    private IntPtr _keyboardHook;

    private void StartHotkeys()
    {
        if (_keyboardHook != IntPtr.Zero) return;
        try
        {
            _keyboardProc ??= OnKeyboardHook;
            _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandleW(null), 0);
        }
        catch { _keyboardHook = IntPtr.Zero; }
    }

    private void StopHotkeys()
    {
        if (_keyboardHook == IntPtr.Zero) return;
        try { UnhookWindowsHookEx(_keyboardHook); } catch { }
        _keyboardHook = IntPtr.Zero;
    }

    private IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && (wParam == new IntPtr(WM_KEYDOWN) || wParam == new IntPtr(WM_SYSKEYDOWN)))
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var settings = ServiceContainer.Settings.TabGroups;
                if (settings.Enabled)
                {
                    bool ctrl = (GetAsyncKeyState(VK_CONTROL_KEY) & 0x8000) != 0;
                    bool alt = (GetAsyncKeyState(VK_MENU_KEY) & 0x8000) != 0;
                    bool shift = (GetAsyncKeyState(VK_SHIFT_KEY) & 0x8000) != 0;
                    bool win = (GetAsyncKeyState(VK_LWIN_KEY) & 0x8000) != 0 ||
                               (GetAsyncKeyState(VK_RWIN_KEY) & 0x8000) != 0;

                    // Configurable switch/cycle tabs hotkey (default Ctrl+Tab).
                    // If the configured chord does not require Shift, holding Shift switches backward.
                    if (TabGroupsHotkeyService.TryParseHotkey(settings.CycleHotkey, out uint mods, out uint vk, out _)
                        && info.vkCode == vk)
                    {
                        bool shiftOptional = (mods & 0x0004) == 0;
                        if (ModifiersMatch(mods, ctrl, alt, shift, win))
                        {
                            if (CycleActiveGroupTab(1)) return new IntPtr(1);
                        }
                        else if (shiftOptional && shift && ModifiersMatch(mods | 0x0004, ctrl, alt, shift, win))
                        {
                            if (CycleActiveGroupTab(-1)) return new IntPtr(1);
                        }
                    }

                    // Configurable rename active tab hotkey (default Ctrl+Shift+F1).
                    if (TabGroupsHotkeyService.TryParseHotkey(settings.RenameTabHotkey, out uint rMods, out uint rVk, out _)
                        && info.vkCode == rVk && ModifiersMatch(rMods, ctrl, alt, shift, win))
                    {
                        if (RenameActiveGroupTab()) return new IntPtr(1);
                    }
                }
            }
        }
        catch { }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private static bool ModifiersMatch(uint mods, bool ctrl, bool alt, bool shift, bool win)
    {
        if (((mods & 0x0002) != 0) != ctrl) return false;
        if (((mods & 0x0001) != 0) != alt) return false;
        if (((mods & 0x0004) != 0) != shift) return false;
        if (((mods & 0x0008) != 0) != win) return false;
        return true;
    }

    private bool RenameActiveGroupTab()
    {
        IntPtr fg = GetForegroundWindow();
        GroupHostWindow? host;
        lock (_lock)
        {
            host = _groups.FirstOrDefault(g => g.Handle == fg ||
                g.Tabs.Any(t => t.IsOverlay && t.Handle == fg.ToInt64()));
        }
        if (host == null) return false;
        host.RequestRenameActiveTab();
        return true;
    }

    private bool CycleActiveGroupTab(int delta)
    {
        IntPtr fg = GetForegroundWindow();
        GroupHostWindow? host;
        lock (_lock)
        {
            host = _groups.FirstOrDefault(g => g.Handle == fg ||
                g.Tabs.Any(t => t.IsOverlay && t.Handle == fg.ToInt64()));
        }
        if (host == null) return false;
        host.CycleTab(delta);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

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

        CaptureUiQueue();
        _tracking.Start();
        _dragDetection.Start();
        _hoverReveal.Start();
        StartHotkeys();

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
        host.TabsChanged += (_, _) => GroupsChanged?.Invoke(this, EventArgs.Empty);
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

    public (GroupHostWindow? Host, List<string> Logs) CreateGroupFromHandles(
        IReadOnlyList<(IntPtr Handle, string? CustomTitle)> items,
        TabOrientation orientation)
    {
        var logs = new List<string>();
        var alive = items.Where(i => i.Handle != IntPtr.Zero && WindowReparentingService.IsWindowAlive(i.Handle)).ToList();
        if (alive.Count == 0)
        {
            logs.Add("No launched windows were available to group.");
            return (null, logs);
        }

        CaptureUiQueue();
        _tracking.Start();
        _dragDetection.Start();
        _hoverReveal.Start();
        StartHotkeys();

        int hostX = 140, hostY = 120, hostW = 1080, hostH = 700;
        if (GetWindowRect(alive[0].Handle, out var wr) && wr.Right > wr.Left && wr.Bottom > wr.Top)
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
        host.TabsChanged += (_, _) => GroupsChanged?.Invoke(this, EventArgs.Empty);
        host.GroupClosed += (_, _) =>
        {
            lock (_lock) _groups.Remove(host);
            GroupsChanged?.Invoke(this, EventArgs.Empty);
        };

        foreach (var item in alive)
        {
            var res = host.AddWindow(item.Handle);
            if (!string.IsNullOrWhiteSpace(item.CustomTitle))
                host.SetTabCustomTitle(item.Handle, item.CustomTitle);
            logs.Add($"{GetProcessName(item.Handle)}: {res.Message}");
        }

        if (host.TabCount == 0)
        {
            logs.Add("No windows could be reparented; closing empty group.");
            host.Dispose();
            return (null, logs);
        }

        host.SetOrientation(orientation);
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
        StopHotkeys();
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
