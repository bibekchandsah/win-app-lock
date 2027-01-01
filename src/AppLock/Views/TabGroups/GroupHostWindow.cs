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
    private const int CaptionFallbackHeight = 32;
    private const int CaptionButtonWidth = 46;
    private const int TabPaddingX = 12;
    private const int CloseGlyphWidth = 22;
    private const int CollapsedRailWidth = 44;
    private const int MinSidebarWidth = 160;
    private const int MaxSidebarWidth = 420;
    private const int SidebarHeaderHeight = 36;
    private const int VerticalRowHeight = 36;
    private const int ResizeGripWidth = 6;
    private const int SidebarAnimDurationMs = 180;
    private const nuint SidebarAnimTimerId = 1;
    private const nuint HoverPollTimerId = 2;
    private const uint WM_TIMER = 0x0113;

    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_MOVE = 0x0003;
    private const uint WM_SIZE = 0x0005;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_NCCALCSIZE = 0x0083;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_NCMOUSEMOVE = 0x00A0;
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const uint WM_NCMOUSELEAVE = 0x02A2;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_PARENTNOTIFY = 0x0210;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint WM_MOUSEHOVER = 0x02A1;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_MOUSEHWHEEL = 0x020E;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int SW_SHOW = 5;
    private const int TRANSPARENT = 1;
    private const int PS_SOLID = 0;
    private const uint TME_LEAVE = 0x00000002;
    private const uint TME_HOVER = 0x00000001;
    private const uint WM_FOCUS_HOSTED = 0x8000 + 0x22;
    private const int WH_MOUSE_LL = 14;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, GroupHostWindow> _instances = new();
    private static IntPtr _mouseHook;
    private static LowLevelMouseProc? _mouseHookProcRef;

    private readonly WindowReparentingService _reparenting = new();
    private readonly WindowTrackingService _tracking;
    private readonly List<ReparentedWindowSnapshot> _tabs = new();
    private readonly List<(RECT Bounds, RECT CloseBounds)> _tabRects = new();
    private RECT _orientToggleRect;
    private RECT _collapseToggleRect;
    private RECT _addTabRect;
    private RECT _closeAllRect;
    private readonly Action _panicCloseCallback;
    private int _activeIndex;
    private bool _disposed;
    private bool _isActiveWindow = true;
    private bool _hoverRevealed;
    private bool IsSidebarCollapsed =>
        Orientation == TabOrientation.Vertical &&
        !ServiceContainer.Settings.TabGroups.VerticalPinned &&
        !_hoverRevealed;
    private bool _resizingSidebar;
    private int _resizeStartX;
    private int _resizeStartWidth;
    private int _sidebarWidth;
    private int _tabScrollOffset;
    private int _tabMaxScroll;
    private int _verticalScrollOffset;
    private int _verticalMaxScroll;
    private int _hoveredTabIndex = -1;
    private int _hoveredCloseIndex = -1;
    private bool _hoveredOrientToggle;
    private bool _hoveredCollapseToggle;
    private bool _hoveredAddTab;
    private bool _hoveredCloseAll;
    private bool _hoveredTabMenu;
    private RECT _tabMenuRect;
    private RECT _minRect;
    private RECT _maxRect;
    private RECT _closeRect;
    private bool _hoveredMin;
    private bool _hoveredMax;
    private bool _hoveredClose;
    private IntPtr _fontCaption;
    private IntPtr _fontPin;
    private TabPreviewFlyout? _previewFlyout;
    private TabHostTooltip? _buttonTooltip;
    private int _previewShownForTab = -1;
    private bool _trackingMouseLeave;
    private bool _sidebarAnimating;
    private float _sidebarAnimFrom;
    private float _sidebarAnimTo;
    private long _sidebarAnimStartMs;
    private int _sidebarWidthRendered;
    private int _draggingTabIndex = -1;
    private int _dragStartX;
    private int _dragStartY;
    private bool _dragMoved;
    private IntPtr _fontRegular;
    private IntPtr _fontSemibold;
    private uint _fontDpi;
    private bool _suppressChildSync;
    private IntPtr _draggingChildHwnd;
    private IntPtr _compositeIcon;
    private readonly Dictionary<long, (IntPtr Icon, bool Owned, long Tick)> _tabIcons = new();
    private readonly Dictionary<long, (IntPtr Bitmap, int Width, int Height)> _tabThumbnails = new();

    private const uint WM_GETICON = 0x007F;
    private const uint WM_SETICON = 0x0080;
    private const uint ICON_SMALL = 0;
    private const uint ICON_BIG = 1;
    private const uint ICON_SMALL2 = 2;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint DI_NORMAL = 0x0003;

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
        _sidebarAnimating = false;
        if (Handle != IntPtr.Zero) KillTimer(Handle, SidebarAnimTimerId);
        _hoveredMin = false;
        _hoveredMax = false;
        _hoveredClose = false;
        _minRect = default;
        _maxRect = default;
        _closeRect = default;
        ApplyDarkWindowFrame();
        // Horizontal layout uses the merged custom caption; vertical uses the standard frame.
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);
        LayoutTabs();
        RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0400 | 0x0001 | 0x0004 | 0x0100); // RDW_FRAME | RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private int GetTargetSidebarWidth()
    {
        var s = ServiceContainer.Settings.TabGroups;
        if (!s.VerticalPinned && !_hoverRevealed)
            return CollapsedRailWidth; // narrow icon rail; expands on hover
        return Math.Clamp(_sidebarWidth, MinSidebarWidth, MaxSidebarWidth);
    }

    private int GetEffectiveSidebarWidth()
    {
        int target = GetTargetSidebarWidth();
        if (ServiceContainer.Settings.TabGroups.DisableTabAnimations)
        {
            _sidebarAnimating = false;
            _sidebarWidthRendered = target;
            if (Handle != IntPtr.Zero) KillTimer(Handle, SidebarAnimTimerId);
            return target;
        }
        if (!_sidebarAnimating)
        {
            _sidebarWidthRendered = target;
            return target;
        }

        double t = Math.Clamp((Environment.TickCount64 - _sidebarAnimStartMs) / (double)SidebarAnimDurationMs, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);
        int width = (int)Math.Round(_sidebarAnimFrom + (_sidebarAnimTo - _sidebarAnimFrom) * eased);
        if (t >= 1)
        {
            _sidebarAnimating = false;
            width = (int)Math.Round(_sidebarAnimTo);
            if (Handle != IntPtr.Zero) KillTimer(Handle, SidebarAnimTimerId);
        }
        _sidebarWidthRendered = width;
        return width;
    }

    private void StartSidebarAnimation(int fromWidth)
    {
        if (Orientation != TabOrientation.Vertical || Handle == IntPtr.Zero)
        {
            _sidebarAnimating = false;
            return;
        }
        int target = GetTargetSidebarWidth();
        if (fromWidth == target)
        {
            _sidebarAnimating = false;
            _sidebarWidthRendered = target;
            return;
        }
        if (ServiceContainer.Settings.TabGroups.DisableTabAnimations)
        {
            _sidebarAnimating = false;
            _sidebarWidthRendered = target;
            if (Handle != IntPtr.Zero) KillTimer(Handle, SidebarAnimTimerId);
            return;
        }
        _sidebarAnimFrom = fromWidth;
        _sidebarAnimTo = target;
        _sidebarAnimStartMs = Environment.TickCount64;
        _sidebarAnimating = true;
        SetTimer(Handle, SidebarAnimTimerId, 15, IntPtr.Zero);
    }

    private void OnSidebarAnimTick()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        GetEffectiveSidebarWidth();
        LayoutTabs();
        InvalidateRect(Handle, IntPtr.Zero, false);
        if (!_sidebarAnimating)
            KillTimer(Handle, SidebarAnimTimerId);
    }

    private const int VerticalCaptionHeight = 32;

    private void GetContentBounds(int clientW, int clientH, out int left, out int top, out int width, out int height)
    {
        int frame = IsHostMaximized() ? 0 : 4;
        if (Orientation == TabOrientation.Vertical)
        {
            // Unpinned sidebars float above the child on hover. Keep the child
            // at the collapsed rail width so hovering never resizes the child.
            int sw = !ServiceContainer.Settings.TabGroups.VerticalPinned
                ? CollapsedRailWidth
                : GetEffectiveSidebarWidth();
            bool dockRight = ServiceContainer.Settings.TabGroups.VerticalDockSide == DockSide.Right;
            left = dockRight ? frame : sw;
            top = VerticalCaptionHeight;
            width = Math.Max(100, clientW - sw - frame);
            height = Math.Max(80, clientH - top - frame);
            return;
        }

        int captionHeight = GetCaptionHeight();
        left = frame;
        top = captionHeight;
        width = Math.Max(100, clientW - frame * 2);
        height = Math.Max(80, clientH - captionHeight - frame);
    }

    private int GetCaptionHeight()
    {
        if (Orientation == TabOrientation.Vertical)
            return VerticalCaptionHeight;
        int strip = TabStripHeight;
        return strip > 0 ? strip : CaptionFallbackHeight;
    }

    private RECT GetSidebarRect(int clientW, int clientH)
    {
        int frame = IsHostMaximized() ? 0 : 4;
        int sw = GetEffectiveSidebarWidth();
        bool dockRight = ServiceContainer.Settings.TabGroups.VerticalDockSide == DockSide.Right;
        return dockRight
            ? new RECT { Left = Math.Max(0, clientW - sw), Top = VerticalCaptionHeight, Right = clientW - frame, Bottom = Math.Max(VerticalCaptionHeight, clientH - frame) }
            : new RECT { Left = frame, Top = VerticalCaptionHeight, Right = sw, Bottom = Math.Max(VerticalCaptionHeight, clientH - frame) };
    }

    private WindowReparentingService.RoundedWindowCutout? GetSidebarOverlayCutout(int clientW, int clientH)
    {
        if (Orientation != TabOrientation.Vertical) return null;
        var s = ServiceContainer.Settings.TabGroups;
        if (s.VerticalPinned) return null;
        if (GetEffectiveSidebarWidth() <= CollapsedRailWidth) return null;
        var sb = GetSidebarRect(clientW, clientH);
        int radius = Math.Max(1, (int)Math.Round(8 * GetDpiScale()));
        bool dockRight = s.VerticalDockSide == DockSide.Right;
        return new WindowReparentingService.RoundedWindowCutout(
            sb.Left, sb.Top, sb.Right, sb.Bottom, radius, roundRight: !dockRight);
    }

    private static IntPtr CreateRoundedSidebarRegion(RECT r, int radius, bool roundRight)
    {
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return IntPtr.Zero;
        radius = Math.Min(radius, Math.Min(w, h) / 2);
        if (radius <= 0) return CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
        IntPtr rgn = CreateRoundRectRgn(r.Left, r.Top, r.Right, r.Bottom, radius * 2, radius * 2);
        if (rgn == IntPtr.Zero) return IntPtr.Zero;
        IntPtr strip = roundRight
            ? CreateRectRgn(r.Left, r.Top, r.Left + radius, r.Bottom)
            : CreateRectRgn(r.Right - radius, r.Top, r.Right, r.Bottom);
        if (strip != IntPtr.Zero)
        {
            CombineRgn(rgn, rgn, strip, 2 /* RGN_OR */);
            DeleteObject(strip);
        }
        return rgn;
    }

    private bool IsOnSidebarResizeEdge(int x, int clientW)
    {
        if (Orientation != TabOrientation.Vertical || IsSidebarCollapsed) return false;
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
            TabVisibility.ShowOnActive => _isActiveWindow || _hoverRevealed,
            TabVisibility.HideWhenMaximized => !IsHostMaximized() || _hoverRevealed,
            TabVisibility.AlwaysHide => _hoverRevealed,
            _ => true
        };
        if (!visible) return 0;
        return s.TallerTabs ? TallerTabStripHeight : DefaultTabStripHeight;
    }

    private bool IsHostMaximized() => Handle != IntPtr.Zero && IsZoomed(Handle);

    private static TabPlacement ResolveEffectivePlacement(
        IntPtr hwnd,
        string className,
        TabPlacement requestedPlacement,
        TabGroupsSettings settings)
    {
        bool isNativeTabbed = WindowReparentingService.IsNativeTabbedWindowClass(className);
        if (isNativeTabbed)
        {
            if (settings.NativeTabs != NativeTabHandling.Replace)
                return TabPlacement.Above;
            return WindowReparentingService.CanSafelyIntegrate(hwnd, out _)
                ? TabPlacement.Integrated
                : TabPlacement.Above;
        }

        if (requestedPlacement == TabPlacement.Integrated &&
            !WindowReparentingService.CanSafelyIntegrate(hwnd, out _))
        {
            return TabPlacement.Above;
        }

        return requestedPlacement;
    }

    public void RefreshAppearance()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        var settings = ServiceContainer.Settings.TabGroups;
        int sidebarFromWidth = Orientation == TabOrientation.Vertical ? GetEffectiveSidebarWidth() : 0;

        // Apply a changed sidebar width to open vertical groups right away.
        if (Orientation == TabOrientation.Vertical)
        {
            if (!_resizingSidebar)
                _sidebarWidth = Math.Clamp(settings.VerticalSidebarWidth, MinSidebarWidth, MaxSidebarWidth);
            if (!settings.VerticalPinned) _hoverRevealed = false;
            StartSidebarAnimation(sidebarFromWidth);
        }

        // Always re-apply placement & native-tab rules to open tabs so toggling
        // "Place tabs above / Integrate" or "Replace / Do not replace" updates immediately.
        Placement = settings.DefaultPlacement;
        foreach (var tab in _tabs)
        {
            if (tab.IsOverlay) continue;
            var hwnd = new IntPtr(tab.Handle);
            if (!WindowReparentingService.IsWindowAlive(hwnd)) continue;
            var effective = ResolveEffectivePlacement(hwnd, tab.ClassName, Placement, settings);
            if (effective != tab.Placement)
            {
                tab.Placement = effective;
                WindowReparentingService.ApplyPlacementStyle(hwnd, tab, effective);
            }
        }

        UpdateHostTitle();
        LayoutTabs();
        TaskbarButtonService.Shared.ApplyGroupButtons(Handle, _tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
        RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0400 | 0x0001 | 0x0004 | 0x0080 | 0x0100);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CycleTab(int delta = 1)
    {
        if (_tabs.Count <= 1) return;
        int next = (_activeIndex + delta + _tabs.Count) % _tabs.Count;
        SwitchToTab(next);
    }

    private static void FocusForeignWindow(IntPtr host, IntPtr target)
    {
        if (target == IntPtr.Zero) return;
        uint tid = GetWindowThreadProcessId(target, out _);
        uint cur = GetCurrentThreadId();
        bool attached = tid != 0 && tid != cur && AttachThreadInput(cur, tid, true);
        try
        {
            if (GetForegroundWindow() != host)
                SetForegroundWindow(host);
            if (GetFocus() != target)
                SetFocus(target);
        }
        finally
        {
            if (attached) AttachThreadInput(cur, tid, false);
        }
    }

    private void FocusActiveTab()
    {
        if (_tabs.Count == 0 || _activeIndex < 0 || _activeIndex >= _tabs.Count) return;
        var active = _tabs[_activeIndex];
        IntPtr activeHwnd = new(active.Handle);
        if (active.IsOverlay)
        {
            // Office overlay tabs are top-level windows; activate them directly.
            SetForegroundWindow(activeHwnd);
            return;
        }
        FocusForeignWindow(Handle, activeHwnd);
    }

    private void FocusClickedHostedControl()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        GetCursorPos(out var pt);
        IntPtr target = WindowFromPoint(pt);
        FocusHostedTarget(target);
    }

    private void FocusHostedTarget(IntPtr target)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (target == IntPtr.Zero || target == Handle) return;
        // Only forward focus into windows that belong to this group host.
        if (GetAncestor(target, 2 /* GA_ROOT */) != Handle) return;
        // FocusForeignWindow attaches thread input and only calls SetFocus when the
        // target is not already focused, so browser Omnibox typing works without
        // resetting an already-focused Chromium/Gecko control.
        FocusForeignWindow(Handle, target);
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
        var s = ServiceContainer.Settings.TabGroups;
        if (!string.IsNullOrWhiteSpace(s.SelectedAccentColorId))
        {
            var selected = s.AccentColors.Find(c => string.Equals(c.Id, s.SelectedAccentColorId, StringComparison.OrdinalIgnoreCase));
            if (selected != null)
                return ParseColorRefBgr(selected.Hex);
        }
        // Use the Windows accent color the user picked in Windows Settings.
        try
        {
            var ui = new Windows.UI.ViewManagement.UISettings();
            var color = ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            uint bgr = (uint)((color.B << 16) | (color.G << 8) | color.R);
            if (bgr != 0) return bgr;
        }
        catch { }
        return 0x00D47800u; // Windows Blue #0078D4
    }

    private static uint BlendBgr(uint accentBgr, uint baseBgr, int accentPercent)
    {
        int p = Math.Clamp(accentPercent, 0, 100);
        uint ar = accentBgr & 0xFF, ag = (accentBgr >> 8) & 0xFF, ab = (accentBgr >> 16) & 0xFF;
        uint br = baseBgr & 0xFF, bg = (baseBgr >> 8) & 0xFF, bb = (baseBgr >> 16) & 0xFF;
        uint r = (uint)((ar * p + br * (100 - p)) / 100);
        uint g = (uint)((ag * p + bg * (100 - p)) / 100);
        uint b = (uint)((ab * p + bb * (100 - p)) / 100);
        return (b << 16) | (g << 8) | r;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public IntPtr Handle { get; private set; }
    public TabPlacement Placement { get; private set; }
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
        _sidebarWidthRendered = _sidebarWidth;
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

        ApplyDarkWindowFrame();
        ApplyGroupAppUserModelId();
        EnsureFontsForDpi();

        _instances[Handle] = this;
        // WM_NCCALCSIZE was not handled during CreateWindowExW yet (the instance
        // was not registered then). Force it now so the merged caption applies
        // before the window is shown for the first time in both orientations.
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
            0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
        EnsureMouseHook();
        _panicCloseCallback = DisposeWithoutRestoringAgain;
        PanicRestoreService.Shared.RegisterHostCloseCallback(_panicCloseCallback);

        _tracking.WindowTitleChanged += OnTrackedTitleChanged;
        _tracking.WindowDestroyed += OnTrackedWindowDestroyed;
        _tracking.ForegroundChanged += OnForegroundChanged;
        _tracking.MoveSizeStarted += OnTrackedMoveSizeStarted;
        _tracking.MoveSizeEnded += OnTrackedMoveSizeEnded;
        _tracking.WindowLocationChanged += OnTrackedLocationChanged;
        _tracking.WindowMinimizeStarted += OnTrackedMinimizeStarted;

        ShowWindow(Handle, SW_SHOW);
        UpdateWindow(Handle);
        SetTimer(Handle, HoverPollTimerId, 80, IntPtr.Zero);
    }

    /// <summary>
    /// Low-level mouse hook: forwards keyboard focus into the clicked hosted control.
    /// Without this, cross-process child windows receive the click but never take keyboard focus.
    /// </summary>
    private static void EnsureMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseHookProcRef ??= StaticMouseHook;
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseHookProcRef, GetModuleHandleW(null), 0);
    }

    private static void ReleaseMouseHookIfUnused()
    {
        if (_instances.Count > 0 || _mouseHook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_mouseHook);
        _mouseHook = IntPtr.Zero;
    }

    private static IntPtr StaticMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == new IntPtr(WM_LBUTTONDOWN))
        {
            try
            {
                int x = Marshal.ReadInt32(lParam);
                int y = Marshal.ReadInt32(lParam, 4);
                var pt = new POINT { X = x, Y = y };
                IntPtr target = WindowFromPoint(pt);
                if (target != IntPtr.Zero)
                {
                    IntPtr root = GetAncestor(target, 2 /* GA_ROOT */);
                    if (_instances.ContainsKey(root))
                        PostMessageW(root, WM_FOCUS_HOSTED, target, IntPtr.Zero);
                }
            }
            catch { }
        }
        else if (nCode >= 0 && wParam == new IntPtr(WM_MOUSEMOVE))
        {
            try
            {
                int x = Marshal.ReadInt32(lParam);
                int y = Marshal.ReadInt32(lParam, 4);
                var pt = new POINT { X = x, Y = y };
                IntPtr target = WindowFromPoint(pt);
                IntPtr root = target != IntPtr.Zero ? GetAncestor(target, 2 /* GA_ROOT */) : IntPtr.Zero;
                GroupHostWindow? hovered = null;
                if (root != IntPtr.Zero) _instances.TryGetValue(root, out hovered);

                foreach (var inst in _instances.Values)
                {
                    if (!ReferenceEquals(inst, hovered))
                        inst.OnGlobalHoverLost();
                }

                if (hovered != null)
                {
                    POINT client = pt;
                    ScreenToClient(root, ref client);
                    hovered.OnGlobalHoverMove(client.X, client.Y);
                }
            }
            catch { }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsHoverRevealMode()
    {
        if (Orientation != TabOrientation.Horizontal) return false;
        var s = ServiceContainer.Settings.TabGroups;
        return s.Visibility == TabVisibility.AlwaysHide ||
            s.Visibility == TabVisibility.ShowOnActive ||
            (s.Visibility == TabVisibility.HideWhenMaximized && IsHostMaximized());
    }

    /// <summary>
    /// Polls the cursor so hover reveal works without mouse movement. The low-level
    /// mouse hook only fires on movement, so a still cursor at the top edge would
    /// otherwise not reveal the strip.
    /// </summary>
    private void OnHoverPollTick()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (Orientation != TabOrientation.Horizontal) return;
        if (!IsHoverRevealMode())
        {
            if (_hoverRevealed)
            {
                _hoverRevealed = false;
                LayoutTabs();
                InvalidateRect(Handle, IntPtr.Zero, false);
            }
            return;
        }
        if (IsIconic(Handle)) return;
        if (!GetCursorPos(out var pt) || !GetWindowRect(Handle, out var wr)) return;

        var s = ServiceContainer.Settings.TabGroups;
        double scale = GetDpiScale();
        int edge = (int)Math.Round(12 * scale);
        int stripHeight = s.TallerTabs ? TallerTabStripHeight : DefaultTabStripHeight;
        int keepBelow = stripHeight + (int)Math.Round(8 * scale);

        // Only reveal while the pointer is over this group (host or a docked overlay),
        // so a covered inactive group does not reveal behind another window.
        IntPtr under = WindowFromPoint(pt);
        IntPtr root = under != IntPtr.Zero ? GetAncestor(under, 2 /* GA_ROOT */) : IntPtr.Zero;
        bool overOwn = root == Handle ||
            _tabs.Exists(t => t.IsOverlay && t.Handle == root.ToInt64());
        bool insideX = pt.X >= wr.Left && pt.X <= wr.Right;
        bool nearTop = overOwn && insideX && pt.Y >= wr.Top && pt.Y <= wr.Top + edge;
        bool keepOpen = _hoverRevealed && overOwn && insideX && pt.Y <= wr.Top + keepBelow;
        bool should = nearTop || keepOpen;
        if (_draggingTabIndex >= 0) should = _hoverRevealed;
        if (should == _hoverRevealed) return;

        _hoverRevealed = should;
        LayoutTabs();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void OnGlobalHoverMove(int x, int y)
    {
        if (_disposed || Handle == IntPtr.Zero || !IsHoverRevealMode()) return;
        if (_draggingTabIndex >= 0 || _resizingSidebar) return;

        int stripHeight = ServiceContainer.Settings.TabGroups.TallerTabs ? TallerTabStripHeight : DefaultTabStripHeight;
        bool revealTop = (y <= 12 && y >= -80) || (_hoverRevealed && y <= stripHeight + 8);
        if (revealTop != _hoverRevealed)
        {
            _hoverRevealed = revealTop;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void OnGlobalHoverLost()
    {
        if (_disposed || Handle == IntPtr.Zero || !_hoverRevealed) return;
        if (Orientation == TabOrientation.Horizontal)
        {
            _hoverRevealed = false;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void OnForegroundChanged(object? sender, IntPtr hwnd)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (hwnd != Handle)
        {
            int overlayIdx = _tabs.FindIndex(t => t.IsOverlay && t.Handle == hwnd.ToInt64());
            if (overlayIdx >= 0)
            {
                if (IsZoomed(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
                LayoutTabs();
            }
        }
        UpdateActiveState(hwnd == Handle || _tabs.Exists(t => new IntPtr(t.Handle) == hwnd));
    }

    private void UpdateActiveState(bool nowActive)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (nowActive == _isActiveWindow) return;
        _isActiveWindow = nowActive;
        if (ServiceContainer.Settings.TabGroups.Visibility == TabVisibility.ShowOnActive)
        {
            if (!nowActive) _hoverRevealed = false;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void UpdateActiveStateFromForeground()
    {
        IntPtr fg = GetForegroundWindow();
        bool nowActive = fg == Handle || _tabs.Exists(t => new IntPtr(t.Handle) == fg);
        UpdateActiveState(nowActive);
    }

    public ReparentOperationResult AddWindow(IntPtr childHwnd)
    {
        if (_disposed || Handle == IntPtr.Zero)
            return new ReparentOperationResult { Succeeded = false, Message = "Group host is already closed." };

        // Prevent duplicate tab for same HWND
        if (_tabs.Exists(t => t.Handle == childHwnd.ToInt64()))
            return new ReparentOperationResult { Succeeded = false, Message = "Window is already in this group." };

        var settings = ServiceContainer.Settings.TabGroups;
        string childClass = WindowReparentingService.GetWindowClassName(childHwnd);
        bool isNativeTabbed = WindowReparentingService.IsNativeTabbedWindowClass(childClass);
        TabPlacement effectivePlacement = ResolveEffectivePlacement(childHwnd, childClass, Placement, settings);
        string fallbackNote = string.Empty;
        if (isNativeTabbed && settings.NativeTabs != NativeTabHandling.Replace && Placement == TabPlacement.Integrated)
        {
            fallbackNote = " (native tabs kept visible per 'Do not replace tabs')";
        }
        else if (Placement == TabPlacement.Integrated && effectivePlacement == TabPlacement.Above &&
                 !WindowReparentingService.CanSafelyIntegrate(childHwnd, out string reason))
        {
            fallbackNote = $" ({reason})";
        }

        GetClientRect(Handle, out var rect);
        GetContentBounds(
            Math.Max(100, rect.Right - rect.Left),
            Math.Max(80, rect.Bottom - rect.Top),
            out int contentLeft, out int contentTop, out int contentWidth, out int contentHeight);

        var result = _reparenting.ReparentIntoHost(
            childHwnd,
            Handle,
            effectivePlacement,
            contentLeft,
            contentTop,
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
            // Snapshot the previously visible tab right before adding and switching to the new tab.
            if (_tabs.Count > 0 && _activeIndex >= 0 && _activeIndex < _tabs.Count)
                CacheActiveTabThumbnail();
            _tabs.Add(result.Snapshot);
            _tracking.Track(childHwnd);
            PanicRestoreService.Shared.Track(result.Snapshot);
            _activeIndex = _tabs.Count - 1;
            LayoutTabs();
            // Some apps (WebView2/Chromium like WhatsApp, WinUI 3 like Notepad) paint blank
            // right after reparenting until a resize/redraw cycle happens. Force hide/show,
            // a 1px layout nudge, and a full RedrawWindow so content appears immediately.
            if (!result.Snapshot.IsOverlay)
            {
                ShowWindow(childHwnd, 0 /* SW_HIDE */);
                LayoutTabs();
                NudgeChildRedraw(childHwnd);
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(180);
                    if (!_disposed && Handle != IntPtr.Zero && WindowReparentingService.IsWindowAlive(childHwnd))
                    {
                        NudgeChildRedraw(childHwnd);
                    }
                });
            }
            TaskbarButtonService.Shared.ApplyGroupButtons(Handle, _tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
            UpdateHostTitle();
            InvalidateRect(Handle, IntPtr.Zero, false);
            TabsChanged?.Invoke(this, EventArgs.Empty);
            FocusActiveTab();
            if (result.Snapshot.IsOverlay && WindowReparentingService.IsUwpFrameClass(result.Snapshot.ClassName))
                ScheduleUwpOverlayRepaint(childHwnd);
        }

        return result;
    }

    /// <summary>
    /// UWP frames can paint blank right after they are shown as a docked overlay.
    /// Re-show them like a tab switch after a short delay so content paints at once.
    /// </summary>
    private void ScheduleUwpOverlayRepaint(IntPtr childHwnd)
    {
        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            NudgeUwpOverlayRedraw(childHwnd);
            return;
        }
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(180);
            dq.TryEnqueue(() => NudgeUwpOverlayRedraw(childHwnd));
        });
    }

    private void NudgeUwpOverlayRedraw(IntPtr childHwnd)
    {
        if (_disposed || Handle == IntPtr.Zero || !WindowReparentingService.IsWindowAlive(childHwnd)) return;
        if (_activeIndex < 0 || _activeIndex >= _tabs.Count) return;
        var active = _tabs[_activeIndex];
        if (active.Handle != childHwnd.ToInt64() || !active.IsOverlay) return;
        if (!WindowReparentingService.IsUwpFrameClass(active.ClassName)) return;
        IntPtr fg = GetForegroundWindow();
        if (fg != childHwnd && fg != Handle) return;
        if (!GetClientRect(Handle, out var client)) return;

        int clientW = Math.Max(100, client.Right - client.Left);
        int clientH = Math.Max(80, client.Bottom - client.Top);
        GetContentBounds(clientW, clientH, out int left, out int top, out int width, out int height);
        var cutout = GetSidebarOverlayCutout(clientW, clientH);
        _suppressChildSync = true;
        try
        {
            ShowWindow(childHwnd, 0 /* SW_HIDE */);
            WindowReparentingService.PositionOverlayInHost(childHwnd, Handle, left, top, width, height, true, cutout);
            WindowReparentingService.PositionOverlayInHost(childHwnd, Handle, left, top, width + 1, height, true, cutout);
            WindowReparentingService.PositionOverlayInHost(childHwnd, Handle, left, top, width, height, true, cutout);
        }
        finally { _suppressChildSync = false; }
        RedrawWindow(childHwnd, IntPtr.Zero, IntPtr.Zero,
            0x0400 | 0x0001 | 0x0004 | 0x0080 | 0x0100);
        if (GetForegroundWindow() != childHwnd)
            SetForegroundWindow(childHwnd);
    }

    private void NudgeChildRedraw(IntPtr childHwnd)
    {
        if (childHwnd == IntPtr.Zero || !WindowReparentingService.IsWindowAlive(childHwnd)) return;
        try
        {
            if (GetClientRect(Handle, out var rect))
            {
                int clientW = Math.Max(100, rect.Right - rect.Left);
                int clientH = Math.Max(80, rect.Bottom - rect.Top);
                GetContentBounds(clientW, clientH, out int left, out int top, out int width, out int height);
                bool replaceNative = ServiceContainer.Settings.TabGroups.NativeTabs == NativeTabHandling.Replace;
                string cls = WindowReparentingService.GetWindowClassName(childHwnd);
                int crop = replaceNative && WindowReparentingService.IsNativeTabbedWindowClass(cls)
                    ? Math.Max(32, 40 * (int)GetHostDpi() / 96)
                    : 0;
                var cutout = GetSidebarOverlayCutout(clientW, clientH);
                _suppressChildSync = true;
                try
                {
                    WindowReparentingService.PositionChildInHost(childHwnd, left, top, width + 1, height, true, crop, cutout);
                    WindowReparentingService.PositionChildInHost(childHwnd, left, top, width, height, true, crop, cutout);
                }
                finally { _suppressChildSync = false; }
            }
            RedrawWindow(childHwnd, IntPtr.Zero, IntPtr.Zero,
                0x0400 /* RDW_FRAME */ | 0x0001 /* RDW_INVALIDATE */ | 0x0004 /* RDW_ERASE */ |
                0x0080 /* RDW_ALLCHILDREN */ | 0x0100 /* RDW_UPDATENOW */);
        }
        catch { }
    }

    private void CacheActiveTabThumbnail()
    {
        if (!ServiceContainer.Settings.TabGroups.ShowPreviewOnHover) return;
        if (_activeIndex < 0 || _activeIndex >= _tabs.Count) return;
        var tab = _tabs[_activeIndex];
        var (bmp, w, h) = TabPreviewFlyout.CaptureScaledThumbnail(new IntPtr(tab.Handle));
        if (bmp == IntPtr.Zero) return;
        RemoveCachedThumbnail(tab.Handle);
        _tabThumbnails[tab.Handle] = (bmp, w, h);
    }

    private void RemoveCachedThumbnail(long handle)
    {
        if (_tabThumbnails.TryGetValue(handle, out var old))
        {
            _tabThumbnails.Remove(handle);
            if (old.Bitmap != IntPtr.Zero) DeleteObject(old.Bitmap);
        }
    }

    private void ClearThumbnailCache()
    {
        foreach (var entry in _tabThumbnails.Values)
        {
            if (entry.Bitmap != IntPtr.Zero) DeleteObject(entry.Bitmap);
        }
        _tabThumbnails.Clear();
    }

    public void SwitchToTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        if (index != _activeIndex)
            CacheActiveTabThumbnail();
        _activeIndex = index;
        LayoutTabs();
        TaskbarButtonService.Shared.ApplyGroupButtons(Handle, _tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
        UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
        FocusActiveTab();
        if (_activeIndex >= 0 && _activeIndex < _tabs.Count)
        {
            var active = _tabs[_activeIndex];
            if (active.IsOverlay && WindowReparentingService.IsUwpFrameClass(active.ClassName))
                ScheduleUwpOverlayRepaint(new IntPtr(active.Handle));
        }
    }

    public void DetachTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        var snap = _tabs[index];
        _tabs.RemoveAt(index);
        _tracking.Untrack(new IntPtr(snap.Handle));
        PanicRestoreService.Shared.Untrack(snap.Handle);
        RemoveCachedThumbnail(snap.Handle);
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
        // File Explorer and other apps swap their HICON when navigating between views/tabs.
        InvalidateTabIcon(e.Handle.ToInt64());
        if (idx == _activeIndex) UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void OnTrackedMoveSizeStarted(object? sender, IntPtr hWnd)
    {
        if (_disposed || _suppressChildSync || Handle == IntPtr.Zero) return;
        if (_activeIndex < 0 || _activeIndex >= _tabs.Count) return;
        if (_tabs[_activeIndex].Handle != hWnd.ToInt64()) return;
        _draggingChildHwnd = hWnd;
    }

    private void OnTrackedLocationChanged(object? sender, IntPtr hWnd)
    {
        if (_disposed || _suppressChildSync || Handle == IntPtr.Zero) return;
        if (_activeIndex < 0 || _activeIndex >= _tabs.Count) return;
        var active = _tabs[_activeIndex];
        if (active.Handle != hWnd.ToInt64()) return;

        // Child window minimized directly -> restore it inside host and minimize the parent instead.
        if (IsIconic(hWnd))
        {
            ForwardMinimizeToHost(hWnd);
            return;
        }

        // Child window maximized directly -> restore child bounds and maximize/restore the parent instead.
        if (IsZoomed(hWnd))
        {
            _suppressChildSync = true;
            try
            {
                ShowWindow(hWnd, 9 /* SW_RESTORE */);
                ShowWindow(Handle, IsHostMaximized() ? 9 /* SW_RESTORE */ : 3 /* SW_MAXIMIZE */);
            }
            finally { _suppressChildSync = false; }
            LayoutTabs();
            return;
        }

        if (!GetClientRect(Handle, out var client) || !GetWindowRect(Handle, out var hostRect) || !GetWindowRect(hWnd, out var childRect))
            return;

        int clientW = Math.Max(100, client.Right - client.Left);
        int clientH = Math.Max(80, client.Bottom - client.Top);
        GetContentBounds(clientW, clientH, out int left, out int top, out int width, out int height);

        bool replaceNative = ServiceContainer.Settings.TabGroups.NativeTabs == NativeTabHandling.Replace;
        bool hideNativeTabs = !active.IsOverlay &&
            replaceNative &&
            WindowReparentingService.IsNativeTabbedWindowClass(active.ClassName);
        int nativeTabCrop = hideNativeTabs ? Math.Max(32, 40 * (int)GetHostDpi() / 96) : 0;

        var expectedClientTopLeft = new POINT { X = left, Y = top - nativeTabCrop };
        ClientToScreen(Handle, ref expectedClientTopLeft);

        int dx = childRect.Left - expectedClientTopLeft.X;
        int dy = childRect.Top - expectedClientTopLeft.Y;
        if (Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2)
        {
            // Keep child flush if it only resized inside the host.
            int childW = childRect.Right - childRect.Left;
            int childH = childRect.Bottom - childRect.Top;
            int expectedH = height + nativeTabCrop;
            if (Math.Abs(childW - width) > 4 || Math.Abs(childH - expectedH) > 4)
                LayoutTabs();
            return;
        }

        if (_draggingChildHwnd == hWnd || active.IsOverlay)
        {
            // Forward the drag delta to the parent host window so moving the child's
            // title bar naturally moves the entire grouped window. Docked overlay tabs
            // (Office/UWP) are top-level windows, so always forward their drag.
            _suppressChildSync = true;
            try
            {
                if (IsHostMaximized())
                {
                    ShowWindow(Handle, 9 /* SW_RESTORE */);
                    GetWindowRect(Handle, out hostRect);
                }
                SetWindowPos(
                    Handle,
                    IntPtr.Zero,
                    hostRect.Left + dx,
                    hostRect.Top + dy,
                    0,
                    0,
                    0x0001 | 0x0004 | 0x0010 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
            }
            finally { _suppressChildSync = false; }
            LayoutTabs();
        }
    }

    private void OnTrackedMinimizeStarted(object? sender, IntPtr hWnd)
    {
        if (_disposed || _suppressChildSync || Handle == IntPtr.Zero) return;
        int idx = _tabs.FindIndex(t => t.Handle == hWnd.ToInt64());
        if (idx < 0) return;
        ForwardMinimizeToHost(hWnd);
    }

    private void ForwardMinimizeToHost(IntPtr childHwnd)
    {
        _suppressChildSync = true;
        try
        {
            if (IsIconic(childHwnd))
                ShowWindow(childHwnd, 9 /* SW_RESTORE */);
            ShowWindow(Handle, 6 /* SW_MINIMIZE */);
        }
        finally { _suppressChildSync = false; }
        LayoutTabs();
    }

    private void OnTrackedMoveSizeEnded(object? sender, IntPtr hWnd)
    {
        if (_draggingChildHwnd == hWnd)
            _draggingChildHwnd = IntPtr.Zero;
        if (_disposed || Handle == IntPtr.Zero) return;
        int idx = _tabs.FindIndex(t => t.Handle == hWnd.ToInt64());
        if (idx < 0) return;
        // Snap the child back flush into the host area whenever move/resize ends.
        LayoutTabs();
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

    private void InvalidateTabIcon(long handle)
    {
        if (_tabIcons.TryGetValue(handle, out var entry))
        {
            if (entry.Owned && entry.Icon != IntPtr.Zero)
                DestroyIcon(entry.Icon);
            _tabIcons.Remove(handle);
        }
    }

    private IntPtr GetTabIcon(ReparentedWindowSnapshot tab)
    {
        long now = Environment.TickCount64;
        if (_tabIcons.TryGetValue(tab.Handle, out var cached))
        {
            // Keep extracted exe fallback only briefly when no live HICON was available;
            // re-query live window icons periodically so dynamic icons (e.g. File Explorer
            // folder icons, browser tab icons) never stay stale or point at destroyed HICONs.
            if (cached.Icon != IntPtr.Zero && now - cached.Tick < 400)
                return cached.Icon;
        }

        IntPtr hChild = new(tab.Handle);
        IntPtr icon = IntPtr.Zero;
        bool owned = false;

        if (WindowReparentingService.IsWindowAlive(hChild))
        {
            SendMessageTimeoutW(hChild, WM_GETICON, new IntPtr(ICON_SMALL2), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(hChild, WM_GETICON, new IntPtr(ICON_SMALL), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(hChild, WM_GETICON, new IntPtr(ICON_BIG), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(hChild, GCLP_HICONSM);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(hChild, GCLP_HICON);
        }

        if (icon == IntPtr.Zero && WindowReparentingService.IsUwpFrameClass(tab.ClassName))
        {
            icon = WindowReparentingService.ResolveUwpIcon(hChild, small: true, out owned);
        }

        if (icon == IntPtr.Zero && cached.Icon != IntPtr.Zero && cached.Owned)
        {
            // Reuse existing owned exe fallback icon instead of re-extracting from disk.
            _tabIcons[tab.Handle] = (cached.Icon, true, now);
            return cached.Icon;
        }

        if (icon == IntPtr.Zero && tab.ProcessId > 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById(tab.ProcessId);
                string? exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    IntPtr[] small = new IntPtr[1];
                    IntPtr[] large = new IntPtr[1];
                    uint extracted = ExtractIconExW(exePath, 0, large, small, 1);
                    if (extracted > 0)
                    {
                        if (small[0] != IntPtr.Zero)
                        {
                            icon = small[0];
                            owned = true;
                            if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                        }
                        else if (large[0] != IntPtr.Zero)
                        {
                            icon = large[0];
                            owned = true;
                        }
                    }
                }
            }
            catch { }
        }

        if (cached.Owned && cached.Icon != IntPtr.Zero && cached.Icon != icon)
            DestroyIcon(cached.Icon);

        _tabIcons[tab.Handle] = (icon, owned, now);
        return icon;
    }

    private void ClearIconCache()
    {
        foreach (var entry in _tabIcons.Values)
        {
            if (entry.Owned && entry.Icon != IntPtr.Zero)
                DestroyIcon(entry.Icon);
        }
        _tabIcons.Clear();
        if (_compositeIcon != IntPtr.Zero)
        {
            DestroyIcon(_compositeIcon);
            _compositeIcon = IntPtr.Zero;
        }
    }

    private IntPtr BuildCompositeTaskbarIcon()
    {
        try
        {
            int count = Math.Min(4, _tabs.Count);
            if (count <= 1) return IntPtr.Zero;

            using var bmp = new System.Drawing.Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                const int cell = 16;
                for (int i = 0; i < count; i++)
                {
                    IntPtr icon = GetTabIcon(_tabs[i]);
                    if (icon == IntPtr.Zero) continue;
                    using var appIcon = System.Drawing.Icon.FromHandle(icon);
                    using var appBmp = appIcon.ToBitmap();
                    int col = i % 2;
                    int row = i / 2;
                    g.DrawImage(appBmp, new System.Drawing.Rectangle(col * cell, row * cell, cell, cell));
                }
            }
            return bmp.GetHicon();
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static bool IsReplacingNativeTabs(ReparentedWindowSnapshot tab) =>
        ServiceContainer.Settings.TabGroups.NativeTabs == NativeTabHandling.Replace &&
        WindowReparentingService.IsNativeTabbedWindowClass(tab.ClassName);

    private void CloseAllTabs()
    {
        var handles = new List<IntPtr>();
        foreach (var tab in _tabs) handles.Add(new IntPtr(tab.Handle));
        foreach (var hwnd in handles)
        {
            if (WindowReparentingService.IsWindowAlive(hwnd))
                PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public const uint WM_APP_RENAME_TAB = 0x8001;
    public const uint WM_APP_ATTACH_HWND = 0x8002;

    private static string GetTabDisplayLabel(ReparentedWindowSnapshot tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.CustomTitle))
            return tab.CustomTitle!;
        return string.IsNullOrWhiteSpace(tab.WindowTitle)
            ? tab.ProcessName
            : tab.WindowTitle;
    }

    public void RequestRenameActiveTab()
    {
        if (_disposed || Handle == IntPtr.Zero || _tabs.Count == 0) return;
        PostMessageW(Handle, WM_APP_RENAME_TAB, IntPtr.Zero, IntPtr.Zero);
    }

    public void SetTabCustomTitle(IntPtr hWnd, string? customTitle)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        int idx = _tabs.FindIndex(t => t.Handle == hWnd.ToInt64());
        if (idx < 0) return;
        _tabs[idx].CustomTitle = string.IsNullOrWhiteSpace(customTitle) ? null : customTitle.Trim();
        if (idx == _activeIndex) UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void PromptRenameActiveTab() => PromptRenameTab(_activeIndex);

    private void PromptRenameTab(int index)
    {
        if (_disposed || Handle == IntPtr.Zero || index < 0 || index >= _tabs.Count) return;
        var tab = _tabs[index];
        string current = GetTabDisplayLabel(tab);
        var (accepted, reset, newTitle) = RenameTabDialog.Show(Handle, current, tab.WindowTitle);
        if (!accepted) return;

        tab.CustomTitle = reset || string.IsNullOrWhiteSpace(newTitle) ? null : newTitle;
        if (index == _activeIndex) UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateHostTitle()
    {
        if (Handle == IntPtr.Zero) return;
        string title = _tabs.Count > 0 && _activeIndex < _tabs.Count
            ? $"{GetTabDisplayLabel(_tabs[_activeIndex])} — Tab Group ({_tabs.Count}) [Beta]"
            : "AppLock Tab Group (Beta)";
        // Keep the real title for the taskbar and Alt+Tab. HideCaptionText only
        // suppresses the caption text painted in the host title bar.
        SetWindowTextW(Handle, title);

        if (_tabs.Count > 0 && _activeIndex >= 0 && _activeIndex < _tabs.Count)
        {
            IntPtr activeIcon = GetTabIcon(_tabs[_activeIndex]);
            if (ServiceContainer.Settings.TabGroups.TaskbarButtons == TaskbarButtonMode.ShowCombined && _tabs.Count > 1)
            {
                IntPtr composite = BuildCompositeTaskbarIcon();
                if (composite != IntPtr.Zero)
                {
                    if (_compositeIcon != IntPtr.Zero) DestroyIcon(_compositeIcon);
                    _compositeIcon = composite;
                    activeIcon = composite;
                }
            }
            else if (_compositeIcon != IntPtr.Zero)
            {
                DestroyIcon(_compositeIcon);
                _compositeIcon = IntPtr.Zero;
            }
            if (activeIcon != IntPtr.Zero)
            {
                SendMessageW(Handle, WM_SETICON, new IntPtr(ICON_SMALL), activeIcon);
                SendMessageW(Handle, WM_SETICON, new IntPtr(ICON_BIG), activeIcon);
            }
        }
    }

    private void LayoutTabs()
    {
        if (Handle == IntPtr.Zero) return;
        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);
        int clientH = Math.Max(80, rect.Bottom - rect.Top);
        GetContentBounds(clientW, clientH, out int left, out int top, out int width, out int height);

        bool replaceNative = ServiceContainer.Settings.TabGroups.NativeTabs == NativeTabHandling.Replace;
        int nativeTabCrop = Math.Max(32, 40 * (int)GetHostDpi() / 96);
        var cutout = GetSidebarOverlayCutout(clientW, clientH);
        _suppressChildSync = true;
        try
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool visible = i == _activeIndex;
                var tab = _tabs[i];
                if (tab.IsOverlay)
                {
                    WindowReparentingService.PositionOverlayInHost(new IntPtr(tab.Handle), Handle, left, top, width, height, visible, cutout);
                }
                else
                {
                    // Hide the native Explorer/Notepad tab row only in Replace mode.
                    // In "Do not replace tabs" mode, native tabs stay visible even when
                    // default placement is Integrated.
                    bool hideNativeTabs = replaceNative &&
                        WindowReparentingService.IsNativeTabbedWindowClass(tab.ClassName);
                    int crop = hideNativeTabs ? nativeTabCrop : 0;
                    WindowReparentingService.PositionChildInHost(new IntPtr(tab.Handle), left, top, width, height, visible, crop, cutout);
                }
            }
        }
        finally
        {
            _suppressChildSync = false;
        }
    }

    private uint GetHostDpi()
    {
        try { return GetDpiForWindow(Handle); }
        catch { return 96; }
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
        _tracking.MoveSizeStarted -= OnTrackedMoveSizeStarted;
        _tracking.MoveSizeEnded -= OnTrackedMoveSizeEnded;
        _tracking.WindowLocationChanged -= OnTrackedLocationChanged;
        _tracking.WindowMinimizeStarted -= OnTrackedMinimizeStarted;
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
        ReleaseMouseHookIfUnused();
        GroupClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gives this group window its own AppUserModelID so Windows shows a separate taskbar
    /// button for each group, not one shared AppLock button.
    /// </summary>
    private void ApplyGroupAppUserModelId()
    {
        try
        {
            Guid iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(Handle, ref iid, out IPropertyStore? store) != 0 || store == null)
                return;
            var key = new PROPERTYKEY
            {
                fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                pid = 5
            };
            var pv = new PROPVARIANT
            {
                vt = 31, // VT_LPWSTR
                ptr = Marshal.StringToCoTaskMemUni($"AppLock.TabGroup.{Id}")
            };
            try
            {
                store.SetValue(ref key, ref pv);
                store.Commit();
            }
            finally
            {
                Marshal.FreeCoTaskMem(pv.ptr);
                Marshal.ReleaseComObject(store);
            }
        }
        catch { }
    }

    private void ApplyDarkWindowFrame()
    {
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int captionColor = 0x001E1E1E; // #1E1E1E in BGR
            DwmSetWindowAttribute(Handle, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            int textColor = 0x00EAEAEA;
            DwmSetWindowAttribute(Handle, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
            // Windows 11 rounded corners for the custom caption frame.
            int cornerPref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref cornerPref, sizeof(int));
            // Thin dark border around the rounded window.
            int borderColor = 0x00404040;
            DwmSetWindowAttribute(Handle, 34 /* DWMWA_BORDER_COLOR */, ref borderColor, sizeof(int));
        }
        catch { }
    }

    private static void FillClientBackground(IntPtr hwnd, IntPtr hdc)
    {
        if (hwnd == IntPtr.Zero || hdc == IntPtr.Zero) return;
        if (!GetClientRect(hwnd, out var rc)) return;
        bool bar = ServiceContainer.Settings.TabGroups.BackgroundBar;
        IntPtr brush = CreateSolidBrush(bar ? 0x001E1E1Eu : 0x00171717u);
        FillRect(hdc, ref rc, brush);
        DeleteObject(brush);
    }

    private void DrawCaptionButtons(IntPtr hdc, int captionHeight)
    {
        uint glyphFormat = 0x00000025; // DT_CENTER | DT_VCENTER | DT_SINGLELINE
        if (_hoveredClose)
        {
            IntPtr b = CreateSolidBrush(0x001C2BC4u); // #C42B1C
            FillRect(hdc, ref _closeRect, b);
            DeleteObject(b);
        }
        else if (_hoveredMax)
        {
            IntPtr b = CreateSolidBrush(0x0038383Au);
            FillRect(hdc, ref _maxRect, b);
            DeleteObject(b);
        }
        else if (_hoveredMin)
        {
            IntPtr b = CreateSolidBrush(0x0038383Au);
            FillRect(hdc, ref _minRect, b);
            DeleteObject(b);
        }

        if (_fontCaption != IntPtr.Zero) SelectObject(hdc, _fontCaption);
        string closeGlyph = "\uE8BB";
        string maxGlyph = IsHostMaximized() ? "\uE923" : "\uE922";
        string minGlyph = "\uE921";

        SetTextColor(hdc, _hoveredClose ? 0x00FFFFFFu : 0x00E0E0E0u);
        DrawTextW(hdc, closeGlyph, closeGlyph.Length, ref _closeRect, glyphFormat);
        SetTextColor(hdc, 0x00E0E0E0u);
        DrawTextW(hdc, maxGlyph, maxGlyph.Length, ref _maxRect, glyphFormat);
        DrawTextW(hdc, minGlyph, minGlyph.Length, ref _minRect, glyphFormat);
    }

    private void DrawRoundedRect(IntPtr hdc, RECT r, int radius, uint fillBgr, uint borderBgr)
    {
        IntPtr brush = CreateSolidBrush(fillBgr);
        IntPtr pen = CreatePen(PS_SOLID, 1, borderBgr);
        IntPtr oldBrush = SelectObject(hdc, brush);
        IntPtr oldPen = SelectObject(hdc, pen);
        RoundRect(hdc, r.Left, r.Top, r.Right, r.Bottom, radius, radius);
        SelectObject(hdc, oldBrush);
        SelectObject(hdc, oldPen);
        DeleteObject(brush);
        DeleteObject(pen);
    }

    private void DrawPinToggleIcon(IntPtr hdc, RECT btn, bool pinned, bool hovered, uint accentColor)
    {
        DrawRoundedRect(hdc, btn, 6, hovered ? 0x00454545u : 0x002E2E2Eu, hovered ? 0x00606060u : 0x003D3D3Du);
        // Segoe MDL2 Assets: E718 = Pin (points left), E77A = Unpin (points down).
        // Rotate each glyph 45 degrees so both needles point to the bottom-left corner.
        bool useUnpinGlyph = pinned;
        string glyph = useUnpinGlyph ? "\uE77A" : "\uE718";
        uint color = hovered ? 0x00FFFFFFu : (pinned ? accentColor : 0x00CCCCCCu);
        SetTextColor(hdc, color);
        IntPtr oldFont = _fontPin != IntPtr.Zero ? SelectObject(hdc, _fontPin) : IntPtr.Zero;
        int cx = (btn.Left + btn.Right) / 2;
        int cy = (btn.Top + btn.Bottom) / 2;
        int oldMode = SetGraphicsMode(hdc, GM_ADVANCED);
        bool rotated = false;
        if (oldMode != 0)
        {
            const float c = 0.70710678f;
            // E718 turns counterclockwise; E77A turns clockwise.
            float s = useUnpinGlyph ? -0.70710678f : 0.70710678f;
            var xf = new XFORM
            {
                eM11 = c,
                eM12 = -s,
                eM21 = s,
                eM22 = c,
                eDx = cx - cx * c - cy * s,
                eDy = cy + cx * s - cy * c
            };
            rotated = SetWorldTransform(hdc, ref xf);
        }
        var rect = btn;
        DrawTextW(hdc, glyph, glyph.Length, ref rect, 0x00000025 | 0x00000800);
        if (rotated)
        {
            var identity = new XFORM { eM11 = 1, eM12 = 0, eM21 = 0, eM22 = 1, eDx = 0, eDy = 0 };
            SetWorldTransform(hdc, ref identity);
        }
        if (oldMode != 0) SetGraphicsMode(hdc, oldMode);
        if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
    }

    private void DrawOrientToggleIcon(IntPtr hdc, RECT btn, bool toVertical, bool hovered)
    {
        DrawRoundedRect(hdc, btn, 6, hovered ? 0x00454545u : 0x002E2E2Eu, hovered ? 0x00606060u : 0x003D3D3Du);
        IntPtr pen = CreatePen(PS_SOLID, 1, 0x00E0E0E0u);
        IntPtr oldPen = SelectObject(hdc, pen);
        IntPtr oldBrush = SelectObject(hdc, GetStockObject(5)); // HOLLOW_BRUSH

        int cx = (btn.Left + btn.Right) / 2;
        int cy = (btn.Top + btn.Bottom) / 2;
        var box = new RECT { Left = cx - 7, Top = cy - 6, Right = cx + 7, Bottom = cy + 6 };
        Rectangle(hdc, box.Left, box.Top, box.Right, box.Bottom);

        if (toVertical)
        {
            // Draw left vertical pane divider line inside mini window
            MoveToEx(hdc, box.Left + 4, box.Top, IntPtr.Zero);
            LineTo(hdc, box.Left + 4, box.Bottom);
        }
        else
        {
            // Draw top horizontal strip line inside mini window
            MoveToEx(hdc, box.Left, box.Top + 4, IntPtr.Zero);
            LineTo(hdc, box.Right, box.Top + 4);
        }

        SelectObject(hdc, oldBrush);
        SelectObject(hdc, oldPen);
        DeleteObject(pen);
    }

    private void DetachTabToCursor(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        var snap = _tabs[index];
        GetCursorPos(out var pt);
        int origW = Math.Max(420, snap.OriginalRight - snap.OriginalLeft);
        int origH = Math.Max(300, snap.OriginalBottom - snap.OriginalTop);

        _tabs.RemoveAt(index);
        _tracking.Untrack(new IntPtr(snap.Handle));
        PanicRestoreService.Shared.Untrack(snap.Handle);
        RemoveCachedThumbnail(snap.Handle);
        TaskbarButtonService.Shared.RestoreTab(new IntPtr(snap.Handle));
        _reparenting.RestoreWindow(snap);

        // Place the detached window right where the user dropped it.
        var hChild = new IntPtr(snap.Handle);
        if (WindowReparentingService.IsWindowAlive(hChild))
        {
            SetWindowPos(hChild, IntPtr.Zero, pt.X - Math.Min(160, origW / 3), pt.Y - 18, origW, origH, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }

        if (_tabs.Count == 0)
        {
            Dispose();
            return;
        }

        _activeIndex = Math.Clamp(_activeIndex, 0, _tabs.Count - 1);
        LayoutTabs();
        TaskbarButtonService.Shared.ApplyGroupButtons(Handle, _tabs, _activeIndex, ServiceContainer.Settings.TabGroups.TaskbarButtons);
        UpdateHostTitle();
        InvalidateRect(Handle, IntPtr.Zero, false);
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) KillTimer(Handle, SidebarAnimTimerId);
        if (Handle != IntPtr.Zero) KillTimer(Handle, HoverPollTimerId);
        _sidebarAnimating = false;
        if (_disposed) return;
        _disposed = true;
        _tracking.WindowTitleChanged -= OnTrackedTitleChanged;
        _tracking.WindowDestroyed -= OnTrackedWindowDestroyed;
        _tracking.ForegroundChanged -= OnForegroundChanged;
        _tracking.MoveSizeStarted -= OnTrackedMoveSizeStarted;
        _tracking.MoveSizeEnded -= OnTrackedMoveSizeEnded;
        _tracking.WindowLocationChanged -= OnTrackedLocationChanged;
        _tracking.WindowMinimizeStarted -= OnTrackedMinimizeStarted;
        PanicRestoreService.Shared.UnregisterHostCloseCallback(_panicCloseCallback);
        RestoreAllHostedTabs();

        if (_fontRegular != IntPtr.Zero) { DeleteObject(_fontRegular); _fontRegular = IntPtr.Zero; }
        if (_fontSemibold != IntPtr.Zero) { DeleteObject(_fontSemibold); _fontSemibold = IntPtr.Zero; }
        if (_fontCaption != IntPtr.Zero) { DeleteObject(_fontCaption); _fontCaption = IntPtr.Zero; }
        if (_fontPin != IntPtr.Zero) { DeleteObject(_fontPin); _fontPin = IntPtr.Zero; }
        ClearIconCache();
        ClearThumbnailCache();
        _previewFlyout?.Dispose();
        _previewFlyout = null;
        _buttonTooltip?.Dispose();
        _buttonTooltip = null;

        if (Handle != IntPtr.Zero)
        {
            IntPtr h = Handle;
            Handle = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        ReleaseMouseHookIfUnused();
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
            // Fill the whole client area first. Uncovered pixels during resize then
            // show the dark background instead of stale trails.
            FillClientBackground(Handle, hdc);
            _tabRects.Clear();
            _orientToggleRect = default;
            _collapseToggleRect = default;
            _addTabRect = default;
            _tabMenuRect = default;
            _closeAllRect = default;
            _minRect = default;
            _maxRect = default;
            _closeRect = default;

            var settings = ServiceContainer.Settings.TabGroups;
            uint bgColor = settings.BackgroundBar ? 0x001E1E1Eu : 0x00171717u;
            uint accentColor = GetActiveAccentColorBgr();
            SetBkMode(hdc, TRANSPARENT);
            IntPtr oldFont = _fontRegular != IntPtr.Zero ? SelectObject(hdc, _fontRegular) : IntPtr.Zero;

            try
            {
                if (Orientation == TabOrientation.Vertical)
                {
                    PaintVerticalSidebar(hdc, width, height, bgColor, accentColor, settings);
                    return;
                }

                bool tabsVisible = TabStripHeight > 0;
                int stripHeight = tabsVisible ? TabStripHeight : CaptionFallbackHeight;

                var stripRect = new RECT { Left = 0, Top = 0, Right = width, Bottom = stripHeight };
                IntPtr bgBrush = CreateSolidBrush(bgColor);
                FillRect(hdc, ref stripRect, bgBrush);

                // Paint thin outer resize frame borders when restored so edges look clean and remain grabbable.
                if (!IsHostMaximized())
                {
                    var leftFrame = new RECT { Left = 0, Top = stripHeight, Right = 4, Bottom = height };
                    var rightFrame = new RECT { Left = Math.Max(0, width - 4), Top = stripHeight, Right = width, Bottom = height };
                    var bottomFrame = new RECT { Left = 0, Top = Math.Max(0, height - 4), Right = width, Bottom = height };
                    FillRect(hdc, ref leftFrame, bgBrush);
                    FillRect(hdc, ref rightFrame, bgBrush);
                    FillRect(hdc, ref bottomFrame, bgBrush);
                }
                DeleteObject(bgBrush);

                // Caption buttons on the merged title bar row.
                int captionButtonsWidth = CaptionButtonWidth * 3;
                _closeRect = new RECT { Left = width - CaptionButtonWidth, Top = 0, Right = width, Bottom = stripHeight };
                _maxRect = new RECT { Left = width - CaptionButtonWidth * 2, Top = 0, Right = width - CaptionButtonWidth, Bottom = stripHeight };
                _minRect = new RECT { Left = width - captionButtonsWidth, Top = 0, Right = width - CaptionButtonWidth * 2, Bottom = stripHeight };
                DrawCaptionButtons(hdc, stripHeight);

                // Subtle bottom border line separating strip from hosted child
                if (!(settings.HideIntegratedUnderline && Placement == TabPlacement.Integrated))
                {
                    var bottomLine = new RECT { Left = 0, Top = stripHeight - 1, Right = width, Bottom = stripHeight };
                    IntPtr lineBrush = CreateSolidBrush(0x00333333u);
                    FillRect(hdc, ref bottomLine, lineBrush);
                    DeleteObject(lineBrush);
                }

                if (!tabsVisible)
                {
                    // Tabs are hidden: show the window title in the caption row instead.
                    if (_fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
                    SetTextColor(hdc, 0x00EAEAEAu);
                    if (!settings.HideCaptionText)
                    {
                        string capTitle = _tabs.Count > 0 && _activeIndex >= 0 && _activeIndex < _tabs.Count
                            ? _tabs[_activeIndex].WindowTitle
                            : "Tab Group";
                        if (capTitle.Length > 60) capTitle = capTitle[..57] + "...";
                        var capText = new RECT { Left = 12, Top = 0, Right = Math.Max(40, width - captionButtonsWidth - 6), Bottom = stripHeight };
                        DrawTextW(hdc, capTitle, capTitle.Length, ref capText, 0x00008824);
                    }
                    return;
                }

                // Per-group orientation toggle button (vector icon — never missing glyph box)
                int toggleSize = Math.Min(28, stripHeight - 8);
                _orientToggleRect = new RECT
                {
                    Left = Math.Max(6, width - captionButtonsWidth - toggleSize - 8),
                    Top = (stripHeight - toggleSize) / 2,
                    Right = Math.Max(34, width - captionButtonsWidth - 8),
                    Bottom = (stripHeight + toggleSize) / 2
                };
                DrawOrientToggleIcon(hdc, _orientToggleRect, toVertical: true, hovered: _hoveredOrientToggle);

                bool showCloseAll = settings.ShowCloseAllButton;
                _closeAllRect = default;
                if (showCloseAll)
                {
                    int closeAllSize = Math.Min(28, stripHeight - 8);
                    _closeAllRect = new RECT
                    {
                        Left = _orientToggleRect.Left - closeAllSize - 6,
                        Top = (stripHeight - closeAllSize) / 2,
                        Right = _orientToggleRect.Left - 6,
                        Bottom = (stripHeight + closeAllSize) / 2
                    };
                    if (_hoveredCloseAll)
                        DrawRoundedRect(hdc, _closeAllRect, settings.SquareTabs ? 0 : 6, 0x0038383Au, 0x00505054u);
                    if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
                    SetTextColor(hdc, _hoveredCloseAll ? 0x00FFFFFFu : 0x00CCCCCCu);
                    DrawTextW(hdc, "×", 1, ref _closeAllRect, 0x00000025);
                }

                // Right-side controls boundary so tabs & "+" NEVER overlap close-all "×" or toggle button.
                int rightControlsLeft = showCloseAll ? _closeAllRect.Left : _orientToggleRect.Left;
                int addBtnSize = Math.Min(28, stripHeight - 8);
                int addReserve = settings.HideNewTabArrow ? 0 : (addBtnSize + 10);
                int tabAreaLeft = 8;
                int maxTabAreaRight = Math.Max(tabAreaLeft, rightControlsLeft - addReserve - 6);
                bool hideSingleTab = settings.HideSingleTab && _tabs.Count == 1 && !IsReplacingNativeTabs(_tabs[0]);
                int tabRadius = settings.SquareTabs ? 0 : 8;

                // Measure total width of all tabs for horizontal scrolling.
                var tabWidths = new List<int>(_tabs.Count);
                int totalTabsWidth = 0;
                for (int i = 0; i < _tabs.Count && !hideSingleTab; i++)
                {
                    string lbl = GetTabDisplayLabel(_tabs[i]);
                    if (lbl.Length > 30) lbl = lbl[..27] + "...";
                    int tw = settings.VariableTabWidth
                        ? Math.Min(240, Math.Max(130, lbl.Length * 7 + TabPaddingX * 2 + CloseGlyphWidth + (settings.ShowTabIcons ? 20 : 0)))
                        : 168;
                    tabWidths.Add(tw);
                    totalTabsWidth += tw + 5;
                }
                if (totalTabsWidth > 0) totalTabsWidth -= 5;

                int visibleAreaWidth = Math.Max(1, maxTabAreaRight - tabAreaLeft);
                _tabMaxScroll = Math.Max(0, totalTabsWidth - visibleAreaWidth);
                _tabScrollOffset = Math.Clamp(_tabScrollOffset, 0, _tabMaxScroll);

                // Clip tab strip drawing strictly inside [tabAreaLeft .. maxTabAreaRight].
                int savedClipDc = SaveDC(hdc);
                IntersectClipRect(hdc, tabAreaLeft, 0, maxTabAreaRight, stripHeight);

                int x = tabAreaLeft - _tabScrollOffset;
                for (int i = 0; i < _tabs.Count && !hideSingleTab; i++)
                {
                    int tabWidth = tabWidths[i];
                    var rawTabRect = new RECT { Left = x, Top = 5, Right = x + tabWidth, Bottom = stripHeight - 4 };
                    bool offscreen = rawTabRect.Right <= tabAreaLeft || rawTabRect.Left >= maxTabAreaRight;
                    if (offscreen)
                    {
                        _tabRects.Add((default, default));
                        x += tabWidth + 5;
                        continue;
                    }

                    bool active = i == _activeIndex;
                    bool hovered = i == _hoveredTabIndex;
                    bool closeHovered = i == _hoveredCloseIndex;
                    bool showClose = settings.TabCloseButtons switch
                    {
                        CloseButtonMode.AlwaysShow => true,
                        CloseButtonMode.ActiveTabOnly => active,
                        CloseButtonMode.NeverShow => false,
                        CloseButtonMode.OnHover => hovered,
                        _ => true
                    };

                    string label = GetTabDisplayLabel(_tabs[i]);
                    if (label.Length > 30) label = label[..27] + "...";

                    int closeBtnSize = 18;
                    var closeRect = showClose ? new RECT
                    {
                        Left = rawTabRect.Right - closeBtnSize - 6,
                        Top = rawTabRect.Top + (rawTabRect.Bottom - rawTabRect.Top - closeBtnSize) / 2,
                        Right = rawTabRect.Right - 6,
                        Bottom = rawTabRect.Top + (rawTabRect.Bottom - rawTabRect.Top + closeBtnSize) / 2
                    } : default;

                    // Store clipped hit rects so clicks cannot bleed onto adjacent controls.
                    var hitRect = new RECT
                    {
                        Left = Math.Max(tabAreaLeft, rawTabRect.Left),
                        Top = rawTabRect.Top,
                        Right = Math.Min(maxTabAreaRight, rawTabRect.Right),
                        Bottom = rawTabRect.Bottom
                    };
                    var hitCloseRect = showClose && closeRect.Left >= tabAreaLeft && closeRect.Right <= maxTabAreaRight
                        ? closeRect
                        : default;
                    _tabRects.Add((hitRect, hitCloseRect));

                    uint tabFill = active
                        ? BlendBgr(accentColor, 0x00262628u, 26)
                        : (hovered ? 0x0029292Bu : 0x00222224u);
                    uint tabBorder = active ? accentColor : (hovered ? 0x003C3C40u : 0x002C2C2Fu);
                    DrawRoundedRect(hdc, rawTabRect, tabRadius, tabFill, tabBorder);

                    if (active)
                    {
                        var accent = new RECT { Left = rawTabRect.Left + 10, Top = rawTabRect.Bottom - 2, Right = rawTabRect.Right - 10, Bottom = rawTabRect.Bottom };
                        IntPtr accentBrush = CreateSolidBrush(accentColor);
                        FillRect(hdc, ref accent, accentBrush);
                        DeleteObject(accentBrush);
                    }

                    if (showClose && closeHovered)
                    {
                        DrawRoundedRect(hdc, closeRect, settings.SquareTabs ? 0 : 5, 0x003B3BE0u, 0x003B3BE0u);
                    }

                    if (active && _fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
                    else if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);

                    int textLeft = rawTabRect.Left + 11;
                    if (settings.ShowTabIcons)
                    {
                        IntPtr tabIcon = GetTabIcon(_tabs[i]);
                        if (tabIcon != IntPtr.Zero)
                        {
                            int iconY = rawTabRect.Top + (rawTabRect.Bottom - rawTabRect.Top - 16) / 2;
                            DrawIconEx(hdc, rawTabRect.Left + 8, iconY, tabIcon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);
                            textLeft = rawTabRect.Left + 29;
                        }
                    }

                    SetTextColor(hdc, active ? 0x00FFFFFFu : (hovered ? 0x00EAEAEAu : 0x00BDBDBDu));
                    int textRight = showClose ? closeRect.Left - 4 : rawTabRect.Right - 8;
                    var textRect = new RECT { Left = textLeft, Top = rawTabRect.Top, Right = textRight, Bottom = rawTabRect.Bottom };
                    DrawTextW(hdc, label, label.Length, ref textRect, 0x00008024);

                    if (showClose)
                    {
                        if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
                        SetTextColor(hdc, closeHovered ? 0x00FFFFFFu : (active ? 0x00DDDDDDu : 0x00999999u));
                        DrawTextW(hdc, "×", 1, ref closeRect, 0x00000025);
                    }

                    x += tabWidth + 5;
                }

                RestoreDC(hdc, savedClipDc);

                // Merged "+" button placed cleanly to the left of close-all "×" / toggle button.
                if (!settings.HideNewTabArrow)
                {
                    int rightEdge = rightControlsLeft - addBtnSize - 6;
                    int addLeft = Math.Max(tabAreaLeft, Math.Min(x + 2, rightEdge));
                    _addTabRect = new RECT
                    {
                        Left = addLeft,
                        Top = (stripHeight - addBtnSize) / 2,
                        Right = addLeft + addBtnSize,
                        Bottom = (stripHeight + addBtnSize) / 2
                    };
                    if (_hoveredAddTab)
                        DrawRoundedRect(hdc, _addTabRect, 6, 0x0038383Au, 0x00505054u);
                    if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
                    SetTextColor(hdc, _hoveredAddTab ? 0x00FFFFFFu : 0x00CCCCCCu);
                    DrawTextW(hdc, "+", 1, ref _addTabRect, 0x00000025);
                }
            }
            finally
            {
                if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
            }
        }
        finally
        {
            EndPaint(Handle, ref ps);
        }
    }

    private IntPtr OnNcCalcSize(IntPtr lParam)
    {
        // Horizontal layout: merge the caption and tab strip. The client area covers
        // the whole window so we can draw tabs in the caption row. Resize borders still
        // work through the default non-client hit test.
        try
        {
            if (IsZoomed(Handle))
            {
                var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(lParam);
                IntPtr mon = MonitorFromWindow(Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (mon != IntPtr.Zero)
                {
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfoW(mon, ref mi))
                    {
                        p.rgrc[0] = mi.rcWork;
                        Marshal.StructureToPtr(p, lParam, false);
                    }
                }
            }
            // Non-maximized: leave the proposed window rect so the full window is client.
            return IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
    }

    private IntPtr OnNcHitTest(IntPtr lParam, uint msg, IntPtr wParam)
    {
        if (Handle == IntPtr.Zero)
            return DefWindowProcW(Handle, msg, wParam, lParam);
        try
        {
            int sx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            int sy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
            var pt = new POINT { X = sx, Y = sy };
            ScreenToClient(Handle, ref pt);

            // Handle 8-way resize borders when not maximized (WM_NCCALCSIZE covers the full window).
            if (!IsZoomed(Handle) && GetClientRect(Handle, out var client))
            {
                const int border = 7;
                bool left = pt.X >= 0 && pt.X < border;
                bool right = pt.X <= client.Right && pt.X >= client.Right - border;
                bool top = pt.Y >= 0 && pt.Y < border;
                bool bottom = pt.Y <= client.Bottom && pt.Y >= client.Bottom - border;

                if (top && left) return new IntPtr(13);     // HTTOPLEFT
                if (top && right) return new IntPtr(14);    // HTTOPRIGHT
                if (bottom && left) return new IntPtr(16);  // HTBOTTOMLEFT
                if (bottom && right) return new IntPtr(17); // HTBOTTOMRIGHT
                if (left) return new IntPtr(10);            // HTLEFT
                if (right) return new IntPtr(11);           // HTRIGHT
                if (top) return new IntPtr(12);             // HTTOP
                if (bottom) return new IntPtr(15);          // HTBOTTOM
            }

            int cap = GetCaptionHeight();
            if (pt.Y >= 0 && pt.Y < cap)
            {
                // Return the system maximize-button hit code so Windows 11 can show
                // snap layouts when the mouse hovers our custom maximize button.
                if (PointInRect(pt.X, pt.Y, _maxRect)) return new IntPtr(9); // HTMAXBUTTON
                bool onControl =
                    PointInRect(pt.X, pt.Y, _closeRect) || PointInRect(pt.X, pt.Y, _maxRect) || PointInRect(pt.X, pt.Y, _minRect) ||
                    PointInRect(pt.X, pt.Y, _addTabRect) || PointInRect(pt.X, pt.Y, _tabMenuRect) ||
                    PointInRect(pt.X, pt.Y, _orientToggleRect) || PointInRect(pt.X, pt.Y, _closeAllRect) ||
                    PointInRect(pt.X, pt.Y, _collapseToggleRect);
                if (!onControl)
                {
                    foreach (var hit in _tabRects)
                    {
                        if (PointInRect(pt.X, pt.Y, hit.Bounds)) { onControl = true; break; }
                    }
                }
                if (onControl) return new IntPtr(1); // HTCLIENT
                return new IntPtr(2); // HTCAPTION: drag, double-click maximize, snap
            }
            if (IsZoomed(Handle)) return new IntPtr(1);
        }
        catch { }
        return DefWindowProcW(Handle, msg, wParam, lParam);
    }

    private double GetDpiScale()
    {
        uint dpi = 96;
        try
        {
            if (Handle != IntPtr.Zero)
            {
                uint d = GetDpiForWindow(Handle);
                if (d >= 96) dpi = d;
            }
        }
        catch { }
        return dpi / 96.0;
    }

    private void EnsureFontsForDpi()
    {
        uint dpi = 96;
        try
        {
            if (Handle != IntPtr.Zero)
            {
                uint d = GetDpiForWindow(Handle);
                if (d >= 96) dpi = d;
            }
        }
        catch { }

        if (_fontDpi == dpi && _fontRegular != IntPtr.Zero) return;
        _fontDpi = dpi;
        double scale = dpi / 96.0;
        int textPx = Math.Max(13, (int)Math.Round(13 * scale));
        int capPx = Math.Max(10, (int)Math.Round(10 * scale));

        if (_fontRegular != IntPtr.Zero) DeleteObject(_fontRegular);
        if (_fontSemibold != IntPtr.Zero) DeleteObject(_fontSemibold);
        if (_fontCaption != IntPtr.Zero) DeleteObject(_fontCaption);
        if (_fontPin != IntPtr.Zero) DeleteObject(_fontPin);

        _fontRegular = CreateFontW(-textPx, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontSemibold = CreateFontW(-textPx, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontCaption = CreateFontW(-capPx, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe MDL2 Assets");
        int pinPx = Math.Max(14, (int)Math.Round(14 * scale));
        _fontPin = CreateFontW(-pinPx, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe MDL2 Assets");
    }

    private void OnDisplayOrDpiChanged()
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        EnsureFontsForDpi();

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
        EnsureFontsForDpi();
        double dpiScale = GetDpiScale();
        int iconSize = Math.Max(16, (int)Math.Round(16 * dpiScale));

        // Paint custom dark title bar with icon, title, and reliable min/max/close buttons
        // (avoids Windows 11 DWM dropping min/max buttons on non-client frame transitions).
        // The title bar always paints unclipped. The floating sidebar clip starts below it.
        int capH = VerticalCaptionHeight;
        int frame = IsHostMaximized() ? 0 : 4;
        var capRect = new RECT { Left = 0, Top = 0, Right = clientW, Bottom = capH };
        IntPtr bgBrush = CreateSolidBrush(bgColor);
        FillRect(hdc, ref capRect, bgBrush);

        if (frame > 0)
        {
            var leftFrame = new RECT { Left = 0, Top = capH, Right = frame, Bottom = clientH };
            var rightFrame = new RECT { Left = Math.Max(0, clientW - frame), Top = capH, Right = clientW, Bottom = clientH };
            var bottomFrame = new RECT { Left = 0, Top = Math.Max(0, clientH - frame), Right = clientW, Bottom = clientH };
            FillRect(hdc, ref leftFrame, bgBrush);
            FillRect(hdc, ref rightFrame, bgBrush);
            FillRect(hdc, ref bottomFrame, bgBrush);
        }

        int captionButtonsWidth = CaptionButtonWidth * 3;
        _closeRect = new RECT { Left = clientW - CaptionButtonWidth, Top = 0, Right = clientW, Bottom = capH };
        _maxRect = new RECT { Left = clientW - CaptionButtonWidth * 2, Top = 0, Right = clientW - CaptionButtonWidth, Bottom = capH };
        _minRect = new RECT { Left = clientW - captionButtonsWidth, Top = 0, Right = clientW - CaptionButtonWidth * 2, Bottom = capH };
        DrawCaptionButtons(hdc, capH);

        int capTextLeft = 12;
        if (_tabs.Count > 0 && _activeIndex >= 0 && _activeIndex < _tabs.Count)
        {
            IntPtr titleIcon = GetTabIcon(_tabs[_activeIndex]);
            if (titleIcon != IntPtr.Zero)
            {
                int tIconSize = Math.Min(capH - 8, iconSize);
                DrawIconEx(hdc, 10, (capH - tIconSize) / 2, titleIcon, tIconSize, tIconSize, 0, IntPtr.Zero, DI_NORMAL);
                capTextLeft = 10 + tIconSize + 8;
            }
        }
        string capTitle = _tabs.Count > 0 && _activeIndex >= 0 && _activeIndex < _tabs.Count
            ? $"{_tabs[_activeIndex].WindowTitle} — Tab Group ({_tabs.Count}) [Beta]"
            : "AppLock Tab Group (Beta)";
        if (!settings.HideCaptionText)
        {
            if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
            SetTextColor(hdc, 0x00EAEAEAu);
            var capText = new RECT { Left = capTextLeft, Top = 0, Right = Math.Max(capTextLeft + 20, clientW - captionButtonsWidth - 8), Bottom = capH };
            DrawTextW(hdc, capTitle, capTitle.Length, ref capText, 0x00008824);
        }

        var capLine = new RECT { Left = 0, Top = capH - 1, Right = clientW, Bottom = capH };
        IntPtr divBrush = CreateSolidBrush(0x003D3D3Du);
        FillRect(hdc, ref capLine, divBrush);

        // When the unpinned sidebar is revealed, clip painting to a rounded panel
        // so the panel floats above the child window with rounded corners. The title
        // bar above this point stays fully visible.
        int overlaySavedDc = 0;
        if (GetSidebarOverlayCutout(clientW, clientH) is { } overlayCut)
        {
            var clipRect = new RECT { Left = overlayCut.Left, Top = overlayCut.Top, Right = overlayCut.Right, Bottom = overlayCut.Bottom };
            IntPtr clipRgn = CreateRoundedSidebarRegion(clipRect, overlayCut.Radius, overlayCut.RoundRight);
            if (clipRgn != IntPtr.Zero)
            {
                overlaySavedDc = SaveDC(hdc);
                ExtSelectClipRgn(hdc, clipRgn, 1 /* RGN_AND */);
                DeleteObject(clipRgn);
            }
        }

        var sb = GetSidebarRect(clientW, clientH);
        FillRect(hdc, ref sb, bgBrush);
        DeleteObject(bgBrush);

        // Divider border between sidebar and child content
        bool dockRight = settings.VerticalDockSide == DockSide.Right;
        var divider = dockRight
            ? new RECT { Left = sb.Left, Top = sb.Top, Right = sb.Left + 1, Bottom = sb.Bottom }
            : new RECT { Left = sb.Right - 1, Top = sb.Top, Right = sb.Right, Bottom = sb.Bottom };
        FillRect(hdc, ref divider, divBrush);
        DeleteObject(divBrush);

        // Use the current animated width for compact layout, not the target state.
        bool compactRail = (sb.Right - sb.Left) < 96;

        // Header bar with pin toggle + switch-to-horizontal button
        int headerTop = sb.Top;
        int headerBottom = headerTop + SidebarHeaderHeight;
        var headerBrush = CreateSolidBrush(0x002C2C2Cu);
        var headerRect = new RECT { Left = sb.Left, Top = headerTop, Right = sb.Right, Bottom = headerBottom };
        FillRect(hdc, ref headerRect, headerBrush);
        DeleteObject(headerBrush);

        if (compactRail)
        {
            _orientToggleRect = default;
            int pinSize = Math.Min(28, Math.Max(20, sb.Right - sb.Left - 8));
            int pinLeft = sb.Left + Math.Max(2, (sb.Right - sb.Left - pinSize) / 2);
            _collapseToggleRect = new RECT { Left = pinLeft, Top = headerTop + 4, Right = pinLeft + pinSize, Bottom = headerBottom - 4 };
            DrawPinToggleIcon(hdc, _collapseToggleRect, pinned: settings.VerticalPinned, _hoveredCollapseToggle, accentColor);
        }
        else
        {
            var titleRect = new RECT { Left = sb.Left + 10, Top = headerTop, Right = sb.Right - 64, Bottom = headerBottom };
            SetTextColor(hdc, 0x00EAEAEAu);
            string hLabel = $"Tabs ({_tabs.Count})";
            DrawTextW(hdc, hLabel, hLabel.Length, ref titleRect, 0x00000024);

            _orientToggleRect = new RECT { Left = sb.Right - 60, Top = headerTop + 5, Right = sb.Right - 34, Bottom = headerBottom - 5 };
            _collapseToggleRect = new RECT { Left = sb.Right - 30, Top = headerTop + 5, Right = sb.Right - 6, Bottom = headerBottom - 5 };

            DrawOrientToggleIcon(hdc, _orientToggleRect, toVertical: false, hovered: _hoveredOrientToggle);
            DrawPinToggleIcon(hdc, _collapseToggleRect, pinned: settings.VerticalPinned, _hoveredCollapseToggle, accentColor);
        }

        // Tab rows with vertical scrolling
        int rowHeight = settings.TallerTabs ? 44 : VerticalRowHeight;
        int listTop = headerBottom + 4;
        int footerReserve = settings.HideNewTabArrow ? 6 : 40;
        int listBottom = Math.Max(listTop, sb.Bottom - footerReserve);
        bool hideSingleRow = settings.HideSingleTab && _tabs.Count == 1 && !IsReplacingNativeTabs(_tabs[0]);
        int totalRowsHeight = hideSingleRow ? 0 : _tabs.Count * rowHeight;
        _verticalMaxScroll = Math.Max(0, totalRowsHeight - (listBottom - listTop));
        _verticalScrollOffset = Math.Clamp(_verticalScrollOffset, 0, _verticalMaxScroll);

        int savedVClip = SaveDC(hdc);
        IntersectClipRect(hdc, sb.Left, listTop, sb.Right, listBottom);

        int y = listTop - _verticalScrollOffset;
        for (int i = 0; i < _tabs.Count && !hideSingleRow; i++)
        {
            if (y + rowHeight <= listTop || y >= listBottom)
            {
                _tabRects.Add((default, default));
                y += rowHeight;
                continue;
            }
            bool active = i == _activeIndex;
            bool hovered = i == _hoveredTabIndex;
            bool showClose = settings.TabCloseButtons switch
            {
                CloseButtonMode.AlwaysShow => true,
                CloseButtonMode.ActiveTabOnly => active,
                CloseButtonMode.NeverShow => false,
                CloseButtonMode.OnHover => hovered,
                _ => true
            };
            var rowRect = new RECT { Left = sb.Left + 4, Top = y, Right = sb.Right - 4, Bottom = y + rowHeight - 2 };
            var closeRect = compactRail || !showClose
                ? default
                : new RECT { Left = rowRect.Right - CloseGlyphWidth - 2, Top = rowRect.Top, Right = rowRect.Right, Bottom = rowRect.Bottom };
            bool closeHovered = showClose && i == _hoveredCloseIndex;
            var clippedRow = new RECT
            {
                Left = rowRect.Left,
                Top = Math.Max(listTop, rowRect.Top),
                Right = rowRect.Right,
                Bottom = Math.Min(listBottom, rowRect.Bottom)
            };
            var clippedClose = showClose && closeRect.Top >= listTop && closeRect.Bottom <= listBottom
                ? closeRect
                : default;
            _tabRects.Add((clippedRow, clippedClose));

            uint rowFill = active ? BlendBgr(accentColor, 0x00303030u, 28) : (hovered ? 0x00333336u : 0x002B2B2Bu);
            uint rowBorder = active ? accentColor : (hovered ? 0x00454548u : 0x00333336u);
            DrawRoundedRect(hdc, rowRect, settings.SquareTabs ? 0 : 6, rowFill, rowBorder);

            if (active)
            {
                var indicator = new RECT { Left = rowRect.Left, Top = rowRect.Top + 4, Right = rowRect.Left + 3, Bottom = rowRect.Bottom - 4 };
                IntPtr accentBrush = CreateSolidBrush(accentColor);
                FillRect(hdc, ref indicator, accentBrush);
                DeleteObject(accentBrush);
            }

            if (showClose && closeHovered)
            {
                DrawRoundedRect(hdc, closeRect, settings.SquareTabs ? 0 : 5, 0x003B3BE0u, 0x003B3BE0u);
            }

            IntPtr rowIcon = settings.ShowTabIcons ? GetTabIcon(_tabs[i]) : IntPtr.Zero;
            if (_fontRegular != IntPtr.Zero || _fontSemibold != IntPtr.Zero)
                SelectObject(hdc, active && _fontSemibold != IntPtr.Zero ? _fontSemibold : _fontRegular);
            SetTextColor(hdc, active ? 0x00FFFFFFu : 0x00CCCCCCu);
            if (compactRail)
            {
                if (rowIcon != IntPtr.Zero)
                {
                    int cIconSize = Math.Min(Math.Max(16, rowRect.Right - rowRect.Left - 10), iconSize);
                    int iconX = rowRect.Left + (rowRect.Right - rowRect.Left - cIconSize) / 2;
                    int iconY = rowRect.Top + (rowRect.Bottom - rowRect.Top - cIconSize) / 2;
                    DrawIconEx(hdc, iconX, iconY, rowIcon, cIconSize, cIconSize, 0, IntPtr.Zero, DI_NORMAL);
                }
                else
                {
                    string initial = string.IsNullOrWhiteSpace(_tabs[i].ProcessName) ? "?" : _tabs[i].ProcessName[..1].ToUpperInvariant();
                    DrawTextW(hdc, initial, 1, ref rowRect, 0x00000025);
                }
            }
            else
            {
                string label = GetTabDisplayLabel(_tabs[i]);
                int vTextLeft = rowRect.Left + 10;
                if (rowIcon != IntPtr.Zero)
                {
                    int rIconSize = Math.Min(rowRect.Bottom - rowRect.Top - 8, iconSize);
                    int iconY = rowRect.Top + (rowRect.Bottom - rowRect.Top - rIconSize) / 2;
                    DrawIconEx(hdc, rowRect.Left + 8, iconY, rowIcon, rIconSize, rIconSize, 0, IntPtr.Zero, DI_NORMAL);
                    vTextLeft = rowRect.Left + 8 + rIconSize + 7;
                }
                int vTextRight = showClose ? closeRect.Left - 4 : rowRect.Right - 6;
                var textRect = new RECT { Left = vTextLeft, Top = rowRect.Top, Right = vTextRight, Bottom = rowRect.Bottom };
                DrawTextW(hdc, label, label.Length, ref textRect, 0x00008024);
                if (showClose)
                {
                    SetTextColor(hdc, closeHovered ? 0x00FFFFFFu : (active ? 0x00DDDDDDu : 0x00999999u));
                    DrawTextW(hdc, "×", 1, ref closeRect, 0x00000025);
                }
            }

            y += rowHeight;
        }

        RestoreDC(hdc, savedVClip);

        // "+" Add-tab button pinned at the bottom of the vertical sidebar.
        if (!settings.HideNewTabArrow && listBottom + 34 <= clientH)
        {
            _addTabRect = new RECT { Left = sb.Left + 6, Top = listBottom + 4, Right = sb.Right - 6, Bottom = listBottom + 34 };
            DrawRoundedRect(hdc, _addTabRect, 6, _hoveredAddTab ? 0x0038383Au : 0x00262628u, _hoveredAddTab ? 0x00505054u : 0x00343438u);
            SetTextColor(hdc, _hoveredAddTab ? 0x00FFFFFFu : 0x00CCCCCCu);
            string addLabel = compactRail ? "+" : "+ Add window";
            DrawTextW(hdc, addLabel, addLabel.Length, ref _addTabRect, 0x00000025);
        }

        if (overlaySavedDc != 0) RestoreDC(hdc, overlaySavedDc);
    }

    private void OnMouseHover()
    {
        if (_disposed || Handle == IntPtr.Zero) return;

        // Tooltip for the "+" button
        if (_hoveredAddTab && _addTabRect.Right > _addTabRect.Left)
        {
            _previewFlyout?.Hide();
            var addPt = new POINT { X = _addTabRect.Left, Y = _addTabRect.Bottom + 4 };
            ClientToScreen(Handle, ref addPt);
            _buttonTooltip ??= new TabHostTooltip();
            _buttonTooltip.Show(addPt.X, addPt.Y, "New tab & actions");
            return;
        }

        // Tooltip for the pin / unpin sidebar button
        if (_hoveredCollapseToggle && _collapseToggleRect.Right > _collapseToggleRect.Left)
        {
            _previewFlyout?.Hide();
            var pinPt = new POINT { X = _collapseToggleRect.Left, Y = _collapseToggleRect.Bottom + 4 };
            ClientToScreen(Handle, ref pinPt);
            _buttonTooltip ??= new TabHostTooltip();
            string pinTip = ServiceContainer.Settings.TabGroups.VerticalPinned ? "Unpin sidebar" : "Pin sidebar";
            _buttonTooltip.Show(pinPt.X, pinPt.Y, pinTip);
            return;
        }

        // Tooltip for the close-all "×" button
        if (_hoveredCloseAll && _closeAllRect.Right > _closeAllRect.Left)
        {
            _previewFlyout?.Hide();
            var caPt = new POINT { X = _closeAllRect.Left, Y = _closeAllRect.Bottom + 4 };
            ClientToScreen(Handle, ref caPt);
            _buttonTooltip ??= new TabHostTooltip();
            _buttonTooltip.Show(caPt.X, caPt.Y, "Close all tabs");
            return;
        }

        // Tooltip for the tab close "×" button
        if (_hoveredCloseIndex >= 0 && _hoveredCloseIndex < _tabRects.Count)
        {
            _previewFlyout?.Hide();
            var cb = _tabRects[_hoveredCloseIndex].CloseBounds;
            var closePt = new POINT { X = cb.Left, Y = cb.Bottom + 4 };
            ClientToScreen(Handle, ref closePt);
            _buttonTooltip ??= new TabHostTooltip();
            _buttonTooltip.Show(closePt.X, closePt.Y, "Close tab");
            return;
        }

        _buttonTooltip?.Hide();

        var settings = ServiceContainer.Settings.TabGroups;
        if (!settings.ShowPreviewOnHover) return;
        int idx = _hoveredTabIndex;
        if (idx < 0 || idx >= _tabs.Count || idx >= _tabRects.Count || idx == _activeIndex) return;
        var tab = _tabs[idx];
        string displayTitle = GetTabDisplayLabel(tab);
        var bounds = _tabRects[idx].Bounds;

        POINT pt;
        if (Orientation == TabOrientation.Vertical)
        {
            bool dockRight = settings.VerticalDockSide == DockSide.Right;
            pt = new POINT { X = dockRight ? bounds.Left - 324 : bounds.Right + 6, Y = bounds.Top };
        }
        else
        {
            pt = new POINT { X = bounds.Left, Y = bounds.Bottom + 4 };
        }

        ClientToScreen(Handle, ref pt);
        _previewFlyout ??= new TabPreviewFlyout();
        _tabThumbnails.TryGetValue(tab.Handle, out var cached);
        _previewFlyout.ShowFor(
            pt.X,
            pt.Y,
            new IntPtr(tab.Handle),
            displayTitle,
            tab.ProcessName,
            GetTabIcon(tab),
            cached.Bitmap,
            cached.Width,
            cached.Height);
        _previewShownForTab = idx;
    }

    private void RearmMouseHoverTrack()
    {
        var tme = new TRACKMOUSEEVENT
        {
            cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
            dwFlags = TME_LEAVE | TME_HOVER,
            hwndTrack = Handle,
            dwHoverTime = 350
        };
        TrackMouseEvent(ref tme);
        _trackingMouseLeave = true;
    }

    private void OnMouseMove(int x, int y)
    {
        if (!_trackingMouseLeave)
            RearmMouseHoverTrack();

        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);
        var s = ServiceContainer.Settings.TabGroups;

        // Drag-to-detach or drag-to-reorder an active tab!
        if (_draggingTabIndex >= 0 && _draggingTabIndex < _tabs.Count)
        {
            int dist = Math.Abs(x - _dragStartX) + Math.Abs(y - _dragStartY);
            if (dist > 6) _dragMoved = true;

            if (_dragMoved)
            {
                if (Orientation == TabOrientation.Horizontal)
                {
                    int stripHeight = Math.Max(DefaultTabStripHeight, TabStripHeight);
                    if (y > stripHeight + 18 || y < -18)
                    {
                        int detachIdx = _draggingTabIndex;
                        _draggingTabIndex = -1;
                        _dragMoved = false;
                        ReleaseCapture();
                        DetachTabToCursor(detachIdx);
                        return;
                    }
                }
                else
                {
                    int sw = GetEffectiveSidebarWidth();
                    bool dockRight = s.VerticalDockSide == DockSide.Right;
                    bool outsideSidebar = dockRight ? (x < clientW - sw - 22 || x > clientW + 18) : (x > sw + 22 || x < -18);
                    if (outsideSidebar)
                    {
                        int detachIdx = _draggingTabIndex;
                        _draggingTabIndex = -1;
                        _dragMoved = false;
                        ReleaseCapture();
                        DetachTabToCursor(detachIdx);
                        return;
                    }
                }

                // Reorder tabs live when dragged over another tab slot
                for (int i = 0; i < _tabRects.Count; i++)
                {
                    if (i != _draggingTabIndex && PointInRect(x, y, _tabRects[i].Bounds))
                    {
                        var moved = _tabs[_draggingTabIndex];
                        _tabs.RemoveAt(_draggingTabIndex);
                        _tabs.Insert(i, moved);
                        _draggingTabIndex = i;
                        _activeIndex = i;
                        InvalidateRect(Handle, IntPtr.Zero, false);
                        break;
                    }
                }
            }
            return;
        }

        // Update hover visuals
        int newHoverTab = -1;
        int newHoverClose = -1;
        for (int i = 0; i < _tabRects.Count; i++)
        {
            if (PointInRect(x, y, _tabRects[i].Bounds))
            {
                newHoverTab = i;
                if (_tabRects[i].CloseBounds.Right > _tabRects[i].CloseBounds.Left && PointInRect(x, y, _tabRects[i].CloseBounds))
                    newHoverClose = i;
                break;
            }
        }
        bool newHoverOrient = _orientToggleRect.Right > _orientToggleRect.Left && PointInRect(x, y, _orientToggleRect);
        bool newHoverCollapse = _collapseToggleRect.Right > _collapseToggleRect.Left && PointInRect(x, y, _collapseToggleRect);
        bool newHoverAdd = _addTabRect.Right > _addTabRect.Left && PointInRect(x, y, _addTabRect);
        bool newHoverTabMenu = _tabMenuRect.Right > _tabMenuRect.Left && PointInRect(x, y, _tabMenuRect);
        bool newHoverCloseAll = _closeAllRect.Right > _closeAllRect.Left && PointInRect(x, y, _closeAllRect);
        bool newHoverMin = _minRect.Right > _minRect.Left && PointInRect(x, y, _minRect);
        bool newHoverMax = _maxRect.Right > _maxRect.Left && PointInRect(x, y, _maxRect);
        bool newHoverCaptionClose = _closeRect.Right > _closeRect.Left && PointInRect(x, y, _closeRect);

        if (newHoverTab != _hoveredTabIndex || newHoverClose != _hoveredCloseIndex ||
            newHoverOrient != _hoveredOrientToggle || newHoverCollapse != _hoveredCollapseToggle ||
            newHoverAdd != _hoveredAddTab || newHoverTabMenu != _hoveredTabMenu || newHoverCloseAll != _hoveredCloseAll ||
            newHoverMin != _hoveredMin || newHoverMax != _hoveredMax || newHoverCaptionClose != _hoveredClose)
        {
            bool tabChanged = newHoverTab != _hoveredTabIndex;
            bool tipTargetChanged = newHoverClose != _hoveredCloseIndex || newHoverAdd != _hoveredAddTab || newHoverCloseAll != _hoveredCloseAll || newHoverCollapse != _hoveredCollapseToggle;
            _hoveredTabIndex = newHoverTab;
            _hoveredCloseIndex = newHoverClose;
            _hoveredOrientToggle = newHoverOrient;
            _hoveredCollapseToggle = newHoverCollapse;
            _hoveredAddTab = newHoverAdd;
            _hoveredTabMenu = newHoverTabMenu;
            _hoveredCloseAll = newHoverCloseAll;
            _hoveredMin = newHoverMin;
            _hoveredMax = newHoverMax;
            _hoveredClose = newHoverCaptionClose;

            if (tipTargetChanged)
            {
                _buttonTooltip?.Hide();
                if (newHoverAdd || newHoverClose >= 0 || newHoverCloseAll || newHoverCollapse)
                    RearmMouseHoverTrack();
            }

            if (tabChanged)
            {
                if (_previewShownForTab != -1 && newHoverTab != _previewShownForTab)
                {
                    _previewFlyout?.Hide();
                    _previewShownForTab = -1;
                }
                if (newHoverTab >= 0 && newHoverTab != _activeIndex && ServiceContainer.Settings.TabGroups.ShowPreviewOnHover)
                    RearmMouseHoverTrack();
            }

            InvalidateRect(Handle, IntPtr.Zero, false);
        }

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
                bool nearEdge = dockRight ? x >= clientW - CollapsedRailWidth : x <= CollapsedRailWidth;
                int expandedLimit = Math.Clamp(_sidebarWidth, MinSidebarWidth, MaxSidebarWidth);
                bool insideExpanded = _hoverRevealed && (dockRight ? x >= clientW - expandedLimit : x <= expandedLimit);
                bool shouldReveal = nearEdge || insideExpanded;

                if (shouldReveal != _hoverRevealed)
                {
                    int sidebarFromWidth = GetEffectiveSidebarWidth();
                    _hoverRevealed = shouldReveal;
                    StartSidebarAnimation(sidebarFromWidth);
                    LayoutTabs();
                    InvalidateRect(Handle, IntPtr.Zero, false);
                }
            }
            return;
        }

        bool hoverMode = s.Visibility == TabVisibility.AlwaysHide ||
            s.Visibility == TabVisibility.ShowOnActive ||
            (s.Visibility == TabVisibility.HideWhenMaximized && IsHostMaximized());
        int revealStripHeight = s.TallerTabs ? TallerTabStripHeight : DefaultTabStripHeight;
        bool revealTop = hoverMode && (y <= 10 || (_hoverRevealed && y <= revealStripHeight + 8));
        if (revealTop != _hoverRevealed)
        {
            _hoverRevealed = revealTop;
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void OnMouseLeave()
    {
        _trackingMouseLeave = false;
        if (Orientation == TabOrientation.Vertical &&
            !ServiceContainer.Settings.TabGroups.VerticalPinned && _hoverRevealed)
        {
            // Unpinned sidebar collapses back to the icon rail when the mouse leaves it.
            int sidebarFromWidth = GetEffectiveSidebarWidth();
            _hoverRevealed = false;
            StartSidebarAnimation(sidebarFromWidth);
            LayoutTabs();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
        _previewFlyout?.Hide();
        _buttonTooltip?.Hide();
        _previewShownForTab = -1;
        if (_hoveredTabIndex != -1 || _hoveredCloseIndex != -1 || _hoveredOrientToggle || _hoveredCollapseToggle || _hoveredAddTab || _hoveredTabMenu || _hoveredCloseAll || _hoveredMin || _hoveredMax || _hoveredClose)
        {
            _hoveredTabIndex = -1;
            _hoveredCloseIndex = -1;
            _hoveredOrientToggle = false;
            _hoveredCollapseToggle = false;
            _hoveredAddTab = false;
            _hoveredTabMenu = false;
            _hoveredCloseAll = false;
            _hoveredMin = false;
            _hoveredMax = false;
            _hoveredClose = false;
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private void OnLeftButtonDown(int x, int y)
    {
        GetClientRect(Handle, out var rect);
        int clientW = Math.Max(100, rect.Right - rect.Left);

        // Caption buttons on the merged title bar.
        if (_closeRect.Right > _closeRect.Left && PointInRect(x, y, _closeRect))
        {
            PostMessageW(Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        if (_maxRect.Right > _maxRect.Left && PointInRect(x, y, _maxRect))
        {
            PostMessageW(Handle, WM_SYSCOMMAND, new IntPtr(IsHostMaximized() ? 0xF120 : 0xF030), IntPtr.Zero);
            return;
        }
        if (_minRect.Right > _minRect.Left && PointInRect(x, y, _minRect))
        {
            PostMessageW(Handle, WM_SYSCOMMAND, new IntPtr(0xF020), IntPtr.Zero);
            return;
        }

        if (Orientation == TabOrientation.Vertical && IsOnSidebarResizeEdge(x, clientW))
        {
            _resizingSidebar = true;
            _resizeStartX = x;
            _resizeStartWidth = _sidebarWidth;
            SetCapture(Handle);
            return;
        }

        if (_closeAllRect.Right > _closeAllRect.Left && PointInRect(x, y, _closeAllRect))
        {
            CloseAllTabs();
            return;
        }

        if (_addTabRect.Right > _addTabRect.Left && PointInRect(x, y, _addTabRect))
        {
            ShowTabActionsMenu(_activeIndex);
            return;
        }

        if (_tabMenuRect.Right > _tabMenuRect.Left && PointInRect(x, y, _tabMenuRect))
        {
            ShowTabActionsMenu(_activeIndex);
            return;
        }

        if (_orientToggleRect.Right > _orientToggleRect.Left && PointInRect(x, y, _orientToggleRect))
        {
            ToggleOrientation();
            return;
        }

        if (_collapseToggleRect.Right > _collapseToggleRect.Left && PointInRect(x, y, _collapseToggleRect))
        {
            var s = ServiceContainer.Settings.TabGroups;
            s.VerticalPinned = !s.VerticalPinned;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            if (!s.VerticalPinned) _hoverRevealed = false;
            TabGroupManager.Shared.RefreshAllAppearances();
            TabsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        for (int i = 0; i < _tabRects.Count; i++)
        {
            var hit = _tabRects[i];
            if (PointInRect(x, y, hit.Bounds))
            {
                if (hit.CloseBounds.Right > hit.CloseBounds.Left && PointInRect(x, y, hit.CloseBounds))
                {
                    _buttonTooltip?.Hide();
                    CloseTabAt(i);
                }
                else
                {
                    SwitchToTab(i);
                    _draggingTabIndex = i;
                    _dragStartX = x;
                    _dragStartY = y;
                    _dragMoved = false;
                    SetCapture(Handle);
                }
                return;
            }
        }
    }

    private void ShowAddWindowMenu()
    {
        var candidates = _reparenting.EnumerateCandidateWindows();
        var settings = ServiceContainer.Settings.TabGroups;
        var available = new List<CandidateWindowInfo>();
        foreach (var c in candidates)
        {
            if (c.Handle == Handle || _tabs.Exists(t => t.Handle == c.Handle.ToInt64())) continue;
            if (!TabGroupRulesEngine.CanGroupWindow(settings, c.ProcessName, c.ClassName, out _)) continue;
            available.Add(c);
        }

        GetCursorPos(out var pt);
        var chosen = AddWindowMenu.Show(Handle, pt.X, pt.Y, available);
        if (chosen != null)
            AddWindow(chosen.Handle);
    }

    private void ShowTabActionsMenu(int targetIndex = -1)
    {
        _previewFlyout?.Hide();
        _previewShownForTab = -1;
        int idx = targetIndex >= 0 && targetIndex < _tabs.Count ? targetIndex : _activeIndex;
        bool hasTarget = idx >= 0 && idx < _tabs.Count;
        var settings = ServiceContainer.Settings.TabGroups;
        string renameShortcut = string.IsNullOrWhiteSpace(settings.RenameTabHotkey)
            ? string.Empty
            : settings.RenameTabHotkey;

        var tempOwnedIcons = new List<IntPtr>();
        try
        {
            var newTabSub = new List<TabActionItem>
            {
                new() { Id = "launch:notepad", Label = "Notepad", IconHandle = ExtractIconForPath(ResolveQuickAppExePath("notepad"), tempOwnedIcons), IconGlyph = "\uE70B" },
                new() { Id = "launch:explorer", Label = "File Explorer", IconHandle = ExtractIconForPath(ResolveQuickAppExePath("explorer"), tempOwnedIcons), IconGlyph = "\uED25" },
                new() { Id = "launch:browser", Label = "Browser", IconHandle = IntPtr.Zero, IconGlyph = "\uE774" },
                new() { Id = "launch:word", Label = "Word", IconHandle = ExtractIconForPath(ResolveQuickAppExePath("word"), tempOwnedIcons), IconGlyph = "\uE8A5" },
                new() { Id = "launch:excel", Label = "Excel", IconHandle = ExtractIconForPath(ResolveQuickAppExePath("excel"), tempOwnedIcons), IconGlyph = "\uE9D2" },
                new() { Id = "launch:powerpoint", Label = "PowerPoint", IconHandle = ExtractIconForPath(ResolveQuickAppExePath("powerpoint"), tempOwnedIcons), IconGlyph = "\uE737" },
            };

            var closeOtherSub = new List<TabActionItem>
            {
                new() { Id = "close:left", Label = "Close tabs to the left", IconGlyph = "\uE76B", Enabled = hasTarget && idx > 0 },
                new() { Id = "close:right", Label = "Close tabs to the right", IconGlyph = "\uE76C", Enabled = hasTarget && idx < _tabs.Count - 1 },
                new() { Id = "close:all", Label = "Close all windows in this group", IconGlyph = "\uE74D", Enabled = _tabs.Count > 0 },
            };

            var items = new List<TabActionItem>
            {
                new() { Label = "New tab", IconGlyph = "\uE710", SubItems = newTabSub },
                new() { Id = "rename", Label = "Rename tab", Shortcut = renameShortcut, IconGlyph = "\uE8AC", Enabled = hasTarget },
                new() { Id = "close", Label = "Close", Shortcut = "Alt + F4", IconGlyph = "\uE711", Enabled = hasTarget },
                new() { Id = "close:others", Label = "Close other tabs", IconGlyph = "\uE8BB", Enabled = _tabs.Count > 0, SubItems = closeOtherSub },
                new() { Id = "ungroup:tab", Label = "Ungroup this tab", IconGlyph = "\uE8B9", Enabled = hasTarget },
                new() { Id = "ungroup", Label = "Ungroup this group", IconGlyph = "\uE8B8", Enabled = _tabs.Count > 0 },
            };

            // Append eligible ungrouped running windows after a separator.
            var available = new List<CandidateWindowInfo>();
            foreach (var c in _reparenting.EnumerateCandidateWindows())
            {
                if (c.Handle == Handle || _tabs.Exists(t => t.Handle == c.Handle.ToInt64())) continue;
                if (!TabGroupRulesEngine.CanGroupWindow(settings, c.ProcessName, c.ClassName, out _)) continue;
                available.Add(c);
            }

            items.Add(TabActionItem.Separator());
            if (available.Count == 0)
            {
                items.Add(new TabActionItem { Label = "No other eligible windows", Enabled = false });
            }
            else
            {
                for (int i = 0; i < available.Count; i++)
                {
                    var c = available[i];
                    IntPtr icon = GetCandidateIcon(c, tempOwnedIcons);
                    string fullTitle = string.IsNullOrWhiteSpace(c.Title) ? c.ProcessName : $"{c.ProcessName} — {c.Title}";
                    items.Add(new TabActionItem
                    {
                        Id = $"win:{i}",
                        Label = c.DisplayText,
                        IconHandle = icon,
                        IconGlyph = icon == IntPtr.Zero ? "\uE737" : string.Empty,
                        Tooltip = fullTitle,
                        Enabled = true
                    });
                }
            }

            GetCursorPos(out var pt);
            string? choice = TabActionsMenu.Show(Handle, pt.X, pt.Y, items);
            if (string.IsNullOrEmpty(choice)) return;

            if (choice.StartsWith("win:", StringComparison.Ordinal) &&
                int.TryParse(choice[4..], out int winIdx) &&
                winIdx >= 0 && winIdx < available.Count)
            {
                AddWindow(available[winIdx].Handle);
                return;
            }

            if (choice.StartsWith("launch:", StringComparison.Ordinal))
            {
                LaunchQuickAppAndAttach(choice[7..]);
                return;
            }

            switch (choice)
            {
                case "rename":
                    PromptRenameTab(idx);
                    break;
                case "close":
                    CloseTabAt(idx);
                    break;
                case "close:others":
                    CloseTabsExcept(idx);
                    break;
                case "close:left":
                    for (int i = 0; i < idx && i < _tabs.Count; i++) CloseTabAt(i);
                    break;
                case "close:right":
                    for (int i = idx + 1; i < _tabs.Count; i++) CloseTabAt(i);
                    break;
                case "close:all":
                    CloseAllTabs();
                    break;
                case "ungroup:tab":
                    DetachTabAt(idx);
                    break;
                case "ungroup":
                    UngroupAll();
                    break;
            }
        }
        finally
        {
            foreach (var hIcon in tempOwnedIcons)
            {
                if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            }
        }
    }

    private static IntPtr GetCandidateIcon(CandidateWindowInfo c, List<IntPtr> ownedIcons)
    {
        IntPtr icon = IntPtr.Zero;
        if (WindowReparentingService.IsWindowAlive(c.Handle))
        {
            SendMessageTimeoutW(c.Handle, WM_GETICON, new IntPtr(ICON_SMALL2), IntPtr.Zero, SMTO_ABORTIFHUNG, 35, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(c.Handle, WM_GETICON, new IntPtr(ICON_SMALL), IntPtr.Zero, SMTO_ABORTIFHUNG, 35, out icon);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(c.Handle, GCLP_HICONSM);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(c.Handle, GCLP_HICON);
        }

        if (icon == IntPtr.Zero && WindowReparentingService.IsUwpFrameClass(c.ClassName))
        {
            icon = WindowReparentingService.ResolveUwpIcon(c.Handle, small: true, out bool uwpOwned);
            if (icon != IntPtr.Zero && uwpOwned) ownedIcons.Add(icon);
        }

        if (icon == IntPtr.Zero && c.ProcessId > 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById(c.ProcessId);
                icon = ExtractIconForPath(proc.MainModule?.FileName, ownedIcons);
            }
            catch { }
        }
        return icon;
    }

    private static IntPtr ExtractIconForPath(string? exePath, List<IntPtr> ownedIcons)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !System.IO.File.Exists(exePath)) return IntPtr.Zero;
        try
        {
            IntPtr[] small = new IntPtr[1];
            IntPtr[] large = new IntPtr[1];
            uint count = ExtractIconExW(exePath, 0, large, small, 1);
            if (count > 0)
            {
                if (large[0] != IntPtr.Zero && small[0] != IntPtr.Zero)
                {
                    DestroyIcon(large[0]);
                    ownedIcons.Add(small[0]);
                    return small[0];
                }
                if (small[0] != IntPtr.Zero)
                {
                    ownedIcons.Add(small[0]);
                    return small[0];
                }
                if (large[0] != IntPtr.Zero)
                {
                    ownedIcons.Add(large[0]);
                    return large[0];
                }
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    private static string? ResolveQuickAppExePath(string key)
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        return key switch
        {
            "notepad" => System.IO.Path.Combine(sysDir, "notepad.exe"),
            "explorer" => System.IO.Path.Combine(winDir, "explorer.exe"),
            "word" => FirstExisting(
                GetAppPathFromRegistry("WINWORD.EXE"),
                System.IO.Path.Combine(pf, @"Microsoft Office\root\Office16\WINWORD.EXE"),
                System.IO.Path.Combine(pf86, @"Microsoft Office\root\Office16\WINWORD.EXE")),
            "excel" => FirstExisting(
                GetAppPathFromRegistry("EXCEL.EXE"),
                System.IO.Path.Combine(pf, @"Microsoft Office\root\Office16\EXCEL.EXE"),
                System.IO.Path.Combine(pf86, @"Microsoft Office\root\Office16\EXCEL.EXE")),
            "powerpoint" => FirstExisting(
                GetAppPathFromRegistry("POWERPNT.EXE"),
                System.IO.Path.Combine(pf, @"Microsoft Office\root\Office16\POWERPNT.EXE"),
                System.IO.Path.Combine(pf86, @"Microsoft Office\root\Office16\POWERPNT.EXE")),
            "browser" => ResolveDefaultBrowserExe(),
            _ => null
        };
    }

    private static string? ResolveDefaultBrowserExe()
    {
        try
        {
            using var userChoice = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            string? progId = userChoice?.GetValue("ProgId") as string;
            if (!string.IsNullOrWhiteSpace(progId))
            {
                using var cmdKey = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
                string? cmd = cmdKey?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    cmd = cmd.Trim();
                    string exePath;
                    if (cmd.StartsWith('"'))
                    {
                        int endQuote = cmd.IndexOf('"', 1);
                        exePath = endQuote > 1 ? cmd[1..endQuote] : cmd.Trim('"');
                    }
                    else
                    {
                        int space = cmd.IndexOf(' ');
                        exePath = space > 0 ? cmd[..space] : cmd;
                    }
                    if (System.IO.File.Exists(exePath))
                        return exePath;
                }
            }
        }
        catch { }
        return null;
    }

    private static string? GetAppPathFromRegistry(string exeName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            return key?.GetValue(null) as string;
        }
        catch { return null; }
    }

    private static string? FirstExisting(params string?[] paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p) && System.IO.File.Exists(p))
                return p;
        }
        return null;
    }

    private static string EnsureBlankExcelTemplate()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AppLock_BlankWorkbook.xlsx");
        if (System.IO.File.Exists(path)) return path;

        using var fs = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write);
        using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);

        static void AddEntry(System.IO.Compression.ZipArchive z, string name, string content)
        {
            var entry = z.CreateEntry(name);
            using var writer = new System.IO.StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
            writer.Write(content);
        }

        AddEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "</Types>");
        AddEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        AddEntry(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        AddEntry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "</Relationships>");
        AddEntry(zip, "xl/worksheets/sheet1.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData/></worksheet>");
        return path;
    }

    private void OnMouseWheel(int wheelDelta)
    {
        if (wheelDelta == 0) return;
        int step = (int)Math.Round((-wheelDelta / 120.0) * 72.0);
        if (step == 0) step = wheelDelta > 0 ? -12 : 12;

        if (Orientation == TabOrientation.Vertical)
        {
            if (_verticalMaxScroll <= 0) return;
            int next = Math.Clamp(_verticalScrollOffset + step, 0, _verticalMaxScroll);
            if (next != _verticalScrollOffset)
            {
                _verticalScrollOffset = next;
                InvalidateRect(Handle, IntPtr.Zero, false);
            }
        }
        else
        {
            if (_tabMaxScroll <= 0) return;
            int next = Math.Clamp(_tabScrollOffset + step, 0, _tabMaxScroll);
            if (next != _tabScrollOffset)
            {
                _tabScrollOffset = next;
                InvalidateRect(Handle, IntPtr.Zero, false);
            }
        }
    }

    private void OnMouseHWheel(int wheelDelta)
    {
        if (Orientation != TabOrientation.Horizontal || _tabMaxScroll <= 0 || wheelDelta == 0) return;
        // WM_MOUSEHWHEEL convention: positive delta scrolls right, negative scrolls left.
        int step = (int)Math.Round((wheelDelta / 120.0) * 72.0);
        if (step == 0) step = wheelDelta > 0 ? 12 : -12;
        int next = Math.Clamp(_tabScrollOffset + step, 0, _tabMaxScroll);
        if (next != _tabScrollOffset)
        {
            _tabScrollOffset = next;
            InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    private static IntPtr TryLaunchOfficeViaCom(string key, out bool comLaunched)
    {
        comLaunched = false;
        try
        {
            if (key == "excel")
            {
                var t = Type.GetTypeFromProgID("Excel.Application");
                if (t == null) return IntPtr.Zero;
                dynamic app = Activator.CreateInstance(t)!;
                app.Visible = true;
                app.Workbooks.Add(); // Opens genuine "Book1" blank workbook
                comLaunched = true;
                try { return new IntPtr((int)app.Hwnd); } catch { }
                try { return new IntPtr((long)app.Hwnd); } catch { }
                return IntPtr.Zero;
            }
            if (key == "powerpoint")
            {
                var t = Type.GetTypeFromProgID("PowerPoint.Application");
                if (t == null) return IntPtr.Zero;
                dynamic app = Activator.CreateInstance(t)!;
                app.Visible = -1; // msoTrue
                // Always mark launched before creating/reading HWND so we never open a duplicate window via CLI fallback.
                comLaunched = true;
                app.Presentations.Add(-1); // Opens genuine "Presentation1" blank presentation
                try { return new IntPtr((int)app.ActiveWindow.HWND); } catch { }
                try { return new IntPtr((long)app.ActiveWindow.HWND); } catch { }
                try { return new IntPtr((int)app.HWND); } catch { }
                try { return new IntPtr((long)app.HWND); } catch { }
                return IntPtr.Zero;
            }
            if (key == "word")
            {
                var t = Type.GetTypeFromProgID("Word.Application");
                if (t == null) return IntPtr.Zero;
                dynamic app = Activator.CreateInstance(t)!;
                app.Visible = true;
                app.Documents.Add(); // Opens genuine "Document1" blank document
                comLaunched = true;
                try { return new IntPtr((int)app.ActiveWindow.Hwnd); } catch { }
                try { return new IntPtr((long)app.ActiveWindow.Hwnd); } catch { }
                return IntPtr.Zero;
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    private void LaunchQuickAppAndAttach(string key)
    {
        IntPtr hostHwnd = Handle;
        if (hostHwnd == IntPtr.Zero) return;

        var before = new HashSet<long>();
        foreach (var c in _reparenting.EnumerateCandidateWindows())
            before.Add(c.Handle.ToInt64());

        string? exe = ResolveQuickAppExePath(key);

        // For installed Office apps, use COM automation first so Excel opens a real "Book1",
        // PowerPoint opens a real "Presentation1", Word opens "Document1", and we get the exact HWND.
        if (key is "word" or "excel" or "powerpoint" && !string.IsNullOrWhiteSpace(exe))
        {
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                IntPtr officeHwnd = TryLaunchOfficeViaCom(key, out bool comLaunched);
                if (officeHwnd != IntPtr.Zero && WindowReparentingService.IsWindowAlive(officeHwnd))
                {
                    await System.Threading.Tasks.Task.Delay(key == "powerpoint" ? 600 : 300);
                    PostMessageW(hostHwnd, WM_APP_ATTACH_HWND, officeHwnd, IntPtr.Zero);
                    return;
                }

                string preferredCls = key switch
                {
                    "word" => "OpusApp",
                    "excel" => "XLMAIN",
                    "powerpoint" => "PPTFrameClass",
                    _ => ""
                };

                // Only launch via CLI if COM did NOT already start the Office app — otherwise we open two windows!
                if (!comLaunched)
                {
                    string fallbackArgs = key switch
                    {
                        "word" => "/w",
                        "excel" => "/x",
                        "powerpoint" => "/B",
                        _ => ""
                    };
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = fallbackArgs,
                            UseShellExecute = true
                        });
                    }
                    catch { return; }
                }

                var rep = new WindowReparentingService();
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(250);
                    if (!WindowReparentingService.IsWindowAlive(hostHwnd)) return;
                    foreach (var c in rep.EnumerateCandidateWindows())
                    {
                        if (before.Contains(c.Handle.ToInt64()) || c.Handle == hostHwnd) continue;
                        if (string.Equals(c.ClassName, preferredCls, StringComparison.OrdinalIgnoreCase))
                        {
                            await System.Threading.Tasks.Task.Delay(600);
                            PostMessageW(hostHwnd, WM_APP_ATTACH_HWND, c.Handle, IntPtr.Zero);
                            return;
                        }
                    }
                }
            });
            return;
        }

        string args = string.Empty;
        string? expectedProcess = null;
        string? preferredClass = null;
        bool openingInBrowser = false;

        switch (key)
        {
            case "notepad":
                exe ??= "notepad.exe";
                expectedProcess = "notepad";
                preferredClass = "Notepad";
                break;
            case "explorer":
                exe ??= "explorer.exe";
                expectedProcess = "explorer";
                preferredClass = "CabinetWClass";
                break;
            case "browser":
                openingInBrowser = true;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    string name = System.IO.Path.GetFileName(exe).ToLowerInvariant();
                    args = name.Contains("firefox") ? "-new-window" : "--new-window";
                }
                else
                {
                    exe = "https://www.google.com";
                }
                preferredClass = "Chrome_WidgetWin_1";
                break;
            case "word":
                openingInBrowser = true;
                exe = "https://word.new";
                preferredClass = "Chrome_WidgetWin_1";
                break;
            case "excel":
                openingInBrowser = true;
                exe = "https://excel.new";
                preferredClass = "Chrome_WidgetWin_1";
                break;
            case "powerpoint":
                openingInBrowser = true;
                exe = "https://powerpoint.new";
                preferredClass = "Chrome_WidgetWin_1";
                break;
            default:
                return;
        }

        if (openingInBrowser && exe.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string? defaultBrowser = ResolveDefaultBrowserExe();
            if (!string.IsNullOrWhiteSpace(defaultBrowser))
            {
                string bName = System.IO.Path.GetFileName(defaultBrowser).ToLowerInvariant();
                args = bName.Contains("firefox") ? $"-new-window \"{exe}\"" : $"--new-window \"{exe}\"";
                exe = defaultBrowser;
                expectedProcess = System.IO.Path.GetFileNameWithoutExtension(defaultBrowser);
                preferredClass = bName.Contains("firefox") ? "MozillaWindowClass" : "Chrome_WidgetWin_1";
            }
        }
        else if (openingInBrowser && !string.IsNullOrWhiteSpace(exe))
        {
            expectedProcess = System.IO.Path.GetFileNameWithoutExtension(exe);
            string bName = System.IO.Path.GetFileName(exe).ToLowerInvariant();
            preferredClass = bName.Contains("firefox") ? "MozillaWindowClass" : "Chrome_WidgetWin_1";
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GroupHostWindow] Failed to launch {key}: {ex.Message}");
            return;
        }

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var rep = new WindowReparentingService();
            for (int attempt = 0; attempt < 40; attempt++)
            {
                await System.Threading.Tasks.Task.Delay(250);
                if (!WindowReparentingService.IsWindowAlive(hostHwnd)) return;

                CandidateWindowInfo? match = null;
                foreach (var c in rep.EnumerateCandidateWindows())
                {
                    if (before.Contains(c.Handle.ToInt64())) continue;
                    if (c.Handle == hostHwnd) continue;

                    bool classMatches = !string.IsNullOrEmpty(preferredClass) &&
                                        string.Equals(c.ClassName, preferredClass, StringComparison.OrdinalIgnoreCase);
                    bool procMatches = !string.IsNullOrEmpty(expectedProcess) &&
                                       string.Equals(c.ProcessName, expectedProcess, StringComparison.OrdinalIgnoreCase);

                    if (classMatches) { match = c; break; }
                    if (procMatches && match == null) match = c;
                }

                if (match != null)
                {
                    await System.Threading.Tasks.Task.Delay(250);
                    PostMessageW(hostHwnd, WM_APP_ATTACH_HWND, match.Handle, IntPtr.Zero);
                    return;
                }
            }
        });
    }

    private void CloseTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        var hwnd = new IntPtr(_tabs[index].Handle);
        if (WindowReparentingService.IsWindowAlive(hwnd))
            PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private void CloseTabsExcept(int keepIndex)
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (i != keepIndex) CloseTabAt(i);
        }
    }

    private void UngroupAll()
    {
        // Detach restores each window to a normal top-level window without closing it.
        int guard = 0;
        while (_tabs.Count > 0 && !_disposed && guard++ < 64)
            DetachTabAt(0);
    }

    private void OnLeftButtonUp()
    {
        if (_draggingTabIndex >= 0)
        {
            _draggingTabIndex = -1;
            _dragMoved = false;
            ReleaseCapture();
        }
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
        if (_tabs.Count == 0)
        {
            Dispose();
            return;
        }

        bool ctrlHeld = DragGroupDetectionService.IsCtrlPressed();
        var behavior = ServiceContainer.Settings.TabGroups.CloseBehavior;

        // Ctrl inverts the configured close-button behavior:
        // - ClosesGroup: normal click closes all windows; Ctrl+click closes only the active window.
        // - ClosesWindowOnly: normal click closes only the active window; Ctrl+click closes all windows.
        bool closeActiveOnly = behavior == CloseBehavior.ClosesWindowOnly ? !ctrlHeld : ctrlHeld;
        if (closeActiveOnly && _activeIndex >= 0 && _activeIndex < _tabs.Count)
        {
            CloseTabAt(_activeIndex);
            return;
        }

        CloseAllTabs();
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
        // An exception that leaves a native window callback terminates the whole app.
        try
        {
            if (_instances.TryGetValue(hWnd, out var self))
            {
                switch (msg)
                {
                case WM_APP_RENAME_TAB:
                    self.PromptRenameActiveTab();
                    return IntPtr.Zero;
                case WM_APP_ATTACH_HWND:
                    if (wParam != IntPtr.Zero && WindowReparentingService.IsWindowAlive(wParam))
                        self.AddWindow(wParam);
                    return IntPtr.Zero;
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    self.OnDisplayOrDpiChanged();
                    return IntPtr.Zero;
                case WM_ACTIVATE:
                    self.UpdateActiveStateFromForeground();
                    break; // Let DefWindowProc repaint the native caption bar & min/max/close buttons.
                case WM_NCCALCSIZE:
                    if (wParam != IntPtr.Zero && lParam != IntPtr.Zero)
                        return self.OnNcCalcSize(lParam);
                    break;
                case WM_NCHITTEST:
                    return self.OnNcHitTest(lParam, msg, wParam);
                case WM_NCLBUTTONDOWN:
                    // Maximize button is HTMAXBUTTON so Windows 11 shows snap layouts on hover.
                    if (wParam.ToInt64() == 9)
                    {
                        PostMessageW(self.Handle, WM_SYSCOMMAND, new IntPtr(self.IsHostMaximized() ? 0xF120 : 0xF030), IntPtr.Zero);
                        return IntPtr.Zero;
                    }
                    break;
                case WM_NCMOUSEMOVE:
                {
                    int ncx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int ncy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    var ncPt = new POINT { X = ncx, Y = ncy };
                    ScreenToClient(self.Handle, ref ncPt);
                    bool overMax = self._maxRect.Right > self._maxRect.Left && PointInRect(ncPt.X, ncPt.Y, self._maxRect);
                    if (overMax != self._hoveredMax)
                    {
                        self._hoveredMax = overMax;
                        InvalidateRect(self.Handle, IntPtr.Zero, false);
                    }
                    return IntPtr.Zero;
                }
                case WM_NCMOUSELEAVE:
                    if (self._hoveredMax)
                    {
                        self._hoveredMax = false;
                        InvalidateRect(self.Handle, IntPtr.Zero, false);
                    }
                    return IntPtr.Zero;
                case WM_TIMER:
                    if (wParam.ToInt64() == (long)SidebarAnimTimerId)
                    {
                        self.OnSidebarAnimTick();
                        return IntPtr.Zero;
                    }
                    if (wParam.ToInt64() == (long)HoverPollTimerId)
                    {
                        self.OnHoverPollTick();
                        return IntPtr.Zero;
                    }
                    break;
                case WM_SIZE:
                case WM_MOVE:
                    self.LayoutTabs();
                    if (msg == WM_SIZE) InvalidateRect(self.Handle, IntPtr.Zero, false);
                    return IntPtr.Zero;
                case 0x0232: // WM_EXITSIZEMOVE
                    self.LayoutTabs();
                    InvalidateRect(self.Handle, IntPtr.Zero, false);
                    return IntPtr.Zero;
                case WM_ERASEBKGND:
                    FillClientBackground(hWnd, wParam);
                    return new IntPtr(1);
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_MOUSEMOVE:
                    int hx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int hy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnMouseMove(hx, hy);
                    return IntPtr.Zero;
                case WM_MOUSELEAVE:
                    self.OnMouseLeave();
                    return IntPtr.Zero;
                case WM_MOUSEHOVER:
                    self.OnMouseHover();
                    return IntPtr.Zero;
                case WM_MOUSEWHEEL:
                {
                    short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnMouseWheel(wheelDelta);
                    return IntPtr.Zero;
                }
                case WM_MOUSEHWHEEL:
                {
                    short hWheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnMouseHWheel(hWheelDelta);
                    return IntPtr.Zero;
                }
                case WM_LBUTTONDOWN:
                    int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnLeftButtonDown(x, y);
                    return IntPtr.Zero;
                case WM_LBUTTONUP:
                    self.OnLeftButtonUp();
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                {
                    int rx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int ry = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    int hitIdx = -1;
                    for (int i = 0; i < self._tabRects.Count; i++)
                    {
                        if (PointInRect(rx, ry, self._tabRects[i].Bounds)) { hitIdx = i; break; }
                    }
                    self.ShowTabActionsMenu(hitIdx);
                    return IntPtr.Zero;
                }
                case WM_PARENTNOTIFY:
                    int notifyEvent = (int)(wParam.ToInt64() & 0xFFFF);
                    if (notifyEvent == WM_LBUTTONDOWN || notifyEvent == WM_LBUTTONDBLCLK)
                        self.FocusClickedHostedControl();
                    break;
                case WM_FOCUS_HOSTED:
                    self.FocusHostedTarget(wParam);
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
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GroupHostWindow] WndProc error: {ex.Message}");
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
    private struct NCCALCSIZE_PARAMS
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public RECT[] rgrc;
        public IntPtr lppos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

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
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern nuint SetTimer(IntPtr hWnd, nuint nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, nuint uIDEvent);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    private const int GM_COMPATIBLE = 1;
    private const int GM_ADVANCED = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct XFORM
    {
        public float eM11, eM12, eM21, eM22, eDx, eDy;
    }

    [DllImport("gdi32.dll")] private static extern int SetGraphicsMode(IntPtr hdc, int iMode);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);
    [DllImport("gdi32.dll")] private static extern int ExtSelectClipRgn(IntPtr hdc, IntPtr hrgn, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetWorldTransform(IntPtr hdc, ref XFORM lpXform);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? propertyStore);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision,
        uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int i);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool Rectangle(IntPtr hdc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool MoveToEx(IntPtr hdc, int x, int y, IntPtr lppt);
    [DllImport("gdi32.dll")] private static extern bool LineTo(IntPtr hdc, int x, int y);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr hdc, int nSavedDC);
    [DllImport("gdi32.dll")] private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
