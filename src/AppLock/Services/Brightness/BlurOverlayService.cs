using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Windows.Graphics;
using Windows.Graphics.DirectX;

namespace AppLock.Services.Brightness;

/// <summary>
/// Blur overlay service: captures the live desktop, blurs it with Win2D and draws the blur
/// full screen, the same way the speed widget blurs the desktop behind it.
/// </summary>
public class BlurOverlayService : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private Window? _overlayWindow;
    private IntPtr _overlayHwnd = IntPtr.Zero;
    private bool _isActive;
    private int _blurLevel;           // 0-100%
    private int _dimAmount;           // 0-60%
    private CanvasControl? _canvasControl;
    private CanvasBitmap? _capturedScreen;
    private DispatcherQueueTimer? _captureTimer;
    private byte[]? _pixelBuffer;
    private RectInt32 _displayBounds;
    private double _rasterScale = 1.0;
    private bool _canvasReady;

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, uint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    private const uint DWMWA_NCRENDERING_POLICY = 2;
    private const uint DWMNCRP_DISABLED = 1;
    private const uint DWMWA_USE_HOSTBACKDROPBRUSH = 17;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWCP_DONOTROUND = 1;

    private const int GWL_EXSTYLE = -20;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    public bool IsActive => _isActive;

    public BlurOverlayService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;

        // Load initial values from settings
        var settings = ServiceContainer.Settings.Brightness.Blur;
        _blurLevel = Math.Clamp(settings.LevelPercent, 0, 100);
        _dimAmount = Math.Clamp(settings.DimPercent, 0, 60);
    }

    public void Toggle()
    {
        if (_isActive)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void Show()
    {
        _dispatcher.TryEnqueue(() =>
        {
            try
            {
                if (_overlayWindow == null)
                {
                    CreateOverlayWindow();
                }

                if (_overlayWindow != null)
                {
                    // Always use the current slider values when the overlay is shown.
                    var blurSettings = ServiceContainer.Settings.Brightness.Blur;
                    _blurLevel = Math.Clamp(blurSettings.LevelPercent, 0, 100);
                    _dimAmount = Math.Clamp(blurSettings.DimPercent, 0, 60);

                    _overlayWindow.Activate();
                    _isActive = true;
                    ConfigureOverlayWindowStyle();
                    PersistActive(true);
                    StartLiveCapture();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Show error: {ex.Message}");
            }
        });
    }

    public void Hide()
    {
        _dispatcher.TryEnqueue(() =>
        {
            try
            {
                _isActive = false;
                StopLiveCapture();

                _capturedScreen?.Dispose();
                _capturedScreen = null;
                _pixelBuffer = null;
                _canvasReady = false;

                if (_canvasControl != null)
                {
                    _canvasControl.CreateResources -= Canvas_CreateResources;
                    _canvasControl.Draw -= Canvas_Draw;
                    _canvasControl.RemoveFromVisualTree();
                    _canvasControl = null;
                }

                _overlayWindow?.Close();
                _overlayWindow = null;
                _overlayHwnd = IntPtr.Zero;
                PersistActive(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Hide error: {ex.Message}");
            }
        });
    }

    /// <summary>Mirrors the overlay state into settings so the dashboard reports the real switch.</summary>
    private static void PersistActive(bool active)
    {
        try
        {
            var settings = ServiceContainer.Settings;
            if (settings.Brightness.Blur.Enabled == active) return;

            settings.Brightness.Blur.Enabled = active;
            ServiceContainer.SettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] State save error: {ex.Message}");
        }
    }

    public void SetBlurLevel(int percent)
    {
        _blurLevel = Math.Clamp(percent, 0, 100);

        if (_isActive && _overlayWindow != null)
        {
            _dispatcher.TryEnqueue(UpdateOverlayEffect);
        }
    }

    public void SetDimAmount(int percent)
    {
        _dimAmount = Math.Clamp(percent, 0, 60);

        if (_isActive && _overlayWindow != null)
        {
            _dispatcher.TryEnqueue(UpdateOverlayEffect);
        }
    }

    private void CreateOverlayWindow()
    {
        _overlayWindow = new Window();

        // Create canvas for blur rendering
        _canvasControl = new CanvasControl();
        _canvasControl.CreateResources += Canvas_CreateResources;
        _canvasControl.Draw += Canvas_Draw;

        _overlayWindow.Content = _canvasControl;

        // Configure window for borderless, no titlebar
        _overlayWindow.ExtendsContentIntoTitleBar = true;
        _overlayWindow.SetTitleBar(null);

        // Transparent window surface so "no blur, no dim" shows the real desktop and not an
        // opaque window background. The canvas draws the blurred capture on top.
        _overlayWindow.SystemBackdrop = new AppLock.Views.TransparentBackdrop();

        var appWindow = _overlayWindow.AppWindow;
        if (appWindow != null)
        {
            // Remove titlebar
            appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
            appWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Collapsed;

            // Make borderless
            var presenter = appWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
            if (presenter != null)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsAlwaysOnTop = true;
            }

            // Make it fullscreen on the primary display
            var displayArea = Microsoft.UI.Windowing.DisplayArea.Primary;
            var bounds = displayArea.OuterBounds;
            appWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            _displayBounds = bounds;
        }

        // Get HWND
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_overlayWindow);
        _overlayHwnd = hwnd;

        uint dpi = GetDpiForWindow(hwnd);
        _rasterScale = dpi > 0 ? dpi / 96.0 : 1.0;

        ApplyTransparentChrome(hwnd);
    }

    /// <summary>
    /// Same transparent window chrome as the speed widget: per-pixel transparency with no
    /// DWM rounding or backdrop brush over the canvas.
    /// </summary>
    private static void ApplyTransparentChrome(IntPtr hwnd)
    {
        try
        {
            uint corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(uint));

            uint ncPolicy = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hwnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(uint));

            uint hostBackdrop = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref hostBackdrop, sizeof(uint));

            var margins = new MARGINS(-1);
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Chrome error: {ex.Message}");
        }
    }

    private void Canvas_CreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
        _canvasReady = true;
        if (_isActive) CaptureScreen();
        sender.Invalidate();
    }

    private void StartLiveCapture()
    {
        if (_captureTimer == null)
        {
            _captureTimer = _dispatcher.CreateTimer();
            _captureTimer.Interval = TimeSpan.FromMilliseconds(350);
            _captureTimer.IsRepeating = true;
            _captureTimer.Tick += (_, _) => CaptureScreen();
        }
        if (!_captureTimer.IsRunning) _captureTimer.Start();
        CaptureScreen();
    }

    private void StopLiveCapture()
    {
        _captureTimer?.Stop();
    }

    /// <summary>
    /// Grabs the live desktop under the overlay. The overlay window is excluded from capture
    /// while it is on, so the capture shows only what is really on the screen.
    /// </summary>
    private void CaptureScreen()
    {
        if (!_isActive || !_canvasReady || _canvasControl == null) return;
        if (_blurLevel <= 0 && _dimAmount <= 0) return;
        if (_displayBounds.Width <= 0 || _displayBounds.Height <= 0) return;

        try
        {
            EnsureCaptureExclusion();

            int width = _displayBounds.Width;
            int height = _displayBounds.Height;

            using var bmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(
                    _displayBounds.X, _displayBounds.Y, 0, 0,
                    new System.Drawing.Size(width, height),
                    System.Drawing.CopyPixelOperation.SourceCopy);
            }

            var pixels = _pixelBuffer;
            if (pixels == null || pixels.Length != width * height * 4)
            {
                pixels = _pixelBuffer = new byte[width * height * 4];
            }

            var data = bmp.LockBits(
                new System.Drawing.Rectangle(0, 0, width, height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            var bitmap = CanvasBitmap.CreateFromBytes(
                _canvasControl, pixels, width, height,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f * (float)_rasterScale);
            var old = _capturedScreen;
            _capturedScreen = bitmap;
            old?.Dispose();
            _canvasControl.Invalidate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Live capture error: {ex.Message}");
        }
    }

    /// <summary>Keeps the overlay window out of its own capture.</summary>
    private void EnsureCaptureExclusion()
    {
        if (_overlayHwnd == IntPtr.Zero) return;

        try
        {
            if (GetWindowDisplayAffinity(_overlayHwnd, out var current) && current == WDA_EXCLUDEFROMCAPTURE)
            {
                return;
            }

            SetWindowDisplayAffinity(_overlayHwnd, WDA_EXCLUDEFROMCAPTURE);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Capture exclusion error: {ex.Message}");
        }
    }

    private void Canvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!_isActive) return;

        try
        {
            var canvasWidth = (float)sender.ActualWidth;
            var canvasHeight = (float)sender.ActualHeight;
            if (canvasWidth <= 0 || canvasHeight <= 0) return;

            // Nothing to blur or dim: show the live desktop unchanged.
            if (_blurLevel <= 0 && _dimAmount <= 0)
            {
                args.DrawingSession.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
                return;
            }

            var captured = _capturedScreen;
            if (captured != null)
            {
                // Map 0-100% to 0-48 px, the same blur range as the speed widget live blur.
                float blurAmount = _blurLevel / 100f * 48f;
                using var blurEffect = new GaussianBlurEffect
                {
                    Source = captured,
                    BlurAmount = blurAmount,
                    BorderMode = EffectBorderMode.Hard
                };

                // The captured pixels are 1:1 with the screen; scale them to the canvas size.
                float sourceWidth = captured.SizeInPixels.Width;
                float scale = sourceWidth > 0
                    ? canvasWidth * (float)_rasterScale / sourceWidth
                    : 1f;

                args.DrawingSession.Transform = Matrix3x2.CreateScale(scale);
                args.DrawingSession.DrawImage(blurEffect);
                args.DrawingSession.Transform = Matrix3x2.Identity;
            }

            // Apply dim overlay
            if (_dimAmount > 0)
            {
                var dimAlpha = (byte)(255 * _dimAmount / 100.0);
                var dimColor = Windows.UI.Color.FromArgb(dimAlpha, 0, 0, 0);
                args.DrawingSession.FillRectangle(0, 0, canvasWidth, canvasHeight, dimColor);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Draw failed: {ex.Message}");
        }
    }

    private void ConfigureOverlayWindowStyle()
    {
        if (_overlayHwnd == IntPtr.Zero) return;

        try
        {
            // Get current extended style
            uint exStyle = GetWindowLong(_overlayHwnd, GWL_EXSTYLE);

            // Hide from Alt+Tab/taskbar, and ensure clicks are captured by the blur overlay (not passed through)
            exStyle |= WS_EX_TOOLWINDOW;
            exStyle &= ~WS_EX_TRANSPARENT;

            // Set new style
            SetWindowLong(_overlayHwnd, GWL_EXSTYLE, exStyle);

            // Make it topmost and apply frame change
            SetWindowPos(_overlayHwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_SHOWWINDOW | SWP_NOACTIVATE | 0x0002 | 0x0001 | 0x0020); // NOMOVE | NOSIZE | FRAMECHANGED

            EnsureCaptureExclusion();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BlurOverlay] Window style error: {ex.Message}");
        }
    }

    private void UpdateOverlayEffect()
    {
        if (_canvasControl == null) return;

        if (_isActive && (_blurLevel > 0 || _dimAmount > 0))
        {
            CaptureScreen();
        }

        _canvasControl.Invalidate();
    }

    public void Dispose()
    {
        Hide();
    }
}
