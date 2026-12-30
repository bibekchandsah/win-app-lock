using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models.TabGroups;
using AppLock.Services;
using AppLock.Services.TabGroups;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Foundation Tab Group host window (Milestone 2): horizontal "Place tabs above" strip
/// with live title updates and automatic tab removal when a child window closes externally.
/// </summary>
public sealed class GroupHostWindow : IDisposable
{
    private const string HostClassName = "AppLock_TabGroups_Host_v1";
    private const int DefaultTabStripHeight = 36;
    private const int TallerTabStripHeight = 46;
    private const int TabPaddingX = 12;
    private const int CloseGlyphWidth = 22;
    private const int CollapsedRailWidth = 44;
    private const int MinSidebarWidth = 160;
    private const int MaxSidebarWidth = 420;
    private const int SidebarHeaderHeight = 36;
    private const int VerticalRowHeight = 36;
    private const int ResizeGripWidth = 6;

    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_SIZE = 0x0005;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const int SW_SHOW = 5;
    private const int TRANSPARENT = 1;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, GroupHostWindow> _instances = new();

    private readonly WindowReparentingService _reparenting = new();
    private readonly WindowTrackingService _tracking;
    private readonly List<ReparentedWindowSnapshot> _tabs = new();
    private readonly List<(RECT Bounds, RECT CloseBounds)> _tabRects = new();
    private RECT _orientToggleRect;
    private RECT _collapseToggleRect;
    private readonly Action _panicCloseCallback;
    private int _activeIndex;
    private bool _disposed;
    private bool _isActiveWindow = true;
    private bool _hoverRevealed;
    private bool _sidebarCollapsed;
    private bool _resizingSidebar;
    private int _resizeStartX;
    private int _resizeStartWidth;
    private int _sidebarWidth;

    public TabOrientation Orientation { get; private set; }

    public void ToggleOrientation()
    {
        SetOrientation(Orientation == TabOrientation.Horizontal ? TabOrientation.Vertical : TabOrientation.Horizontal);
    }

    public void SetOrientation(TabOrientation orientation)
    {
        if (Orientation == orientation) return;
        Orientation = orientation;
        _resizingSidebar = false;
        _hoverRevealed = false;
        LayoutTabs();
        InvalidateRect(Handle, IntPtr.Zero, false);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private int GetEffectiveSidebarWidth()
    {
        var s = ServiceContainer.Settings.TabGroups;
        if (!s.VerticalPinned && !_hoverRevealed)
            return 8; // thin edge hover zone for auto-hide
        if (_sidebarCollapsed)
            return CollapsedRailWidth;
        return Math.Clamp(_sidebarWidth, MinSidebarWidth, MaxSidebarWidth);
    }

    private void GetContentBounds(int clientW, int clientH, out int left, out int top, out int width, out int height)
    {
        if (Orientation == TabOrientation.Vertical)
        {
            int sw = GetEffectiveSidebarWidth();
            bool dockRight = ServiceContainer.Settings.TabGroups.VerticalDockSide == DockSide.Right;
            left = dockRight ? 0 : sw;
            top = 0;
            width = Math.Max(100, clientW - sw);
            height = Math.Max(80, clientH);
            return;
        }

        int stripHeight = TabStripHeight;
        left = 0;
        top = stripHeight;
        width = Math.Max(100, clientW);
        height = Math.Max(80, clientH - stripHeight);
    }

    private RECT GetSidebarRect(int clientW, int clientH)
    {
        int sw = GetEffectiveSidebarWidth();
        bool dockRight = ServiceContainer.Settings.TabGroups.VerticalDockSide == DockSide.Right;
        return dockRight
            ? new RECT { Left = Math.Max(0, clientW - sw), Top = 0, Right = clientW, Bottom = clientH }
            : new RECT { Left = 0, Top = 0, Right = sw, Bottom = clientH };
    }

    private bool IsOnSidebarResizeEdge(int x, int clientW)
    {
        if (Orientation != TabOrientation.Vertical || _sidebarCollapsed) return false;
        var s = ServiceContainer.Settings.TabGroups;
        if (!s.VerticalPinned && !_hoverRevealed) return false;
        int sw = GetEffectiveSidebarWidth();
        bool dockRight = s.VerticalDockSide == DockSide.Right;
        int edgeX = dockRight ? clientW - sw : sw;
        return Math.Abs(x - edgeX) <= ResizeGripWidth;
    }

    private static bool PointInRect(int x, int y, RECT r) =>
        x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

    private int TabStripHeight => GetEffectiveTabStripHeight();

    private int GetEffectiveTabStripHeight()
    {
        var s = ServiceContainer.Settings.TabGroups;
        bool visible = s.Visibility switch
        {
            TabVisibility.AlwaysVisible => true,
            TabVisibility.ShowOnActive => _isActiveWindow,
            TabVisibility.HideWhenMaximized => !IsHostMaximized(),
            TabVisibility.AlwaysHide => _hoverRevealed,
            _ => true
        };
        if (!visible) return 0;
        return s.TallerTabs ? TallerTabStripHeight : DefaultTabStripHeight;
    }

    private bool IsHostMaximized() => Handle != IntPtr.Zero && IsZoomed(Handle);

    public void RefreshAppearance()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        LayoutTabs();
        TaskbarButtonService.Shared.ApplyGroupButtons(_tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    public void CycleTab(int delta = 1)
    {
        if (_tabs.Count <= 1) return;
        int next = (_activeIndex + delta + _tabs.Count) % _tabs.Count;
        SwitchToTab(next);
    }

    private static uint ParseColorRefBgr(string? hex, uint fallbackBgr = 0x00D47800u)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallbackBgr;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6) return fallbackBgr;
        try
        {
            byte r = Convert.ToByte(clean[..2], 16);
            byte g = Convert.ToByte(clean.Substring(2, 2), 16);
            byte b = Convert.ToByte(clean.Substring(4, 2), 16);
            return (uint)((b << 16) | (g << 8) | r);
        }
        catch
        {
            return fallbackBgr;
        }
    }

    private uint GetActiveAccentColorBgr()
    {
        var colors = ServiceContainer.Settings.TabGroups.AccentColors;
        if (colors.Count > 0)
            return ParseColorRefBgr(colors[0].Hex);
        return 0x00D47800u; // Windows Blue #0078D4
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public IntPtr Handle { get; private set; }
    public TabPlacement Placement { get; }
    public int TabCount => _tabs.Count;
    public IReadOnlyList<ReparentedWindowSnapshot> Tabs => _tabs;

    public event EventHandler? GroupClosed;
    public event EventHandler? TabsChanged;

    public GroupHostWindow(
        WindowTrackingService tracking,
        TabPlacement placement = TabPlacement.Above,
        int x = 140,
        int y = 120,
        int width = 1080,
        int height = 700)
    {
        _tracking = tracking;
        Placement = placement;
        Orientation = ServiceContainer.Settings.TabGroups.DefaultOrientation;
        _sidebarWidth = Math.Clamp(ServiceContainer.Settings.TabGroups.VerticalSidebarWidth, MinSidebarWidth, MaxSidebarWidth);
        EnsureClassRegistered();

        Handle = CreateWindowExW(
            0,
            HostClassName,
            "AppLock Tab Group (Beta)",
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
            x, y, width, height,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastWin32Error()}");

        _instances[Handle] = this;
        _panicCloseCallback = DisposeWithoutRestoringAgain;
        PanicRestoreService.Shared.RegisterHostCloseCallback(_panicCloseCallback);

        _tracking.WindowTitleChanged += OnTrackedTitleChanged;
        _tracking.WindowDestroyed += OnTrackedWindowDestroyed;
        _tracking.ForegroundChanged += OnForegroundChanged;

        ShowWindow(Handle, SW_SHOW);
        UpdateWindow(Handle);
    }

    private void OnForegroundChanged(object? sender, IntPtr hwnd)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        bool nowActive = hwnd == Handle || _tabs.Exists(t => new IntPtr(t.Handle) == hwnd);
        if (nowActive == _isActiveWindow) return;
        _isActiveWindow = nowActive;
        if (ServiceContainer.Settings.TabGroups.Visibility == TabVisibility.ShowOnActive)
        {
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    public ReparentOperationResult AddWindow(IntPtr childHwnd)
    {
        if (_disposed || Handle == IntPtr.Zero)
            return new ReparentOperationResult { Succeeded = false, Message = "Group host is already closed." };

        // Prevent duplicate tab for same HWND
        if (_tabs.Exists(t => t.Handle == childHwnd.ToInt64()))
            return new ReparentOperationResult { Succeeded = false, Message = "Window is already in this group." };

        TabPlacement effectivePlacement = Placement;
        string fallbackNote = string.Empty;
        if (effectivePlacement == TabPlacement.Integrated &&
            !WindowReparentingService.CanSafelyIntegrate(childHwnd, out string reason))
        {
            effectivePlacement = TabPlacement.Above;
            fallbackNote = $" ({reason})";
        }

        int stripHeight = TabStripHeight;
        GetClientRect(Handle, out var rect);
        int contentWidth = Math.Max(200, rect.Right - rect.Left);
        int contentHeight = Math.Max(150, rect.Bottom - rect.Top - stripHeight);

        var result = _reparenting.ReparentIntoHost(
            childHwnd,
            Handle,
            effectivePlacement,
            0,
            stripHeight,
            contentWidth,
            contentHeight);

        if (!string.IsNullOrEmpty(fallbackNote))
        {
            result = new ReparentOperationResult
            {
                Succeeded = result.Succeeded,
                LastWin32Error = result.LastWin32Error,
                Snapshot = result.Snapshot,
                Message = result.Message + fallbackNote
            };
        }

        if (result.Succeeded && result.Snapshot != null)
        {
            _tabs.Add(result.Snapshot);
            _tracking.Track(childHwnd);
            PanicRestoreService.Shared.Track(result.Snapshot);
            _activeIndex = _tabs.Count - 1;
            LayoutTabs();
            TaskbarButtonService.Shared.ApplyGroupButtons(_tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
            UpdateHostTitle();
            InvalidateRect(Handle, IntPtr.Zero, false);
            TabsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public void SwitchToTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        _activeIndex = index;
        LayoutTabs();
        TaskbarButtonService.Shared.ApplyGroupButtons(_tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
        UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    public void DetachTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        var snap = _tabs[index];
        _tabs.RemoveAt(index);
        _tracking.Untrack(new IntPtr(snap.Handle));
        PanicRestoreService.Shared.Untrack(snap.Handle);
        TaskbarButtonService.Shared.RestoreTab(new IntPtr(snap.Handle));
        _reparenting.RestoreWindow(snap);

        if (_tabs.Count == 0)
        {
            Dispose();
            return;
        }

        _activeIndex = Math.Clamp(_activeIndex, 0, _tabs.Count - 1);
        LayoutTabs();
        UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackedTitleChanged(object? sender, (IntPtr Handle, string NewTitle) e)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        int idx = _tabs.FindIndex(t => t.Handle == e.Handle.ToInt64());
        if (idx < 0) return;

        _tabs[idx].WindowTitle = e.NewTitle;
        if (idx == _activeIndex) UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void OnTrackedWindowDestroyed(object? sender, IntPtr hWnd)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        int idx = _tabs.FindIndex(t => t.Handle == hWnd.ToInt64());
        if (idx < 0) return;

        var snap = _tabs[idx];
        _tabs.RemoveAt(idx);
        PanicRestoreService.Shared.Untrack(snap.Handle);

        if (_tabs.Count == 0)
        {
            Dispose();
            return;
        }

        _activeIndex = Math.Clamp(_activeIndex, 0, _tabs.Count - 1);
        LayoutTabs();
        UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateHostTitle()
    {
        if (Handle == IntPtr.Zero) return;
        string title = _tabs.Count > 0 && _activeIndex < _tabs.Count
            ? $"{_tabs[_activeIndex].WindowTitle} — Tab Group ({_tabs.Count}) [Beta]"
            : "AppLock Tab Group (Beta)";
        SetWindowTextW(Handle, title);
    }

    private void LayoutTabs()
    {
        if (Handle == IntPtr.Zero) return;
        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);
        int clientH = Math.Max(80, rect.Bottom - rect.Top);
        GetContentBounds(clientW, clientH, out int left, out int top, out int width, out int height);

        for (int i = 0; i < _tabs.Count; i++)
        {
            bool visible = i == _activeIndex;
            WindowReparentingService.PositionChildInHost(new IntPtr(_tabs[i].Handle), left, top, width, height, visible);
        }
    }

    private void RestoreAllHostedTabs()
    {
        foreach (var snap in _tabs)
        {
            _tracking.Untrack(new IntPtr(snap.Handle));
            PanicRestoreService.Shared.Untrack(snap.Handle);
            TaskbarButtonService.Shared.RestoreTab(new IntPtr(snap.Handle));
            _reparenting.RestoreWindow(snap);
        }
        _tabs.Clear();
    }

    private void DisposeWithoutRestoringAgain()
    {
        if (_disposed) return;
        _disposed = true;
        _tracking.WindowTitleChanged -= OnTrackedTitleChanged;
        _tracking.WindowDestroyed -= OnTrackedWindowDestroyed;
        _tracking.ForegroundChanged -= OnForegroundChanged;
        foreach (var snap in _tabs)
            _tracking.Untrack(new IntPtr(snap.Handle));
        _tabs.Clear();

        if (Handle != IntPtr.Zero)
        {
            IntPtr h = Handle;
            Handle = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        GroupClosed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracking.WindowTitleChanged -= OnTrackedTitleChanged;
        _tracking.WindowDestroyed -= OnTrackedWindowDestroyed;
        _tracking.ForegroundChanged -= OnForegroundChanged;
        PanicRestoreService.Shared.UnregisterHostCloseCallback(_panicCloseCallback);
        RestoreAllHostedTabs();

        if (Handle != IntPtr.Zero)
        {
            IntPtr h = Handle;
            Handle = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        GroupClosed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPaint()
    {
        IntPtr hdc = BeginPaint(Handle, out var ps);
        try
        {
            GetClientRect(Handle, out var rect);
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            _tabRects.Clear();
            _orientToggleRect = default;
            _collapseToggleRect = default;

            var settings = ServiceContainer.Settings.TabGroups;
            uint bgColor = settings.BackgroundBar ? 0x00242424u : 0x001B1B1Bu;
            uint accentColor = GetActiveAccentColorBgr();
            SetBkMode(hdc, TRANSPARENT);

            if (Orientation == TabOrientation.Vertical)
            {
                PaintVerticalSidebar(hdc, width, height, bgColor, accentColor, settings);
                return;
            }

            int stripHeight = TabStripHeight;
            if (stripHeight <= 0) return;

            var stripRect = new RECT { Left = 0, Top = 0, Right = width, Bottom = stripHeight };
            IntPtr bgBrush = CreateSolidBrush(bgColor);
            FillRect(hdc, ref stripRect, bgBrush);
            DeleteObject(bgBrush);

            // Per-group orientation toggle button on the right side of the horizontal strip
            int toggleWidth = 30;
            _orientToggleRect = new RECT
            {
                Left = Math.Max(6, width - toggleWidth - 6),
                Top = 4,
                Right = Math.Max(36, width - 6),
                Bottom = stripHeight - 4
            };
            IntPtr tBrush = CreateSolidBrush(0x00333333u);
            FillRect(hdc, ref _orientToggleRect, tBrush);
            DeleteObject(tBrush);
            SetTextColor(hdc, 0x00EAEAEAu);
            DrawTextW(hdc, "⫿", 1, ref _orientToggleRect, 0x00000025);

            int maxTabAreaRight = _orientToggleRect.Left - 8;
            int x = 6;
            for (int i = 0; i < _tabs.Count; i++)
            {
                if (x + 60 > maxTabAreaRight) break;
                bool active = i == _activeIndex;
                string label = string.IsNullOrWhiteSpace(_tabs[i].WindowTitle)
                    ? _tabs[i].ProcessName
                    : _tabs[i].WindowTitle;
                if (label.Length > 28) label = label[..25] + "...";

                int tabWidth = Math.Min(250, Math.Max(120, label.Length * 7 + TabPaddingX * 2 + CloseGlyphWidth));
                if (x + tabWidth > maxTabAreaRight) tabWidth = Math.Max(60, maxTabAreaRight - x);

                int closeLeft = x + tabWidth - CloseGlyphWidth;
                var tabRect = new RECT { Left = x, Top = 4, Right = x + tabWidth, Bottom = stripHeight };
                var closeRect = new RECT { Left = closeLeft, Top = 4, Right = x + tabWidth, Bottom = stripHeight };
                _tabRects.Add((tabRect, closeRect));

                IntPtr tabBrush = CreateSolidBrush(active ? 0x00464646u : 0x002E2E2Eu);
                FillRect(hdc, ref tabRect, tabBrush);
                DeleteObject(tabBrush);

                if (active)
                {
                    var accent = new RECT { Left = x, Top = stripHeight - 3, Right = x + tabWidth, Bottom = stripHeight };
                    IntPtr accentBrush = CreateSolidBrush(accentColor);
                    FillRect(hdc, ref accent, accentBrush);
                    DeleteObject(accentBrush);
                }

                SetTextColor(hdc, active ? 0x00FFFFFFu : 0x00CCCCCCu);
                int textTop = settings.TallerTabs ? 12 : 8;
                var textRect = new RECT { Left = x + 10, Top = textTop, Right = closeLeft - 4, Bottom = stripHeight - 3 };
                DrawTextW(hdc, label, label.Length, ref textRect, 0x00008024);

                var closeDrawRect = new RECT { Left = closeLeft, Top = textTop, Right = x + tabWidth - 4, Bottom = stripHeight - 3 };
                DrawTextW(hdc, "×", 1, ref closeDrawRect, 0x00000025);

                x += tabWidth + 4;
            }
        }
        finally
        {
            EndPaint(Handle, ref ps);
        }
    }

    private void OnDisplayOrDpiChanged()
    {
        if (_disposed || Handle == IntPtr.Zero) return;

        // If the monitor this host was on disconnected, bring the host back to primary screen.
        if (MonitorFromWindow(Handle, MONITOR_DEFAULTTONULL) == IntPtr.Zero)
        {
            SetWindowPos(Handle, IntPtr.Zero, 100, 100, 1000, 680, 0x0004 | 0x0040); // SWP_NOZORDER | SWP_SHOWWINDOW
        }

        // Prune any tabs whose process died without emitting EVENT_OBJECT_DESTROY.
        for (int i = _tabs.Count - 1; i >= 0; i--)
        {
            if (!WindowReparentingService.IsWindowAlive(new IntPtr(_tabs[i].Handle)))
            {
                var dead = _tabs[i];
                _tabs.RemoveAt(i);
                _tracking.Untrack(new IntPtr(dead.Handle));
                PanicRestoreService.Shared.Untrack(dead.Handle);
            }
        }

        if (_tabs.Count == 0)
        {
            Dispose();
            return;
        }

        _activeIndex = Math.Clamp(_activeIndex, 0, _tabs.Count - 1);
        LayoutTabs();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void PaintVerticalSidebar(
        IntPtr hdc,
        int clientW,
        int clientH,
        uint bgColor,
        uint accentColor,
        TabGroupsSettings settings)
    {
        var sb = GetSidebarRect(clientW, clientH);
        int sw = sb.Right - sb.Left;

        IntPtr bgBrush = CreateSolidBrush(bgColor);
        FillRect(hdc, ref sb, bgBrush);
        DeleteObject(bgBrush);

        // Divider border between sidebar and child content
        bool dockRight = settings.VerticalDockSide == DockSide.Right;
        var divider = dockRight
            ? new RECT { Left = sb.Left, Top = 0, Right = sb.Left + 1, Bottom = clientH }
            : new RECT { Left = sb.Right - 1, Top = 0, Right = sb.Right, Bottom = clientH };
        IntPtr divBrush = CreateSolidBrush(0x003D3D3Du);
        FillRect(hdc, ref divider, divBrush);
        DeleteObject(divBrush);

        // Auto-hide collapsed edge strip — nothing else to draw until hovered
        if (!settings.VerticalPinned && !_hoverRevealed)
        {
            var hint = new RECT { Left = sb.Left + 2, Top = clientH / 2 - 24, Right = sb.Right - 2, Bottom = clientH / 2 + 24 };
            IntPtr accentBrush = CreateSolidBrush(accentColor);
            FillRect(hdc, ref hint, accentBrush);
            DeleteObject(accentBrush);
            return;
        }

        // Header bar with collapse toggle + switch-to-horizontal button
        var headerBrush = CreateSolidBrush(0x002C2C2Cu);
        var headerRect = new RECT { Left = sb.Left, Top = 0, Right = sb.Right, Bottom = SidebarHeaderHeight };
        FillRect(hdc, ref headerRect, headerBrush);
        DeleteObject(headerBrush);

        if (_sidebarCollapsed)
        {
            _collapseToggleRect = new RECT { Left = sb.Left + 6, Top = 4, Right = sb.Right - 6, Bottom = SidebarHeaderHeight - 4 };
            SetTextColor(hdc, 0x00EAEAEAu);
            DrawTextW(hdc, dockRight ? "«" : "»", 1, ref _collapseToggleRect, 0x00000025);
        }
        else
        {
            var titleRect = new RECT { Left = sb.Left + 10, Top = 0, Right = sb.Right - 64, Bottom = SidebarHeaderHeight };
            SetTextColor(hdc, 0x00EAEAEAu);
            string hLabel = $"Tabs ({_tabs.Count})";
            DrawTextW(hdc, hLabel, hLabel.Length, ref titleRect, 0x00000024);

            _orientToggleRect = new RECT { Left = sb.Right - 60, Top = 5, Right = sb.Right - 34, Bottom = SidebarHeaderHeight - 5 };
            _collapseToggleRect = new RECT { Left = sb.Right - 30, Top = 5, Right = sb.Right - 6, Bottom = SidebarHeaderHeight - 5 };

            IntPtr btnBrush = CreateSolidBrush(0x003A3A3Au);
            FillRect(hdc, ref _orientToggleRect, btnBrush);
            FillRect(hdc, ref _collapseToggleRect, btnBrush);
            DeleteObject(btnBrush);

            DrawTextW(hdc, "⬌", 1, ref _orientToggleRect, 0x00000025);
            DrawTextW(hdc, dockRight ? "»" : "«", 1, ref _collapseToggleRect, 0x00000025);
        }

        // Tab rows
        int rowHeight = settings.TallerTabs ? 44 : VerticalRowHeight;
        int y = SidebarHeaderHeight + 4;
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (y > clientH - 8) break;
            bool active = i == _activeIndex;
            var rowRect = new RECT { Left = sb.Left + 4, Top = y, Right = sb.Right - 4, Bottom = y + rowHeight - 2 };
            var closeRect = _sidebarCollapsed
                ? default
                : new RECT { Left = rowRect.Right - CloseGlyphWidth - 2, Top = rowRect.Top, Right = rowRect.Right, Bottom = rowRect.Bottom };
            _tabRects.Add((rowRect, closeRect));

            IntPtr rowBrush = CreateSolidBrush(active ? 0x00464646u : 0x002B2B2Bu);
            FillRect(hdc, ref rowRect, rowBrush);
            DeleteObject(rowBrush);

            if (active)
            {
                var indicator = new RECT { Left = rowRect.Left, Top = rowRect.Top + 4, Right = rowRect.Left + 3, Bottom = rowRect.Bottom - 4 };
                IntPtr accentBrush = CreateSolidBrush(accentColor);
                FillRect(hdc, ref indicator, accentBrush);
                DeleteObject(accentBrush);
            }

            SetTextColor(hdc, active ? 0x00FFFFFFu : 0x00CCCCCCu);
            if (_sidebarCollapsed)
            {
                string initial = string.IsNullOrWhiteSpace(_tabs[i].ProcessName) ? "?" : _tabs[i].ProcessName[..1].ToUpperInvariant();
                DrawTextW(hdc, initial, 1, ref rowRect, 0x00000025);
            }
            else
            {
                string label = string.IsNullOrWhiteSpace(_tabs[i].WindowTitle)
                    ? _tabs[i].ProcessName
                    : _tabs[i].WindowTitle;
                var textRect = new RECT { Left = rowRect.Left + 10, Top = rowRect.Top, Right = closeRect.Left - 4, Bottom = rowRect.Bottom };
                DrawTextW(hdc, label, label.Length, ref textRect, 0x00008024);
                DrawTextW(hdc, "×", 1, ref closeRect, 0x00000025);
            }

            y += rowHeight;
        }
    }

    private void OnMouseMove(int x, int y)
    {
        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);
        var s = ServiceContainer.Settings.TabGroups;

        if (Orientation == TabOrientation.Vertical)
        {
            if (_resizingSidebar)
            {
                bool dockRight = s.VerticalDockSide == DockSide.Right;
                int delta = dockRight ? (_resizeStartX - x) : (x - _resizeStartX);
                _sidebarWidth = Math.Clamp(_resizeStartWidth + delta, MinSidebarWidth, MaxSidebarWidth);
                LayoutTabs();
                InvalidateRect(Handle, IntPtr.Zero, false);
                return;
            }

            if (!s.VerticalPinned)
            {
                bool dockRight = s.VerticalDockSide == DockSide.Right;
                int revealEdge = dockRight ? clientW - 14 : 14;
                bool nearEdge = dockRight ? x >= revealEdge : x <= revealEdge;
                int expandedLimit = _sidebarCollapsed ? CollapsedRailWidth : Math.Clamp(_sidebarWidth, MinSidebarWidth, MaxSidebarWidth);
                bool insideExpanded = _hoverRevealed && (dockRight ? x >= clientW - expandedLimit : x <= expandedLimit);
                bool shouldReveal = nearEdge || insideExpanded;

                if (shouldReveal != _hoverRevealed)
                {
                    _hoverRevealed = shouldReveal;
                    LayoutTabs();
                    InvalidateRect(Handle, IntPtr.Zero, false);
                }
            }
            return;
        }

        if (s.Visibility != TabVisibility.AlwaysHide)
        {
            if (_hoverRevealed)
            {
                _hoverRevealed = false;
                LayoutTabs();
                InvalidateRect(Handle, IntPtr.Zero, false);
            }
            return;
        }

        bool revealTop = y <= 10 || (_hoverRevealed && y <= TallerTabStripHeight);
        if (revealTop != _hoverRevealed)
        {
            _hoverRevealed = revealTop;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void OnLeftButtonDown(int x, int y)
    {
        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);

        if (Orientation == TabOrientation.Vertical && IsOnSidebarResizeEdge(x, clientW))
        {
            _resizingSidebar = true;
            _resizeStartX = x;
            _resizeStartWidth = _sidebarWidth;
            SetCapture(Handle);
            return;
        }

        if (_orientToggleRect.Right > _orientToggleRect.Left && PointInRect(x, y, _orientToggleRect))
        {
            ToggleOrientation();
            return;
        }

        if (_collapseToggleRect.Right > _collapseToggleRect.Left && PointInRect(x, y, _collapseToggleRect))
        {
            _sidebarCollapsed = !_sidebarCollapsed;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
            return;
        }

        for (int i = 0; i < _tabRects.Count; i++)
        {
            var hit = _tabRects[i];
            if (PointInRect(x, y, hit.Bounds))
            {
                if (hit.CloseBounds.Right > hit.CloseBounds.Left && PointInRect(x, y, hit.CloseBounds))
                    DetachTabAt(i);
                else
                    SwitchToTab(i);
                return;
            }
        }
    }

    private void OnLeftButtonUp()
    {
        if (_resizingSidebar)
        {
            _resizingSidebar = false;
            ReleaseCapture();
            ServiceContainer.Settings.TabGroups.VerticalSidebarWidth = _sidebarWidth;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }
    }

    private void OnMiddleButtonDown(int x, int y)
    {
        if (ServiceContainer.Settings.TabGroups.MiddleClickTab != MiddleClickTabAction.CloseTab) return;

        for (int i = 0; i < _tabRects.Count; i++)
        {
            if (PointInRect(x, y, _tabRects[i].Bounds))
            {
                DetachTabAt(i);
                return;
            }
        }
    }

    private void OnCloseRequested()
    {
        bool ctrlHeld = DragGroupDetectionService.IsCtrlPressed();
        var behavior = ServiceContainer.Settings.TabGroups.CloseBehavior;

        // If configured to close only active window, or Ctrl is held as override for ClosesGroup:
        bool closeSingleOnly = behavior == CloseBehavior.ClosesWindowOnly ? !ctrlHeld : ctrlHeld;
        if (closeSingleOnly && _tabs.Count > 1 && _activeIndex >= 0 && _activeIndex < _tabs.Count)
        {
            DetachTabAt(_activeIndex);
            return;
        }

        Dispose();
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;
        _wndProcRef = StaticWndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcRef,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = HostClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            switch (msg)
            {
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    self.OnDisplayOrDpiChanged();
                    return IntPtr.Zero;
                case WM_SIZE:
                    self.LayoutTabs();
                    return IntPtr.Zero;
                case WM_ERASEBKGND:
                    return new IntPtr(1);
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_MOUSEMOVE:
                    int hx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int hy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnMouseMove(hx, hy);
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnLeftButtonDown(x, y);
                    return IntPtr.Zero;
                case WM_LBUTTONUP:
                    self.OnLeftButtonUp();
                    return IntPtr.Zero;
                case WM_MBUTTONDOWN:
                    int mx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int my = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnMiddleButtonDown(mx, my);
                    return IntPtr.Zero;
                case WM_CLOSE:
                    self.OnCloseRequested();
                    return IntPtr.Zero;
                case WM_DESTROY:
                    _instances.Remove(hWnd);
                    return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
