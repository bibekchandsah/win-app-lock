using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Services;
using AppLock.Services.SpeedMeter;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace AppLock.Views;

/// <summary>
/// Resource warning toast: shows the app icon (with letter fallback), metric badges for every
/// exceeded resource, and an "Add to exception list" button when an app name is known.
/// </summary>
public sealed partial class ResourceWarningToastWindow : Window
{
    private const int GWL_EXSTYLE      = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint DWMWA_NCRENDERING_POLICY = 2;
    private const uint DWMNCRP_DISABLED          = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight;
        public MARGINS(int all) { cxLeftWidth = cxRightWidth = cyTopHeight = cyBottomHeight = all; }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint h, int n);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint h, int n, nint v);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, uint attr, ref uint val, uint size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS m);

    private readonly string? _appName;
    private DispatcherQueueTimer? _dismissTimer;

    /// <param name="title">Toast title, e.g. "Chrome is using high CPU".</param>
    /// <param name="subtitle">Detail line, e.g. "92% · warning at 85%".</param>
    /// <param name="appName">Process / display name used for the exception list (nullable).</param>
    /// <param name="appPath">Full path for icon extraction (nullable).</param>
    /// <param name="metrics">Set of exceeded metric keys: "cpu","ram","disk","gpu","wifi".</param>
    public ResourceWarningToastWindow(
        string title,
        string subtitle,
        string? appName  = null,
        string? appPath  = null,
        IReadOnlySet<string>? metrics = null)
    {
        InitializeComponent();
        _appName = appName;

        TitleText.Text    = title;
        SubtitleText.Text = subtitle;

        ApplyTheme();
        SetupWindow();
        ApplyNoActivate();
        ApplyWindowChrome();
        PrimeFirstFrame();

        // ── App icon ──────────────────────────────────────────────────────────
        if (!string.IsNullOrWhiteSpace(appPath))
        {
            try
            {
                var bmp = new BitmapImage(new Uri(appPath));
                AppIconImage.Source    = bmp;
                AppIconImage.Visibility = Visibility.Visible;
                LetterBadge.Visibility  = Visibility.Collapsed;
            }
            catch
            {
                // fall back to letter badge
                SetLetterFallback(appName);
            }
        }
        else
        {
            SetLetterFallback(appName);
        }

        // ── Metric icon on the corner badge ───────────────────────────────────
        MetricIcon.Glyph = PickPrimaryGlyph(metrics);

        // ── Chip row ──────────────────────────────────────────────────────────
        bool any = false;
        if (metrics != null)
        {
            if (metrics.Contains("cpu"))  { CpuBadge.Visibility  = Visibility.Visible; any = true; }
            if (metrics.Contains("ram"))  { RamBadge.Visibility  = Visibility.Visible; any = true; }
            if (metrics.Contains("disk")) { DiskBadge.Visibility = Visibility.Visible; any = true; }
            if (metrics.Contains("gpu"))  { GpuBadge.Visibility  = Visibility.Visible; any = true; }
            if (metrics.Contains("wifi")) { WifiBadge.Visibility = Visibility.Visible; any = true; }
            if (metrics.Contains("down")) { DownBadge.Visibility = Visibility.Visible; any = true; }
            if (metrics.Contains("up"))   { UpBadge.Visibility   = Visibility.Visible; any = true; }
        }
        if (any) BadgeRow.Visibility = Visibility.Visible;

        // ── Exception button ──────────────────────────────────────────────────
        if (!string.IsNullOrWhiteSpace(appName))
        {
            SuppressBtnText.Text   = $"Ignore warnings for {appName}";
            ActionRow.Visibility   = Visibility.Visible;
        }

        Card.Loaded        += OnLoaded;
        Card.PointerEntered += (_, _) => _dismissTimer?.Stop();
        Card.PointerExited  += (_, _) => StartDismissTimer();
    }

    private void SetLetterFallback(string? appName)
    {
        LetterText.Text        = string.IsNullOrWhiteSpace(appName) ? "!" : appName[0].ToString().ToUpperInvariant();
        LetterBadge.Visibility = Visibility.Visible;
        AppIconImage.Visibility = Visibility.Collapsed;
    }

    private static string PickPrimaryGlyph(IReadOnlySet<string>? m)
    {
        if (m == null) return "\uE950";           // processor
        if (m.Contains("cpu"))  return "\uE950";  // processor
        if (m.Contains("ram"))  return "\uEEA0";  // RAM
        if (m.Contains("disk")) return "\uEDA2";  // hard drive
        if (m.Contains("gpu"))  return "\uE964";  // Graphics card
        if (m.Contains("wifi")) return "\uE701";  // wifi
        if (m.Contains("down")) return "\uE896";  // download
        if (m.Contains("up"))   return "\uE898";  // upload
        return "\uE783";                           // alert
    }

    // ── Window chrome ─────────────────────────────────────────────────────────

    private void ApplyTheme()
    {
        try
        {
            var theme = ServiceContainer.Settings?.SpeedMeter?.Alerts?.ToastTheme ?? "FollowSystem";
            RootGrid.RequestedTheme = theme switch
            {
                "Dark"  => ElementTheme.Dark,
                "Light" => ElementTheme.Light,
                _       => ElementTheme.Default
            };
        }
        catch { RootGrid.RequestedTheme = ElementTheme.Default; }
    }

    private void SetupWindow()
    {
        try
        {
            if (AppWindow is not { } aw) return;
            aw.IsShownInSwitchers = false;
            if (aw.Presenter is OverlappedPresenter p)
            {
                p.IsResizable   = p.IsMinimizable = p.IsMaximizable = false;
                p.IsAlwaysOnTop = true;
                p.SetBorderAndTitleBar(false, false);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ResWarnToast] setup: {ex.Message}"); }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        MeasureAndPosition();
        AnimateIn();
        StartDismissTimer();
    }

    private void PrimeFirstFrame()
    {
        try
        {
            if (AppWindow is not { } aw) return;
            aw.Resize(new SizeInt32(360, 100));
            MoveToAnchor(360, 100);
        }
        catch { }
    }

    private void MoveToAnchor(int width, int height)
    {
        if (AppWindow is not { } aw) return;
        var area   = DisplayArea.GetFromWindowId(aw.Id, DisplayAreaFallback.Primary);
        var work   = area.WorkArea;
        const int margin = 16;

        // Resource warnings use the speed meter alert anchor; "Custom" keeps the banner's own.
        var anchor = SpeedMeterAlertAppearance.Anchor(ServiceContainer.Settings?.SpeedMeter?.Alerts);

        int x = anchor switch
        {
            "TopLeft" or "MiddleLeft" or "BottomLeft"   => work.X + margin,
            "TopRight" or "MiddleRight" or "BottomRight" => work.X + work.Width - width - margin,
            _                                            => work.X + (work.Width - width) / 2
        };
        int y = anchor switch
        {
            "TopLeft" or "TopCenter" or "TopRight"       => work.Y + margin,
            "BottomLeft" or "BottomCenter" or "BottomRight" => work.Y + work.Height - height - margin,
            _                                            => work.Y + (work.Height - height) / 2
        };

        aw.Move(new PointInt32(x, y));
    }

    private void MeasureAndPosition()
    {
        try
        {
            Card.Measure(new Windows.Foundation.Size(360, double.PositiveInfinity));
            var scale  = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            var width  = Math.Max(1, (int)Math.Ceiling(Card.DesiredSize.Width  * scale));
            var height = Math.Max(1, (int)Math.Ceiling(Card.DesiredSize.Height * scale));
            if (AppWindow is not { } aw) return;
            aw.Resize(new SizeInt32(width, height));
            MoveToAnchor(width, height);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ResWarnToast] layout: {ex.Message}"); }
    }

    private void ApplyWindowChrome()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;
            uint ncPolicy = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hWnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(uint));
            var margins = new MARGINS(-1);
            DwmExtendFrameIntoClientArea(hWnd, ref margins);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ResWarnToast] chrome: {ex.Message}"); }
    }

    private void ApplyNoActivate()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, GetWindowLongPtr(hWnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ResWarnToast] noactivate: {ex.Message}"); }
    }

    public void ShowWithoutActivating()
    {
        try
        {
            ApplyNoActivate();
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const int  SW_SHOWNA      = 8;
            const uint SWP_NOSIZE     = 0x0001;
            const uint SWP_NOMOVE     = 0x0002;
            const uint SWP_NOACTIVATE = 0x0010;
            const uint SWP_SHOWWINDOW = 0x0040;

            ShowWindow(hWnd, SW_SHOWNA);
            SetWindowPos(hWnd, (nint)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ResWarnToast] show: {ex.Message}"); }
    }

    private void AnimateIn()
    {
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1.0, Duration = TimeSpan.FromMilliseconds(200) };
        Storyboard.SetTarget(fade, Card);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private void StartDismissTimer()
    {
        _dismissTimer?.Stop();
        _dismissTimer = DispatcherQueue.CreateTimer();
        _dismissTimer.Interval = TimeSpan.FromSeconds(12);
        _dismissTimer.Tick += (_, _) => Close();
        _dismissTimer.Start();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void SuppressBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_appName)) return;
        try
        {
            var settings = ServiceContainer.Settings.SpeedMeter;
            if (!settings.WarnExcludedApps.Contains(_appName, StringComparer.OrdinalIgnoreCase))
            {
                settings.WarnExcludedApps.Add(_appName);
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
                ServiceContainer.NotifySpeedMeterWarnExcludedAppsChanged();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ResWarnToast] suppress: {ex.Message}");
        }
        finally
        {
            Close();
        }
    }
}
