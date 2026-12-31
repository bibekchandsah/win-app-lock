using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

internal readonly record struct TabActionItem(string Label, string Shortcut, bool Enabled);

/// <summary>
/// Dark, theme-matched tab actions popup (close tab variants and ungroup).
/// Used by the dropdown button next to "+" and by right-click on the tab strip.
/// </summary>
internal sealed class TabActionsMenu
{
    private const string MenuClassName = "AppLock_TabGroups_ActionsMenu_v1";
    private const int RowHeight = 34;
    private const int PaddingV = 8;
    private const int Width = 268;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const int SW_SHOW = 5;
    private const int TRANSPARENT = 1;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_UP = 0x26;
    private const int VK_DOWN = 0x28;
    private const uint DT_VCENTER = 0x00000004;
    private const uint DT_RIGHT = 0x00000002;
    private const uint DT_SINGLELINE = 0x00000020;
    private const uint DT_LEFT = 0x00000000;
    private const uint DT_NOPREFIX = 0x00000800;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static TabActionsMenu? _current;

    private IntPtr _owner;
    private IntPtr _hwnd;
    private IntPtr _font;
    private readonly List<TabActionItem> _items = new();
    private int _height;
    private int _hoverIndex = -1;
    private int _choiceIndex = -1;
    private bool _closed;

    public static int Show(IntPtr owner, int screenX, int screenY, IReadOnlyList<TabActionItem> items)
    {
        var menu = new TabActionsMenu { _owner = owner };
        foreach (var item in items) menu._items.Add(item);
        menu.ShowAt(screenX, screenY);
        return menu._choiceIndex;
    }

    private void ShowAt(int screenX, int screenY)
    {
        EnsureClassRegistered();
        _height = PaddingV * 2 + _items.Count * RowHeight;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (screenX + Width > wa.Right) screenX = wa.Right - Width;
            if (screenY + _height > wa.Bottom) screenY = wa.Bottom - _height;
            if (screenX < wa.Left) screenX = wa.Left;
            if (screenY < wa.Top) screenY = wa.Top;
        }

        _font = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW,
            MenuClassName,
            "",
            WS_POPUP,
            screenX, screenY, Width, _height,
            _owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
            return;
        }

        IntPtr region = CreateRoundRectRgn(0, 0, Width + 1, _height + 1, 14, 14);
        if (region != IntPtr.Zero) SetWindowRgn(_hwnd, region, true);

        _current = this;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Enabled) { _hoverIndex = i; break; }
        }

        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        SetFocus(_hwnd);
        SetCapture(_hwnd);

        MSG msg;
        while (!_closed && GetMessage(out msg, IntPtr.Zero, 0, 0))
        {
            if (msg.message == 0x0012)
            {
                PostQuitMessage((int)msg.wParam.ToInt64());
                break;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        ReleaseCapture();
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            DestroyWindow(h);
        }
        if (ReferenceEquals(_current, this)) _current = null;
    }

    private void Close() => _closed = true;

    private int IndexAt(int x, int y)
    {
        if (x < 4 || x > Width - 4) return -1;
        if (y < PaddingV || y > PaddingV + _items.Count * RowHeight) return -1;
        int idx = (y - PaddingV) / RowHeight;
        return idx >= 0 && idx < _items.Count ? idx : -1;
    }

    private void SetHover(int index)
    {
        if (index >= 0 && index < _items.Count && !_items[index].Enabled) index = -1;
        if (_hoverIndex == index) return;
        _hoverIndex = index;
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    private void OnLeftButtonDown(int x, int y)
    {
        int idx = IndexAt(x, y);
        if (idx >= 0 && _items[idx].Enabled)
        {
            _choiceIndex = idx;
            Close();
        }
        else if (idx < 0)
        {
            Close();
        }
    }

    private void OnKeyDown(int vk)
    {
        if (vk == VK_ESCAPE) { Close(); return; }
        if (_items.Count == 0) return;
        if (vk == VK_DOWN)
        {
            for (int i = _hoverIndex + 1; i < _items.Count; i++)
                if (_items[i].Enabled) { SetHover(i); break; }
        }
        else if (vk == VK_UP)
        {
            for (int i = _hoverIndex - 1; i >= 0; i--)
                if (_items[i].Enabled) { SetHover(i); break; }
        }
        else if (vk == VK_RETURN)
        {
            if (_hoverIndex >= 0 && _hoverIndex < _items.Count && _items[_hoverIndex].Enabled)
            {
                _choiceIndex = _hoverIndex;
                Close();
            }
        }
    }

    private void OnPaint()
    {
        IntPtr hdc = BeginPaint(_hwnd, out var ps);
        try
        {
            IntPtr bgBrush = CreateSolidBrush(0x001E1E1Eu);
            IntPtr borderPen = CreatePen(0, 1, 0x003D3D3Du);
            IntPtr prevBrush = SelectObject(hdc, bgBrush);
            IntPtr prevPen = SelectObject(hdc, borderPen);
            RoundRect(hdc, 0, 0, Width, _height, 14, 14);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
            IntPtr oldFont = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
            try
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    var item = _items[i];
                    bool hovered = i == _hoverIndex && item.Enabled;
                    int rowTop = PaddingV + i * RowHeight;
                    var rowRect = new RECT { Left = 4, Top = rowTop + 2, Right = Width - 4, Bottom = rowTop + RowHeight - 2 };

                    if (hovered)
                    {
                        IntPtr fill = CreateSolidBrush(0x002E2E2Eu);
                        IntPtr pen = CreatePen(0, 1, 0x00454545u);
                        IntPtr ob = SelectObject(hdc, fill);
                        IntPtr op = SelectObject(hdc, pen);
                        RoundRect(hdc, rowRect.Left, rowRect.Top, rowRect.Right, rowRect.Bottom, 6, 6);
                        SelectObject(hdc, ob);
                        SelectObject(hdc, op);
                        DeleteObject(fill);
                        DeleteObject(pen);
                    }

                    uint textColor = !item.Enabled ? 0x007A7A7Au : (hovered ? 0x00FFFFFFu : 0x00EAEAEAu);
                    SetTextColor(hdc, textColor);
                    var textRect = new RECT { Left = rowRect.Left + 12, Top = rowTop, Right = rowRect.Right - 90, Bottom = rowTop + RowHeight };
                    DrawTextW(hdc, item.Label, item.Label.Length, ref textRect, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);

                    if (!string.IsNullOrEmpty(item.Shortcut))
                    {
                        SetTextColor(hdc, 0x009A9A9Au);
                        var scRect = new RECT { Left = rowRect.Right - 96, Top = rowTop, Right = rowRect.Right - 12, Bottom = rowTop + RowHeight };
                        DrawTextW(hdc, item.Shortcut, item.Shortcut.Length, ref scRect, DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
                    }
                }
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
            lpszClassName = MenuClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var self = _current;
        if (self != null && self._hwnd == hWnd)
        {
            int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
            switch (msg)
            {
                case WM_ERASEBKGND: return new IntPtr(1);
                case WM_PAINT: self.OnPaint(); return IntPtr.Zero;
                case WM_MOUSEMOVE: self.SetHover(self.IndexAt(x, y)); return IntPtr.Zero;
                case WM_LBUTTONDOWN: self.OnLeftButtonDown(x, y); return IntPtr.Zero;
                case WM_RBUTTONDOWN: self.Close(); return IntPtr.Zero;
                case WM_KEYDOWN: self.OnKeyDown((int)wParam.ToInt64()); return IntPtr.Zero;
                case WM_ACTIVATE:
                    if ((wParam.ToInt64() & 0xFFFF) == 0) self.Close();
                    return IntPtr.Zero;
                case WM_CLOSE: self.Close(); return IntPtr.Zero;
                case WM_DESTROY:
                    self._hwnd = IntPtr.Zero;
                    self._closed = true;
                    if (ReferenceEquals(_current, self)) _current = null;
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
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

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
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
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
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
