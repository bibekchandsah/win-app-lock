using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Web.WebView2.Core;
using Windows.System;
using AppLock.Models.Vault;
using AppLock.Services;
using WinRT.Interop;

namespace AppLock.Views.Vault;

public sealed partial class PasswordManagerPage : Page
{
    private const string DefaultManagerName = "Mero Password Manager";
    private const string DefaultManagerUrl = "https://meropasswordmanager.vercel.app/";
    private const int MaxCustomManagers = 10;
    private const string HostClassName = "AppLock.PasswordManagerHost";

    // Owned WS_POPUP host pattern (same approach used by Window Island Chat tab):
    // - WS_EX_TOOLWINDOW keeps it off the taskbar and Alt+Tab.
    // - Owner = MainWindow HWND guarantees Windows ALWAYS keeps it above MainWindow
    //   when clicking outside the web area, while remaining a normal non-topmost window.
    // - Real window class (DefWindowProcW) ensures 100% native click, scroll, and keyboard input.
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOZORDER = 0x0004;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWA_BORDER_COLOR = 34;
    private const uint DWMWCP_DONOTROUND = 1;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hWnd, nint hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    private sealed class CachedManagerView
    {
        public string Url { get; init; } = string.Empty;
        public nint HostHwnd { get; set; }
        public CoreWebView2Controller Controller { get; set; } = null!;
        public CoreWebView2 Core { get; set; } = null!;
        public bool IsLoaded { get; set; }
    }

    private static bool _classRegistered;
    private static readonly WndProcDelegate HostWndProcDelegate = DefWindowProcW;
    private static Task<CoreWebView2Environment>? _sharedEnvTask;
    private static readonly object EnvLock = new();
    private static readonly Dictionary<string, CachedManagerView> CachedViews = new(StringComparer.OrdinalIgnoreCase);

    private CachedManagerView? _activeView;
    private nint _hostHwnd;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _core;
    private DispatcherTimer? _syncTimer;
    private int _lastX = int.MinValue, _lastY = int.MinValue, _lastW = -1, _lastH = -1;
    private bool _isUnloaded;
    private bool _updatingSelector;
    private bool _isDialogOpen;
    private string _currentUrl = DefaultManagerUrl;

    private ElementTheme CurrentActualTheme =>
        (XamlRoot?.Content as FrameworkElement)?.ActualTheme ?? ServiceContainer.CurrentTheme;

    public PasswordManagerPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Disabled;
        Loaded += PasswordManagerPage_Loaded;
        Unloaded += PasswordManagerPage_Unloaded;
        WebViewHost.SizeChanged += WebViewHost_SizeChanged;
        WebViewHost.LayoutUpdated += WebViewHost_LayoutUpdated;
    }

    private async void PasswordManagerPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        LoadManagersIntoSelector();
        StartSyncTimer();
        await AttachAndNavigateWebViewAsync(_currentUrl);
    }

    private void PasswordManagerPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        StopSyncTimer();
        HideActiveWebView();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _isUnloaded = true;
        StopSyncTimer();
        HideActiveWebView();
    }

    public static void ShutdownAll()
    {
        List<CachedManagerView> views;
        lock (CachedViews)
        {
            views = CachedViews.Values.ToList();
            CachedViews.Clear();
        }

        foreach (var v in views)
        {
            DisposeCachedView(v);
        }
    }

    private static string NormalizeKey(string url) => url.Trim().TrimEnd('/');

    private static void DisposeCachedView(CachedManagerView? view)
    {
        if (view == null) return;
        try { view.Controller.Close(); } catch { }
        if (view.HostHwnd != 0)
        {
            try { DestroyWindow(view.HostHwnd); } catch { }
        }
        view.HostHwnd = 0;
    }

    private void HideActiveWebView()
    {
        // Keep the CoreWebView2Controller alive (just hidden) so logins, cookies,
        // localStorage, sessionStorage, and in-memory state persist across navigation —
        // matching how Window Island's Chat tab works.
        if (_activeView != null)
        {
            try { _activeView.Controller.IsVisible = false; } catch { }
            if (_activeView.HostHwnd != 0)
            {
                try { ShowWindow(_activeView.HostHwnd, SW_HIDE); } catch { }
            }
        }
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        _lastW = -1;
        _lastH = -1;
    }

    private static void HideAllCachedViewsExcept(CachedManagerView? keep)
    {
        List<CachedManagerView> snapshot;
        lock (CachedViews)
        {
            snapshot = CachedViews.Values.ToList();
        }

        foreach (var v in snapshot)
        {
            if (ReferenceEquals(v, keep)) continue;
            try { v.Controller.IsVisible = false; } catch { }
            if (v.HostHwnd != 0)
            {
                try { ShowWindow(v.HostHwnd, SW_HIDE); } catch { }
            }
        }
    }

    private void StartSyncTimer()
    {
        if (_syncTimer != null) return;
        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _syncTimer.Tick += (_, _) => SyncControllerBounds(forceResize: false);
        _syncTimer.Start();
    }

    private void StopSyncTimer()
    {
        if (_syncTimer == null) return;
        _syncTimer.Stop();
        _syncTimer = null;
    }

    private void WebViewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncControllerBounds(forceResize: true);
    }

    private void WebViewHost_LayoutUpdated(object? sender, object e)
    {
        SyncControllerBounds(forceResize: false);
    }

    private void EnsureHostClassRegistered()
    {
        if (_classRegistered) return;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = HostWndProcDelegate,
            hInstance = GetModuleHandleW(null),
            lpszClassName = HostClassName
        };
        ushort atom = RegisterClassExW(ref wc);
        if (atom == 0 && Marshal.GetLastWin32Error() != 1410)
            throw new InvalidOperationException($"RegisterClassExW failed ({Marshal.GetLastWin32Error()}).");
        _classRegistered = true;
    }

    private void SyncControllerBounds(bool forceResize)
    {
        if (_hostHwnd == 0 || _controller == null || _isUnloaded) return;

        var parentWin = App.MainWindowInstance;
        if (parentWin == null) return;

        bool parentHidden = parentWin is MainWindow mw && mw.IsMinimizedOrHidden;
        if (_isDialogOpen || parentHidden || ErrorPanel.Visibility == Visibility.Visible ||
            WebViewHost.ActualWidth < 1 || WebViewHost.ActualHeight < 1)
        {
            SetControllerVisible(false);
            return;
        }

        try
        {
            nint parentHwnd = WindowNative.GetWindowHandle(parentWin);
            if (parentHwnd == 0) return;

            var transform = WebViewHost.TransformToVisual(parentWin.Content);
            var localPt = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
            double scale = WebViewHost.XamlRoot?.RasterizationScale ?? 1.0;

            var screenPt = new POINT
            {
                x = (int)Math.Round(localPt.X * scale),
                y = (int)Math.Round(localPt.Y * scale)
            };
            ClientToScreen(parentHwnd, ref screenPt);

            int w = Math.Max(1, (int)Math.Round(WebViewHost.ActualWidth * scale));
            int h = Math.Max(1, (int)Math.Round(WebViewHost.ActualHeight * scale));

            bool movedOrResized = forceResize ||
                                  screenPt.x != _lastX || screenPt.y != _lastY ||
                                  w != _lastW || h != _lastH;

            if (movedOrResized)
            {
                _lastX = screenPt.x;
                _lastY = screenPt.y;
                _lastW = w;
                _lastH = h;
                SetWindowPos(_hostHwnd, 0, screenPt.x, screenPt.y, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                _controller.Bounds = new Windows.Foundation.Rect(0, 0, w, h);
                _controller.NotifyParentWindowPositionChanged();
            }

            if (!_controller.IsVisible)
            {
                ShowWindow(_hostHwnd, SW_SHOWNOACTIVATE);
                _controller.IsVisible = true;
                _controller.NotifyParentWindowPositionChanged();
            }
            PausedOverlay.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    private void SetControllerVisible(bool visible)
    {
        try
        {
            if (_hostHwnd != 0)
                ShowWindow(_hostHwnd, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
            if (_controller != null)
            {
                _controller.IsVisible = visible;
                if (visible)
                    _controller.NotifyParentWindowPositionChanged();
            }
            PausedOverlay.Visibility = (!visible && _isDialogOpen) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private static List<PasswordManagerEntry> GetEffectiveManagers()
    {
        var vaultSettings = ServiceContainer.Settings.Vault;
        var list = new List<PasswordManagerEntry>();

        if (vaultSettings.PasswordManagers == null)
            vaultSettings.PasswordManagers = new List<PasswordManagerEntry>();

        bool hasDefault = vaultSettings.PasswordManagers.Any(m =>
            string.Equals(m.Url.TrimEnd('/'), DefaultManagerUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

        if (!hasDefault)
        {
            list.Add(new PasswordManagerEntry
            {
                Name = DefaultManagerName,
                Url = DefaultManagerUrl,
                IsBuiltIn = true
            });
        }

        foreach (var entry in vaultSettings.PasswordManagers)
        {
            if (string.IsNullOrWhiteSpace(entry.Url)) continue;
            list.Add(entry);
        }

        return list;
    }

    private void LoadManagersIntoSelector()
    {
        _updatingSelector = true;
        try
        {
            var managers = GetEffectiveManagers();
            ManagerSelector.Items.Clear();

            string activeUrl = ServiceContainer.Settings.Vault.ActivePasswordManagerUrl;
            int selectedIndex = 0;

            for (int i = 0; i < managers.Count; i++)
            {
                var m = managers[i];
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrWhiteSpace(m.Name) ? m.Url : m.Name,
                    Tag = m.Url
                };
                ToolTipService.SetToolTip(item, m.Url);
                ManagerSelector.Items.Add(item);

                if (!string.IsNullOrEmpty(activeUrl) &&
                    string.Equals(m.Url.TrimEnd('/'), activeUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i;
                }
            }

            if (ManagerSelector.Items.Count > 0)
            {
                ManagerSelector.SelectedIndex = selectedIndex;
                var selectedItem = ManagerSelector.Items[selectedIndex] as ComboBoxItem;
                _currentUrl = selectedItem?.Tag as string ?? DefaultManagerUrl;
            }
            else
            {
                _currentUrl = DefaultManagerUrl;
            }

            UpdateHostLabel(_currentUrl);
        }
        finally
        {
            _updatingSelector = false;
        }
    }

    private void UpdateHostLabel(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            ActiveHostText.Text = uri.Host + (uri.AbsolutePath != "/" ? uri.AbsolutePath : "");
        else
            ActiveHostText.Text = url;
    }

    private static Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
    {
        lock (EnvLock)
        {
            if (_sharedEnvTask == null || _sharedEnvTask.IsFaulted || _sharedEnvTask.IsCanceled)
            {
                var userDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AppLock", "WebView2", "PasswordManager");
                Directory.CreateDirectory(userDataDir);
                _sharedEnvTask = CoreWebView2Environment.CreateWithOptionsAsync(null, userDataDir, null).AsTask();
            }
            return _sharedEnvTask;
        }
    }

    private async Task AttachAndNavigateWebViewAsync(string url)
    {
        if (_isUnloaded) return;

        ErrorPanel.Visibility = Visibility.Collapsed;
        UpdateHostLabel(url);

        string key = NormalizeKey(url);
        CachedManagerView? existing;
        lock (CachedViews)
        {
            CachedViews.TryGetValue(key, out existing);
        }

        if (existing != null && existing.HostHwnd != 0)
        {
            HideAllCachedViewsExcept(existing);
            _activeView = existing;
            _hostHwnd = existing.HostHwnd;
            _controller = existing.Controller;
            _core = existing.Core;

            LoadingRing.IsActive = !existing.IsLoaded;
            LoadingRing.Visibility = existing.IsLoaded ? Visibility.Collapsed : Visibility.Visible;
            SyncControllerBounds(forceResize: true);
            return;
        }

        HideActiveWebView();
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        nint newHwnd = 0;
        CoreWebView2Controller? newController = null;
        try
        {
            var parentWin = App.MainWindowInstance;
            if (parentWin == null)
                throw new InvalidOperationException("Main window is not available.");

            nint parentHwnd = WindowNative.GetWindowHandle(parentWin);
            if (parentHwnd == 0)
                throw new InvalidOperationException("Main window handle is invalid.");

            EnsureHostClassRegistered();

            newHwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW,
                HostClassName,
                string.Empty,
                WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                0, 0, 1, 1,
                parentHwnd,
                0,
                GetModuleHandleW(null),
                0);

            if (newHwnd == 0)
                throw new InvalidOperationException("Failed to create embedded browser host window.");

            uint cornerPref = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(newHwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(uint));
            uint borderColor = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(newHwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(uint));

            var env = await GetSharedEnvironmentAsync();
            if (_isUnloaded)
            {
                try { DestroyWindow(newHwnd); } catch { }
                return;
            }

            var windowRef = CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)newHwnd);
            newController = await env.CreateCoreWebView2ControllerAsync(windowRef);
            if (_isUnloaded)
            {
                try { newController.Close(); } catch { }
                try { DestroyWindow(newHwnd); } catch { }
                return;
            }

            var newCore = newController.CoreWebView2;
            newController.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, 24, 24, 24);
            newController.ShouldDetectMonitorScaleChanges = false;
            newCore.Settings.AreDefaultContextMenusEnabled = true;
            newCore.Settings.IsStatusBarEnabled = false;
            newCore.Settings.IsZoomControlEnabled = true;

            var cached = new CachedManagerView
            {
                Url = url,
                HostHwnd = newHwnd,
                Controller = newController,
                Core = newCore,
                IsLoaded = false
            };

            lock (CachedViews)
            {
                if (CachedViews.TryGetValue(key, out var old))
                    DisposeCachedView(old);
                CachedViews[key] = cached;
            }

            newCore.NavigationStarting += (_, args) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_activeView != cached) return;
                    ErrorPanel.Visibility = Visibility.Collapsed;
                    LoadingRing.IsActive = true;
                    LoadingRing.Visibility = Visibility.Visible;
                    UpdateHostLabel(args.Uri);
                });
            };

            newCore.NavigationCompleted += (_, args) =>
            {
                cached.IsLoaded = true;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_activeView != cached) return;
                    LoadingRing.IsActive = false;
                    LoadingRing.Visibility = Visibility.Collapsed;

                    if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    {
                        ShowError($"Navigation failed ({args.WebErrorStatus}). Check your internet connection and try again.");
                    }
                    else
                    {
                        SyncControllerBounds(forceResize: true);
                    }
                });
            };

            newCore.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                try { newCore.Navigate(args.Uri); } catch { }
            };

            newCore.ProcessFailed += (_, args) =>
            {
                lock (CachedViews)
                {
                    CachedViews.Remove(key);
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    DisposeCachedView(cached);
                    if (_activeView == cached)
                    {
                        _activeView = null;
                        _hostHwnd = 0;
                        _controller = null;
                        _core = null;
                        ShowError($"The embedded browser stopped unexpectedly ({args.ProcessFailedKind}). Click Retry to reload.");
                    }
                });
            };

            HideAllCachedViewsExcept(cached);
            _activeView = cached;
            _hostHwnd = newHwnd;
            _controller = newController;
            _core = newCore;

            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                newCore.Navigate(uri.ToString());
                SyncControllerBounds(forceResize: true);
            }
            else
            {
                ShowError($"Invalid URL: {url}");
            }
        }
        catch (Exception ex)
        {
            if (newController != null)
            {
                try { newController.Close(); } catch { }
            }
            if (newHwnd != 0)
            {
                try { DestroyWindow(newHwnd); } catch { }
            }
            LogService.LogAction("Vault", $"PasswordManager WebView2 init failed: {ex.Message}");
            ShowError($"WebView2 could not be initialized: {ex.Message}");
        }
    }

    private void ShowError(string message)
    {
        SetControllerVisible(false);
        LoadingRing.IsActive = false;
        LoadingRing.Visibility = Visibility.Collapsed;
        ErrorDetailText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void ManagerSelector_DropDownOpened(object? sender, object e)
    {
        _isDialogOpen = true;
        SetControllerVisible(false);
    }

    private void ManagerSelector_DropDownClosed(object? sender, object e)
    {
        _isDialogOpen = false;
        SyncControllerBounds(forceResize: true);
    }

    private async void ManagerSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelector) return;
        if (ManagerSelector.SelectedItem is not ComboBoxItem item || item.Tag is not string url)
            return;

        _currentUrl = url;
        ServiceContainer.Settings.Vault.ActivePasswordManagerUrl = url;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

        await AttachAndNavigateWebViewAsync(url);
    }

    private async void ManageManagersButton_Click(object sender, RoutedEventArgs e)
    {
        var vaultSettings = ServiceContainer.Settings.Vault;
        if (vaultSettings.PasswordManagers == null)
            vaultSettings.PasswordManagers = new List<PasswordManagerEntry>();

        var root = new StackPanel { Spacing = 12, MinWidth = 420, MaxWidth = 480 };

        var countText = new TextBlock
        {
            FontSize = 12,
            Foreground = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sb) && sb is Brush b ? b : null
        };

        var listPanel = new StackPanel { Spacing = 6 };
        var listScroll = new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel
        };

        var nameBox = new TextBox
        {
            Header = "Display name",
            PlaceholderText = "e.g. Bitwarden Web, 1Password…",
            CornerRadius = new CornerRadius(4)
        };
        var urlBox = new TextBox
        {
            Header = "Password manager URL",
            PlaceholderText = "https://vault.bitwarden.com/",
            CornerRadius = new CornerRadius(4)
        };
        var errText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources.TryGetValue("SystemErrorTextColor", out var ec) && ec is Windows.UI.Color c
                ? new SolidColorBrush(c)
                : new SolidColorBrush(Microsoft.UI.Colors.OrangeRed)
        };
        var addBtn = new Button
        {
            Content = "Add URL",
            Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var abs) && abs is Style st ? st : null,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Right
        };

        ContentDialog? dlg = null;

        void RefreshList()
        {
            listPanel.Children.Clear();
            var customCount = vaultSettings.PasswordManagers.Count;
            countText.Text = $"Custom password manager URLs: {customCount} / {MaxCustomManagers}";
            addBtn.IsEnabled = customCount < MaxCustomManagers;

            var cardBg = Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var cbg) && cbg is Brush b1 ? b1 : null;
            var cardBorder = Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var cbd) && cbd is Brush b2 ? b2 : null;
            var primaryFg = Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var pf) && pf is Brush b3 ? b3 : null;
            var secondaryFg = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sf) && sf is Brush b4 ? b4 : null;

            foreach (var entry in GetEffectiveManagers())
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(entry.Name) ? entry.Url : entry.Name,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = primaryFg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                info.Children.Add(new TextBlock
                {
                    Text = entry.Url,
                    FontSize = 11.5,
                    Foreground = secondaryFg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                var openBtn = new Button
                {
                    Content = "Open",
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 4, 10, 4)
                };
                openBtn.Click += async (_, _) =>
                {
                    _currentUrl = entry.Url;
                    vaultSettings.ActivePasswordManagerUrl = entry.Url;
                    ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
                    LoadManagersIntoSelector();
                    dlg?.Hide();
                    await AttachAndNavigateWebViewAsync(entry.Url);
                };
                actions.Children.Add(openBtn);

                if (!entry.IsBuiltIn)
                {
                    var delBtn = new Button
                    {
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(8, 4, 8, 4),
                        Content = new FontIcon
                        {
                            Glyph = "\uE74D",
                            FontFamily = new FontFamily("Segoe Fluent Icons"),
                            FontSize = 13
                        }
                    };
                    ToolTipService.SetToolTip(delBtn, "Remove");
                    delBtn.Click += (_, _) =>
                    {
                        vaultSettings.PasswordManagers.Remove(entry);
                        string removedKey = NormalizeKey(entry.Url);
                        lock (CachedViews)
                        {
                            if (CachedViews.TryGetValue(removedKey, out var cachedView))
                            {
                                CachedViews.Remove(removedKey);
                                DisposeCachedView(cachedView);
                                if (_activeView == cachedView)
                                {
                                    _activeView = null;
                                    _hostHwnd = 0;
                                    _controller = null;
                                    _core = null;
                                }
                            }
                        }
                        if (string.Equals(vaultSettings.ActivePasswordManagerUrl.TrimEnd('/'), entry.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                        {
                            vaultSettings.ActivePasswordManagerUrl = DefaultManagerUrl;
                        }
                        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
                        LoadManagersIntoSelector();
                        RefreshList();
                    };
                    actions.Children.Add(delBtn);
                }

                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);

                listPanel.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = cardBorder,
                    Background = cardBg,
                    Padding = new Thickness(12, 8, 12, 8),
                    Child = row
                });
            }
        }

        void TryAddUrl()
        {
            errText.Visibility = Visibility.Collapsed;
            if (vaultSettings.PasswordManagers.Count >= MaxCustomManagers)
            {
                errText.Text = $"You can add up to {MaxCustomManagers} custom password manager URLs.";
                errText.Visibility = Visibility.Visible;
                return;
            }

            string rawUrl = urlBox.Text.Trim();
            if (string.IsNullOrEmpty(rawUrl))
            {
                errText.Text = "Please enter a URL.";
                errText.Visibility = Visibility.Visible;
                return;
            }

            if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                rawUrl = "https://" + rawUrl;
            }

            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                errText.Text = "Please enter a valid web URL (e.g. https://example.com).";
                errText.Visibility = Visibility.Visible;
                return;
            }

            string normalized = uri.ToString();
            bool exists = GetEffectiveManagers().Any(m =>
                string.Equals(m.Url.TrimEnd('/'), normalized.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            if (exists)
            {
                errText.Text = "This URL is already in your list.";
                errText.Visibility = Visibility.Visible;
                return;
            }

            string displayName = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(displayName))
                displayName = uri.Host;

            vaultSettings.PasswordManagers.Add(new PasswordManagerEntry
            {
                Name = displayName,
                Url = normalized,
                IsBuiltIn = false
            });
            vaultSettings.ActivePasswordManagerUrl = normalized;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            nameBox.Text = string.Empty;
            urlBox.Text = string.Empty;
            LoadManagersIntoSelector();
            RefreshList();
        }

        addBtn.Click += (_, _) => TryAddUrl();

        // Enter in Display name -> focus URL box.
        nameBox.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                urlBox.Focus(FocusState.Programmatic);
                args.Handled = true;
            }
        };

        // Enter in URL box -> trigger Add URL.
        urlBox.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                TryAddUrl();
                args.Handled = true;
            }
        };

        var addCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var cb2) && cb2 is Brush bb2 ? bb2 : null,
            Background = Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var cbg2) && cbg2 is Brush bb1 ? bb1 : null,
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { nameBox, urlBox, errText, addBtn }
            }
        };

        root.Children.Add(countText);
        root.Children.Add(listScroll);
        root.Children.Add(addCard);

        dlg = new ContentDialog
        {
            Title = "Manage Password Managers",
            Content = root,
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };

        RefreshList();

        // Hide the native host window while the dialog is open so the dialog appears above it.
        _isDialogOpen = true;
        SetControllerVisible(false);
        try
        {
            await dlg.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
            SyncControllerBounds(forceResize: true);
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(VaultPage));
    }

    private async void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        if (_core == null)
        {
            await AttachAndNavigateWebViewAsync(_currentUrl);
            return;
        }
        _core.Reload();
    }

    private void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _currentUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"Open password manager in browser failed: {ex.Message}");
        }
    }
}
