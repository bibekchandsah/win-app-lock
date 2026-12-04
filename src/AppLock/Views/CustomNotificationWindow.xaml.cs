using System;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace AppLock.Views;

/// <summary>
/// AppLock's user-configurable desktop notification: themed, rounded, topmost, never activated,
/// and sized to its content so the message always fits the window.
/// </summary>
public sealed partial class CustomNotificationWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint DWMWA_NCRENDERING_POLICY = 2;
    private const uint DWMNCRP_DISABLED = 1;

    private const int MinWidth = 280;
    private const int MaxWidth = 380;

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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    private readonly CustomNotificationSettings _settings;
    private DispatcherQueueTimer? _dismissTimer;

    public CustomNotificationWindow(string title, string message, NotificationSeverity severity)
    {
        InitializeComponent();

        _settings = ServiceContainer.Settings.CustomNotification;

        ApplySeverity(severity);
        TitleText.Text = title;
        MessageText.Text = message;

        RootGrid.Opacity = Math.Clamp(_settings.OpacityPercent, 0, 100) / 100.0;

        ApplyTheme();
        SetupWindow();

        // Build the first frame before it is shown so a black rectangle never flashes.
        ApplyNoActivate();
        ApplyWindowChrome();
        PrimeFirstFrame();

        Card.Loaded += OnLoaded;
        Card.PointerEntered += (_, _) => _dismissTimer?.Stop();
        Card.PointerExited += (_, _) => StartDismissTimer();
    }

    private void ApplySeverity(NotificationSeverity severity)
    {
        var (glyph, color) = severity switch
        {
            NotificationSeverity.Success => ("\uE73E", Windows.UI.Color.FromArgb(255, 0x4A, 0xDE, 0x80)),
            NotificationSeverity.Warning => ("\uE7BA", Windows.UI.Color.FromArgb(255, 0xE8, 0xA5, 0x00)),
            NotificationSeverity.Error => ("\uE783", Windows.UI.Color.FromArgb(255, 0xE8, 0x11, 0x23)),
            _ => ("\uE946", Windows.UI.Color.FromArgb(255, 0x00, 0x78, 0xD4))
        };

        StatusIcon.Glyph = glyph;
        StatusIcon.Foreground = new SolidColorBrush(color);
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _settings.Theme switch
        {
            "Dark" => ElementTheme.Dark,
            "Light" => ElementTheme.Light,
            _ => ElementTheme.Default
        };
    }

    private void SetupWindow()
    {
        try
        {
            if (AppWindow is not { } appWindow) return;

            appWindow.IsShownInSwitchers = false;

            var presenter = OverlappedPresenter.Create();
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.SetBorderAndTitleBar(false, false);
            appWindow.SetPresenter(presenter);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Setup error: {ex.Message}");
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        MeasureAndPosition();
        AnimateIn();
        StartDismissTimer();
    }

    /// <summary>Sizes and places the window from an estimate, before the card has been measured.</summary>
    private void PrimeFirstFrame()
    {
        try
        {
            const int estimatedWidth = 380;
            const int estimatedHeight = 96;

            if (AppWindow is not { } appWindow) return;

            appWindow.Resize(new SizeInt32(estimatedWidth, estimatedHeight));
            MoveToAnchor(estimatedWidth, estimatedHeight);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] First frame error: {ex.Message}");
        }
    }

    /// <summary>Resizes the window to the card it renders, so nothing is clipped or left empty.</summary>
    private void MeasureAndPosition()
    {
        try
        {
            Card.Measure(new Windows.Foundation.Size(MaxWidth, double.PositiveInfinity));
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;

            var width = Math.Clamp(
                (int)Math.Ceiling(Card.DesiredSize.Width * scale), MinWidth, MaxWidth);
            var height = Math.Max(1, (int)Math.Ceiling(Card.DesiredSize.Height * scale));

            if (AppWindow is not { } appWindow) return;

            appWindow.Resize(new SizeInt32(width, height));
            MoveToAnchor(width, height);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Layout error: {ex.Message}");
        }
    }

    private void MoveToAnchor(int width, int height)
    {
        if (AppWindow is not { } appWindow) return;

        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var margin = Math.Clamp(_settings.MarginPx, 0, 200);

        int x = _settings.Anchor switch
        {
            "TopLeft" or "MiddleLeft" or "BottomLeft" => work.X + margin,
            "TopRight" or "MiddleRight" or "BottomRight" => work.X + work.Width - width - margin,
            _ => work.X + (work.Width - width) / 2
        };

        int y = _settings.Anchor switch
        {
            "TopLeft" or "TopCenter" or "TopRight" => work.Y + margin,
            "BottomLeft" or "BottomCenter" or "BottomRight" => work.Y + work.Height - height - margin,
            _ => work.Y + (work.Height - height) / 2
        };

        appWindow.Move(new PointInt32(x, y));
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
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Chrome error: {ex.Message}");
        }
    }

    private void ApplyNoActivate()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            var exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            SetWindowLongPtr(hWnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] No-activate error: {ex.Message}");
        }
    }

    /// <summary>Shows the notification without activating it, so the foreground window keeps focus.</summary>
    public void ShowWithoutActivating()
    {
        try
        {
            ApplyNoActivate();
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const int SW_SHOWNA = 8;
            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOACTIVATE = 0x0010;
            const uint SWP_SHOWWINDOW = 0x0040;

            ShowWindow(hWnd, SW_SHOWNA);
            SetWindowPos(hWnd, (nint)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Show error: {ex.Message}");
        }
    }

    private void AnimateIn()
    {
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(200)
        };

        Storyboard.SetTarget(fade, Card);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private void StartDismissTimer()
    {
        _dismissTimer?.Stop();
        _dismissTimer = DispatcherQueue.CreateTimer();
        _dismissTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.DurationSeconds, 2, 30));
        _dismissTimer.Tick += (_, _) => Close();
        _dismissTimer.Start();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _dismissTimer?.Stop();
        Close();
    }
}
