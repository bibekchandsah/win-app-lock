using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Small click-through hover flyout that shows an inactive tab's icon,
/// full window title, and process name.
/// </summary>
internal sealed class TabPreviewFlyout : IDisposable
{
    private const string FlyoutClassName = "AppLock_TabGroups_PreviewFlyout_v1";
    private const int Width = 300;
    private const int Height = 58;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_NCHITTEST = 0x0084;
    private const int TRANSPARENT = 1;
    private const int DI_NORMAL = 3;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint DS_LEFT = 0x00008024;
    private const uint SPI_GETWORKAREA = 0x0030;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, TabPreviewFlyout> _instances = new();

    private IntPtr _hwnd;
    private IntPtr _fontSemibold;
    private IntPtr _fontSmall;
    private IntPtr _icon;
    private string _title = string.Empty;
    private string _processName = string.Empty;
    private bool _disposed;

    public TabPreviewFlyout()
    {
        EnsureClassRegistered();
        _fontSemibold = CreateFontW(-13, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontSmall = CreateFontW(-11, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
            FlyoutClassName,
            "",
            WS_POPUP,
            0, 0, Width, Height,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr region = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 12, 12);
            if (region != IntPtr.Zero) SetWindowRgn(_hwnd, region, false);
            _instances[_hwnd] = this;
        }
    }

    public void ShowFor(int screenX, int screenY, string title, string processName, IntPtr icon)
    {
        if (_hwnd == IntPtr.Zero) return;
        _title = string.IsNullOrWhiteSpace(title) ? "(Untitled)" : title;
        if (_title.Length > 44) _title = _title[..41] + "...";
        _processName = string.IsNullOrWhiteSpace(processName) ? string.Empty : processName;
        _icon = icon;

        int x = screenX;
        int y = screenY;
        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (x < wa.Left) x = wa.Left;
            if (y + Height > wa.Bottom) y = wa.Bottom - Height;
            if (y < wa.Top) y = wa.Top;
        }

        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, Width, Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        if (_fontSemibold != IntPtr.Zero) { DeleteObject(_fontSemibold); _fontSemibold = IntPtr.Zero; }
        if (_fontSmall != IntPtr.Zero) { DeleteObject(_fontSmall); _fontSmall = IntPtr.Zero; }
    }

    private void OnPaint()
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr hdc = BeginPaint(_hwnd, out var ps);
        try
        {
            IntPtr bgBrush = CreateSolidBrush(0x00202022u);
            IntPtr borderPen = CreatePen(0, 1, 0x00424246u);
            IntPtr prevBrush = SelectObject(hdc, bgBrush);
            IntPtr prevPen = SelectObject(hdc, borderPen);
            RoundRect(hdc, 0, 0, Width, Height, 12, 12);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
            if (_icon != IntPtr.Zero)
                DrawIconEx(hdc, 12, 12, _icon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);

            if (_fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
            SetTextColor(hdc, 0x00FFFFFFu);
            var titleRect = new RECT { Left = 36, Top = 9, Right = Width - 12, Bottom = 31 };
            DrawTextW(hdc, _title, _title.Length, ref titleRect, DS_LEFT);

            if (_fontSmall != IntPtr.Zero) SelectObject(hdc, _fontSmall);
            SetTextColor(hdc, 0x00A8A8A8u);
            var procRect = new RECT { Left = 36, Top = 30, Right = Width - 12, Bottom = 48 };
            DrawTextW(hdc, _processName, _processName.Length, ref procRect, DS_LEFT);
        }
        finally
        {
            EndPaint(_hwnd, ref ps);
        }
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;
        _wndProcRef = StaticWndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcRef,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = FlyoutClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            switch (msg)
            {
                case WM_ERASEBKGND: return new IntPtr(1);
                case WM_MOUSEACTIVATE: return new IntPtr(3);
                case WM_NCHITTEST: return new IntPtr(-1); // HTTRANSPARENT
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_DESTROY:
                    _instances.Remove(hWnd);
                    self._hwnd = IntPtr.Zero;
                    return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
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
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision,
        uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
