using System;
using System.Linq;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Services;
using AppLock.Services.SpeedMeter;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace AppLock.Views;

/// <summary>
/// The floating speed widget: borderless, rounded, topmost, never activates, draggable,
/// snappable, optionally click-through and excluded from screen capture.
/// </summary>
public sealed partial class SpeedWidgetWindow : Window
{
    private const uint DWMWA_NCRENDERING_POLICY = 2;
    private const uint DWMNCRP_USEWINDOWSTYLE = 0;
    private const uint DWMNCRP_DISABLED = 1;
    private const uint DWMWA_USE_HOSTBACKDROPBRUSH = 17;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWCP_DONOTROUND = 1;
    private const uint DWMWCP_ROUNDSMALL = 3;
    private const uint DWMWA_BORDER_COLOR = 34;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int VK_MENU = 0x12;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
        public MARGINS(int all)
        {
            cxLeftWidth = all;
            cxRightWidth = all;
            cyTopHeight = all;
            cyBottomHeight = all;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint hWnd, out uint pdwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _altTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _tapTimer;

    private bool _dragging;
    private bool _clickThroughActive;
    private bool _forceCaptureExclusion;
    private bool _hiddenForFullscreen;
    private bool _idleHidden;
    private bool _disconnectedHidden;
    private bool _currentlyHidden;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _strictTopmostTimer;

    public SpeedWidgetWindow()
    {
        InitializeComponent();
        Title = "Speed Meter";
        Widget.UseHostBackdropBlur = true;
        Widget.BeforeLiveCapture = ApplyCaptureAffinity;

        SetupWindow();

        // Build the first frame before the window is ever shown. Windows would otherwise display a
        // default-sized, unpainted (black) rectangle until Loaded ran, which is the large black
        // box that appeared when the app started.
        Update(new NetworkSpeedSample());
        ApplyWindowChrome();
        ApplyBackdrop();
        ResizeToContent();
        PositionOnScreen();

        Widget.Loaded += OnWidgetLoaded;

        // Rows and top-app lines change at runtime; the window has to follow the content.
        Widget.SizeChanged += (_, _) => ResizeToContent();
        Widget.CarouselChanged += ResizeToContent;

        Widget.ManipulationMode = ManipulationModes.None;
        Widget.PointerPressed += OnPointerPressed;
        Widget.PointerMoved += OnPointerMoved;
        Widget.PointerReleased += OnPointerReleased;
        Widget.PointerCaptureLost += OnPointerCaptureLost;

        // A single click opens the details flyout; the short delay lets a double-click win instead.
        _tapTimer = DispatcherQueue.CreateTimer();
        _tapTimer.Interval = TimeSpan.FromMilliseconds(250);
        _tapTimer.IsRepeating = false;
        _tapTimer.Tick += (_, _) => ServiceContainer.SpeedMeterService?.ToggleFlyout();

        Widget.Tapped += OnWidgetTapped;
        Widget.DoubleTapped += OnWidgetDoubleTapped;

        // While click-through is on, holding Alt temporarily makes the widget draggable again.
        _altTimer = DispatcherQueue.CreateTimer();
        _altTimer.Interval = TimeSpan.FromMilliseconds(150);
        _altTimer.IsRepeating = true;
        _altTimer.Tick += (_, _) => UpdateClickThroughForAlt();

        Closed += (_, _) =>
        {
            _altTimer?.Stop();
            _tapTimer?.Stop();
            _strictTopmostTimer?.Stop();
            Widget.StopLiveCapture();
            if (_subclassProc != null)
            {
                try
                {
                    var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                    if (hWnd != nint.Zero) RemoveWindowSubclass(hWnd, _subclassProc, 1);
                }
                catch { }
                _subclassProc = null;
            }
        };
    }

    private void SetupWindow()
    {
        try
        {
            if (AppWindow is { } appWindow)
            {
                appWindow.IsShownInSwitchers = false;

                var presenter = OverlappedPresenter.Create();
                presenter.IsAlwaysOnTop = ServiceContainer.Settings.SpeedMeter.AlwaysOnTop;
                presenter.IsResizable = false;
                presenter.IsMinimizable = false;
                presenter.IsMaximizable = false;
                presenter.SetBorderAndTitleBar(false, false);
                appWindow.SetPresenter(presenter);
            }

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Window setup error: {ex.Message}");
        }
    }

    private void OnWidgetLoaded(object sender, RoutedEventArgs e)
    {
        ApplyWindowChrome();
        ApplyBackdrop();

        // Rebuild once more from the saved settings: the constructor runs before every service has
        // finished coming up, and this is what guarantees all enabled rows exist on first show.
        Widget.ApplyAppearance(ServiceContainer.Settings.SpeedMeter);
        ResizeToContent();
        PositionOnScreen();

        Update(new NetworkSpeedSample());
        SetStats(SystemStats.Empty);
        ApplyClickThrough();
        ApplyStrictTopmostTimer();
        SyncBackdropGeometry();
    }

    /// <summary>Passes the widget window position on the display to the live blur control.</summary>
    private void SyncBackdropGeometry()
    {
        try
        {
            if (AppWindow is not { } appWindow) return;
            var area = ResolveArea();
            double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            Widget.SetScreenGeometry(appWindow.Position, appWindow.Size, area.OuterBounds, scale);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Backdrop geometry error: {ex.Message}");
        }
    }

    /// <summary>
    /// Glass and Custom with blur above 0 use the desktop acrylic backdrop; Follow Windows uses
    /// Mica. The widget draws its own tinted card on top. Other presets use the transparent
    /// backdrop so the window does not show its opaque black surface.
    /// </summary>
    private bool _usingHostBlurChrome;

    private void ApplyBackdrop(SpeedMeterSettings? settingsOverride = null)
    {
        try
        {
            var settings = settingsOverride ?? ServiceContainer.Settings.SpeedMeter;
            var preset = settings.ThemePreset ?? "Glass";

            var mica = MicaController.IsSupported();

            bool isGlass = string.Equals(preset, "Glass", StringComparison.OrdinalIgnoreCase);
            bool isCustom = string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase);
            int blurAmount = Math.Clamp(settings.BlurAmountPercent, 0, 40);
            bool useLiveBlur = (isGlass || isCustom) && blurAmount > 0;
            bool useMica = string.Equals(preset, "FollowWindows", StringComparison.OrdinalIgnoreCase) && mica;

            // Keep the widget out of its own live capture so it blurs the desktop behind it.
            _forceCaptureExclusion = useLiveBlur;
            ApplyWindowChrome(useMica);

            // Glass and Custom blur draw the live blurred desktop inside the widget (like the
            // brightness page blur overlay), so the window only needs a transparent surface.
            if (useMica)
            {
                if (SystemBackdrop is not AlwaysActiveMicaBackdrop)
                {
                    SystemBackdrop = new AlwaysActiveMicaBackdrop();
                }
            }
            else if (SystemBackdrop is not TransparentBackdrop)
            {
                SystemBackdrop = new TransparentBackdrop();
            }

            ApplyCaptureAffinity();
            Widget.SetBackdropAvailable(useLiveBlur || useMica);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Backdrop error: {ex.Message}");
        }
    }

    /// <summary>
    /// After the first frame exists, make the window per-pixel transparent (so the rounded card
    /// shows the desktop through its corners) and keep it out of Alt+Tab and focus.
    /// </summary>
    private void ApplyWindowChrome(bool? useHostBackdropOverride = null)
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            bool useHostBackdrop = useHostBackdropOverride ?? _usingHostBlurChrome;
            _usingHostBlurChrome = useHostBackdrop;

            // DWM rounds the whole window (including the backdrop) for blur presets, since a
            // custom window region stops the system backdrop from rendering.
            uint cornerPref = useHostBackdrop ? DWMWCP_ROUNDSMALL : DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(uint));

            // The composition backdrop only renders with the minimal chrome: no non-client
            // rendering policy and no DWM blur-behind call.
            uint ncPolicy = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hWnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(uint));

            if (useHostBackdrop)
            {
                uint noBorder = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(hWnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));
            }

            // The legacy host backdrop brush would replace the composition Mica backdrop.
            uint hostBackdrop = useHostBackdrop ? 0u : 1u;
            DwmSetWindowAttribute(hWnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref hostBackdrop, sizeof(uint));

            var margins = new MARGINS(-1);
            DwmExtendFrameIntoClientArea(hWnd, ref margins);

            // IsShownInSwitchers=false already keeps it out of Alt+Tab and the taskbar; the volume
            // overlay had WS_EX_TOOLWINDOW make the window invisible here, so it is not applied.
            var exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            exStyle |= WS_EX_NOACTIVATE;
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, exStyle);

            ApplyCaptureAffinity();

            if (_subclassProc == null)
            {
                _subclassProc = OnSubclassProc;
                SetWindowSubclass(hWnd, _subclassProc, 1, nint.Zero);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Chrome error: {ex.Message}");
        }
    }

    private delegate nint SubclassProc(nint hWnd, uint msg, nint wParam, nint lParam, nint id, nint data);
    private SubclassProc? _subclassProc;

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc proc, nint id, nint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc proc, nint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);

    private static nint OnSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam, nint id, nint data)
    {
        const uint WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO && lParam != nint.Zero)
        {
            nint result = DefSubclassProc(hWnd, msg, wParam, lParam);
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.x = 40;
            mmi.ptMinTrackSize.y = 30;
            Marshal.StructureToPtr(mmi, lParam, false);
            return result;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>Keeps the widget out of screenshots and screen sharing when the setting is on.</summary>
    private void ApplyCaptureAffinity()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            var exclude = ServiceContainer.Settings.SpeedMeter.HideFromCapture || _forceCaptureExclusion;
            var want = exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE;

            // Compare with the real window state, not with our last request: the window may have
            // been set to WDA_NONE in between, and Windows can reset the affinity on its own.
            if (GetWindowDisplayAffinity(hWnd, out var current) && current == want) return;

            SetWindowDisplayAffinity(hWnd, want);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Capture affinity error: {ex.Message}");
        }
    }

    private void ResizeToContent()
    {
        try
        {
            // The control is already in the live tree, so its desired size is cached for the
            // window's current constraints; invalidating gives the intrinsic (unconstrained) size.
            Widget.InvalidateMeasure();
            Widget.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = Widget.DesiredSize;

            // AppWindow sizes are physical pixels, DesiredSize is DIPs.
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;

            // Before the first layout pass the content can measure to nothing; a small fallback
            // keeps the window from appearing at its huge default size.
            if (size.Width < 20 || size.Height < 20)
            {
                size = new Windows.Foundation.Size(320, 80);
            }

            var width = Math.Max(1, (int)Math.Ceiling(size.Width * scale));
            var height = Math.Max(1, (int)Math.Ceiling(size.Height * scale));

            if (AppWindow is not { } appWindow) return;
            bool sizeChanged = appWindow.Size.Width != width || appWindow.Size.Height != height;
            if (sizeChanged)
            {
                appWindow.Resize(new SizeInt32(width, height));
            }
            if (!sizeChanged) return;

            // Growing downwards must not push the widget off the bottom of the screen.
            var area = ResolveArea();
            var settings = ServiceContainer.Settings.SpeedMeter;
            var widgetSize = new SizeInt32(width, height);
            var clamped = settings.SnapToEdges
                ? WidgetPositioner.Clamp(appWindow.Position, widgetSize, area.WorkArea)
                : WidgetPositioner.ClampKeepVisible(appWindow.Position, widgetSize, area.WorkArea);

            if (clamped.X != appWindow.Position.X || clamped.Y != appWindow.Position.Y)
            {
                appWindow.Move(clamped);
            }
            SyncBackdropGeometry();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Resize error: {ex.Message}");
        }
    }

    /// <summary>Finds the monitor the widget belongs on: the saved one if it still exists.</summary>
    private DisplayArea ResolveArea()
    {
        var settings = ServiceContainer.Settings.SpeedMeter;

        // Indexed access on purpose: enumerating DisplayArea.FindAll() throws InvalidCastException
        // in this WinRT projection, which aborted positioning and left the widget at the default
        // cascade position (and never saved it).
        var areas = DisplayArea.FindAll();

        if (!string.IsNullOrEmpty(settings.MonitorId))
        {
            for (var i = 0; i < areas.Count; i++)
            {
                if (DescribeArea(areas[i].WorkArea) == settings.MonitorId) return areas[i];
            }
        }

        if (AppWindow is { } appWindow)
        {
            var fromWindow = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            if (fromWindow is not null) return fromWindow;
        }

        return areas.Count > 0 ? areas[0] : DisplayArea.Primary;
    }

    private static string DescribeArea(RectInt32 work) => $"{work.X},{work.Y},{work.Width},{work.Height}";

    /// <summary>Places the widget at the stored percentage of its monitor work area.</summary>
    private void PositionOnScreen()
    {
        try
        {
            if (AppWindow is not { } appWindow) return;

            var settings = ServiceContainer.Settings.SpeedMeter;
            var area = ResolveArea();
            var size = appWindow.Size;

            var position = WidgetPositioner.FromPercent(settings, area.WorkArea, size);
            position = WidgetPositioner.ClampKeepVisible(position, size, area.WorkArea);

            // No SavePercent here: this also runs while the window is still being created, when
            // its size and monitor are not final yet, and it used to overwrite the remembered
            // spot with the default one. Only a drag or "Reset position" stores the position.
            appWindow.Move(position);
            SyncBackdropGeometry();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Position error: {ex.Message}");
        }
    }

    /// <summary>Where the widget currently sits, so the details flyout can open beside it.</summary>
    public (PointInt32 Position, SizeInt32 Size)? GetBounds()
        => AppWindow is { } appWindow ? (appWindow.Position, appWindow.Size) : null;

    /// <summary>Moves the widget back onto the primary monitor and stores that position.</summary>
    public void ResetPosition()
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        settings.PositionPercentX = 98;
        settings.PositionPercentY = 90;
        settings.MonitorId = null;

        PositionOnScreen();

        if (AppWindow is { } appWindow)
        {
            var area = ResolveArea();
            WidgetPositioner.SavePercent(settings, appWindow.Position, appWindow.Size, area.WorkArea);
            settings.MonitorId = DescribeArea(area.WorkArea);
        }
    }

    /// <summary>Re-applies appearance, chrome flags and geometry after a settings change.</summary>
    public void ApplySettings()
    {
        ApplyBackdrop();
        Widget.ApplyAppearance(ServiceContainer.Settings.SpeedMeter);
        ResizeToContent();
        PositionOnScreen();
        SyncBackdropGeometry();
        ApplyCaptureAffinity();
        ApplyClickThrough();
        ApplyAlwaysOnTop();
    }

    /// <summary>Temporarily applies a preset appearance for live preview without saving or moving the window.</summary>
    public void PreviewAppearance(SpeedMeterSettings settings)
    {
        ApplyBackdrop(settings);
        Widget.ApplyAppearance(settings);
        ResizeToContent();
        SyncBackdropGeometry();
    }

    /// <summary>Writes one reading into the widget with the configured units and decimals.</summary>
    public void Update(NetworkSpeedSample sample)
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        var units = settings.Units;
        var decimals = settings.Decimals;

        Widget.SetRates(
            SpeedFormatter.Format(sample.BytesDownPerSec, units, decimals),
            SpeedFormatter.Format(sample.BytesUpPerSec, units, decimals),
            sample.BytesDownPerSec,
            sample.BytesUpPerSec);

        Widget.AddSparkSample(sample.BytesDownPerSec, sample.BytesUpPerSec);

        // The widget is sized to its content; the content grows when a reading arrives.
        ResizeToContent();
    }

    /// <summary>Feeds the top CPU / RAM / disk / GPU process lines.</summary>
    public void SetTopApps(TopAppsStats stats)
    {
        Widget.SetTopApps(stats);
        ResizeToContent();
    }

    /// <summary>Updates the optional CPU / RAM / disk / GPU / battery rows.</summary>
    public void SetStats(SystemStats stats)
    {
        Widget.SetStats(stats);
        ResizeToContent();
    }

    /// <summary>Today's totals row plus the metered and VPN badges.</summary>
    public void SetUsage(long todayDown, long todayUp, bool metered, bool vpn)
    {
        Widget.SetUsage(todayDown, todayUp, metered, vpn);
        ResizeToContent();
    }

    /// <summary>Hides for full-screen apps / unhides afterwards without closing the window.</summary>
    public void SetFullscreenHidden(bool hidden)
    {
        _hiddenForFullscreen = hidden;
        ApplyVisibility();
    }

    /// <summary>Hidden because traffic stayed below the idle threshold.</summary>
    public void SetIdleHidden(bool hidden)
    {
        _idleHidden = hidden;
        ApplyVisibility();
    }

    /// <summary>Hidden because the connection is down and the user asked for that.</summary>
    public void SetDisconnectedHidden(bool hidden)
    {
        _disconnectedHidden = hidden;
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        var hide = _hiddenForFullscreen || _idleHidden || _disconnectedHidden;
        if (hide == _currentlyHidden) return;

        try
        {
            if (hide)
            {
                AppWindow?.Hide();
            }
            else
            {
                AppWindow?.Show();
                KeepOnTop();
            }

            _currentlyHidden = hide;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Visibility error: {ex.Message}");
        }
    }

    /// <summary>True when the mouse is over the widget, used to "peek" while idle-hidden.</summary>
    public bool ContainsCursor()
    {
        try
        {
            if (AppWindow is not { } appWindow) return false;
            if (!GetCursorPos(out var cursor)) return false;

            var position = appWindow.Position;
            var size = appWindow.Size;

            return cursor.x >= position.X && cursor.x < position.X + size.Width
                && cursor.y >= position.Y && cursor.y < position.Y + size.Height;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ApplyAlwaysOnTop()
    {
        try
        {
            bool alwaysOnTop = ServiceContainer.Settings.SpeedMeter.AlwaysOnTop;
            if (AppWindow?.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = alwaysOnTop;
            }

            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOACTIVATE = 0x0010;
            nint insertAfter = alwaysOnTop ? (nint)(-1) /* HWND_TOPMOST */ : (nint)(-2) /* HWND_NOTOPMOST */;
            SetWindowPos(hWnd, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] AlwaysOnTop error: {ex.Message}");
        }

        ApplyStrictTopmostTimer();
    }

    /// <summary>
    /// Strict mode: re-apply the top-most state every second so the widget also stays above
    /// other top-most windows. The island and the volume mixer use the same approach. Runs
    /// only while both "Always on top" and "Strict always on top" are on.
    /// </summary>
    private void ApplyStrictTopmostTimer()
    {
        try
        {
            var settings = ServiceContainer.Settings.SpeedMeter;
            bool strict = settings.AlwaysOnTop && settings.StrictAlwaysOnTop;

            if (!strict)
            {
                _strictTopmostTimer?.Stop();
                return;
            }

            if (_strictTopmostTimer == null)
            {
                _strictTopmostTimer = DispatcherQueue.CreateTimer();
                _strictTopmostTimer.Interval = TimeSpan.FromSeconds(1);
                _strictTopmostTimer.IsRepeating = true;
                _strictTopmostTimer.Tick += (_, _) => KeepOnTop();
            }

            if (!_strictTopmostTimer.IsRunning) _strictTopmostTimer.Start();
            KeepOnTop();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Strict topmost error: {ex.Message}");
        }
    }

    private void KeepOnTop()
    {
        if (!ServiceContainer.Settings.SpeedMeter.AlwaysOnTop) return;

        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOACTIVATE = 0x0010;

            SetWindowPos(hWnd, (nint)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Topmost error: {ex.Message}");
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    // ── Dragging ─────────────────────────────────────────────────────────────

    private Windows.Foundation.Point _dragStartPointDip;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartWindow;
    private bool _dragIsTouch;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        if (!settings.Draggable || settings.LockPosition || _clickThroughActive) return;

        var point = e.GetCurrentPoint(Widget);
        if (!point.Properties.IsLeftButtonPressed && !point.IsInContact) return;
        if (AppWindow is null) return;

        _dragIsTouch = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch;
        if (_dragIsTouch)
        {
            _dragStartPointDip = point.Position;
        }
        else
        {
            if (!GetCursorPos(out _dragStartCursor)) return;
            _dragStartWindow = AppWindow.Position;
        }

        _dragging = Widget.CapturePointer(e.Pointer);

        // Not marked handled: a press-and-release without movement should still raise Tapped.
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || AppWindow is null) return;

        if (!_dragIsTouch)
        {
            if (!GetCursorPos(out var cursor)) return;
            var target = new PointInt32(
                _dragStartWindow.X + (cursor.x - _dragStartCursor.x),
                _dragStartWindow.Y + (cursor.y - _dragStartCursor.y));
            AppWindow.Move(target);
            SyncBackdropGeometry();
            return;
        }

        var point = e.GetCurrentPoint(Widget);
        double scale = Widget.XamlRoot?.RasterizationScale ?? 1.0;
        int dx = (int)Math.Truncate((point.Position.X - _dragStartPointDip.X) * scale);
        int dy = (int)Math.Truncate((point.Position.Y - _dragStartPointDip.Y) * scale);
        if (Math.Abs(dx) < 2 && Math.Abs(dy) < 2) return;

        var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hWnd == nint.Zero) return;
        var pos = AppWindow.Position;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        SetWindowPos(hWnd, nint.Zero, pos.X + dx, pos.Y + dy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        SyncBackdropGeometry();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;

        _dragging = false;
        Widget.ReleasePointerCapture(e.Pointer);
        FinishDrag();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;

        _dragging = false;
        FinishDrag();
    }

    /// <summary>Snaps to a nearby edge, then stores the position as percentages.</summary>
    private void FinishDrag()
    {
        try
        {
            if (AppWindow is not { } appWindow) return;

            var settings = ServiceContainer.Settings.SpeedMeter;
            var area = ResolveArea();
            var size = appWindow.Size;
            var position = appWindow.Position;

            if (settings.SnapToEdges)
            {
                position = WidgetPositioner.Snap(position, size, area.WorkArea);
                position = WidgetPositioner.Clamp(position, size, area.WorkArea);
            }
            else
            {
                // Snapping is off: leave the widget where it was released, only keeping a
                // strip on screen so it stays reachable.
                position = WidgetPositioner.ClampKeepVisible(position, size, area.WorkArea);
            }

            appWindow.Move(position);
            SyncBackdropGeometry();

            WidgetPositioner.SavePercent(settings, position, size, area.WorkArea);
            settings.MonitorId = DescribeArea(area.WorkArea);
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Drop error: {ex.Message}");
        }
    }

    private void OnWidgetTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_dragging) return;
        _tapTimer?.Start();
    }

    private void OnWidgetDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Cancel the pending single-click action so a double-click never opens the flyout twice.
        _tapTimer?.Stop();

        var settings = ServiceContainer.Settings.SpeedMeter;
        switch (settings.DoubleClickAction)
        {
            case "Compact":
                settings.Compact = !settings.Compact;
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
                ApplySettings();
                break;

            case "None":
                break;

            default:
                ServiceContainer.SpeedMeterService?.ToggleFlyout();
                break;
        }

        e.Handled = true;
    }

    // ── Click-through ────────────────────────────────────────────────────────

    /// <summary>Applies WS_EX_TRANSPARENT | WS_EX_LAYERED so clicks pass through, unless Alt is held.</summary>
    private void ApplyClickThrough(bool forceOff = false)
    {
        bool clickThroughSetting = ServiceContainer.Settings.SpeedMeter.ClickThrough;
        var want = !forceOff && clickThroughSetting;

        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const int flags = WS_EX_TRANSPARENT | WS_EX_LAYERED;
            var exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            var updated = want
                ? exStyle | flags
                : exStyle & ~flags;

            if (updated != exStyle)
            {
                SetWindowLongPtr(hWnd, GWL_EXSTYLE, updated);
                if (want)
                {
                    SetLayeredWindowAttributes(hWnd, 0, 255, 0x02 /* LWA_ALPHA */);
                }
                const uint SWP_NOSIZE = 0x0001;
                const uint SWP_NOMOVE = 0x0002;
                const uint SWP_NOZORDER = 0x0004;
                const uint SWP_NOACTIVATE = 0x0010;
                const uint SWP_FRAMECHANGED = 0x0020;
                SetWindowPos(hWnd, nint.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }

            _clickThroughActive = want;
            Widget.SetClickThroughActive(want);

            // Keep the Alt poll timer running whenever ClickThrough is enabled in settings,
            // so releasing Alt restores click-through instead of leaving it permanently off.
            if (clickThroughSetting)
            {
                if (_altTimer != null && !_altTimer.IsRunning) _altTimer.Start();
            }
            else
            {
                _altTimer?.Stop();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Click-through error: {ex.Message}");
        }
    }

    private void UpdateClickThroughForAlt()
    {
        if (!ServiceContainer.Settings.SpeedMeter.ClickThrough)
        {
            _altTimer?.Stop();
            return;
        }

        var altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        ApplyClickThrough(forceOff: altDown);
    }
}

/// <summary>
/// Mica backdrop that keeps its desktop-tinted look when the window is not focused.
/// The built-in MicaBackdrop goes to a solid colour when its window is inactive, and the
/// widget is never activated (WS_EX_NOACTIVATE).
/// </summary>
public sealed class AlwaysActiveMicaBackdrop : SystemBackdrop
{
    private MicaController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private FrameworkElement? _root;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        try
        {
            _configuration = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = ResolveTheme(xamlRoot)
            };

            _controller = new MicaController { Kind = MicaKind.Base };
            _controller.SetSystemBackdropConfiguration(_configuration);
            _controller.AddSystemBackdropTarget(connectedTarget);

            if (xamlRoot.Content is FrameworkElement root)
            {
                _root = root;
                _root.ActualThemeChanged += OnActualThemeChanged;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Mica backdrop error: {ex.Message}");
            _controller?.Dispose();
            _controller = null;
            _configuration = null;
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        try
        {
            if (_root != null) _root.ActualThemeChanged -= OnActualThemeChanged;
            _root = null;
            _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
            _controller?.Dispose();
        }
        catch { }
        _controller = null;
        _configuration = null;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_configuration != null && _root?.XamlRoot != null)
        {
            _configuration.Theme = ResolveTheme(_root.XamlRoot);
        }
    }

    private static SystemBackdropTheme ResolveTheme(XamlRoot xamlRoot)
        => xamlRoot.Content is FrameworkElement root
            ? root.ActualTheme switch
            {
                ElementTheme.Dark => SystemBackdropTheme.Dark,
                ElementTheme.Light => SystemBackdropTheme.Light,
                _ => SystemBackdropTheme.Default
            }
            : SystemBackdropTheme.Default;
}
