using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace AppLock.Services.Brightness;

/// <summary>
/// Software dimming fallback: a black, click-through, topmost overlay window on one display.
/// The overlay lives on its own thread so it does not depend on the UI thread message pump.
/// </summary>
public class SoftwareDimProvider : IBrightnessProvider, IDisposable
{
    private readonly string _displayId;
    private readonly DispatcherQueue _dispatcher;
    private readonly BlockingCollection<int> _requests = new();
    private readonly Thread _thread;
    private IntPtr _overlayHwnd = IntPtr.Zero;
    private volatile int _currentBrightness = 100;
    private volatile int _minBrightness;
    private volatile bool _disposed;

    private const string ClassName = "AppLockSoftwareDimOverlay";
    private static readonly object ClassLock = new();
    private static bool _classRegistered;
    private static IntPtr _blackBrush = IntPtr.Zero;
    private static WndProcDelegate? _wndProc;

    // User32 / Gdi32 imports
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int width, int height,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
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
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint PM_REMOVE = 0x0001;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    public string DisplayId => _displayId;
    public string ControlMethod => "Software dimming";

    public SoftwareDimProvider(string displayId, int minBrightness, DispatcherQueue dispatcher)
    {
        _displayId = displayId;
        _dispatcher = dispatcher;
        _minBrightness = Math.Clamp(minBrightness, 0, 100);

        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "SoftwareDim " + displayId
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void SetMinBrightness(int percent)
    {
        _minBrightness = Math.Clamp(percent, 0, 50);
    }

    public bool IsAvailable() => true;

    public Task<int> GetBrightnessAsync()
    {
        return Task.FromResult(_currentBrightness);
    }

    public Task<bool> SetBrightnessAsync(int percent)
    {
        if (percent < _minBrightness) percent = _minBrightness;
        if (percent > 100) percent = 100;

        _currentBrightness = percent;

        if (_disposed) return Task.FromResult(false);

        try
        {
            _requests.Add(percent);
            return Task.FromResult(true);
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult(false);
        }
    }

    private void ThreadMain()
    {
        try
        {
            while (!_disposed)
            {
                PumpMessages();

                if (_requests.TryTake(out int percent, 50))
                {
                    if (_disposed) break;
                    ApplyOverlay(percent);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SoftwareDim thread error: {ex.Message}");
        }
        finally
        {
            DestroyOverlay();
        }
    }

    private static void PumpMessages()
    {
        while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private bool EnsureClass()
    {
        lock (ClassLock)
        {
            if (_classRegistered) return true;

            _wndProc = DefWindowProcW;
            _blackBrush = CreateSolidBrush(0);

            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandleW(null),
                hbrBackground = _blackBrush,
                lpszClassName = ClassName
            };

            if (RegisterClassExW(ref wc) == 0)
            {
                System.Diagnostics.Debug.WriteLine($"SoftwareDim: RegisterClassEx failed ({Marshal.GetLastWin32Error()})");
                return false;
            }

            _classRegistered = true;
            return true;
        }
    }

    private void ApplyOverlay(int percent)
    {
        try
        {
            if (percent >= 100)
            {
                DestroyOverlay();
                return;
            }

            if (!DisplayEnumerator.TryGetDisplayBounds(_displayId, out int x, out int y, out int w, out int h))
            {
                x = 0; y = 0; w = 0; h = 0;
            }
            if (w <= 0 || h <= 0) return;

            if (_overlayHwnd == IntPtr.Zero)
            {
                if (!EnsureClass()) return;

                _overlayHwnd = CreateWindowExW(
                    WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                    ClassName,
                    "AppLock Software Dim",
                    WS_POPUP,
                    x, y, w, h,
                    IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

                if (_overlayHwnd == IntPtr.Zero)
                {
                    System.Diagnostics.Debug.WriteLine($"SoftwareDim: CreateWindowEx failed ({Marshal.GetLastWin32Error()})");
                    return;
                }
            }
            else
            {
                // Follow display moves or resolution changes.
                SetWindowPos(_overlayHwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            // 100% brightness = no dim, 0% brightness = fully black.
            byte alpha = (byte)Math.Round((1.0 - (percent / 100.0)) * 255.0);
            SetLayeredWindowAttributes(_overlayHwnd, 0, alpha, LWA_ALPHA);
            if (_overlayHwnd != IntPtr.Zero)
            {
                SetWindowPos(_overlayHwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SoftwareDim overlay error: {ex.Message}");
        }
    }

    private void DestroyOverlay()
    {
        if (_overlayHwnd != IntPtr.Zero)
        {
            try { DestroyWindow(_overlayHwnd); } catch { }
            _overlayHwnd = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _requests.CompleteAdding(); } catch { }

        try
        {
            if (_thread.IsAlive) _thread.Join(500);
        }
        catch { }

        DestroyOverlay();
    }
}
