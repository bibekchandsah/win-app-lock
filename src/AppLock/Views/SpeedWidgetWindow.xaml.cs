using System;
using System.Linq;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Services;
using AppLock.Services.SpeedMeter;
using Microsoft.UI.Composition;
using System.Numerics;
using Microsoft.Graphics.Canvas.Effects;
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
    private const uint DWMNCRP_DISABLED = 1;
    private const uint DWMWA_USE_HOSTBACKDROPBRUSH = 17;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWCP_DONOTROUND = 1;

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

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(nint hWnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fEnable;
        public nint hRgnBlur;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fTransitionOnMaximized;
    }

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
    private static extern bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _altTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _tapTimer;

    private bool _dragging;
    private bool _clickThroughActive;
    private bool _captureExcluded;
    private bool _hiddenForFullscreen;
    private bool _idleHidden;
    private bool _disconnectedHidden;
    private bool _currentlyHidden;

    public SpeedWidgetWindow()
    {
        InitializeComponent();
        Title = "Speed Meter";
        Widget.UseHostBackdropBlur = true;

        SetupWindow();

        // Build the first frame before the window is ever shown. Windows would otherwise display a
        // default-sized, unpainted (black) rectangle until Loaded ran, which is the large black
        // box that appeared when the app started.
        Update(new NetworkSpeedSample());
        ApplyBackdrop();
        ApplyWindowChrome();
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
        ApplyBackdrop();
        ApplyWindowChrome();

        // Rebuild once more from the saved settings: the constructor runs before every service has
        // finished coming up, and this is what guarantees all enabled rows exist on first show.
        Widget.ApplyAppearance(ServiceContainer.Settings.SpeedMeter);
        ResizeToContent();
        PositionOnScreen();

        Update(new NetworkSpeedSample());
        SetStats(SystemStats.Empty);
        ApplyClickThrough();
    }

    /// <summary>
    /// Glass uses the acrylic system backdrop and Follow Windows uses Mica; the widget draws its
    /// own rounded card on top. Without a backdrop those presets only showed the window's black
    /// default background, which is why opacity seemed to do nothing. Transparent draws no card fill
    /// at all, so it needs the transparent backdrop for the same reason: otherwise the window's own
    /// opaque surface is what shows behind the readings.
    /// </summary>
    private ConfigurableHostBlurBackdrop? _hostBlurBackdrop;

    private void ApplyBackdrop(SpeedMeterSettings? settingsOverride = null)
    {
        try
        {
            var settings = settingsOverride ?? ServiceContainer.Settings.SpeedMeter;
            var preset = settings.ThemePreset ?? "Glass";

            var mica = MicaController.IsSupported();

            bool isGlassOrCustom = string.Equals(preset, "Glass", StringComparison.OrdinalIgnoreCase)
                || string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase);
            bool useBlurBackdrop = isGlassOrCustom && settings.BlurAmountPercent > 0;

            if (useBlurBackdrop)
            {
                _hostBlurBackdrop ??= new ConfigurableHostBlurBackdrop();
                UpdateHostBlurGeometry(settings);

                if (!ReferenceEquals(SystemBackdrop, _hostBlurBackdrop))
                {
                    SystemBackdrop = _hostBlurBackdrop;
                }
            }
            else
            {
                _hostBlurBackdrop = null;
                if (string.Equals(preset, "FollowWindows", StringComparison.OrdinalIgnoreCase) && mica)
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
            }

            Widget.SetBackdropAvailable(preset switch
            {
                "FollowWindows" => mica,
                _ => false
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Backdrop error: {ex.Message}");
        }
    }

    private void UpdateHostBlurGeometry(SpeedMeterSettings? settingsOverride = null)
    {
        if (_hostBlurBackdrop == null) return;

        var settings = settingsOverride ?? ServiceContainer.Settings.SpeedMeter;
        float blurPx = Math.Clamp(settings.BlurAmountPercent, 0, 40);

        double dipW = Widget.ActualWidth > 0 ? Widget.ActualWidth : (AppWindow?.Size.Width ?? 200) / (Content?.XamlRoot?.RasterizationScale ?? 1.0);
        double dipH = Widget.ActualHeight > 0 ? Widget.ActualHeight : (AppWindow?.Size.Height ?? 80) / (Content?.XamlRoot?.RasterizationScale ?? 1.0);
        double widgetScale = Math.Clamp(settings.ScalePercent, 50, 250) / 100.0;
        float radius = (float)(Math.Clamp(settings.CornerRadiusPx, 0, 40) * widgetScale);

        _hostBlurBackdrop.Update(blurPx, (float)Math.Max(1, dipW), (float)Math.Max(1, dipH), radius);
    }

    private abstract class AlwaysActiveBackdropBase : SystemBackdrop
    {
        private ISystemBackdropControllerWithTargets? _controller;
        private SystemBackdropConfiguration? _config;

        protected abstract ISystemBackdropControllerWithTargets CreateController();
        protected virtual void ConfigureController(ISystemBackdropControllerWithTargets controller) { }

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            _controller = CreateController();
            _config = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = ResolveBackdropTheme(xamlRoot)
            };
            ConfigureController(_controller);
            _controller.AddSystemBackdropTarget(connectedTarget);
            _controller.SetSystemBackdropConfiguration(_config);
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            base.OnTargetDisconnected(disconnectedTarget);
            _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
            _controller?.Dispose();
            _controller = null;
            _config = null;
        }

        protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
        {
            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
            if (_controller != null && _config != null)
            {
                _config.IsInputActive = true;
                _config.Theme = ResolveBackdropTheme(xamlRoot);
                _controller.SetSystemBackdropConfiguration(_config);
            }
        }

        private static SystemBackdropTheme ResolveBackdropTheme(XamlRoot xamlRoot)
        {
            var theme = (xamlRoot?.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
            return theme switch
            {
                ElementTheme.Light => SystemBackdropTheme.Light,
                ElementTheme.Dark => SystemBackdropTheme.Dark,
                _ => Application.Current.RequestedTheme == ApplicationTheme.Light
                    ? SystemBackdropTheme.Light
                    : SystemBackdropTheme.Dark
            };
        }

        protected ISystemBackdropControllerWithTargets? ActiveController => _controller;
    }

    private sealed class AlwaysActiveMicaBackdrop : AlwaysActiveBackdropBase
    {
        protected override ISystemBackdropControllerWithTargets CreateController() => new MicaController();
    }

    private sealed class ConfigurableHostBlurBackdrop : SystemBackdrop
    {
        private static nint _wuiDispatcherQueueController;
        private Windows.UI.Composition.Compositor? _wuiCompositor;
        private Windows.UI.Composition.CompositionEffectBrush? _effectBrush;
        private Windows.UI.Composition.CompositionBackdropBrush? _hostBackdropBrush;
        private Windows.UI.Composition.CompositionRoundedRectangleGeometry? _maskGeo;
        private Windows.UI.Composition.ShapeVisual? _maskVisual;
        private Windows.UI.Composition.CompositionVisualSurface? _maskSurface;
        private Windows.UI.Composition.CompositionSurfaceBrush? _maskSurfaceBrush;
        private Windows.UI.Composition.CompositionMaskBrush? _outputMaskBrush;
        private float _blurPx = 12f;
        private float _width = 200f;
        private float _height = 80f;
        private float _radius = 12f;

        [StructLayout(LayoutKind.Sequential)]
        private struct DispatcherQueueOptions
        {
            public int dwSize;
            public int threadType;
            public int apartmentType;
        }

        [DllImport("CoreMessaging.dll")]
        private static extern int CreateDispatcherQueueController(
            DispatcherQueueOptions options,
            out nint dispatcherQueueController);

        private static void EnsureWindowsDispatcherQueue()
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() != null) return;
            if (_wuiDispatcherQueueController != nint.Zero) return;

            var options = new DispatcherQueueOptions
            {
                dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                threadType = 2,
                apartmentType = 0
            };
            CreateDispatcherQueueController(options, out _wuiDispatcherQueueController);
        }

        public void Update(float blurPx, float width, float height, float radius)
        {
            _blurPx = Math.Clamp(blurPx, 0f, 40f);
            _width = Math.Max(1f, width);
            _height = Math.Max(1f, height);
            _radius = Math.Max(0f, Math.Min(radius, Math.Min(_width, _height) * 0.5f));

            if (_effectBrush != null)
            {
                try { _effectBrush.Properties.InsertScalar("Blur.BlurAmount", _blurPx); } catch { }
            }

            if (_maskGeo != null && _maskVisual != null && _maskSurface != null)
            {
                try
                {
                    var sz = new Vector2(_width, _height);
                    _maskGeo.Size = sz;
                    _maskGeo.CornerRadius = new Vector2(_radius, _radius);
                    _maskVisual.Size = sz;
                    _maskSurface.SourceSize = sz;
                }
                catch { }
            }
        }

        protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            try
            {
                EnsureWindowsDispatcherQueue();
                _wuiCompositor ??= new Windows.UI.Composition.Compositor();
                _hostBackdropBrush ??= _wuiCompositor.CreateHostBackdropBrush();

                var blurEffect = new GaussianBlurEffect
                {
                    Name = "Blur",
                    Source = new Windows.UI.Composition.CompositionEffectSourceParameter("Backdrop"),
                    BlurAmount = _blurPx,
                    BorderMode = EffectBorderMode.Hard
                };

                using var factory = _wuiCompositor.CreateEffectFactory(
                    blurEffect,
                    new[] { "Blur.BlurAmount" });
                _effectBrush?.Dispose();
                _effectBrush = factory.CreateBrush();
                _effectBrush.SetSourceParameter("Backdrop", _hostBackdropBrush);

                var sz = new Vector2(_width, _height);
                _maskGeo = _wuiCompositor.CreateRoundedRectangleGeometry();
                _maskGeo.Size = sz;
                _maskGeo.CornerRadius = new Vector2(_radius, _radius);

                var shape = _wuiCompositor.CreateSpriteShape(_maskGeo);
                shape.FillBrush = _wuiCompositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));

                _maskVisual = _wuiCompositor.CreateShapeVisual();
                _maskVisual.Size = sz;
                _maskVisual.Shapes.Add(shape);

                _maskSurface = _wuiCompositor.CreateVisualSurface();
                _maskSurface.SourceVisual = _maskVisual;
                _maskSurface.SourceSize = sz;

                _maskSurfaceBrush = _wuiCompositor.CreateSurfaceBrush(_maskSurface);
                _maskSurfaceBrush.Stretch = Windows.UI.Composition.CompositionStretch.None;

                _outputMaskBrush = _wuiCompositor.CreateMaskBrush();
                _outputMaskBrush.Source = _effectBrush;
                _outputMaskBrush.Mask = _maskSurfaceBrush;

                connectedTarget.SystemBackdrop = _outputMaskBrush;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SpeedMeter] HostBlur error: {ex.Message}");
            }
        }

        protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            try { disconnectedTarget.SystemBackdrop = null; } catch { }
            _outputMaskBrush?.Dispose(); _outputMaskBrush = null;
            _maskSurfaceBrush?.Dispose(); _maskSurfaceBrush = null;
            _maskSurface?.Dispose(); _maskSurface = null;
            _maskVisual?.Dispose(); _maskVisual = null;
            _maskGeo?.Dispose(); _maskGeo = null;
            _effectBrush?.Dispose(); _effectBrush = null;
            _hostBackdropBrush?.Dispose(); _hostBackdropBrush = null;
            _wuiCompositor?.Dispose(); _wuiCompositor = null;
            base.OnTargetDisconnected(disconnectedTarget);
        }

        protected override void OnDefaultSystemBackdropConfigurationChanged(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
        {
            if (_outputMaskBrush != null)
            {
                target.SystemBackdrop = _outputMaskBrush;
            }
        }
    }

    /// <summary>
    /// After the first frame exists, make the window per-pixel transparent (so the rounded card
    /// shows the desktop through its corners) and keep it out of Alt+Tab and focus.
    /// </summary>
    private void ApplyWindowChrome()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            uint cornerPref = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(uint));

            uint ncPolicy = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hWnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(uint));

            uint hostBackdrop = 1;
            DwmSetWindowAttribute(hWnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref hostBackdrop, sizeof(uint));

            var margins = new MARGINS(-1);
            DwmExtendFrameIntoClientArea(hWnd, ref margins);

            nint hRgn = CreateRectRgn(-2, -2, -1, -1);
            if (hRgn != nint.Zero)
            {
                var blur = new DWM_BLURBEHIND
                {
                    dwFlags = 0x00000001 | 0x00000002, // DWM_BB_ENABLE | DWM_BB_BLURREGION
                    fEnable = true,
                    hRgnBlur = hRgn
                };
                DwmEnableBlurBehindWindow(hWnd, ref blur);
                DeleteObject(hRgn);
            }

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

            var exclude = ServiceContainer.Settings.SpeedMeter.HideFromCapture;
            if (exclude == _captureExcluded) return;

            _captureExcluded = SetWindowDisplayAffinity(hWnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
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
            UpdateHostBlurGeometry();
            if (appWindow.Size.Width == width && appWindow.Size.Height == height) return;

            appWindow.Resize(new SizeInt32(width, height));

            // Growing downwards must not push the widget off the bottom of the screen.
            var area = ResolveArea();
            var clamped = WidgetPositioner.Clamp(appWindow.Position, new SizeInt32(width, height), area.WorkArea);

            if (clamped.X != appWindow.Position.X || clamped.Y != appWindow.Position.Y)
            {
                appWindow.Move(clamped);
            }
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
            position = WidgetPositioner.Clamp(position, size, area.WorkArea);

            // No SavePercent here: this also runs while the window is still being created, when
            // its size and monitor are not final yet, and it used to overwrite the remembered
            // spot with the default one. Only a drag or "Reset position" stores the position.
            appWindow.Move(position);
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
            }

            position = WidgetPositioner.Clamp(position, size, area.WorkArea);
            appWindow.Move(position);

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
