using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace AppLock.Views;

/// <summary>
/// AppLock's user-configurable desktop notification: themed, rounded, topmost, never activated,
/// sized to its content, with an optional icon (and corner badge), optional descriptor chips and
/// optional action buttons.
/// </summary>
public sealed partial class CustomNotificationWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint DWMWA_NCRENDERING_POLICY = 2;
    private const uint DWMNCRP_DISABLED = 1;

    // Sizes are in DIPs; the window itself is sized in physical pixels from the rasterization scale.
    // Windows 11 toast width. The height follows the content, with a toast-like minimum below.
    private const int NotificationWidthDip = 364;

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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    /// <summary>PNG of AppLock's own exe icon, produced once per process for the "app icon" choice.</summary>
    private static string? _appIconFile;

    private readonly CustomNotificationSettings _settings;
    private readonly bool _hasActions;
    private readonly Action? _onClick;
    private DispatcherQueueTimer? _dismissTimer;

    /// <summary>Raised after the card has been measured, so the service can place the stack.</summary>
    public event EventHandler? Measured;

    /// <summary>Current window size in physical pixels, set when the window is sized.</summary>
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }

    public CustomNotificationWindow(
        string title,
        string message,
        NotificationSeverity severity,
        string? iconGlyph = null,
        string? iconImagePath = null,
        string? iconBadgeGlyph = null,
        IReadOnlyList<CustomNotificationBadge>? badges = null,
        IReadOnlyList<CustomNotificationAction>? actions = null,
        string? imagePath = null,
        string? appName = null,
        CustomNotificationSettings? settingsOverride = null,
        Action? onClick = null)
    {
        InitializeComponent();

        // The service hands in a copy when a caller overrides position, theme or sound for its own
        // alerts (Port Watch); otherwise this is the user's global custom notification settings.
        _settings = settingsOverride ?? ServiceContainer.Settings.CustomNotification;
        _hasActions = actions is { Count: > 0 };
        _onClick = onClick;

        ApplySeverity(severity);
        ApplyIcon(iconGlyph, iconImagePath);
        ApplyIconBadge(iconBadgeGlyph);
        BuildBadges(badges);
        BuildActions(actions);

        TitleText.Text = title;
        MessageText.Text = message;
        ApplyRichLayout(imagePath, appName);

        ApplyTheme();
        SetupWindow();

        // Build the first frame before it is shown so a black rectangle never flashes.
        ApplyNoActivate();
        ApplyWindowChrome();
        ApplyLayeredOpacity();
        PrimeFirstFrame();

        Card.Loaded += OnLoaded;
        Card.PointerEntered += (_, _) => _dismissTimer?.Stop();
        Card.PointerExited += (_, _) => StartDismissTimer();
        Card.Tapped += OnCardTapped;
    }

    /// <summary>
    /// A click on the banner body opens the page the notification came from. The close button and
    /// the action buttons handle their own clicks, so a tap inside them is ignored here.
    /// </summary>
    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInsideButton(source)) return;

        _dismissTimer?.Stop();
        var click = _onClick;
        Close();

        if (click is null) return;
        try
        {
            click();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Click action failed: {ex.Message}");
        }
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase) return true;
        }
        return false;
    }

    /// <summary>
    /// The rich variant of the banner: a wide picture across the top, the app's name in the header
    /// and the notification's own title as a headline beneath it. Used for event and sale posts,
    /// where the picture and a single full-width button carry the message.
    /// </summary>
    private void ApplyRichLayout(string? imagePath, string? appName)
    {
        if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
        {
            try
            {
                HeroImage.Source = new BitmapImage(new Uri(imagePath));
                HeroPanel.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CustomNotification] Banner image failed: {ex.Message}");
            }
        }

        if (string.IsNullOrWhiteSpace(appName)) return;

        // The header line becomes the app name; the title moves down into the headline.
        HeadlineText.Text = TitleText.Text;
        HeadlineText.Visibility = Visibility.Visible;
        TitleText.Text = appName;
        TitleText.FontSize = 12;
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

        // A tinted tile behind the glyph; cleared again when an image fills the tile instead.
        IconTile.Background = new SolidColorBrush(color) { Opacity = 0.16 };
        IconBadge.Background = new SolidColorBrush(color);
    }

    /// <summary>
    /// Picks the icon: a caller supplied image or glyph first, then the user's choice from the
    /// settings page (message glyph, AppLock's own icon, or a custom image file).
    /// </summary>
    private void ApplyIcon(string? iconGlyph, string? iconImagePath)
    {
        if (!string.IsNullOrWhiteSpace(iconImagePath) && ShowImageIcon(iconImagePath)) return;

        if (!string.IsNullOrWhiteSpace(iconGlyph))
        {
            StatusIcon.Glyph = iconGlyph;
            return;
        }

        switch (_settings.IconKind)
        {
            case "App":
                if (ShowImageIcon(GetAppIconFile())) return;
                break;

            case "Custom":
                if (ShowImageIcon(ToPngIfIconFile(_settings.CustomIconPath))) return;
                break;
        }

        // Severity: the glyph and colour ApplySeverity already set.
    }

    private bool ShowImageIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

        try
        {
            StatusImage.Source = new BitmapImage(new Uri(path));
            StatusImage.Visibility = Visibility.Visible;
            StatusIcon.Visibility = Visibility.Collapsed;
            IconTile.Background = new SolidColorBrush(Colors.Transparent);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Icon load failed: {ex.Message}");
            return false;
        }
    }

    private void ApplyIconBadge(string? badgeGlyph)
    {
        if (string.IsNullOrWhiteSpace(badgeGlyph))
        {
            IconBadge.Visibility = Visibility.Collapsed;
            return;
        }

        BadgeIcon.Glyph = badgeGlyph;
        IconBadge.Visibility = Visibility.Visible;
    }

    /// <summary>Small chips under the description (for example "Disk", "TCP 8080").</summary>
    private void BuildBadges(IReadOnlyList<CustomNotificationBadge>? badges)
    {
        if (badges is not { Count: > 0 }) return;

        // Tinted with the window accent, like the chip in the notification this mirrors.
        var accent = MainWindow.GetWindowAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        var chipFill = new SolidColorBrush(accent) { Opacity = 0.18 };

        foreach (var badge in badges)
        {
            if (string.IsNullOrWhiteSpace(badge.Text)) continue;

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (!string.IsNullOrWhiteSpace(badge.Glyph))
            {
                content.Children.Add(new FontIcon
                {
                    Glyph = badge.Glyph,
                    FontSize = 10,
                    Foreground = accentBrush
                });
            }

            content.Children.Add(new TextBlock
            {
                Text = badge.Text,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });

            BadgesPanel.Children.Add(new Border
            {
                Background = chipFill,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Child = content
            });
        }

        BadgesPanel.Visibility = BadgesPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>BitmapImage cannot load .ico files, so they are converted to a temp PNG first.</summary>
    private static string? ToPngIfIconFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return path;
        if (!path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) return path;

        try
        {
            using var icon = new System.Drawing.Icon(path);
            using var bitmap = icon.ToBitmap();

            var dir = Path.Combine(Path.GetTempPath(), "AppLock");
            Directory.CreateDirectory(dir);
            var png = Path.Combine(dir, "custom-notification-icon.png");

            bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            return png;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Icon convert failed: {ex.Message}");
            return path;
        }
    }

    private static string? GetAppIconFile()
    {
        if (_appIconFile != null) return _appIconFile;

        try
        {
            var exe = Environment.ProcessPath
                ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;

            if (string.IsNullOrEmpty(exe)) return null;

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if (icon is null) return null;

            var dir = Path.Combine(Path.GetTempPath(), "AppLock");
            Directory.CreateDirectory(dir);
            var png = Path.Combine(dir, "notification-app-icon.png");

            using var bitmap = icon.ToBitmap();
            bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);

            _appIconFile = png;
            return png;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] App icon failed: {ex.Message}");
            return null;
        }
    }

    private void BuildActions(IReadOnlyList<CustomNotificationAction>? actions)
    {
        if (actions is not { Count: > 0 }) return;

        for (int i = 0; i < actions.Count; i++)
        {
            ActionsPanel.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var action = actions[i];
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(10, 5, 10, 5)
            };

            if (string.IsNullOrWhiteSpace(action.Glyph))
            {
                button.Content = action.Text;
            }
            else
            {
                var content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center
                };

                content.Children.Add(new FontIcon { Glyph = action.Glyph, FontSize = 12 });
                content.Children.Add(new TextBlock { Text = action.Text, TextTrimming = TextTrimming.CharacterEllipsis });

                button.Content = content;
            }

            button.Click += (_, _) =>
            {
                _dismissTimer?.Stop();

                try
                {
                    action.Invoke?.Invoke();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[CustomNotification] Action '{action.Text}' failed: {ex.Message}");
                }

                Close();
            };

            Grid.SetColumn(button, i);
            ActionsPanel.Children.Add(button);
        }

        ActionsPanel.Visibility = Visibility.Visible;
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
        ApplyLayeredOpacity();
        MeasureAndPosition();
        AnimateIn();
        StartDismissTimer();
    }

    /// <summary>The configured transparency as a layered-window alpha, clamped to 10-100%.</summary>
    private static byte AlphaFor(int opacityPercent) =>
        (byte)Math.Round(Math.Clamp(opacityPercent, 10, 100) / 100.0 * 255);

    /// <summary>
    /// Sets the notification's transparency on the window itself with WS_EX_LAYERED and
    /// SetLayeredWindowAttributes, the same way the app's own toasts do it, clamped to 10-100%.
    /// XAML and compositor opacity could be overwritten by sizing or animations, so only the
    /// window's own alpha decides how see-through the banner is.
    /// </summary>
    private void ApplyLayeredOpacity()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            var exStyle = (int)GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_LAYERED) == 0)
            {
                exStyle |= WS_EX_LAYERED;
                SetWindowLongPtr(hWnd, GWL_EXSTYLE, exStyle);

                // A window that is already shown only picks up the layered style after a frame change.
                const uint SWP_FRAMECHANGED = 0x0020;
                const uint SWP_NOMOVE = 0x0002;
                const uint SWP_NOSIZE = 0x0001;
                const uint SWP_NOZORDER = 0x0004;
                const uint SWP_NOACTIVATE = 0x0010;

                SetWindowPos(hWnd, nint.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }

            SetLayeredWindowAttributes(hWnd, 0, AlphaFor(_settings.OpacityPercent), LWA_ALPHA);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Opacity error: {ex.Message}");
        }
    }

    /// <summary>Sizes and places the window from an estimate, before the card has been measured.</summary>
    private void PrimeFirstFrame()
    {
        try
        {
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            var estimatedWidth = (int)Math.Ceiling(NotificationWidthDip * scale);
            var estimatedHeight = (int)Math.Ceiling((_hasActions ? 148 : 96) * scale);

            PixelWidth = estimatedWidth;
            PixelHeight = estimatedHeight;

            if (AppWindow is not { } appWindow) return;

            appWindow.Resize(new SizeInt32(estimatedWidth, estimatedHeight));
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
            Card.Measure(new Windows.Foundation.Size(NotificationWidthDip, double.PositiveInfinity));
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;

            var width = Math.Max(1, (int)Math.Ceiling(NotificationWidthDip * scale));
            var height = Math.Max(1, (int)Math.Ceiling(Card.DesiredSize.Height * scale));

            PixelWidth = width;
            PixelHeight = height;

            if (AppWindow is { } appWindow)
                appWindow.Resize(new SizeInt32(width, height));

            Measured?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Layout error: {ex.Message}");
        }
    }

    /// <summary>
    /// Places this banner in the active group. The size list is ordered newest first, matching the
    /// service: index 0 is the newest. A pile puts the newest banner on top and tucks the older ones
    /// behind it, each showing only a thin strip; a stack keeps all of them fully visible below it.
    /// </summary>
    public void ApplyPlacement(int index, int count, string layout, IReadOnlyList<(int Width, int Height)> sizes)
    {
        if (AppWindow is not { } appWindow || sizes.Count == 0) return;

        count = Math.Clamp(count, 1, sizes.Count);
        index = Math.Clamp(index, 0, count - 1);

        try
        {
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var margin = Math.Clamp(_settings.MarginPx, 0, 200);
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            var gap = Math.Max(1, (int)Math.Round(8 * scale));

            bool left = _settings.Anchor is "TopLeft" or "MiddleLeft" or "BottomLeft";
            bool right = _settings.Anchor is "TopRight" or "MiddleRight" or "BottomRight";
            bool top = _settings.Anchor is "TopLeft" or "TopCenter" or "TopRight";
            bool bottom = _settings.Anchor is "BottomLeft" or "BottomCenter" or "BottomRight";

            bool pile = string.Equals(layout, "Pile", StringComparison.OrdinalIgnoreCase);

            int maxWidth = 0;
            int maxHeight = 0;
            int stackHeight = gap * (count - 1);
            for (int i = 0; i < count; i++)
            {
                maxWidth = Math.Max(maxWidth, sizes[i].Width);
                maxHeight = Math.Max(maxHeight, sizes[i].Height);
                stackHeight += sizes[i].Height;
            }

            // How much of an older banner stays in view below the one in front of it.
            int peek = Math.Max(2, (int)Math.Round(16 * scale));
            int totalHeight = pile ? maxHeight + peek * (count - 1) : stackHeight;

            int x = left
                ? work.X + margin
                : right
                    ? work.X + work.Width - margin - maxWidth
                    : work.X + (work.Width - maxWidth) / 2;

            int startY = top
                ? work.Y + margin
                : bottom
                    ? work.Y + work.Height - margin - totalHeight
                    : work.Y + (work.Height - totalHeight) / 2;

            // A group that does not fit still starts at the top margin rather than above it.
            startY = Math.Max(work.Y + margin, startY);

            // Index 0 is the newest: it takes the top spot and the older banners follow below it.
            int y = startY;
            for (int i = 0; i < index; i++)
                y += pile ? peek : sizes[i].Height + gap;

            appWindow.Move(new PointInt32(x, y));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Placement error: {ex.Message}");
        }
    }

    /// <summary>
    /// Raises this banner above the ones it overlaps, without taking focus. In a pile the newest
    /// banner has to sit in front of the older ones it is covering.
    /// </summary>
    public void BringToFront()
    {
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == nint.Zero) return;

            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOACTIVATE = 0x0010;

            SetWindowPos(hWnd, (nint)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Z-order error: {ex.Message}");
        }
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

    /// <summary>
    /// Shows the notification without activating it, so the foreground window keeps focus. The
    /// window still receives mouse input, so the close button and any action buttons work.
    /// </summary>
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

    /// <summary>
    /// How a new banner appears: slide in from an edge with a fade (the default), grow into place,
    /// a plain fade, or nothing at all. "Auto" slides in from the edge the banner is anchored to.
    /// Only the content animates; the window's own alpha stays the user's opacity setting
    /// (ApplyLayeredOpacity).
    /// </summary>
    private void AnimateIn()
    {
        var mode = ResolveAnimation();
        if (string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase)) return;

        var storyboard = new Storyboard();

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(200)
        };

        Storyboard.SetTarget(fade, RootGrid);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (string.Equals(mode, "Zoom", StringComparison.OrdinalIgnoreCase))
        {
            // Grow into place from slightly smaller: a banner anchored in the middle of the screen
            // has no edge to slide from, and this still gives it a direction.
            RootGrid.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            var scale = new ScaleTransform { ScaleX = 0.92, ScaleY = 0.92 };
            RootGrid.RenderTransform = scale;

            foreach (var property in new[] { "ScaleX", "ScaleY" })
            {
                var grow = new DoubleAnimation
                {
                    From = 0.92,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(240),
                    EasingFunction = easing
                };

                Storyboard.SetTarget(grow, scale);
                Storyboard.SetTargetProperty(grow, property);
                storyboard.Children.Add(grow);
            }
        }
        else if (!string.Equals(mode, "Fade", StringComparison.OrdinalIgnoreCase) &&
                 TryGetSlideOffset(mode, out var offsetX, out var offsetY))
        {
            // The card travels a little into its resting place from the chosen edge.
            var slideOffset = new TranslateTransform { X = offsetX, Y = offsetY };
            RootGrid.RenderTransform = slideOffset;

            if (offsetY != 0) storyboard.Children.Add(SlideBack(slideOffset, "Y", offsetY, easing));
            if (offsetX != 0) storyboard.Children.Add(SlideBack(slideOffset, "X", offsetX, easing));
        }

        storyboard.Begin();
    }

    /// <summary>"Auto" turns into the slide that matches the banner's anchor edge.</summary>
    private string ResolveAnimation()
    {
        var mode = _settings.Animation ?? string.Empty;

        if (!string.Equals(mode, "Auto", StringComparison.OrdinalIgnoreCase)) return mode;

        return _settings.Anchor switch
        {
            "TopLeft" or "TopCenter" or "TopRight" => "SlideTop",
            "BottomLeft" or "BottomCenter" or "BottomRight" => "SlideBottom",
            "MiddleLeft" => "SlideLeft",
            "MiddleRight" => "SlideRight",
            _ => "Zoom"
        };
    }

    /// <summary>
    /// Offset the slide starts from. Unknown values keep the original slide from above, so a setting
    /// written by an older build still animates.
    /// </summary>
    private static bool TryGetSlideOffset(string mode, out double offsetX, out double offsetY)
    {
        const double distance = 26;

        switch (mode.ToUpperInvariant())
        {
            case "SLIDELEFT":
                offsetX = -distance; offsetY = 0; return true;
            case "SLIDERIGHT":
                offsetX = distance; offsetY = 0; return true;
            case "SLIDEBOTTOM":
                offsetX = 0; offsetY = distance; return true;
            default:
                offsetX = 0; offsetY = -distance; return true;
        }
    }

    private static DoubleAnimation SlideBack(TranslateTransform target, string property, double from, EasingFunctionBase easing)
    {
        var slide = new DoubleAnimation
        {
            From = from,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = easing
        };

        Storyboard.SetTarget(slide, target);
        Storyboard.SetTargetProperty(slide, property);
        return slide;
    }

    private void StartDismissTimer()
    {
        _dismissTimer?.Stop();

        // Every banner obeys the configured "Show for" time, buttons or not; hovering it holds
        // it open (Card.PointerEntered) and leaving restarts the countdown.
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
