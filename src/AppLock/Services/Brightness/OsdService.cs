using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AppLock.Services.Brightness;

/// <summary>
/// On-screen display service for showing brightness changes
/// </summary>
public class OsdService : IDisposable
{
    private const int OsdWidthDip = 264;
    private const int OsdHeightDip = 74;

    private readonly DispatcherQueue _dispatcher;
    private IntPtr _osdHwnd = IntPtr.Zero;
    private Window? _osdWindow;
    private TextBlock? _brightnessText;
    private Border? _progressFill;
    private FontIcon? _sunIcon;
    private DispatcherTimer? _hideTimer;
    private int _currentPercent;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    public OsdService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Show(int brightnessPercent)
    {
        int clamped = Math.Clamp(brightnessPercent, 0, 100);
        _dispatcher.TryEnqueue(() =>
        {
            try
            {
                if (_osdWindow == null)
                {
                    CreateOsdWindow();
                }

                if (_osdWindow != null)
                {
                    UpdateContent(clamped);
                    ShowOsdWindow();
                    StartHideTimer();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OSD Show error: {ex.Message}");
            }
        });
    }

    private void CreateOsdWindow()
    {
        _osdWindow = new Window
        {
            SystemBackdrop = null
        };

        var root = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(245, 28, 28, 30)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(55, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 16, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var layout = new Grid
        {
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _sunIcon = new FontIcon
        {
            Glyph = "\uE706",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 22,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 200, 100)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_sunIcon, 0);

        var rightStack = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerRow = new Grid();
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = "Brightness",
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleText, 0);

        _brightnessText = new TextBlock
        {
            Text = "0%",
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_brightnessText, 1);

        headerRow.Children.Add(titleText);
        headerRow.Children.Add(_brightnessText);

        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(60, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        _progressFill = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 200, 100)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };
        track.Child = _progressFill;
        track.SizeChanged += (_, _) => UpdateProgressFillWidth(track.ActualWidth);

        rightStack.Children.Add(headerRow);
        rightStack.Children.Add(track);
        Grid.SetColumn(rightStack, 1);

        layout.Children.Add(_sunIcon);
        layout.Children.Add(rightStack);
        root.Child = layout;

        _osdWindow.Content = root;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_osdWindow);
        _osdHwnd = hwnd;

        // Make it a borderless, non-activating, topmost tool window so it never clips or steals focus.
        var appWindow = _osdWindow.AppWindow;
        if (appWindow != null)
        {
            appWindow.IsShownInSwitchers = false;
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMinimizable = false;
                presenter.IsMaximizable = false;
                presenter.IsAlwaysOnTop = true;
            }
        }

        if (_osdHwnd != IntPtr.Zero)
        {
            long exStyle = GetWindowLongPtr(_osdHwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(_osdHwnd, GWL_EXSTYLE, new IntPtr(exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));

            int roundPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(_osdHwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));
        }

        PositionAndSizeOsd();
    }

    private void PositionAndSizeOsd()
    {
        var appWindow = _osdWindow?.AppWindow;
        if (appWindow == null) return;

        uint dpi = _osdHwnd != IntPtr.Zero ? GetDpiForWindow(_osdHwnd) : 96;
        double scale = dpi == 0 ? 1.0 : dpi / 96.0;
        int w = (int)Math.Round(OsdWidthDip * scale);
        int h = (int)Math.Round(OsdHeightDip * scale);
        int bottomMargin = (int)Math.Round(48 * scale);

        appWindow.Resize(new Windows.Graphics.SizeInt32(w, h));

        var displayArea = DisplayArea.Primary;
        var workArea = displayArea.WorkArea;
        int x = workArea.X + (workArea.Width - w) / 2;
        int y = workArea.Y + workArea.Height - h - bottomMargin;
        appWindow.Move(new Windows.Graphics.PointInt32(x, y));
    }

    private void UpdateContent(int brightnessPercent)
    {
        _currentPercent = brightnessPercent;
        if (_brightnessText != null)
        {
            _brightnessText.Text = $"{brightnessPercent}%";
        }
        if (_progressFill?.Parent is Border track && track.ActualWidth > 0)
        {
            UpdateProgressFillWidth(track.ActualWidth);
        }
    }

    private void UpdateProgressFillWidth(double trackWidth)
    {
        if (_progressFill == null || trackWidth <= 0) return;
        _progressFill.Width = Math.Clamp(trackWidth * (_currentPercent / 100.0), 0, trackWidth);
    }

    private void ShowOsdWindow()
    {
        if (_osdWindow == null || _osdHwnd == IntPtr.Zero) return;

        try
        {
            PositionAndSizeOsd();
            ShowWindow(_osdHwnd, SW_SHOWNOACTIVATE);
            SetWindowPos(_osdHwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OSD ShowWindow error: {ex.Message}");
        }
    }

    private void StartHideTimer()
    {
        _hideTimer?.Stop();
        _hideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1400)
        };
        _hideTimer.Tick += (s, e) =>
        {
            _hideTimer.Stop();
            HideWindow();
        };
        _hideTimer.Start();
    }

    private void HideWindow()
    {
        try
        {
            if (_osdHwnd != IntPtr.Zero)
            {
                ShowWindow(_osdHwnd, SW_HIDE);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OSD HideWindow error: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _hideTimer?.Stop();
        _hideTimer = null;
        try
        {
            _osdWindow?.Close();
        }
        catch { }
        _osdWindow = null;
        _osdHwnd = IntPtr.Zero;
        _brightnessText = null;
        _progressFill = null;
        _sunIcon = null;
    }
}
