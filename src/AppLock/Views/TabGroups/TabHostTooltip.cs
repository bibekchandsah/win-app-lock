using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Lightweight dark rounded tooltip popup for GroupHostWindow buttons (e.g. close × and +).
/// </summary>
internal sealed class TabHostTooltip : IDisposable
{
    private const string ClassName = "AppLock_TabGroups_HostTooltip_v1";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_DESTROY = 0x0002;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const uint DT_LEFT = 0x00000000;
    private const uint DT_VCENTER = 0x00000004;
    private const uint DT_SINGLELINE = 0x00000020;
    private const uint DT_NOPREFIX = 0x00000800;
    private const uint DT_CALCRECT = 0x00000400;
    private const int TRANSPARENT = 1;

    private static bool _registered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, TabHostTooltip> _instances = new();

    private IntPtr _hwnd;
    private IntPtr _font;
    private string _text = string.Empty;
    private int _width;
    private int _height;
    private bool _disposed;

    public void Show(int screenX, int screenY, string text)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) { Hide(); return; }
        EnsureRegistered();

        if (_font == IntPtr.Zero)
            _font = CreateFontW(-12, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
                ClassName,
                "",
                WS_POPUP,
                0, 0, 100, 26,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return;
            _instances[_hwnd] = this;
        }

        _text = text;
        IntPtr hdc = GetDC(_hwnd);
        var calc = new RECT { Left = 0, Top = 0, Right = 320, Bottom = 0 };
        if (hdc != IntPtr.Zero)
        {
            IntPtr oldF = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
            DrawTextW(hdc, _text, _text.Length, ref calc, DT_LEFT | DT_SINGLELINE | DT_NOPREFIX | DT_CALCRECT);
            if (oldF != IntPtr.Zero) SelectObject(hdc, oldF);
            ReleaseDC(_hwnd, hdc);
        }

        _width = Math.Clamp(calc.Right + 18, 60, 320);
        _height = 26;

        int x = screenX;
        int y = screenY;
        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + _width > wa.Right) x = wa.Right - _width;
            if (x < wa.Left) x = wa.Left;
            if (y + _height > wa.Bottom) y = wa.Bottom - _height;
            if (y < wa.Top) y = wa.Top;
        }

        IntPtr rgn = CreateRoundRectRgn(0, 0, _width + 1, _height + 1, 10, 10);
        if (rgn != IntPtr.Zero) SetWindowRgn(_hwnd, rgn, true);
        SetWindowPos(_hwnd, new IntPtr(-1), x, y, _width, _height, 0x0010 | 0x0040);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero)
            ShowWindow(_hwnd, 0);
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
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
    }

    private void OnPaint()
    {
        IntPtr hdc = BeginPaint(_hwnd, out var ps);
        try
        {
            IntPtr bg = CreateSolidBrush(0x00242426u);
            IntPtr pen = CreatePen(0, 1, 0x004A4A4Eu);
            IntPtr ob = SelectObject(hdc, bg);
            IntPtr op = SelectObject(hdc, pen);
            RoundRect(hdc, 0, 0, _width, _height, 10, 10);
            SelectObject(hdc, ob);
            SelectObject(hdc, op);
            DeleteObject(bg);
            DeleteObject(pen);

            SetBkMode(hdc, TRANSPARENT);
            SetTextColor(hdc, 0x00F2F2F2u);
            IntPtr oldF = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
            var tr = new RECT { Left = 9, Top = 0, Right = _width - 9, Bottom = _height };
            DrawTextW(hdc, _text, _text.Length, ref tr, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
            if (oldF != IntPtr.Zero) SelectObject(hdc, oldF);
        }
        finally
        {
            EndPaint(_hwnd, ref ps);
        }
    }

    private static void EnsureRegistered()
    {
        if (_registered) return;
        _wndProcRef = StaticWndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcRef,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = ClassName
        };
        RegisterClassExW(ref wc);
        _registered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            if (msg == WM_ERASEBKGND) return new IntPtr(1);
            if (msg == WM_PAINT) { self.OnPaint(); return IntPtr.Zero; }
            if (msg == WM_DESTROY) { _instances.Remove(hWnd); return IntPtr.Zero; }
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
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
