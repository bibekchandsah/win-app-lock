using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AppLock.Views;
using AppLock.Services;
using AppLock.Services.Activity;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;
using System.Runtime.InteropServices;

namespace AppLock;

/// <summary>
/// Optional metadata for title-bar page search. Any <see cref="Page"/> in <c>AppLock.Views</c>
/// is discovered automatically; attach this attribute to customize its title, group, icon,
/// keywords, or hide internal pages with <see cref="Hidden"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PageSearchAttribute : Attribute
{
    public string? Title { get; set; }
    public string Group { get; set; } = "Tools";
    public string Glyph { get; set; } = "\uE71D";
    public string Keywords { get; set; } = string.Empty;
    public bool Hidden { get; set; }
}

public sealed record PageSearchEntry(
    string Title,
    string Group,
    string Glyph,
    string Keywords,
    Type   Page);

public sealed partial class MainWindow : Window
{
    // Win32 subclassing for WM_HOTKEY interception
    private delegate nint SUBCLASSPROC(nint hWnd, uint uMsg, nint wParam, nint lParam, nint uIdSubclass, nint dwRefData);
    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nint uIdSubclass, nint dwRefData);
    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nint uIdSubclass);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(nint hWnd, uint dwFlags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(nint hWnd);

    private const uint NOTIFY_FOR_THIS_SESSION = 0;
    private const uint WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WTS_CONSOLE_CONNECT = 0x1;
    private const int WTS_CONSOLE_DISCONNECT = 0x2;
    private const int WTS_REMOTE_CONNECT = 0x3;
    private const int WTS_REMOTE_DISCONNECT = 0x4;
    private const int WTS_SESSION_LOGON = 0x5;
    private const int WTS_SESSION_LOGOFF = 0x6;
    private const int WTS_SESSION_LOCK = 0x7;
    private const int WTS_SESSION_UNLOCK = 0x8;

    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private SUBCLASSPROC? _subclassProc; // keep delegate alive to prevent GC

    private SystemBackdropConfiguration? _backdropConfiguration;
    private MicaController? _micaController;
    private Microsoft.UI.Windowing.AppWindow? _appWindow;
    private bool _isExplicitExit = false;
    private bool _isAuthDialogOpen = false;
    private bool _loginShown = false;
    private bool _isMainAuthenticated = false;
    private int _emergencyHotkeyId = -1;
    private int _ringLightHotkeyId = -1;
    private int _notificationToggleHotkeyId = -1;
    private HWND _hwnd;
    private System.Drawing.Icon? _windowIcon;
    private bool _isNavPaneExpanded = false;
    private bool _startInTray;
    private DispatcherTimer? _toastTimer;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;
    private EventWaitHandle? _vaultAddIpcEvent;
    private CancellationTokenSource? _vaultAddIpcCts;

    internal static MainWindow? Instance { get; private set; }
    internal HWND Hwnd => _hwnd;

    // HWND_TOPMOST (-1) / HWND_NOTOPMOST (-2): CsWin32 does not generate these macros.
    private static readonly HWND HwndTopMost = new(new IntPtr(-1));
    private static readonly HWND HwndNoTopMost = new(new IntPtr(-2));

    /// <param name="startInTray">
    /// True when Windows launched the app (autostart): the window is created and hidden so only
    /// the tray icon shows, and the unlock prompt waits until the user opens the window.
    /// </param>
    public MainWindow(bool startInTray = false)
    {
        Instance = this;
        _startInTray = startInTray;
        InitializeComponent();
        
        // Get window handle
        var hWndNative = WindowNative.GetWindowHandle(this);
        _hwnd = new HWND(hWndNative);
        
        // Set window size & wire closing event
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWndNative);
        _appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1180, 760));
        _appWindow.Closing += AppWindow_Closing;
        
        // Configure custom title bar and window/taskbar icons
        SetupTitleBar();
        SetAppIcon();

        // Listen for Windows system accent color changes
        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += (s, e) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    SyncAppAccentColor();
                    UpdateTitleBarTheme();
                    UpdateNavSelection(ContentFrame.CurrentSourcePageType);
                    UpdateToastTheme();
                });
            };
        }
        catch { }
        SyncAppAccentColor();

        // Initialize in-app toast notification service host
        InitializeInAppToast();

        // Wire navigation selection tracking
        ContentFrame.Navigated += ContentFrame_Navigated;
        ContentFrame.NavigationFailed += (s, e) =>
        {
            LogService.LogAction("nav", $"ContentFrame NavigationFailed: {e.Exception?.Message}\n{e.Exception}");
            System.Diagnostics.Debug.WriteLine($"[NavigationFailed] {e.Exception}");
        };

        // WinUI shows the window before Mica's first frame, so the translucent tint painted over
        // black and the window appeared as a large black rectangle for the first seconds. Start
        // with the opaque shell colour and go back to the tint once the first page has loaded.
        PreventBlackFirstFrame();

        // Set up Mica backdrop
        SetupMica();
        
        // Set theme from user settings and keep title bar & nav in sync
        if (Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = ServiceContainer.CurrentTheme;
            rootElement.ActualThemeChanged += (s, e) =>
            {
                UpdateTitleBarTheme();
                UpdateNavSelection(ContentFrame.CurrentSourcePageType);
                UpdateToastTheme();
            };
        }
        UpdateTitleBarTheme();
        UpdateToastTheme();
        
        // Initialize collapsible navigation pane from settings
        SetNavPaneExpanded(ServiceContainer.Settings.IsNavPaneExpanded, saveSetting: false, animate: false);

        // Show/hide BitLocker nav based on platform support
        UpdateBitLockerNavVisibility();

        // Wire localization
        ServiceContainer.LocalizationService.LanguageChanged += (s, e) =>
        {
            DispatcherQueue.TryEnqueue(() => ApplyLocalization());
        };
        ApplyLocalization();

        // Initialize services
        InitializeServices();
        
        // Check first run
        if (ServiceContainer.AuthService.IsFirstRun)
        {
            ShowFirstRun();
        }
        else
        {
            // CRITICAL: Immediately lock all protected apps on app launch,
            // regardless of whether the user has entered the password for MainWindow yet!
            if (ServiceContainer.Settings.IsProtectionEnabled)
            {
                System.Diagnostics.Debug.WriteLine("App startup: Starting OverlayManager immediately to lock protected apps...");
                ServiceContainer.OverlayManager.Start();
            }

            // Hide navigation rail while login prompt is pending
            NavRailCard.Visibility = Visibility.Collapsed;
            Grid.SetColumn(ContentFrame, 0);
            ContentFrame.SetValue(Grid.ColumnSpanProperty, 2);

            // Show login immediately after loading completes
            ContentFrame.Loaded += async (s, e) =>
            {
                // Startup launches stay in the tray without a prompt; Show() asks for the
                // password once the user actually opens the window.
                if (!_loginShown && !_startInTray)
                {
                    _loginShown = true;
                    await ShowLogin();
                }
            };
        }
    }

    private void SetupTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try
        {
            var iconPngPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "32x32.png");
            if (System.IO.File.Exists(iconPngPath))
            {
                AppTitleIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(iconPngPath));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load title icon bitmap: {ex.Message}");
        }

        UpdateTitleBarTheme();
    }

    private void SetAppIcon()
    {
        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "icon.ico");
            if (System.IO.File.Exists(iconPath))
            {
                _appWindow?.SetIcon(iconPath);

                _windowIcon = new System.Drawing.Icon(iconPath);
                var hIcon = _windowIcon.Handle;
                if (hIcon != IntPtr.Zero)
                {
                    const uint WM_SETICON = 0x0080;
                    PInvoke.SendMessage(_hwnd, WM_SETICON, (WPARAM)(nuint)1 /* ICON_BIG */, (LPARAM)hIcon);
                    PInvoke.SendMessage(_hwnd, WM_SETICON, (WPARAM)(nuint)0 /* ICON_SMALL */, (LPARAM)hIcon);
                }
                System.Diagnostics.Debug.WriteLine($"Window and taskbar icon loaded from: {iconPath}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to set window icon: {ex.Message}");
        }
    }

    public bool IsDarkMode
    {
        get
        {
            if (Content is FrameworkElement rootElement)
            {
                if (rootElement.RequestedTheme == ElementTheme.Default)
                {
                    return Application.Current.RequestedTheme == ApplicationTheme.Dark;
                }
                return rootElement.RequestedTheme == ElementTheme.Dark;
            }
            return ServiceContainer.CurrentTheme == ElementTheme.Dark;
        }
    }

    public void UpdateTitleBarTheme()
    {
        bool isDark = IsDarkMode;

        if (AppTitleText != null)
        {
            AppTitleText.Foreground = isDark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(180, 255, 255, 255))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(180, 50, 50, 50));
        }

        // 1. Sync DWM Immersive Dark Mode for Win32 frame/borders
        unsafe
        {
            const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            int useDarkMode = isDark ? 1 : 0;
            PInvoke.DwmSetWindowAttribute(_hwnd, (DWMWINDOWATTRIBUTE)DWMWA_USE_IMMERSIVE_DARK_MODE, &useDarkMode, sizeof(int));
        }

        // 2. Sync AppWindowTitleBar caption button colors
        if (_appWindow?.TitleBar != null)
        {
            _appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
            _appWindow.TitleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            _appWindow.TitleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);

            if (isDark)
            {
                _appWindow.TitleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
                _appWindow.TitleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
                _appWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(30, 255, 255, 255);
                _appWindow.TitleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
                _appWindow.TitleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(50, 255, 255, 255);
                _appWindow.TitleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(128, 255, 255, 255);
            }
            else
            {
                _appWindow.TitleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 0, 0, 0);
                _appWindow.TitleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 0, 0, 0);
                _appWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(30, 0, 0, 0);
                _appWindow.TitleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 0, 0, 0);
                _appWindow.TitleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(50, 0, 0, 0);
                _appWindow.TitleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(128, 0, 0, 0);
            }
        }
    }

    public void UpdateNavTheme()
    {
        UpdateNavSelection(ContentFrame.CurrentSourcePageType);
    }

    private void ContentFrame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        UpdateNavSelection(e.SourcePageType);
    }

    public static Windows.UI.Color GetWindowAccentColor()
    {
        try
        {
            var uiSettings = new Windows.UI.ViewManagement.UISettings();
            return uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        }
        catch
        {
            return Windows.UI.Color.FromArgb(255, 0, 120, 212);
        }
    }

    public static void SyncAppAccentColor()
    {
        try
        {
            var accentColor = GetWindowAccentColor();
            Application.Current.Resources["AccentColor"] = accentColor;
            Application.Current.Resources["AccentBrush"] = new SolidColorBrush(accentColor);
        }
        catch { }
    }

    private void UpdateNavSelection(Type? pageType)
    {
        bool isProtection = pageType == typeof(ProtectionPage);
        bool isVault = pageType == typeof(VaultPage) || (pageType != null && pageType.FullName?.StartsWith("AppLock.Views.Vault") == true);
        bool isFeedback = pageType == typeof(FeedbackPage);
        bool isSettings = pageType == typeof(SettingsPage);
        bool isBitLocker = pageType == typeof(BitLockerPage);
        bool isInternetAccess = pageType == typeof(InternetAccessPage);
        bool isWebFilter = pageType == typeof(WebFilterPage);
        bool isOthers = pageType == typeof(OthersPage) ||
                        pageType == typeof(BrightnessPage) ||
                        pageType == typeof(EyeCarePage) ||
                        pageType == typeof(ClipboardSettingsPage) ||
                        pageType == typeof(ClipboardHistoryPage) ||
                        pageType == typeof(VolumeMixerSettingsPage) ||
                        pageType == typeof(NotificationsPage) ||
                        pageType == typeof(KeyboardPage) ||
                        pageType == typeof(SpeedMeterPage) ||
                        pageType == typeof(PcCheckerPage) ||
                        pageType == typeof(RingLightPage) ||
                        pageType == typeof(CustomNotificationPage) ||
                        pageType == typeof(WifiPasswordsPage) ||
                        pageType == typeof(SyncSettingsPage) ||
                        pageType == typeof(CameraPage) ||
                        pageType == typeof(FaceLockPage) ||
                        pageType == typeof(HardwareTestsPage) ||
                        pageType == typeof(Views.WindowIslandSettingsPage) ||
                        pageType == typeof(Views.TabGroups.TabGroupsPage);

        bool isDark = IsDarkMode;
        var windowAccentColor = GetWindowAccentColor();

        // Active accent: Exact Windows accent color
        var activeAccentBrush = new SolidColorBrush(windowAccentColor);

        // Active pill background: Subtle Fluent tint of the exact Windows accent color
        var activeBgBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(
            isDark ? (byte)42 : (byte)26,
            windowAccentColor.R,
            windowAccentColor.G,
            windowAccentColor.B));

        // Inactive icon: Crisp fluent secondary gray (#C5FFFFFF in dark, #3C3C3C in light mode - completely visible!)
        var inactiveIconBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(197, 255, 255, 255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(220, 60, 60, 60));

        // Active text
        var activeTextBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 25, 25, 25));

        // Inactive text
        var inactiveTextBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(180, 255, 255, 255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(200, 80, 80, 80));

        UpdateNavItem(isProtection, ProtectionNavBackground, ProtectionNavIndicator, ProtectionNavIcon, ProtectionNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        UpdateNavItem(isVault, VaultNavBackground, VaultNavIndicator, VaultNavIcon, VaultNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        UpdateNavItem(isFeedback, FeedbackNavBackground, FeedbackNavIndicator, FeedbackNavIcon, FeedbackNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        UpdateNavItem(isSettings, SettingsNavBackground, SettingsNavIndicator, SettingsNavIcon, SettingsNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        // Web Filter nav
        UpdateNavItem(isWebFilter, WebFilterNavBackground, WebFilterNavIndicator, WebFilterNavIcon, WebFilterNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        // Internet Access nav
        UpdateNavItem(isInternetAccess, InternetAccessNavBackground, InternetAccessNavIndicator, InternetAccessNavIcon, InternetAccessNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        // BitLocker nav (only if visible / supported)
        if (BitLockerNavButton?.Visibility == Visibility.Visible)
        {
            UpdateNavItem(isBitLocker, BitLockerNavBackground, BitLockerNavIndicator, BitLockerNavIcon, BitLockerNavLabel,
                activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);
        }

        // Others nav
        UpdateNavItem(isOthers, OthersNavBackground, OthersNavIndicator, OthersNavIcon, OthersNavLabel,
            activeBgBrush, activeAccentBrush, inactiveIconBrush, activeTextBrush, inactiveTextBrush);

        // Update toggle button and disabled nav items
        // Slide the accent pill to whichever row is selected.
        Button? selectedButton =
            isProtection ? ProtectionNavButton :
            isVault ? VaultNavButton :
            isFeedback ? FeedbackNavButton :
            isSettings ? SettingsNavButton :
            isWebFilter ? WebFilterNavButton :
            isInternetAccess ? InternetAccessNavButton :
            isBitLocker ? BitLockerNavButton :
            isOthers ? OthersNavButton : null;

        MoveNavSelectionPill(selectedButton, animate: true);

        if (NavTogglePaneIcon != null) NavTogglePaneIcon.Foreground = inactiveIconBrush;
        // Web Filter is a normal, enabled nav item now - no disabled tint.
    }

    private void UpdateNavItem(
        bool isSelected,
        Border? background,
        Border? indicator,
        FontIcon? icon,
        TextBlock? label,
        Brush activeBg,
        Brush activeAccent,
        Brush inactiveIcon,
        Brush activeText,
        Brush inactiveText)
    {
        if (background != null)
        {
            background.Background = activeBg;
            background.Opacity = 1.0;
            background.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
        }
        if (indicator != null)
        {
            // Selection is drawn by the single sliding pill (NavSelectionPill) instead.
            indicator.Background = activeAccent;
            indicator.Visibility = Visibility.Collapsed;
        }
        if (icon != null)
        {
            icon.Foreground = isSelected ? activeAccent : inactiveIcon;
        }
        if (label != null)
        {
            label.Foreground = isSelected ? activeText : inactiveText;
            label.FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    public void UpdateToastTheme()
    {
        if (InAppToastCard == null) return;

        bool isDark = IsDarkMode;
        InAppToastCard.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        var bgBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 36, 36, 36))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));

        var borderBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 65, 65, 65))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 215, 215, 215));

        // Use exact Windows accent color for the notification vertical line
        var windowAccentColor = GetWindowAccentColor();
        var accentBrush = new SolidColorBrush(windowAccentColor);

        var titleBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 24, 24));

        var msgBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(220, 210, 210, 210))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(220, 80, 80, 80));

        var closeBrush = isDark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(200, 180, 180, 180))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(200, 100, 100, 100));

        InAppToastCard.Background = bgBrush;
        InAppToastCard.BorderBrush = borderBrush;
        if (ToastAccentBar != null) ToastAccentBar.Background = accentBrush;
        if (ToastTitleText != null) ToastTitleText.Foreground = titleBrush;
        if (ToastMessageText != null) ToastMessageText.Foreground = msgBrush;
        if (ToastCloseIcon != null) ToastCloseIcon.Foreground = closeBrush;
    }

    private void PreventBlackFirstFrame()
    {
        if (RootGrid is null) return;

        try
        {
            if (Application.Current.Resources.TryGetValue("ShellWindowFallbackBrush", out var fallback) &&
                fallback is Microsoft.UI.Xaml.Media.Brush opaque)
            {
                RootGrid.Background = opaque;
            }

            var restored = false;
            Microsoft.UI.Dispatching.DispatcherQueueTimer? timer = null;

            void Restore()
            {
                if (restored) return;
                restored = true;

                timer?.Stop();
                ContentFrame.Navigated -= RestoreOnNavigate;

                // One dispatcher hop later the page's first frame and the backdrop are both up.
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (Application.Current.Resources.TryGetValue("ShellWindowTintBrush", out var tint) &&
                        tint is Microsoft.UI.Xaml.Media.Brush translucent)
                    {
                        RootGrid.Background = translucent;
                    }
                });
            }

            void RestoreOnNavigate(object? sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e) => Restore();

            // Covers the cases where the first navigation is delayed or never happens (locked app).
            timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => Restore();
            timer.Start();

            ContentFrame.Navigated += RestoreOnNavigate;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Startup] First-frame tint error: {ex.Message}");
        }
    }

    private void SetupMica()
    {
        if (MicaController.IsSupported())
        {
            _backdropConfiguration = new SystemBackdropConfiguration();
            _micaController = new MicaController();
            _micaController.SetSystemBackdropConfiguration(_backdropConfiguration);
            
            SystemBackdrop = new MicaBackdrop() { Kind = MicaKind.Base };
        }
        else if (RootGrid != null)
        {
            // No Mica (older Windows): fall back to the solid purple shell colour.
            RootGrid.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ShellWindowFallbackBrush"];
        }
    }

    private void ShowFirstRun()
    {
        var firstRunPage = new FirstRunPage(ServiceContainer.AuthService);
        firstRunPage.FirstRunCompleted += (s, e) =>
        {
            OnFirstRunComplete();
        };
        ContentFrame.Content = firstRunPage;
        
        // Hide navigation rail during first run
        NavRailCard.Visibility = Visibility.Collapsed;
        Grid.SetColumn(ContentFrame, 0);
        ContentFrame.SetValue(Grid.ColumnSpanProperty, 2);
    }

    public void OnFirstRunComplete()
    {
        _isMainAuthenticated = true;

        StartIdleMonitoring();

        // Restore navigation rail
        Grid.SetColumn(ContentFrame, 1);
        ContentFrame.ClearValue(Grid.ColumnSpanProperty);
        NavRailCard.Visibility = Visibility.Visible;
        
        // Navigate to protection page
        ContentFrame.Navigate(typeof(ProtectionPage));

        // Start overlay manager if protection is enabled
        if (ServiceContainer.Settings.IsProtectionEnabled)
        {
            ServiceContainer.OverlayManager.Start();
        }
    }

    private async Task ShowLogin()
    {
        if (_isMainAuthenticated) return;
        if (_isAuthDialogOpen) return;
        _isAuthDialogOpen = true;

        // Treat the window as a password prompt before the dialog shows. ContentDialog raises
        // Opened a moment after ShowAsync, so keys typed in that gap are skipped too.
        ActivityLogService.EnterSensitivePrompt(_hwnd.Value);

        try
        {
            // The window may have only just been restored from the tray, so give the XAML tree a
            // moment to produce a XamlRoot before hosting a dialog on it.
            for (int attempt = 0; attempt < 25 && ContentFrame.XamlRoot == null && Content?.XamlRoot == null; attempt++)
            {
                await Task.Delay(100);
            }

            while (!_isMainAuthenticated)
            {
                var dialog = new AuthDialog(ServiceContainer.AuthService)
                {
                    XamlRoot = ContentFrame.XamlRoot ?? Content?.XamlRoot,
                    Title = "AppLock is locked",
                    IntroText = "Enter your AppLock password to unlock.",
                    Context = AppLock.Models.AuthContext.AppLockScreen
                };

                try
                {
                    await dialog.ShowAsync();
                }
                catch (Exception ex)
                {
                    // Another ContentDialog was still open (e.g. one that was open when the idle
                    // lock fired). Close it and try the prompt once more instead of leaving the
                    // window usable without a password.
                    IdleService.Log($"Unlock prompt failed ({ex.Message}) - closing leftover dialogs");
                    CloseOpenDialogs();
                    await Task.Delay(150);
                    try
                    {
                        await dialog.ShowAsync();
                    }
                    catch (Exception ex2)
                    {
                        IdleService.Log($"Unlock prompt could not be shown: {ex2.Message}");
                        _isMainAuthenticated = false;
                        Hide();
                        _loginShown = false;
                        break;
                    }
                }

                System.Diagnostics.Debug.WriteLine($"IsAuthenticated: {dialog.IsAuthenticated}");

                // Check IsAuthenticated - this is set to true only when password is correct
                if (dialog.IsAuthenticated)
                {
                    _isMainAuthenticated = true;
                    System.Diagnostics.Debug.WriteLine("Authentication successful");
                    IdleService.Log("AppLock unlocked");

                    // Restore navigation rail. The page the user was on is kept; only an empty
                    // frame (first unlock after launch) is filled with the protection page.
                    Grid.SetColumn(ContentFrame, 1);
                    ContentFrame.ClearValue(Grid.ColumnSpanProperty);
                    NavRailCard.Visibility = Visibility.Visible;

                    if (ContentFrame.Content == null)
                    {
                        ContentFrame.Navigate(typeof(ProtectionPage));
                    }

                    // Start overlay manager if protection is enabled
                    try
                    {
                        if (ServiceContainer.Settings.IsProtectionEnabled)
                        {
                            ServiceContainer.OverlayManager.Start();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"ERROR during initialization: {ex.Message}");
                    }

                    NoteWindowActivity();

                    // The system-idle monitor stops itself when it fires, so start it again now
                    // that this session is unlocked and can be locked by it.
                    StartIdleMonitoring();

                    // Start the activity log session when the user turned on auto-start on the Sync page.
                    try { ServiceContainer.TryAutoStartActivityLog(); } catch { }
                    break;
                }
                else
                {
                    // Cancelled: stay locked and minimized to the tray. Nothing in the window may be
                    // used without the password.
                    _isMainAuthenticated = false;
                    Hide();
                    _loginShown = false;
                    IdleService.Log("Unlock cancelled - AppLock kept locked in the tray");
                    break;
                }
            }
        }
        finally
        {
            ActivityLogService.ExitSensitivePrompt();
            _isAuthDialogOpen = false;
        }
    }

    // ── Title-bar page search ─────────────────────────────────────────────────
    // Modelled after Windows Settings search:
    //   • Click or Ctrl+K → focus & open results (requires unlocked app)
    //   • Type            → instant ranked results with icon + group badge
    //   • ↑ / ↓           → list navigation (handled natively via TextMemberPath + ItemTemplate)
    //   • Enter / click   → navigate to highlighted/first result (checks _isMainAuthenticated)
    //   • Esc             → clear & close

    private bool _searchPointerHooked;

    // Pages that are internal/setup/debug or require navigation arguments and should not appear in search.
    private static readonly HashSet<Type> ExcludedSearchPages = new()
    {
        typeof(FirstRunPage),
        typeof(Views.Vault.VaultBrowserPage),
    };

    // Curated icons, groups, and keywords for built-in pages.
    // Any NEW Page added under AppLock.Views is automatically discovered without editing this map.
    private static readonly Dictionary<Type, (string Title, string Group, string Glyph, string Keywords)> CuratedPageMetadata = new()
    {
        [typeof(ProtectionPage)]           = ("Protection",         "Security",  "\uE72E", "protect apps block self discipline screen lock"),
        [typeof(VaultPage)]                = ("Vault",              "Security",  "\uF540", "passwords secrets notes storage vault"),
        [typeof(BitLockerPage)]            = ("BitLocker",          "Security",  "\uEDA2", "encryption drives lock unlock disk"),
        [typeof(InternetAccessPage)]       = ("Internet Access",    "Network",   "\uEB5E", "network firewall block apps online"),
        [typeof(WebFilterPage)]            = ("Web Filter",         "Network",   "\uE774", "websites domains categories allow block url filter"),
        [typeof(KeyboardPage)]             = ("Keyboard",           "Input",     "\uE765", "keyboard keys disable enable remap shortcuts"),
        [typeof(WifiPasswordsPage)]        = ("Wi-Fi Passwords",    "Network",   "\uE701", "wifi wireless network saved password wlan"),
        [typeof(BrightnessPage)]           = ("Brightness",         "Display",   "\uE706", "screen display monitors brightness dim"),
        [typeof(EyeCarePage)]              = ("Eye Care",           "Display",   "\uE7C8", "eye care screen warm filter blue light"),
        [typeof(WindowIslandSettingsPage)] = ("Window Island",      "Island",    "\uE78B", "island notch floating bar widget overlay"),
        [typeof(Views.TabGroups.TabGroupsPage)] = ("Tab Groups",    "Windows",   "\uE737", "tab groups beta reparent combine windows"),
        [typeof(ClipboardSettingsPage)]    = ("Clipboard Settings", "Clipboard", "\uE77F", "clipboard history copy paste settings"),
        [typeof(ClipboardHistoryPage)]     = ("Clipboard History",  "Clipboard", "\uE8C8", "clipboard items list copies history"),
        [typeof(VolumeMixerSettingsPage)]  = ("Volume Mixer",       "Audio",     "\uE767", "audio volume per app mixer sound"),
        [typeof(NotificationsPage)]        = ("Notifications",      "System",    "\uEA8F", "notifications toasts alerts banners"),
        [typeof(RingLightPage)]            = ("Ring Light",         "Camera",    "\uE714", "camera ring light recording webcam"),
        [typeof(CameraPage)]               = ("Camera",             "Camera",    "\uE722", "camera webcam preview settings"),
        [typeof(SpeedMeterPage)]           = ("Speed Meter",        "System",    "\uEC4A", "network speed cpu usage meter widget"),
        [typeof(PcCheckerPage)]            = ("PC Checker",         "System",    "\uE9D9", "system health check diagnostics pc info hardware"),
        [typeof(HardwareTestsPage)]        = ("Hardware Tests",     "System",    "\uE950", "hardware diagnostics keyboard display audio speaker test"),
        [typeof(SyncSettingsPage)]         = ("Sync",               "Cloud",     "\uE895", "firebase dashboard remote control devices sync"),
        [typeof(SettingsPage)]             = ("Settings",           "App",       "\uE713", "general options preferences app settings"),
        [typeof(FeedbackPage)]             = ("Feedback",           "App",       "\uED15", "message report support community"),
        [typeof(OthersPage)]               = ("Others",             "App",       "\uE712", "more tools list categories"),
    };

    private static readonly Lazy<PageSearchEntry[]> _discoveredPages = new(DiscoverPageSearchEntries);
    private static PageSearchEntry[] PageSearchEntries => _discoveredPages.Value;

    private static string FormatPageTitle(string typeName)
    {
        var raw = typeName.EndsWith("Page", StringComparison.Ordinal)
            ? typeName[..^4]
            : typeName;
        if (string.IsNullOrEmpty(raw)) return typeName;

        // Split PascalCase into words (e.g., "SmartFocusPage" -> "Smart Focus")
        var sb = new System.Text.StringBuilder(raw.Length + 4);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (i > 0 && char.IsUpper(c) &&
                (char.IsLower(raw[i - 1]) || (i + 1 < raw.Length && char.IsLower(raw[i + 1]))))
            {
                sb.Append(' ');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static PageSearchEntry[] DiscoverPageSearchEntries()
    {
        var pageBase = typeof(Page);
        var entries = new List<PageSearchEntry>();

        foreach (var type in typeof(MainWindow).Assembly.GetTypes())
        {
            if (type.IsAbstract || !type.IsClass || !pageBase.IsAssignableFrom(type))
                continue;

            var attr = (PageSearchAttribute?)Attribute.GetCustomAttribute(type, typeof(PageSearchAttribute));
            if (attr?.Hidden == true || ExcludedSearchPages.Contains(type))
                continue;

            // Only include pages under AppLock.Views* that end with "Page" (or explicitly opt in via [PageSearch])
            bool inViews = type.Namespace?.StartsWith("AppLock.Views", StringComparison.Ordinal) == true;
            if (attr == null && (!inViews || !type.Name.EndsWith("Page", StringComparison.Ordinal)))
                continue;

            // Frame.Navigate(Type) requires a public parameterless constructor
            if (type.GetConstructor(Type.EmptyTypes) == null)
                continue;

            if (attr != null)
            {
                var title = string.IsNullOrWhiteSpace(attr.Title) ? FormatPageTitle(type.Name) : attr.Title;
                var keywords = string.IsNullOrWhiteSpace(attr.Keywords) ? title.ToLowerInvariant() : attr.Keywords;
                entries.Add(new PageSearchEntry(title, attr.Group, attr.Glyph, keywords, type));
            }
            else if (CuratedPageMetadata.TryGetValue(type, out var meta))
            {
                entries.Add(new PageSearchEntry(meta.Title, meta.Group, meta.Glyph, meta.Keywords, type));
            }
            else
            {
                var title = FormatPageTitle(type.Name);
                entries.Add(new PageSearchEntry(title, "Tools", "\uE71D", title.ToLowerInvariant(), type));
            }
        }

        // Keep curated order first, then any newly discovered pages alphabetically
        var curatedOrder = CuratedPageMetadata.Keys
            .Select((t, idx) => (t, idx))
            .ToDictionary(x => x.t, x => x.idx);

        return entries
            .OrderBy(e => curatedOrder.TryGetValue(e.Page, out var idx) ? idx : int.MaxValue)
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int PageSearchScore(PageSearchEntry e, string q)
    {
        var t = e.Title;
        if (t.Equals(q, StringComparison.OrdinalIgnoreCase))            return 0;
        if (t.StartsWith(q, StringComparison.OrdinalIgnoreCase))        return 1;
        if (t.Contains(q, StringComparison.OrdinalIgnoreCase))          return 2;
        if (e.Group.Contains(q, StringComparison.OrdinalIgnoreCase))    return 3;
        if (e.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)) return 4;
        return int.MaxValue;
    }

    private static IEnumerable<PageSearchEntry> SearchPages(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return PageSearchEntries;
        var q = query.Trim();
        return PageSearchEntries
            .Select(e => (entry: e, score: PageSearchScore(e, q)))
            .Where(x => x.score < int.MaxValue)
            .OrderBy(x => x.score)
            .ThenBy(x => x.entry.Title)
            .Take(10)
            .Select(x => x.entry);
    }

    private static PageSearchEntry? ResolvePageSearchEntry(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        return PageSearchEntries.FirstOrDefault(e =>
                   e.Title.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
               ?? SearchPages(trimmed).FirstOrDefault();
    }

    private void UpdateTitleBarPassthrough()
    {
        if (_appWindow == null || PageSearchBox == null || PageSearchBox.XamlRoot == null) return;
        if (PageSearchBox.ActualWidth <= 0 || PageSearchBox.ActualHeight <= 0) return;

        try
        {
            var transform = PageSearchBox.TransformToVisual(null);
            var bounds = transform.TransformBounds(
                new Windows.Foundation.Rect(0, 0, PageSearchBox.ActualWidth, PageSearchBox.ActualHeight));
            var scale = PageSearchBox.XamlRoot.RasterizationScale;
            var rect = new Windows.Graphics.RectInt32(
                (int)Math.Floor(bounds.X * scale),
                (int)Math.Floor(bounds.Y * scale),
                (int)Math.Ceiling(bounds.Width * scale),
                (int)Math.Ceiling(bounds.Height * scale));

            var nonClient = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(_appWindow.Id);
            nonClient.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, new[] { rect });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TitleBar passthrough update failed: {ex.Message}");
        }
    }

    private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateTitleBarPassthrough();

    private void PageSearchBox_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateTitleBarPassthrough();

    private void PageSearchBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_searchPointerHooked)
        {
            _searchPointerHooked = true;
            PageSearchBox.AddHandler(
                UIElement.PointerPressedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler(PageSearchBox_PointerPressed),
                true);
        }
        UpdateTitleBarPassthrough();
    }

    private void OpenSearchDropdown(string? query)
    {
        if (!_isMainAuthenticated) return;
        var results = SearchPages(query ?? string.Empty).ToList();
        PageSearchBox.ItemsSource = results;
        PageSearchBox.IsSuggestionListOpen = results.Count > 0;
    }

    private async Task NavigateToSearchEntryAsync(PageSearchEntry entry)
    {
        PageSearchBox.Text = string.Empty;
        PageSearchBox.ItemsSource = null;
        PageSearchBox.IsSuggestionListOpen = false;

        if (!_isMainAuthenticated)
        {
            await ShowLogin();
            if (!_isMainAuthenticated) return;
        }

        if (ContentFrame.CurrentSourcePageType != entry.Page)
            ContentFrame.Navigate(entry.Page);
    }

    private static bool IsPasswordOrHelloConfigured()
    {
        var settings = ServiceContainer.Settings;
        return (settings.PasswordHash is { Length: > 0 }) || settings.WindowsHelloEnabled;
    }

    private void PageSearchBox_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isMainAuthenticated && IsPasswordOrHelloConfigured())
        {
            e.Handled = true;
            _ = ShowLogin();
            return;
        }

        OpenSearchDropdown(PageSearchBox.Text);
    }

    private void PageSearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        // Do NOT open the dropdown on GotFocus: WinUI can focus the first control in the
        // title bar automatically on page load, navigation, or dialog dismissal.
        // Dropdown only opens on explicit user click (PointerPressed), Ctrl+K, or typing.
        if (!_isMainAuthenticated && IsPasswordOrHelloConfigured())
        {
            PageSearchBox.IsSuggestionListOpen = false;
        }
    }

    private void PageSearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        // Let AutoSuggestBox close its popup naturally on LostFocus without clearing ItemsSource
        // mid-click/mid-navigation.
    }

    private void PageSearchBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            PageSearchBox.Text = string.Empty;
            PageSearchBox.ItemsSource = null;
            PageSearchBox.IsSuggestionListOpen = false;
            NavRail?.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void PageSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        if (!_isMainAuthenticated && IsPasswordOrHelloConfigured())
        {
            sender.ItemsSource = null;
            sender.IsSuggestionListOpen = false;
            return;
        }

        OpenSearchDropdown(sender.Text);
    }

    private void PageSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var entry = args.ChosenSuggestion as PageSearchEntry
            ?? ResolvePageSearchEntry(args.QueryText);

        if (entry is not null)
            _ = NavigateToSearchEntryAsync(entry);
    }

    private void FocusPageSearch()
    {
        if (!_isMainAuthenticated && IsPasswordOrHelloConfigured())
        {
            _ = ShowLogin();
            return;
        }

        PageSearchBox.Focus(FocusState.Keyboard);
        OpenSearchDropdown(PageSearchBox.Text);
    }


    private void ProtectionNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(ProtectionPage))
        {
            ContentFrame.Navigate(typeof(ProtectionPage));
        }
    }

    private async void VaultNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        bool alreadyInVault = ContentFrame.CurrentSourcePageType == typeof(VaultPage) ||
                              ContentFrame.CurrentSourcePageType?.FullName?.StartsWith("AppLock.Views.Vault") == true;
        if (alreadyInVault) return;

        if (ServiceContainer.Settings.Vault.RequireFreshAuth)
        {
            bool ok = await PromptVaultFreshAuthAsync();
            if (!ok) return;
        }

        try
        {
            ContentFrame.Navigate(typeof(VaultPage));
        }
        catch (Exception ex)
        {
            LogService.LogAction("nav", $"Error navigating to VaultPage: {ex.Message}");
        }
    }

    private async Task<bool> PromptVaultFreshAuthAsync()
    {
        if (_isAuthDialogOpen) return false;
        if (ServiceContainer.AuthService.IsFirstRun) return true;

        _isAuthDialogOpen = true;
        try
        {
            var panel = new StackPanel { Spacing = 10, MinWidth = 320 };
            panel.Children.Add(new TextBlock
            {
                Text = "Enter your AppLock password to open the Vaults page.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sb) && sb is Microsoft.UI.Xaml.Media.Brush b ? b : null
            });

            var pwdBox = new PasswordBox
            {
                Header = "AppLock password",
                PlaceholderText = "Enter password",
                CornerRadius = new CornerRadius(4)
            };
            var errText = new TextBlock
            {
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Application.Current.Resources.TryGetValue("SystemErrorTextColor", out var ec) && ec is Windows.UI.Color c
                    ? new Microsoft.UI.Xaml.Media.SolidColorBrush(c)
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.OrangeRed)
            };
            panel.Children.Add(pwdBox);
            panel.Children.Add(errText);

            bool verified = false;
            var dlg = new ContentDialog
            {
                Title = "Verify it's you",
                Content = panel,
                PrimaryButtonText = "Continue",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.Content.XamlRoot,
                RequestedTheme = (this.Content as FrameworkElement)?.ActualTheme ?? ServiceContainer.CurrentTheme
            };

            if (ServiceContainer.Settings.WindowsHelloEnabled)
            {
                var helloBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    CornerRadius = new CornerRadius(4),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            new FontIcon
                            {
                                Glyph = "\uE928",
                                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                                FontSize = 15
                            },
                            new TextBlock { Text = "Use Windows Hello" }
                        }
                    }
                };
                helloBtn.Click += async (_, _) =>
                {
                    helloBtn.IsEnabled = false;
                    errText.Visibility = Visibility.Collapsed;
                    try
                    {
                        var hello = new HelloService();
                        if (await hello.RequestVerificationAsync("Verify your identity to open Vaults"))
                        {
                            verified = true;
                            dlg.Hide();
                        }
                        else
                        {
                            errText.Text = "Windows Hello verification was cancelled or failed.";
                            errText.Visibility = Visibility.Visible;
                        }
                    }
                    catch
                    {
                        errText.Text = "Windows Hello is unavailable. Please use your password.";
                        errText.Visibility = Visibility.Visible;
                    }
                    finally
                    {
                        helloBtn.IsEnabled = true;
                    }
                };
                panel.Children.Add(helloBtn);
            }

            dlg.PrimaryButtonClick += (_, args) =>
            {
                errText.Visibility = Visibility.Collapsed;
                if (!ServiceContainer.AuthService.VerifyPassword(pwdBox.Password))
                {
                    pwdBox.Password = string.Empty;
                    errText.Text = "Incorrect password. Please try again.";
                    errText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                verified = true;
            };

            await dlg.ShowAsync();
            return verified;
        }
        finally
        {
            _isAuthDialogOpen = false;
        }
    }

    private void FeedbackNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(FeedbackPage))
        {
            ContentFrame.Navigate(typeof(FeedbackPage));
        }
    }

    private void SettingsNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(SettingsPage))
        {
            ContentFrame.Navigate(typeof(SettingsPage));
        }
    }

    private void UpdateBitLockerNavVisibility()
    {
        if (BitLockerNavButton != null)
        {
            BitLockerNavButton.Visibility = ServiceContainer.BitLockerSupportService.IsSupported
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ── Nav hover helpers ────────────────────────────────────────────────────
    // The nav buttons have ButtonBackground* suppressed to Transparent so the
    // Button's built-in visual-state machine never paints anything.  Hover is
    // instead shown by toggling the NavBackground border via these handlers.
    // The border is already visible (and styled) when the item is *selected*;
    // for unselected items we show it at a lower opacity on PointerEntered and
    // hide it on PointerExited.

    private static readonly double NavHoverOpacity = 0.55;   // opacity applied to the NavBackground border while hovering an unselected item

    private void NavButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var bg = GetNavBackground(btn);
        if (bg == null) return;
        // Only show hover tint when the item is not already selected (selected = Visible)
        if (bg.Visibility != Visibility.Visible)
        {
            var accent = GetWindowAccentColor();
            bg.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(
                IsDarkMode ? (byte)38 : (byte)22,
                accent.R, accent.G, accent.B));
            bg.Visibility = Visibility.Visible;
            bg.Opacity = NavHoverOpacity;
        }
    }

    private void NavButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var bg = GetNavBackground(btn);
        if (bg == null) return;
        // Only collapse if the item is not currently selected (selected items stay visible at full opacity)
        if (bg.Opacity < 1.0)
        {
            bg.Visibility = Visibility.Collapsed;
            bg.Opacity = 1.0;
        }
    }

    private void NavButton_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var bg = GetNavBackground(btn);
        if (bg == null) return;
        if (bg.Opacity < 1.0)
        {
            var accent = GetWindowAccentColor();
            bg.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(
                IsDarkMode ? (byte)58 : (byte)36,
                accent.R, accent.G, accent.B));
            bg.Visibility = Visibility.Visible;
        }
    }

    private Border? GetNavBackground(Button btn) => btn.Name switch
    {
        nameof(ProtectionNavButton)   => ProtectionNavBackground,
        nameof(VaultNavButton)        => VaultNavBackground,
        nameof(WebFilterNavButton)    => WebFilterNavBackground,
        nameof(InternetAccessNavButton) => InternetAccessNavBackground,
        nameof(BitLockerNavButton)    => BitLockerNavBackground,
        nameof(OthersNavButton)       => OthersNavBackground,
        nameof(FeedbackNavButton)     => FeedbackNavBackground,
        nameof(SettingsNavButton)     => SettingsNavBackground,
        _ => null
    };

    private void BitLockerNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(BitLockerPage))
        {
            ContentFrame.Navigate(typeof(BitLockerPage));
        }
    }

    private void InternetAccessNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(InternetAccessPage))
        {
            try
            {
                ContentFrame.Navigate(typeof(InternetAccessPage));
            }
            catch (Exception ex)
            {
                LogService.LogAction("nav", $"Error navigating to InternetAccessPage: {ex.Message}\n{ex}");
            }
        }
    }

    private void WebFilterNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(WebFilterPage))
        {
            try
            {
                ContentFrame.Navigate(typeof(WebFilterPage));
            }
            catch (Exception ex)
            {
                LogService.LogAction("nav", $"Error navigating to WebFilterPage: {ex.Message}\n{ex}");
            }
        }
    }

    private void OthersNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isMainAuthenticated) return;
        if (ContentFrame.CurrentSourcePageType != typeof(OthersPage))
        {
            ContentFrame.Navigate(typeof(OthersPage));
        }
    }

    private void NavTogglePaneButton_Click(object sender, RoutedEventArgs e)
    {
        AnimateNavToggleIcon();
        SetNavPaneExpanded(!_isNavPaneExpanded, saveSetting: true);
    }

    /// <summary>Current rotation of the burger icon, so each click spins on from where it stopped.</summary>
    private float _navToggleIconRotation;

    /// <summary>
    /// Spins the burger a half turn with a short settle — the same feel as the Windows Settings pane
    /// toggle. Driven through the composition layer (not a XAML storyboard property path) so the icon
    /// really rotates about its own centre on every click.
    /// </summary>
    private void AnimateNavToggleIcon()
    {
        try
        {
            var icon = NavTogglePaneIcon;
            if (icon == null) return;

            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(icon);
            var compositor = visual.Compositor;

            float centerX = (float)icon.ActualWidth / 2f;
            float centerY = (float)icon.ActualHeight / 2f;
            if (centerX <= 0 || centerY <= 0) { centerX = 8f; centerY = 8f; }
            visual.CenterPoint = new System.Numerics.Vector3(centerX, centerY, 0f);

            float from = _navToggleIconRotation;
            float to = from + 180f;
            _navToggleIconRotation = to;

            var settle = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.16f, 0.9f),
                new System.Numerics.Vector2(0.28f, 1f));

            var spin = compositor.CreateScalarKeyFrameAnimation();
            spin.Duration = TimeSpan.FromMilliseconds(360);
            spin.InsertKeyFrame(0f, from);
            spin.InsertKeyFrame(0.65f, from + 194f, settle); // small overshoot, then settle back
            spin.InsertKeyFrame(1f, to, settle);

            visual.StartAnimation("RotationAngleInDegrees", spin);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav toggle icon animation error: {ex.Message}");
        }
    }

    /// <summary>Radius of the content panel's rounded corner, matching the pane/chat-list seam.</summary>
    private const float ContentCornerRadius = 12f;

    private void ContentHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyContentCornerClip(e.NewSize);
    }

    /// <summary>
    /// Clips the content card to its rounded rectangle, so page content is cut at the corners like
    /// the card background and border are.
    /// </summary>
    private void ApplyContentCornerClip(Windows.Foundation.Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;

        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ContentHost);
            var compositor = visual.Compositor;

            var geometry = compositor.CreateRoundedRectangleGeometry();
            geometry.CornerRadius = new System.Numerics.Vector2(ContentCornerRadius, ContentCornerRadius);
            geometry.Size = new System.Numerics.Vector2((float)size.Width, (float)size.Height);

            visual.Clip = compositor.CreateGeometricClip(geometry);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Content corner clip error: {ex.Message}");
        }
    }

    // 50 keeps the 40 px nav tiles plus their 4 px insets inside the card's 1 px border.
    private const double NavPaneCollapsedWidth = 50;
    private const double NavPaneExpandedWidth = 300;

    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _navRailStoryboard;

    public void SetNavPaneExpanded(bool expanded, bool saveSetting = true, bool animate = true)
    {
        _isNavPaneExpanded = expanded;

        if (expanded)
        {
            // Labels are revealed by the rail's clip as it widens, and fade in alongside it.
            SetNavLabelsVisible(true);
        }

        if (animate)
        {
            AnimateNavRailWidth(expanded ? NavPaneExpandedWidth : NavPaneCollapsedWidth);
            AnimateNavLabelsOpacity(expanded ? 1f : 0f);
        }
        else
        {
            _navRailStoryboard?.Stop();
            _navRailStoryboard = null;
            if (NavRailCard != null)
            {
                NavRailCard.Width = expanded ? NavPaneExpandedWidth : NavPaneCollapsedWidth;
            }
            SetNavLabelsVisible(expanded);
            SetNavLabelsOpacity(expanded ? 1 : 0);
        }

        if (saveSetting && ServiceContainer.Settings != null)
        {
            ServiceContainer.Settings.IsNavPaneExpanded = expanded;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }
    }

    private void SetNavLabelsVisible(bool visible)
    {
        var labelVis = visible ? Visibility.Visible : Visibility.Collapsed;
        if (ProtectionNavLabel != null) ProtectionNavLabel.Visibility = labelVis;
        if (VaultNavLabel != null) VaultNavLabel.Visibility = labelVis;
        if (WebFilterNavLabel != null) WebFilterNavLabel.Visibility = labelVis;
        if (FeedbackNavLabel != null) FeedbackNavLabel.Visibility = labelVis;
        if (SettingsNavLabel != null) SettingsNavLabel.Visibility = labelVis;
        if (BitLockerNavLabel != null) BitLockerNavLabel.Visibility = labelVis;
        if (InternetAccessNavLabel != null) InternetAccessNavLabel.Visibility = labelVis;
        if (OthersNavLabel != null) OthersNavLabel.Visibility = labelVis;
    }

    /// <summary>
    /// Slides the rail between its collapsed and expanded width. Width is a layout property, so it
    /// needs a dependent animation; the Auto column (and therefore the content) follows each frame.
    /// </summary>
    private void AnimateNavRailWidth(double to)
    {
        if (NavRailCard == null) return;

        _navRailStoryboard?.Stop();

        try
        {
            var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(240)),
                EnableDependentAnimation = true,
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
                {
                    EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseInOut
                }
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, NavRailCard);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Width");

            var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, __) =>
            {
                if (NavRailCard != null) NavRailCard.Width = to;

                var expandedNow = to > NavPaneCollapsedWidth + 1;
                SetNavLabelsVisible(expandedNow);

                // Park the collapsed labels at opacity 0 so the next expand starts from a clean base.
                if (!expandedNow) SetNavLabelsOpacity(0);

                _navRailStoryboard = null;
            };

            _navRailStoryboard = storyboard;
            storyboard.Begin();
        }
        catch (Exception ex)
        {
            // If the width animation cannot run, still land on the requested width.
            NavRailCard.Width = to;
            var landingExpanded = to > NavPaneCollapsedWidth + 1;
            SetNavLabelsVisible(landingExpanded);
            SetNavLabelsOpacity(landingExpanded ? 1 : 0);
            _navRailStoryboard = null;
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav rail animation error: {ex.Message}");
        }
    }

    private IEnumerable<TextBlock> GetNavLabels()
    {
        if (ProtectionNavLabel != null) yield return ProtectionNavLabel;
        if (VaultNavLabel != null) yield return VaultNavLabel;
        if (WebFilterNavLabel != null) yield return WebFilterNavLabel;
        if (FeedbackNavLabel != null) yield return FeedbackNavLabel;
        if (SettingsNavLabel != null) yield return SettingsNavLabel;
        if (BitLockerNavLabel != null) yield return BitLockerNavLabel;
        if (InternetAccessNavLabel != null) yield return InternetAccessNavLabel;
        if (OthersNavLabel != null) yield return OthersNavLabel;
    }

    /// <summary>Fades the nav labels in/out so they don't pop when the pane animates.</summary>
    private void AnimateNavLabelsOpacity(float to)
    {
        if (NavRail == null) return;

        try
        {
            var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                .GetElementVisual(NavRail).Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0f, 0f),
                new System.Numerics.Vector2(0.58f, 1f));

            foreach (var label in GetNavLabels())
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(label);

                // Set the resting opacity first. A row going Collapsed -> Visible is re-realized, which can
                // drop a composition animation started in the same pass; with the base value already at 1
                // the text is still visible if that happens (the cause of the "no labels on first expand"
                // bug), and the fade simply plays when it survives.
                visual.StopAnimation("Opacity");
                label.Opacity = 1;

                var animation = compositor.CreateScalarKeyFrameAnimation();
                animation.Duration = TimeSpan.FromMilliseconds(to > 0.5f ? 160 : 120);
                animation.InsertKeyFrame(0f, to > 0.5f ? 0f : 1f);
                animation.InsertKeyFrame(1f, to, ease);
                visual.StartAnimation("Opacity", animation);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav label fade error: {ex.Message}");
        }
    }

    private void SetNavLabelsOpacity(double value)
    {
        foreach (var label in GetNavLabels())
        {
            try
            {
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                    .GetElementVisual(label).StopAnimation("Opacity");
            }
            catch { }

            label.Opacity = value;
        }
    }

    private bool _navPillPositioned;
    private Button? _pendingPillItem;
    private bool _pillPlacementQueued;

    /// <summary>Slides the single accent pill to the selected row.</summary>
    private void MoveNavSelectionPill(Button? item, bool animate)
    {
        if (item == null || NavSelectionPill == null || NavRail == null) return;

        // Rows have no height until layout has run (e.g. right after the rail becomes visible). Remember
        // the selection and let the rail's next layout place the pill — never re-enqueue from here, or a
        // hidden/unlaid-out rail spins the dispatcher forever.
        if (item.ActualHeight <= 0)
        {
            _pendingPillItem = item;
            return;
        }

        _pendingPillItem = null;

        try
        {
            var origin = item.TransformToVisual(NavRail).TransformPoint(new Windows.Foundation.Point(0, 0));
            var targetY = (float)(origin.Y + (item.ActualHeight - NavSelectionPill.Height) / 2.0);
            if (float.IsNaN(targetY) || float.IsInfinity(targetY)) return;

            NavSelectionPill.Visibility = Visibility.Visible;

            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(NavSelectionPill);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(NavSelectionPill, true);

            if (!animate || !_navPillPositioned)
            {
                visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0f, targetY, 0f));
                _navPillPositioned = true;
                return;
            }

            var compositor = visual.Compositor;
            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(180);
            animation.InsertKeyFrame(1f, new System.Numerics.Vector3(0f, targetY, 0f),
                compositor.CreateCubicBezierEasingFunction(
                    new System.Numerics.Vector2(0.2f, 0f),
                    new System.Numerics.Vector2(0f, 1f)));

            visual.StartAnimation("Translation", animation);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav pill error: {ex.Message}");
        }
    }

    private void NavTogglePaneButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => AnimateNavToggleHover(0.9f);

    private void NavTogglePaneButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        SetNavToggleFill("ShellNavHoverBrush");
        AnimateNavToggleHover(0f);
    }

    private void NavTogglePaneButton_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        SetNavToggleFill("ShellNavPressedBrush");
        AnimateNavToggleIconScale(0.92f);
    }

    private void NavTogglePaneButton_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        SetNavToggleFill("ShellNavHoverBrush");
        AnimateNavToggleIconScale(1f);
    }

    /// <summary>Swaps the hover tile to the pressed token while the button is held down.</summary>
    private void SetNavToggleFill(string resourceKey)
    {
        if (NavToggleHoverFill == null) return;

        try
        {
            if (Application.Current.Resources[resourceKey] is Microsoft.UI.Xaml.Media.Brush brush)
            {
                NavToggleHoverFill.Background = brush;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav toggle fill error: {ex.Message}");
        }
    }

    /// <summary>Fades the rounded hover tile in/out over 150 ms instead of snapping.</summary>
    private void AnimateNavToggleHover(float target)
    {
        if (NavToggleHoverFill == null) return;

        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(NavToggleHoverFill);
            var compositor = visual.Compositor;

            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(150);
            animation.InsertKeyFrame(1f, target, compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0f, 0f),
                new System.Numerics.Vector2(0.58f, 1f)));

            visual.StartAnimation("Opacity", animation);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav toggle hover error: {ex.Message}");
        }
    }

    /// <summary>Scales the burger icon while pressed (about 0.92).</summary>
    private void AnimateNavToggleIconScale(float target)
    {
        if (NavTogglePaneIcon == null) return;

        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(NavTogglePaneIcon);
            visual.CenterPoint = new System.Numerics.Vector3(
                (float)NavTogglePaneIcon.ActualWidth / 2f,
                (float)NavTogglePaneIcon.ActualHeight / 2f,
                0f);

            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(110);
            animation.InsertKeyFrame(1f, new System.Numerics.Vector3(target, target, 1f));

            visual.StartAnimation("Scale", animation);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav toggle scale error: {ex.Message}");
        }
    }

    /// <summary>Clips the rail to its own bounds so labels are cut off while the pane is collapsing.</summary>
    private void NavRail_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(NavRail);
            var compositor = visual.Compositor;

            var geometry = compositor.CreateRoundedRectangleGeometry();
            geometry.CornerRadius = new System.Numerics.Vector2(0f, 0f);
            geometry.Size = new System.Numerics.Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);

            visual.Clip = compositor.CreateGeometricClip(geometry);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Nav rail clip error: {ex.Message}");
        }

        // The rail just laid out, so a selection that arrived before layout can now be placed.
        TryPlacePendingPill();
    }

    /// <summary>Places a pill that was requested before the rows had any height.</summary>
    private void TryPlacePendingPill()
    {
        if (_pendingPillItem == null || _pillPlacementQueued) return;

        _pillPlacementQueued = true;
        var item = _pendingPillItem;
        _pendingPillItem = null;

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _pillPlacementQueued = false;
            if (item != null)
            {
                MoveNavSelectionPill(item, animate: false);
            }
        });
    }

    public void ApplyLocalization()
    {
        var loc = ServiceContainer.LocalizationService;
        if (AppTitleText != null) AppTitleText.Text = loc["AppTitle"];
        if (ProtectionNavLabel != null) ProtectionNavLabel.Text = loc["NavProtection"];
        if (VaultNavLabel != null) VaultNavLabel.Text = loc["NavVault"];
        if (WebFilterNavLabel != null) WebFilterNavLabel.Text = loc["NavWebFilter"];
        if (FeedbackNavLabel != null) FeedbackNavLabel.Text = loc["NavFeedback"];
        if (SettingsNavLabel != null) SettingsNavLabel.Text = loc["NavSettings"];

        if (ProtectionNavButton != null) ToolTipService.SetToolTip(ProtectionNavButton, loc["NavProtection"]);
        if (VaultNavButton != null) ToolTipService.SetToolTip(VaultNavButton, loc["NavVault"]);
        if (WebFilterNavButton != null) ToolTipService.SetToolTip(WebFilterNavButton, loc["NavWebFilter"]);
        if (FeedbackNavButton != null) ToolTipService.SetToolTip(FeedbackNavButton, loc["NavFeedback"]);
        if (SettingsNavButton != null) ToolTipService.SetToolTip(SettingsNavButton, loc["NavSettings"]);
        if (NavTogglePaneButton != null) ToolTipService.SetToolTip(NavTogglePaneButton, loc["NavToggle"]);
        if (BitLockerNavLabel != null) BitLockerNavLabel.Text = "BitLocker";
        if (BitLockerNavButton != null) ToolTipService.SetToolTip(BitLockerNavButton, "BitLocker");
        if (InternetAccessNavLabel != null) InternetAccessNavLabel.Text = "Internet Access";
        if (InternetAccessNavButton != null) ToolTipService.SetToolTip(InternetAccessNavButton, "Internet Access");
        if (OthersNavLabel != null) OthersNavLabel.Text = "Others";
        if (OthersNavButton != null) ToolTipService.SetToolTip(OthersNavButton, "Others");
    }

    private void InitializeServices()
    {
        // Set window handle for hotkey service
        ServiceContainer.HotkeyService.SetWindowHandle(_hwnd);

        // Subclass the window to intercept WM_HOTKEY messages
        InstallWndProcSubclass();

        // Register emergency hotkey if enabled
        RegisterEmergencyHotkey();

        // Register Ring Light toggle hotkey (Ctrl+Shift+L)
        RegisterRingLightHotkey();

        // Register Notification toggle hotkey (Alt+N)
        RegisterNotificationToggleHotkey();

        // Window Island (native WinUI 3 + Composition) — started only when enabled.
        if (ServiceContainer.Settings.WindowIsland.Enabled)
            AppLock.WindowIsland.Host.WindowIslandHost.Instance.Start();

        // Sync presence: one heartbeat a minute once this PC is linked and the email is verified.
        ServiceContainer.SyncDevice.SetPresenceFor(ServiceContainer.SyncAuth);

        // Plain-state sync (battery, perf while watched, radios, brightness, volume).
        ServiceContainer.ApplySyncState();

        // Our own input clock (Windows' idle counter is unreliable on some machines)
        InputActivityMonitor.Start();

        // Start idle monitoring if configured
        StartIdleMonitoring();
        InitializeIdleLockTracking();

        // Wire up idle service event
        ServiceContainer.IdleService.IdleTimeReached += IdleService_IdleTimeReached;

        // Initialize and wire up tray service
        InitializeTrayService();

        // Start Self-Discipline service (idle relock, quota, schedule)
        var sdService = ServiceContainer.GetOrCreateSelfDisciplineService(DispatcherQueue);
        sdService.Start();

        // Initialize global brightness hotkeys
        ServiceContainer.InitializeBrightnessHotkeys(DispatcherQueue);

        // Initialize Volume Mixer hotkeys
        ServiceContainer.InitializeVolumeMixerHotkeys(DispatcherQueue);

        // Initialize Eye Care scheduler
        ServiceContainer.InitializeEyeCare(DispatcherQueue);

        // Start listening for external "Add to AppLock Vault" IPC requests
        StartVaultAddIpcListener();

        // Ensure Explorer context menu and SendTo shortcut match settings
        try
        {
            if (ServiceContainer.Settings.Vault.ContextMenuEnabled)
            {
                AppLock.Services.Vault.ExplorerContextMenuService.Register();
            }
            if (ServiceContainer.Settings.Vault.SendToEnabled && !AppLock.Services.Vault.SendToShortcutService.IsEnabled())
            {
                AppLock.Services.Vault.SendToShortcutService.SetEnabled(true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Shell integration init failed: {ex.Message}");
        }

        // Safety net for an exit that never reached MainWindow_ActualClose. It must stay managed-only:
        // ProcessExit runs while the CLR is shutting down and AppLockHook.dll is detaching, and calling
        // its exported thumbnail-uninstall functions from there made AppLock raise the "stack-based buffer
        // overrun" system error on exit. The native cleanup happens once, in MainWindow_ActualClose.
        AppDomain.CurrentDomain.ProcessExit += (s, e) => ShutdownAfterUnexpectedExit();
    }

    private static int _finalCleanupDone;

    /// <summary>
    /// Runs the shutdown steps that are safe during CLR teardown, once only. The normal exit path marks
    /// this done in MainWindow_ActualClose so ProcessExit does not repeat work (or touch native DLLs).
    /// </summary>
    private static void ShutdownAfterUnexpectedExit()
    {
        if (Interlocked.Exchange(ref _finalCleanupDone, 1) != 0) return;

        try { ServiceContainer.ShutdownNotificationCustomizer(); } catch { }
        try { ServiceContainer.WebFilterService.OnUnexpectedExit(); } catch { }
    }

    private void StartVaultAddIpcListener()
    {
        try
        {
            _vaultAddIpcEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppLock.Services.Vault.VaultIpcService.VaultAddEventName);
            _vaultAddIpcCts = new CancellationTokenSource();
            var token = _vaultAddIpcCts.Token;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var handles = new WaitHandle[] { _vaultAddIpcEvent, token.WaitHandle };
                while (!token.IsCancellationRequested)
                {
                    int index = WaitHandle.WaitAny(handles);
                    if (index == 0) // Event signaled
                    {
                        var pending = AppLock.Services.Vault.VaultIpcService.ReadAndClearPendingAdd();
                        if (pending.Count > 0)
                        {
                            DispatcherQueue.TryEnqueue(() => HandleExternalVaultAdd(pending));
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] StartVaultAddIpcListener failed: {ex.Message}");
        }
    }

    private async void HandleExternalVaultAdd(List<string> paths)
    {
        try
        {
            // Restore window if minimized or hidden
            RevealAfterStartup();
            _appWindow?.Show();

            // Navigate to Vault page if authenticated
            bool alreadyInVault = ContentFrame.CurrentSourcePageType == typeof(VaultPage) ||
                                  ContentFrame.CurrentSourcePageType?.FullName?.StartsWith("AppLock.Views.Vault") == true;
            if (_isMainAuthenticated && !alreadyInVault)
            {
                if (!ServiceContainer.Settings.Vault.RequireFreshAuth || await PromptVaultFreshAuthAsync())
                {
                    ContentFrame.Navigate(typeof(VaultPage));
                }
            }

            ShowToastNotification(new AppNotification
            {
                Title = "AppLock",
                Message = $"Received {paths.Count} item{(paths.Count > 1 ? "s" : "")} to add to Vault. Select or open a vault to add."
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] HandleExternalVaultAdd error: {ex.Message}");
        }
    }

    private void InstallWndProcSubclass()
    {
        // Keep a strong reference to the delegate so GC doesn't collect it
        _subclassProc = WndProcSubclass;
        bool ok = SetWindowSubclass(_hwnd.Value, _subclassProc, 1, 0);
        System.Diagnostics.Debug.WriteLine($"WndProc subclass installed: {ok}");

        try
        {
            bool wtsOk = WTSRegisterSessionNotification(_hwnd.Value, NOTIFY_FOR_THIS_SESSION);
            System.Diagnostics.Debug.WriteLine($"WTSRegisterSessionNotification registered: {wtsOk}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WTSRegisterSessionNotification failed: {ex.Message}");
        }
    }

    private nint WndProcSubclass(nint hWnd, uint uMsg, nint wParam, nint lParam, nint uIdSubclass, nint dwRefData)
    {
        if (uMsg == WM_CLOSE && !_isExplicitExit)
        {
            DispatcherQueue.TryEnqueue(async () => await HandleCloseRequestAsync());
            return 0; // Prevent Win32 window destruction
        }

        // Windows shutdown or logoff: ungroup first so the hosted apps stay open.
        const uint WM_QUERYENDSESSION = 0x0011;
        const uint WM_ENDSESSION = 0x0016;
        if (uMsg == WM_QUERYENDSESSION || (uMsg == WM_ENDSESSION && wParam != 0))
        {
            try { AppLock.Services.TabGroups.TabGroupManager.Shared.RestoreAllAndStop(); } catch { }
        }

        if (uMsg == WM_HOTKEY)
        {
            int hotkeyId = (int)wParam;
            System.Diagnostics.Debug.WriteLine($"WM_HOTKEY received: id={hotkeyId}");
            ServiceContainer.HotkeyService.ProcessHotkeyMessage(hotkeyId);
            return 0;
        }

        if (uMsg == WM_WTSSESSION_CHANGE)
        {
            int reason = (int)wParam;
            System.Diagnostics.Debug.WriteLine($"[MainWindow] WM_WTSSESSION_CHANGE: {reason}");
            try
            {
                var sampler = ServiceContainer.ScreenTimeService?.Sampler;
                if (sampler != null)
                {
                    if (reason == WTS_SESSION_LOCK || reason == WTS_CONSOLE_DISCONNECT || reason == WTS_REMOTE_DISCONNECT)
                    {
                        sampler.NotifySessionLock();
                    }
                    else if (reason == WTS_SESSION_UNLOCK)
                    {
                        sampler.NotifySessionUnlock();
                    }
                    else if (reason == WTS_CONSOLE_CONNECT || reason == WTS_REMOTE_CONNECT)
                    {
                        sampler.NotifySessionConnect();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainWindow] WM_WTSSESSION_CHANGE handling failed: {ex.Message}");
            }

            // Auto-lock when device is locked: locking Windows behaves like the emergency
            // hotkey, so every protected app returns to its lock screen and any unlock
            // session or unlock timer is discarded. Disabled protection stays disabled.
            if (reason == WTS_SESSION_LOCK || reason == WTS_CONSOLE_DISCONNECT || reason == WTS_REMOTE_DISCONNECT)
            {
                ServiceContainer.VaultAutoLockService.NotifySessionLock($"WTS {reason}");

                if (ServiceContainer.Settings.AutoLockOnDeviceLock
                    && ServiceContainer.LockManager.IsProtectionEnabled)
                {
                    RelockAllProtectedApps();
                }
            }
        }
        const uint WM_POWERBROADCAST = 0x0218;
        const nint PBT_APMSUSPEND = 0x0004;
        if (uMsg == WM_POWERBROADCAST && wParam == PBT_APMSUSPEND)
        {
            ServiceContainer.VaultAutoLockService.NotifySystemSuspend();
        }
        const uint WM_SIZE = 0x0005;
        if (uMsg == WM_SIZE)
        {
            if (wParam == 1 /* SIZE_MINIMIZED */)
            {
                ServiceContainer.VaultAutoLockService.OnWindowMinimized();
            }
            else if (wParam == 0 /* SIZE_RESTORED */ || wParam == 2 /* SIZE_MAXIMIZED */)
            {
                ServiceContainer.VaultAutoLockService.OnWindowRestored();
            }
        }
        if (uMsg == WM_DISPLAYCHANGE)
        {
            // Dispatch to UI thread — this message arrives on the message thread
            DispatcherQueue.TryEnqueue(() =>
            {
                ServiceContainer.RingLightService.OnDisplayChanged();
            });
        }

        // Scroll, gesture, and click messages delivered straight to the Win32 window (including
        // Precision Touchpad DirectManipulation scrolling that may bypass XAML PointerWheelChanged).
        if (uMsg is 0x020A /* WM_MOUSEWHEEL */ or 0x020E /* WM_MOUSEHWHEEL */
                 or 0x024E /* WM_POINTERWHEEL */ or 0x024F /* WM_POINTERHWHEEL */
                 or 0x0119 /* WM_GESTURE */ or 0x0201 /* WM_LBUTTONDOWN */
                 or 0x0204 /* WM_RBUTTONDOWN */ or 0x0207 /* WM_MBUTTONDOWN */
                 or 0x0100 /* WM_KEYDOWN */)
        {
            NoteWindowActivity();
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void InitializeTrayService()
    {
        try
        {
            ServiceContainer.TrayService.Initialize();
            
            // Wire up tray events
            ServiceContainer.TrayService.OpenMainWindowRequested += (s, e) =>
            {
                DispatcherQueue.TryEnqueue(() => Show());
            };
            
            ServiceContainer.TrayService.EmergencyLockRequested += (s, e) =>
            {
                OnEmergencyLockHotkey();
            };
            
            ServiceContainer.TrayService.ExitRequested += (s, e) =>
            {
                DispatcherQueue.TryEnqueue(async () => await HandleExitRequestAsync());
            };

            ServiceContainer.TrayService.RestartRequested += (s, e) =>
            {
                DispatcherQueue.TryEnqueue(RestartApplication);
            };

            ServiceContainer.TrayService.RestartAsAdminRequested += (s, e) =>
            {
                DispatcherQueue.TryEnqueue(() => TryRestartAsAdministrator());
            };
            
            ServiceContainer.TrayService.ProtectionToggleRequested += (s, newState) =>
            {
                DispatcherQueue.TryEnqueue(async () => await HandleProtectionToggleAsync(newState));
            };
            
            ServiceContainer.TrayService.BrightnessHotkeysToggleRequested += (s, newState) =>
            {
                DispatcherQueue.TryEnqueue(() => HandleBrightnessHotkeysToggle(newState));
            };
            
            ServiceContainer.TrayService.BlurHotkeyToggleRequested += (s, newState) =>
            {
                DispatcherQueue.TryEnqueue(() => HandleBlurHotkeyToggle(newState));
            };
            
            ServiceContainer.TrayService.VolumeMixerToggleRequested += (s, newState) =>
            {
                DispatcherQueue.TryEnqueue(() => HandleVolumeMixerToggle(newState));
            };
            
            System.Diagnostics.Debug.WriteLine("Tray service initialized");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error initializing tray service: {ex.Message}");
        }
    }

    private async Task HandleProtectionToggleAsync(bool enable)
    {
        if (_isAuthDialogOpen) return;
        _isAuthDialogOpen = true;
        ActivityLogService.EnterSensitivePrompt(_hwnd.Value);

        try
        {
            Show();
            var dialog = new AuthDialog(ServiceContainer.AuthService)
            {
                Title = enable ? "Enable Protection" : "Disable Protection",
                XamlRoot = Content?.XamlRoot,
                Context = AppLock.Models.AuthContext.ProtectionChange
            };

            await dialog.ShowAsync();

            if (dialog.IsAuthenticated)
            {
                if (enable)
                {
                    ServiceContainer.LockManager.EnableProtection();
                    ServiceContainer.OverlayManager.Start();
                }
                else
                {
                    ServiceContainer.LockManager.DisableProtection();
                    ServiceContainer.OverlayManager.Stop();
                }
                
                // Update tray
                ServiceContainer.TrayService.UpdateProtectionMenuItems();
                
                // Show notification
                await ShowNotificationAsync(
                    "Protection " + (enable ? "Enabled" : "Disabled"),
                    "AppLock protection is now " + (enable ? "active" : "inactive") + "."
                );
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error during protection toggle: {ex.Message}");
        }
        finally
        {
            ActivityLogService.ExitSensitivePrompt();
            _isAuthDialogOpen = false;
        }
    }

    private void HandleBrightnessHotkeysToggle(bool enable)
    {
        try
        {
            ServiceContainer.Settings.Brightness.HotkeysEnabled = enable;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            
            // Update tray menu
            ServiceContainer.TrayService.UpdateBrightnessMenuItems();
            
            System.Diagnostics.Debug.WriteLine($"Brightness hotkeys {(enable ? "enabled" : "disabled")} from tray");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error toggling brightness hotkeys: {ex.Message}");
        }
    }

    private void HandleBlurHotkeyToggle(bool enable)
    {
        try
        {
            ServiceContainer.Settings.Brightness.Blur.HotkeyEnabled = enable;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            
            // Update tray menu
            ServiceContainer.TrayService.UpdateBrightnessMenuItems();
            
            System.Diagnostics.Debug.WriteLine($"Blur hotkey {(enable ? "enabled" : "disabled")} from tray");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error toggling blur hotkey: {ex.Message}");
        }
    }

    private void HandleVolumeMixerToggle(bool enable)
    {
        try
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Volume Mixer toggle requested from tray: {enable}");
            ServiceContainer.SetVolumeMixerEnabled(enable);
            
            System.Diagnostics.Debug.WriteLine($"Volume Mixer {(enable ? "enabled" : "disabled")} from tray");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error toggling Volume Mixer: {ex.Message}");
        }
    }

    private async Task HandleCloseRequestAsync()
    {
        if (!IsPasswordOrHelloConfigured())
        {
            ExitApplicationCleanly();
            return;
        }

        if (_isAuthDialogOpen) return;
        _isAuthDialogOpen = true;
        ActivityLogService.EnterSensitivePrompt(_hwnd.Value);

        try
        {
            Show(); // Ensure window is visible so auth dialog can be displayed
            var dialog = new AuthDialog(ServiceContainer.AuthService)
            {
                Title = "Exit AppLock",
                PrimaryButtonText = "Exit AppLock",
                CloseButtonText = "Minimize to Tray",
                XamlRoot = Content?.XamlRoot,
                Context = AppLock.Models.AuthContext.ProtectionChange
            };

            await dialog.ShowAsync();

            if (dialog.IsAuthenticated)
            {
                ExitApplicationCleanly();
            }
            else
            {
                // User cancelled or chose to minimize to tray
                Hide();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error during close request: {ex.Message}");
            Hide();
        }
        finally
        {
            ActivityLogService.ExitSensitivePrompt();
            _isAuthDialogOpen = false;
        }
    }

    private async Task HandleExitRequestAsync()
    {
        await HandleCloseRequestAsync();
    }

    private void RegisterEmergencyHotkey()
    {
        var settings = ServiceContainer.Settings;
        
        if (settings.EmergencyHotkeyEnabled && !string.IsNullOrEmpty(settings.EmergencyHotkey))
        {
            try
            {
                var (modifiers, key) = HotkeyService.ParseHotkey(settings.EmergencyHotkey);
                _emergencyHotkeyId = ServiceContainer.HotkeyService.RegisterHotkey(
                    modifiers,
                    key,
                    OnEmergencyLockHotkey
                );
                
                if (_emergencyHotkeyId > 0)
                {
                    System.Diagnostics.Debug.WriteLine($"Emergency hotkey registered: {settings.EmergencyHotkey}");
                    // Show badge in overlay (registration succeeded)
                    ServiceContainer.OverlayManager.UpdateEmergencyHotkey(settings.EmergencyHotkey, true);
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to register emergency hotkey: {settings.EmergencyHotkey}");
                    // Hide badge — hotkey is non-functional (common: Ctrl+Alt = AltGr conflict on non-US keyboards)
                    ServiceContainer.OverlayManager.UpdateEmergencyHotkey(settings.EmergencyHotkey, false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error registering emergency hotkey: {ex.Message}");
            }
        }
    }

    private void UnregisterEmergencyHotkey()
    {
        if (_emergencyHotkeyId > 0)
        {
            ServiceContainer.HotkeyService.UnregisterHotkey(_emergencyHotkeyId);
            _emergencyHotkeyId = -1;
        }
    }

    internal void RegisterRingLightHotkey()
    {
        UnregisterRingLightHotkey();
        try
        {
            var hotkeyStr = ServiceContainer.Settings.RingLight.ToggleHotkey;
            if (string.IsNullOrWhiteSpace(hotkeyStr)) return;

            var (modifiers, key) = HotkeyService.ParseHotkey(hotkeyStr);
            if (key == 0) return;

            _ringLightHotkeyId = ServiceContainer.HotkeyService.RegisterHotkey(
                modifiers,
                key,
                () =>
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        bool nextState = !ServiceContainer.RingLightService.IsOn;
                        ServiceContainer.SetRingLightEnabled(nextState);
                        if (ServiceContainer.Settings.RingLight.ShowNotificationOnToggle)
                        {
                            ShowToastNotification(new AppNotification
                            {
                                Title = "Ring Light",
                                Message = nextState ? "Ring light turned on" : "Ring light turned off"
                            });
                        }
                    });
                }
            );
            System.Diagnostics.Debug.WriteLine(
                _ringLightHotkeyId > 0
                    ? $"[RingLight] Hotkey {hotkeyStr} registered"
                    : $"[RingLight] Failed to register {hotkeyStr} (conflict?)");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[RingLight] Error registering hotkey: {ex.Message}");
        }
    }

    private void UnregisterRingLightHotkey()
    {
        if (_ringLightHotkeyId > 0)
        {
            ServiceContainer.HotkeyService.UnregisterHotkey(_ringLightHotkeyId);
            _ringLightHotkeyId = -1;
        }
    }

    /// <summary>
    /// Re-register the emergency hotkey after a change in Settings.
    /// Called by SettingsPage after saving the new hotkey string.
    /// Returns true if registered successfully, false otherwise.
    /// </summary>
    internal bool ReregisterEmergencyHotkey()
    {
        UnregisterEmergencyHotkey();
        RegisterEmergencyHotkey();
        bool success = _emergencyHotkeyId > 0;
        System.Diagnostics.Debug.WriteLine($"Emergency hotkey re-registered (success={success}): {ServiceContainer.Settings.EmergencyHotkey}");
        return success;
    }

    internal void RegisterNotificationToggleHotkey()
    {
        UnregisterNotificationToggleHotkey();
        try
        {
            var hotkey = ServiceContainer.Settings.NotificationCustom.ToggleHotkey;
            if (hotkey == null || hotkey.VirtualKey == 0) return;

            _notificationToggleHotkeyId = ServiceContainer.HotkeyService.RegisterHotkey(
                (Windows.Win32.UI.Input.KeyboardAndMouse.HOT_KEY_MODIFIERS)hotkey.Modifiers,
                hotkey.VirtualKey,
                OnNotificationToggleHotkey
            );

            if (_notificationToggleHotkeyId > 0)
            {
                System.Diagnostics.Debug.WriteLine($"Notification toggle hotkey registered: {HotkeyParser.FormatHotkey(hotkey.Modifiers, hotkey.VirtualKey)}");
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"Failed to register notification toggle hotkey");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error registering notification toggle hotkey: {ex.Message}");
        }
    }

    internal void UnregisterNotificationToggleHotkey()
    {
        if (_notificationToggleHotkeyId > 0)
        {
            ServiceContainer.HotkeyService.UnregisterHotkey(_notificationToggleHotkeyId);
            _notificationToggleHotkeyId = -1;
        }
    }

    private void OnNotificationToggleHotkey()
    {
        System.Diagnostics.Debug.WriteLine("Notification toggle hotkey pressed!");
        
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                var newEnabled = !ServiceContainer.Settings.NotificationCustom.Enabled;
                ServiceContainer.SetNotificationCustomizerEnabled(newEnabled);
                
                // Show notification
                var status = newEnabled ? "enabled" : "disabled";
                ServiceContainer.NotificationService.ShowInfo(
                    "Notification Positioning",
                    $"Notification positioning {status}",
                    TimeSpan.FromSeconds(2)
                );
                
                LogService.LogAction("notifications", $"Toggled via hotkey: {status}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error toggling notification positioning: {ex.Message}");
                LogService.LogAction("notifications", $"Error toggling via hotkey: {ex.Message}");
            }
        });
    }

    private void InitializeInAppToast()
    {
        _toastTimer = new DispatcherTimer();
        _toastTimer.Tick += (s, e) =>
        {
            _toastTimer.Stop();
            InAppToastCard.Visibility = Visibility.Collapsed;
        };

        ServiceContainer.NotificationService.NotificationTriggered += (s, notification) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ShowToastNotification(notification);
            });
        };

        ServiceContainer.NotificationService.NotificationDismissRequested += (s, e) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _toastTimer?.Stop();
                InAppToastCard.Visibility = Visibility.Collapsed;
            });
        };
    }

    private void ShowToastNotification(AppNotification notification)
    {
        if (ServiceContainer.Settings.MuteNotifications)
            return;

        // When the user turned on the custom notification window (Others → Custom Notification),
        // it replaces the in-app toast. The service applies its own Do Not Disturb check.
        if (ServiceContainer.Settings.CustomNotification.Enabled)
        {
            CustomNotificationService.Show(notification.Title, notification.Message, notification.Severity);
            return;
        }

        // If MainWindow is not visible or minimized, show tray notification so user never misses it
        bool isWindowShowing = _appWindow != null && _appWindow.IsVisible && !PInvoke.IsIconic(_hwnd);
        if (!isWindowShowing)
        {
            ServiceContainer.TrayService.ShowBalloonNotification(notification.Title, notification.Message, notification.Severity);
            return;
        }

        _toastTimer?.Stop();

        UpdateToastTheme();

        ToastTitleText.Text = notification.Title;
        ToastMessageText.Text = notification.Message;

        // Reset and trigger smooth reveal
        InAppToastCard.Visibility = Visibility.Collapsed;
        InAppToastCard.Visibility = Visibility.Visible;

        if (_toastTimer != null && notification.Duration > TimeSpan.Zero)
        {
            _toastTimer.Interval = notification.Duration;
            _toastTimer.Start();
        }
    }

    private void ToastCloseButton_Click(object sender, RoutedEventArgs e)
    {
        _toastTimer?.Stop();
        InAppToastCard.Visibility = Visibility.Collapsed;
    }

    private void StartIdleMonitoring()
    {
        var settings = ServiceContainer.Settings;
        
                    if (settings.AutoLockIdleMinutes > 0)
            {
                ServiceContainer.IdleService.StartMonitoring(settings.AutoLockIdleMinutes);
                IdleService.Log($"System idle monitor started: {settings.AutoLockIdleMinutes} minutes threshold");
            }
            else
            {
                ServiceContainer.IdleService.StopMonitoring();
            }
    }

    /// <summary>
    /// Tracks interaction with the AppLock window and locks it when this window has been idle for
    /// the configured time. Only activity in this window counts — working in other apps does not
    /// keep AppLock unlocked, and system-wide idleness is not required.
    /// </summary>
    private void InitializeIdleLockTracking()
    {
        try
        {
            if (Content is UIElement root)
            {
                var pointerHandler = new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => NoteWindowActivity());
                root.AddHandler(UIElement.PointerMovedEvent, pointerHandler, true);
                root.AddHandler(UIElement.PointerPressedEvent, pointerHandler, true);
                root.AddHandler(UIElement.PointerWheelChangedEvent, pointerHandler, true);
                root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((s, ev) =>
                {
                    NoteWindowActivity();
                    // Ctrl+K → focus page search box
                    if (ev.Key == Windows.System.VirtualKey.K &&
                        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                    {
                        FocusPageSearch();
                        ev.Handled = true;
                    }
                }), true);
            }

            Activated += (s, e) => NoteWindowActivity();

            _idleWatchdogTimer?.Stop();
            _idleWatchdogTimer = DispatcherQueue.CreateTimer();
            _idleWatchdogTimer.Interval = TimeSpan.FromSeconds(5);
            _idleWatchdogTimer.IsRepeating = true;
            _idleWatchdogTimer.Tick += (s, e) => CheckIdleLock();
            _idleWatchdogTimer.Start();

            IdleService.Log("Idle lock tracking started (per AppLock window)");
        }
        catch (Exception ex)
        {
            IdleService.Log($"Idle lock tracking error: {ex.Message}");
        }
    }

    public static void RecordActivity() => Instance?.NoteWindowActivity();

    private void NoteWindowActivity() => _lastWindowActivity = DateTime.UtcNow;

    private static double GetSystemLastInputMinutes()
    {
        try
        {
            var info = new Windows.Win32.UI.Input.KeyboardAndMouse.LASTINPUTINFO
            {
                cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Windows.Win32.UI.Input.KeyboardAndMouse.LASTINPUTINFO>()
            };
            if (PInvoke.GetLastInputInfo(ref info))
            {
                uint elapsed = unchecked((uint)Environment.TickCount - info.dwTime);
                return elapsed / 60000.0;
            }
        }
        catch { }
        return double.MaxValue;
    }

    private void CheckIdleLock()
    {
        try
        {
            var minutes = ServiceContainer.Settings.AutoLockIdleMinutes;
            if (minutes <= 0) return;

            // Nothing to lock while already locked or while the password prompt is up. Window
            // state is deliberately NOT part of this test: minimising or sending AppLock to the
            // tray is exactly when the idle lock has to keep working, and treating "not visible"
            // as "skip and restart the clock" meant a minimised AppLock never locked at all.
            if (!_isMainAuthenticated || _isAuthDialogOpen)
            {
                NoteWindowActivity();
                return;
            }

            // ContentDialog, ComboBox, CalendarDatePicker, MenuFlyout popups, and DirectManipulation
            // touchpad scrolling can bypass root.AddHandler(...) and InputActivityMonitor's non-injected
            // filter. When AppLock is the foreground window and Windows itself reports recent user input,
            // keep the window active.
            if (_hwnd != HWND.Null &&
                PInvoke.GetForegroundWindow() == _hwnd &&
                (IdleService.CurrentIdleMinutes < 0.25 || GetSystemLastInputMinutes() < 0.25))
            {
                NoteWindowActivity();
                return;
            }

            double idleMinutes = (DateTime.UtcNow - _lastWindowActivity).TotalMinutes;
            if (idleMinutes >= minutes)
            {
                IdleService.Log($"AppLock window idle {idleMinutes:F1} min (threshold {minutes}) - minimizing to tray and locking");
                LockToTray();
            }
        }
        catch (Exception ex)
        {
            IdleService.Log($"Idle lock check error: {ex.Message}");
        }
    }

    private void OnEmergencyLockHotkey()
    {
        System.Diagnostics.Debug.WriteLine("Emergency lock hotkey pressed!");

        // Instantly lock all vaults and wipe temp sessions
        _ = ServiceContainer.VaultAutoLockService.EmergencyLockAllAsync();

        RelockAllProtectedApps();
    }

    /// <summary>
    /// Locks every protected app again, discarding every active unlock session and unlock timer.
    /// The emergency hotkey and the "auto-lock when device is locked" setting share this path.
    /// </summary>
    internal void RelockAllProtectedApps()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                // Stop() closes every overlay and clears the unlock exemptions; re-enabling
                // protection then re-shows the lock screen for every protected window.
                ServiceContainer.OverlayManager.Stop();
                ServiceContainer.LockManager.DisableProtection();
                ServiceContainer.LockManager.EnableProtection();
                ServiceContainer.OverlayManager.Start();
            }
            catch (Exception ex)
            {
                IdleService.Log($"Re-locking all protected apps failed: {ex.Message}");
            }
        });
    }

    private DateTime _lastWindowActivity = DateTime.UtcNow;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _idleWatchdogTimer;

    /// <summary>
    /// Closes every ContentDialog currently open in this window so the window can be locked and the
    /// idle unlock prompt can be shown later. Returns true when nothing is left open.
    /// </summary>
    private bool CloseOpenDialogs()
    {
        try
        {
            var xamlRoot = ContentFrame.XamlRoot ?? Content?.XamlRoot;
            if (xamlRoot == null) return true;

            var openPopups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
            var closed = 0;

            foreach (var popup in openPopups)
            {
                var dialog = FindContentDialog(popup.Child);
                if (dialog == null) continue;

                dialog.Hide();
                closed++;
            }

            if (closed > 0)
            {
                IdleService.Log($"Closed {closed} open dialog(s) before locking");
            }
            else if (openPopups.Count > 0)
            {
                // No ContentDialog element in the popup layer (e.g. a flyout or drop-down): close
                // the popups so nothing is left floating over the locked window.
                foreach (var popup in openPopups)
                {
                    try { popup.IsOpen = false; } catch { }
                }
                IdleService.Log($"Closed {openPopups.Count} open popup(s) before locking");
            }

            return closed == 0 ? openPopups.Count == 0 : true;
        }
        catch (Exception ex)
        {
            IdleService.Log($"Closing open dialogs failed: {ex.Message}");
            return false;
        }
    }

    private static ContentDialog? FindContentDialog(DependencyObject? root)
    {
        if (root == null) return null;
        if (root is ContentDialog dialog) return dialog;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindContentDialog(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }

        return null;
    }

    private void IdleService_IdleTimeReached(object? sender, EventArgs e) => LockToTray();

    /// <summary>
    /// Idle auto-lock: require the password again and minimize AppLock to the tray. The password
    /// prompt is shown inside the AppLock window (never in a separate window) when it is reopened
    /// from the tray, and cancelling that prompt keeps the app minimized and locked.
    /// </summary>
    private void LockToTray()
    {
        try
        {
            if (!_isMainAuthenticated) return;

            _isMainAuthenticated = false;

            // A ContentDialog that is open right now (e.g. a hotkey or settings dialog) would keep
            // the window from being locked and later block the unlock prompt. Close it first.
            CloseOpenDialogs();

            IdleService.Log("Idle auto-lock: minimized to tray, password required");
            Hide();
        }
        catch (Exception ex)
        {
            IdleService.Log($"Idle auto-lock error: {ex.Message}");
        }
    }

    private async Task ShowNotificationAsync(string title, string message)
    {
        if (ServiceContainer.Settings.MuteNotifications)
            return;

        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = Content?.XamlRoot
            };

            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error showing notification: {ex.Message}");
        }
    }

    private void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (!_isExplicitExit)
        {
            // Cancel close and prompt for exit password or minimize to tray
            args.Cancel = true;
            DispatcherQueue.TryEnqueue(async () => await HandleCloseRequestAsync());
        }
    }
    
    /// <summary>
    /// Restarts AppLock from the tray menu: a small hidden PowerShell waits for this process to finish, then
    /// starts it again, so the fresh instance never races the one that is still shutting down.
    /// </summary>
    private void RestartApplication()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            }

            if (string.IsNullOrEmpty(exe)) return;

            // A short delay lets this instance release the single-instance mutex first. The new instance also
            // waits for it, so even a slow shutdown never produces two windows.
            var arguments = $"-NoProfile -WindowStyle Hidden -Command \"Start-Sleep -Seconds 2; Start-Process -FilePath '{exe.Replace("'", "''")}'\"";

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            });

            ExitApplicationCleanly();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Restart failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Restarts AppLock elevated from the tray menu or a page button. If the app is already elevated this is
    /// just a restart; if the UAC prompt is dismissed nothing happens and the app keeps running.
    /// Returns false when the elevated instance did not start, so the caller can tell the user.
    /// </summary>
    public bool TryRestartAsAdministrator()
    {
        try
        {
            if (AppLock.Services.KeyboardService.IsAdministrator())
            {
                RestartApplication();
                return true;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            }

            if (string.IsNullOrEmpty(exe)) return false;

            var startInfo = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = System.IO.Path.GetDirectoryName(exe)
            };

            var process = System.Diagnostics.Process.Start(startInfo);
            if (process == null) return false;

            try { AppLock.Services.LogService.LogAction("app", "restart as administrator requested"); } catch { }

            // The elevated instance waits for this process's single-instance mutex, so the normal exit path
            // (which sets _isExplicitExit, so nothing cancels the close) lets it take over.
            ExitApplicationCleanly();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The user dismissed the UAC prompt: keep running unelevated.
            System.Diagnostics.Debug.WriteLine("[MainWindow] Restart as administrator cancelled by the user");
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] Restart as administrator failed: {ex.Message}");
            return false;
        }
    }

    private int _actualCloseDone;
    private static int _actualCloseFinished;

    private void ExitApplicationCleanly()
    {
        _isExplicitExit = true;

        try { AppLock.Services.LogService.LogAction("app", "exit requested"); } catch { }

        // Always arm the exit fallback immediately so a hung or throwing teardown
        // cannot leave AppLock.exe lingering in Task Manager.
        ArmExitFallback();

        // Run native/service teardown on one fresh dispatcher turn (outside any ContentDialog continuation),
        // then yield to Low priority so secondary WinUI windows (Window Island, Speed Widget, Tray) finish
        // processing their WM_DESTROY / XAML teardown before closing MainWindow and exiting Application.
        // Calling Environment.Exit(0) synchronously right after Window.Close() crashes WinUI / DComp during
        // DLL_PROCESS_DETACH with 0xC0000409 ("overrun of a stack-based buffer").
        DispatcherQueue.TryEnqueue(() =>
        {
            // Teardown must never be able to skip the exit below: a throw here used to leave the
            // process alive with no window left to reach it (a ghost AppLock.exe in Task Manager).
            try
            {
                MainWindow_ActualClose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainWindow] Shutdown error: {ex.Message}");
                try { AppLock.Services.LogService.LogAction("app", $"shutdown error: {ex.Message}"); } catch { }
            }

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                // A notification queued while the services were stopping can only be created now,
                // after the first sweep. Close it again: an open banner outlives Exit() and keeps
                // AppLock.exe in Task Manager.
                try { AppLock.Services.CustomNotificationService.BeginShutdown(); } catch { }
                try { ServiceContainer.SpeedMeterService?.ToastService.Shutdown(); } catch { }

                try { this.Close(); } catch { }
                try { Microsoft.UI.Xaml.Application.Current.Exit(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MainWindow] Application.Exit failed: {ex.Message}");
                    try { AppLock.Services.LogService.LogAction("app", $"Application.Exit failed: {ex.Message}"); } catch { }
                }
            });
        });
    }

    private static int _exitFallbackArmed;

    /// <summary>
    /// Last resort for the exit WinUI occasionally does not finish: if the process is still alive
    /// after Exit(), end it so AppLock never lingers in Task Manager with no window to reach.
    /// Waits for MainWindow_ActualClose to finish (up to ~8 seconds), then terminates cleanly.
    /// </summary>
    private static void ArmExitFallback()
    {
        if (Interlocked.Exchange(ref _exitFallbackArmed, 1) != 0) return;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                // Give normal teardown and Application.Exit() up to 4s to finish after teardown completes,
                // or 8s total even if a service teardown call hung.
                int elapsedMs = 0;
                int postTeardownMs = 0;
                while (elapsedMs < 8000)
                {
                    await System.Threading.Tasks.Task.Delay(250);
                    elapsedMs += 250;
                    if (Volatile.Read(ref _actualCloseFinished) != 0)
                    {
                        postTeardownMs += 250;
                        if (postTeardownMs >= 2500) break;
                    }
                }

                try { AppLock.Services.LogService.LogAction("app", "exit fallback: the process was still running, terminating"); } catch { }

                // Use TerminateProcess via Process.Kill() instead of Environment.Exit(0) because
                // Environment.Exit runs racy DLL_PROCESS_DETACH teardown across WinUI/DComp/WebView2
                // threads, which can trigger "Exception Processing Message 0xc0000005".
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }
            catch
            {
                // Already shutting down; nothing left to do.
            }
        });
    }

    private void MainWindow_ActualClose()
    {
        if (Interlocked.Exchange(ref _actualCloseDone, 1) != 0) return;

        // Ungroup every hosted window before AppLock exits; destroying a host would close its tabs.
        try { AppLock.Services.TabGroups.TabGroupManager.Shared.RestoreAllAndStop(); } catch { }

        // Signal authorized exit to watchdog and restore process DACL
        AppLock.Services.ProcessProtectionService.SignalAuthorizedExit();
        AppLock.Services.ProcessProtectionService.UnprotectCurrentProcess();

        // Actual cleanup when exiting app
        UnregisterEmergencyHotkey();
        UnregisterRingLightHotkey();
        UnregisterNotificationToggleHotkey();
        // Remove WndProc subclass
        if (_subclassProc != null)
        {
            try { WTSUnRegisterSessionNotification(_hwnd.Value); } catch { }
            RemoveWindowSubclass(_hwnd.Value, _subclassProc, 1);
            _subclassProc = null;
        }
        _idleWatchdogTimer?.Stop();
        _idleWatchdogTimer = null;
        ServiceContainer.IdleService.StopMonitoring();
        ServiceContainer.OverlayManager.Stop();

        // Stop the activity log session (hook, timers, scheduler) and flush its closing entry.
        try { ServiceContainer.ShutdownActivityLog(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ActivityLog] Shutdown error: {ex.Message}"); }

        // Close any open vault preview windows, password manager WebView2 hosts, and lock vaults on exit
        try
        {
            AppLock.Views.Vault.SecurePreviewWindow.CloseAllOpenWindows();
            AppLock.Views.Vault.PasswordManagerPage.ShutdownAll();
            ServiceContainer.VaultAutoLockService.OnAppExit();
            ServiceContainer.VaultAutoLockService.Dispose();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Vault] Shutdown cleanup error: {ex.Message}");
        }

        // CRITICAL: Restore all locked thumbnails before exiting.
        // Without this, the "Locked" DWM bitmap persists in target apps after AppLock exits.
        ServiceContainer.ThumbnailService.Dispose();

        // The speed widget, flyout and toasts are separate top-level windows. Close them and stop
        // their timers while the XAML host is still alive, otherwise exiting the process with them
        // open can crash during teardown.
        try
        {
            ServiceContainer.SpeedMeterService?.Stop();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Shutdown error: {ex.Message}");
        }

        // Its watch loop posts alerts to the dispatcher; stop it before the windows are closed so
        // a late alert cannot create one.
        try
        {
            ServiceContainer.PortWatchService?.Stop();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PortWatch] Shutdown error: {ex.Message}");
        }

        try
        {
            AppLock.WindowIsland.Host.WindowIslandHost.Instance.Shutdown();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WindowIsland] Shutdown error: {ex.Message}");
        }

        // Close secondary WinUI windows (brightness OSD, blur overlay, volume overlay, eye care)
        // while the XAML host is still alive to avoid 0xC0000409 during process teardown.
        try
        {
            ServiceContainer.ShutdownSecondaryWindows();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SecondaryWindows] Shutdown error: {ex.Message}");
        }

        // AppLock's own notification banners are separate top-level windows as well: close them
        // while XAML is still alive, or an on-screen banner keeps the process running after
        // Application.Exit() and AppLock stays in Task Manager with no window to reach. BeginShutdown
        // also refuses the notifications that were already queued when the services stopped.
        try
        {
            CustomNotificationService.BeginShutdown();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Shutdown error: {ex.Message}");
        }

        // Hand the shell's toast banner windows back untouched, otherwise a toast that was mid
        // animation keeps the shared window hidden/transparent after we exit.
        ServiceContainer.ShutdownNotificationCustomizer();

        try { ServiceContainer.SettingsStore.Save(ServiceContainer.Settings); } catch { }

        try
        {
            if (ServiceContainer.Settings.WebFilter.Enabled)
            {
                ServiceContainer.TrayService.ShowBalloonNotification(
                    "Web Filter Paused",
                    "Web Filter paused because AppLock closed.",
                    NotificationSeverity.Informational);
            }
            ServiceContainer.WebFilterService.OnAppExit();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebFilter] Shutdown cleanup error: {ex.Message}");
        }

        ServiceContainer.TrayService.Dispose();
        _windowIcon?.Dispose();
        _windowIcon = null;
        Instance = null;

        // Nothing left for the ProcessExit safety net to do; it must not run native cleanup again
        // while the CLR and AppLockHook.dll are detaching.
        Interlocked.Exchange(ref _finalCleanupDone, 1);

        // Tells the exit fallback that the native teardown really finished.
        Interlocked.Exchange(ref _actualCloseFinished, 1);
    }

    internal bool IsMinimizedOrHidden
    {
        get
        {
            try
            {
                if (_appWindow != null && !_appWindow.IsVisible)
                    return true;
                return PInvoke.IsIconic(_hwnd);
            }
            catch
            {
                return false;
            }
        }
    }

    public void Show()
    {
        _startInTray = false;
        ServiceContainer.VaultAutoLockService.OnWindowRestored();

        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_appWindow != null)
            {
                _appWindow.Show();
            }
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
            this.Activate();
            PInvoke.BringWindowToTop(_hwnd);
            PInvoke.SetForegroundWindow(_hwnd);

            // Reopening the window counts as activity for the idle clock.
            NoteWindowActivity();

            System.Diagnostics.Debug.WriteLine("MainWindow restored and brought to foreground");

            if (!_isMainAuthenticated && !_isAuthDialogOpen)
            {
                await ShowLogin();
            }
        });
    }

    /// <summary>
    /// Restores the window if it is minimised or hidden and pulls it in front of other windows.
    /// Needed when an action comes from a background surface (the Port Watch alert toast): there a
    /// plain <see cref="Window.Activate"/> is refused by Windows' foreground lock, so the window and
    /// any dialog opened inside it stayed behind whatever the user was looking at.
    /// Must be called on the UI thread.
    /// </summary>
    public void BringToForeground()
    {
        try
        {
            ServiceContainer.VaultAutoLockService.OnWindowRestored();
            _appWindow?.Show();
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_RESTORE);

            // A window that has just been made top-most is allowed to take the foreground even from
            // a background process; the normal z-order is restored straight after so the app does
            // not stay above everything.
            PInvoke.SetWindowPos(_hwnd, HwndTopMost, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
            PInvoke.SetWindowPos(_hwnd, HwndNoTopMost, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);

            Activate();
            PInvoke.BringWindowToTop(_hwnd);
            PInvoke.SetForegroundWindow(_hwnd);

            NoteWindowActivity();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainWindow] BringToForeground error: {ex.Message}");
        }
    }

    public void Hide()
    {
        ServiceContainer.VaultAutoLockService.OnWindowMinimized();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow != null)
            {
                _appWindow.Hide();
            }
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            System.Diagnostics.Debug.WriteLine("MainWindow hidden to system tray");
        });
    }

    /// <summary>
    /// Hides the window synchronously, before the message loop can paint it. Used by an autostart
    /// launch: the window is activated so its XAML tree is realized, then hidden in the same pass.
    /// </summary>
    /// <summary>Shows the window again once startup finished, instead of the black first frame.</summary>
    internal void RevealAfterStartup()
    {
        try
        {
            _appWindow?.Show();
            Activate();
            PInvoke.SetForegroundWindow(_hwnd);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Startup] Reveal error: {ex.Message}");
        }
    }

    /// <summary>Navigate to the Window Island settings page (called from WindowIslandWindow).</summary>
    public void NavigateToWindowIslandSettings()
        => _ = NavigateProtectedPageAsync(typeof(Views.WindowIslandSettingsPage));

    public void NavigateToSpeedMeterSettings()
        => _ = NavigateProtectedPageAsync(typeof(Views.SpeedMeterPage));

    public void NavigateToInternetAccessPage()
        => _ = NavigateProtectedPageAsync(typeof(Views.InternetAccessPage));

    /// <summary>
    /// Opens a page that a custom notification came from. The page opens only after the app is
    /// unlocked; when the idle lock has locked AppLock, the password prompt shows first.
    /// </summary>
    private async Task NavigateProtectedPageAsync(Type pageType)
    {
        try
        {
            BringToForeground();

            if (!_isMainAuthenticated)
            {
                await ShowLogin();
                if (!_isMainAuthenticated) return;
            }

            if (ContentFrame.CurrentSourcePageType != pageType)
            {
                ContentFrame.Navigate(pageType);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WindowIsland] NavigateProtectedPageAsync error: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens a Window Island tab from a custom notification. The idle lock is respected: a locked
    /// AppLock asks for the password first and opens the tab only after the unlock.
    /// </summary>
    public void OpenWindowIslandTabFromNotification(int tabIndex)
        => _ = OpenWindowIslandTabFromNotificationAsync(tabIndex);

    private async Task OpenWindowIslandTabFromNotificationAsync(int tabIndex)
    {
        try
        {
            if (!_isMainAuthenticated)
            {
                BringToForeground();
                await ShowLogin();
                if (!_isMainAuthenticated) return;
            }

            WindowIsland.Host.WindowIslandHost.Instance.ShowTab(tabIndex);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Notification] OpenWindowIslandTab error: {ex.Message}");
        }
    }

    /// <summary>
    /// Brings AppLock forward and unlocks it when the idle lock is active, then runs the action.
    /// The action does not run when the unlock prompt is cancelled.
    /// </summary>
    public async Task RunUnlockedAsync(Func<Task> action)
    {
        try
        {
            BringToForeground();

            if (!_isMainAuthenticated)
            {
                await ShowLogin();
                if (!_isMainAuthenticated) return;
            }

            await action();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Notification] RunUnlockedAsync error: {ex.Message}");
        }
    }

    internal void HideImmediately()
    {
        ServiceContainer.VaultAutoLockService.OnWindowMinimized();
        if (_appWindow != null)
        {
            _appWindow.Hide();
        }
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        System.Diagnostics.Debug.WriteLine("MainWindow hidden to system tray (startup mode)");
    }
}
