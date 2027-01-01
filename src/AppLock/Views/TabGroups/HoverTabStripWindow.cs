using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Services.TabGroups;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Small rounded tab strip that peeks above an ungrouped window after the mouse
/// rests on its title bar. It shows one tab (icon, title, close) and a "+" button.
/// Clicking "+" lets the user pick another window and start a Tab Group.
/// </summary>
internal sealed class HoverTabStripWindow : IDisposable
{
    public const string WindowClassName = "AppLock_TabGroups_HoverPeek_v1";

    private const int StripHeight = 36;
    private const int StripPadLeft = 8;
    private const int AddButtonSize = 26;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint TME_LEAVE = 0x00000002;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const int TRANSPARENT = 1;
    private const int DI_NORMAL = 3;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint DS_SINGLELINE_VCENTER_LEFT = 0x00008024; // DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_END_ELLIPSIS
    private const uint DS_CENTER = 0x00000025; // DT_CENTER | DT_VCENTER | DT_SINGLELINE

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, HoverTabStripWindow> _instances = new();

    private readonly Action<IntPtr, IntPtr> _onAddClicked;
    private readonly Action<IntPtr> _onCloseClicked;

    private IntPtr _hwnd;
    private IntPtr _target;
    private IntPtr _icon;
    private bool _ownedIcon;
    private IntPtr _fontRegular;
    private IntPtr _fontSemibold;
    private string _title = string.Empty;
    private int _tabWidth = 140;
    private int _width;
    private int _height = StripHeight;
    private int _posX;
    private int _posY;
    private int _anchorOffsetX;
    private bool _trackingLeave;
    private bool _hoverTab;
    private bool _hoverClose;
    private bool _hoverAdd;
    private RECT _tabRect;
    private RECT _closeRect;
    private RECT _addRect;
    private bool _disposed;

    public IntPtr Handle => _hwnd;

    public HoverTabStripWindow(Action<IntPtr, IntPtr> onAddClicked, Action<IntPtr> onCloseClicked)
    {
        _onAddClicked = onAddClicked;
        _onCloseClicked = onCloseClicked;
        EnsureClassRegistered();

        _fontRegular = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontSemibold = CreateFontW(-13, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            WindowClassName,
            "",
            WS_POPUP,
            0, 0, 260, StripHeight,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
            _instances[_hwnd] = this;
    }

    public void ShowFor(IntPtr target, int cursorX)
    {
        if (_hwnd == IntPtr.Zero || target == IntPtr.Zero) return;
        if (_target != target)
            ReplaceIcon(ResolveTargetIcon(target));

        _target = target;
        if (GetWindowRect(target, out var targetRect))
            _anchorOffsetX = Math.Max(0, cursorX - targetRect.Left);
        _title = WindowReparentingService.GetWindowTitle(target);
        if (string.IsNullOrWhiteSpace(_title)) _title = "Window";
        if (_title.Length > 28) _title = _title[..25] + "...";

        _tabWidth = Math.Min(240, Math.Max(140, _title.Length * 7 + 52));
        _width = StripPadLeft + _tabWidth + 6 + AddButtonSize + StripPadLeft;
        _height = StripHeight;

        IntPtr region = CreateRoundRectRgn(0, 0, _width + 1, _height + 1, 12, 12);
        if (region != IntPtr.Zero) SetWindowRgn(_hwnd, region, false);

        ComputePosition(target, _width, _height, _anchorOffsetX, out _posX, out _posY);
        SetWindowPos(_hwnd, HWND_TOPMOST, _posX, _posY, _width, _height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
        UpdateWindow(_hwnd);
    }

    public void SyncPosition()
    {
        if (_hwnd == IntPtr.Zero || _target == IntPtr.Zero) return;
        if (!WindowReparentingService.IsWindowAlive(_target)) return;
        ComputePosition(_target, _width, _height, _anchorOffsetX, out int x, out int y);
        if (x == _posX && y == _posY) return;
        _posX = x;
        _posY = y;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, _width, _height, SWP_NOACTIVATE);
    }

    public bool TryGetScreenRect(out int left, out int top, out int right, out int bottom)
    {
        left = top = right = bottom = 0;
        if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out var r)) return false;
        left = r.Left;
        top = r.Top;
        right = r.Right;
        bottom = r.Bottom;
        return true;
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, 0 /* SW_HIDE */);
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
        ReplaceIcon(IntPtr.Zero, false);
        if (_fontRegular != IntPtr.Zero) { DeleteObject(_fontRegular); _fontRegular = IntPtr.Zero; }
        if (_fontSemibold != IntPtr.Zero) { DeleteObject(_fontSemibold); _fontSemibold = IntPtr.Zero; }
    }

    private (IntPtr Icon, bool Owned) ResolveTargetIcon(IntPtr target)
    {
        GetWindowThreadProcessId(target, out uint pid);
        IntPtr icon = AddWindowMenu.ResolveIcon(target, (int)pid, out bool owned);
        return (icon, owned);
    }

    private void ReplaceIcon((IntPtr Icon, bool Owned) value) => ReplaceIcon(value.Icon, value.Owned);

    private void ReplaceIcon(IntPtr icon, bool owned)
    {
        if (_ownedIcon && _icon != IntPtr.Zero)
            DestroyIcon(_icon);
        _icon = icon;
        _ownedIcon = owned;
    }

    private static void ComputePosition(IntPtr target, int width, int height, int anchorOffsetX, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!GetWindowRect(target, out var r)) return;

        int maxX = Math.Max(r.Left, r.Right - width);
        x = Math.Min(maxX, Math.Max(r.Left, r.Left + anchorOffsetX - width / 2));
        y = r.Top - height - 2;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            // No room above the title bar? Sit on the title bar instead.
            if (y < wa.Top) y = r.Top + 2;
            if (x + width > wa.Right) x = wa.Right - width;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            if (y + height > wa.Bottom) y = wa.Bottom - height;
        }
    }

    private void OnPaint()
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr hdc = BeginPaint(_hwnd, out var ps);
        try
        {
            var full = new RECT { Left = 0, Top = 0, Right = _width, Bottom = _height };
            DrawRoundedRect(hdc, full, 10, 0x001E1E1Eu, 0x003D3D3Du);

            SetBkMode(hdc, TRANSPARENT);
            IntPtr oldFont = _fontRegular != IntPtr.Zero ? SelectObject(hdc, _fontRegular) : IntPtr.Zero;
            try
            {
                var tabRect = new RECT
                {
                    Left = StripPadLeft,
                    Top = 4,
                    Right = StripPadLeft + _tabWidth,
                    Bottom = _height - 4
                };
                int closeSize = 22;
                var closeRect = new RECT
                {
                    Left = tabRect.Right - closeSize - 6,
                    Top = tabRect.Top + (tabRect.Bottom - tabRect.Top - closeSize) / 2,
                    Right = tabRect.Right - 6,
                    Bottom = tabRect.Top + (tabRect.Bottom - tabRect.Top + closeSize) / 2
                };
                var addRect = new RECT
                {
                    Left = tabRect.Right + 6,
                    Top = (_height - AddButtonSize) / 2,
                    Right = tabRect.Right + 6 + AddButtonSize,
                    Bottom = (_height + AddButtonSize) / 2
                };
                _tabRect = tabRect;
                _closeRect = closeRect;
                _addRect = addRect;

                uint tabFill = _hoverTab ? 0x00343438u : 0x002E2E31u;
                uint tabBorder = _hoverTab ? 0x004E4E54u : 0x00444449u;
                DrawRoundedRect(hdc, tabRect, 8, tabFill, tabBorder);

                if (_icon != IntPtr.Zero)
                {
                    int iconY = tabRect.Top + (tabRect.Bottom - tabRect.Top - 16) / 2;
                    DrawIconEx(hdc, tabRect.Left + 8, iconY, _icon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);
                }

                if (_fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
                SetTextColor(hdc, 0x00FFFFFFu);
                var textRect = new RECT
                {
                    Left = tabRect.Left + 28,
                    Top = tabRect.Top,
                    Right = closeRect.Left - 4,
                    Bottom = tabRect.Bottom
                };
                DrawTextW(hdc, _title, _title.Length, ref textRect, DS_SINGLELINE_VCENTER_LEFT);

                if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
                if (_hoverClose)
                    DrawRoundedRect(hdc, closeRect, 5, 0x003B3BE0u, 0x003B3BE0u);
                SetTextColor(hdc, _hoverClose ? 0x00FFFFFFu : 0x00CCCCCCu);
                DrawTextW(hdc, "×", 1, ref closeRect, DS_CENTER);

                if (_hoverAdd)
                    DrawRoundedRect(hdc, addRect, 6, 0x0038383Au, 0x00505054u);
                SetTextColor(hdc, _hoverAdd ? 0x00FFFFFFu : 0x00CCCCCCu);
                DrawTextW(hdc, "+", 1, ref addRect, DS_CENTER);
            }
            finally
            {
                if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
            }
        }
        finally
        {
            EndPaint(_hwnd, ref ps);
        }
    }

    private static bool PointInRect(int x, int y, RECT r) =>
        r.Right > r.Left && x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

    private void OnMouseMove(int x, int y)
    {
        if (!_trackingLeave && _hwnd != IntPtr.Zero)
        {
            var tme = new TRACKMOUSEEVENT
            {
                cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                dwFlags = TME_LEAVE,
                hwndTrack = _hwnd
            };
            TrackMouseEvent(ref tme);
            _trackingLeave = true;
        }

        bool hoverTab = PointInRect(x, y, _tabRect) && !PointInRect(x, y, _closeRect);
        bool hoverClose = PointInRect(x, y, _closeRect);
        bool hoverAdd = PointInRect(x, y, _addRect);
        if (hoverTab != _hoverTab || hoverClose != _hoverClose || hoverAdd != _hoverAdd)
        {
            _hoverTab = hoverTab;
            _hoverClose = hoverClose;
            _hoverAdd = hoverAdd;
            InvalidateRect(_hwnd, IntPtr.Zero, false);
        }
    }

    private void OnMouseLeave()
    {
        _trackingLeave = false;
        if (_hoverTab || _hoverClose || _hoverAdd)
        {
            _hoverTab = false;
            _hoverClose = false;
            _hoverAdd = false;
            InvalidateRect(_hwnd, IntPtr.Zero, false);
        }
    }

    private void OnLeftButtonDown(int x, int y)
    {
        if (PointInRect(x, y, _closeRect))
        {
            _onCloseClicked(_target);
            return;
        }
        if (PointInRect(x, y, _addRect))
        {
            _onAddClicked(_target, _hwnd);
            return;
        }
        if (PointInRect(x, y, _tabRect))
        {
            if (_target != IntPtr.Zero && WindowReparentingService.IsWindowAlive(_target))
                SetForegroundWindow(_target);
        }
    }

    private static void DrawRoundedRect(IntPtr hdc, RECT r, int radius, uint fillBgr, uint borderBgr)
    {
        IntPtr brush = CreateSolidBrush(fillBgr);
        IntPtr pen = CreatePen(0, 1, borderBgr);
        IntPtr oldBrush = SelectObject(hdc, brush);
        IntPtr oldPen = SelectObject(hdc, pen);
        RoundRect(hdc, r.Left, r.Top, r.Right, r.Bottom, radius, radius);
        SelectObject(hdc, oldBrush);
        SelectObject(hdc, oldPen);
        DeleteObject(brush);
        DeleteObject(pen);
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
            lpszClassName = WindowClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
            switch (msg)
            {
                case WM_ERASEBKGND:
                    return new IntPtr(1);
                case WM_MOUSEACTIVATE:
                    return new IntPtr(3); // MA_NOACTIVATE
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_MOUSEMOVE:
                    self.OnMouseMove(x, y);
                    return IntPtr.Zero;
                case WM_MOUSELEAVE:
                    self.OnMouseLeave();
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    self.OnLeftButtonDown(x, y);
                    return IntPtr.Zero;
                case WM_RBUTTONDOWN:
                case WM_CLOSE:
                    self._onCloseClicked(self._target);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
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
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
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
