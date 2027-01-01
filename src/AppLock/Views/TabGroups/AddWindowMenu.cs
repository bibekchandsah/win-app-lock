using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models.TabGroups;
using AppLock.Services.TabGroups;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Dark, theme-matched popup list for the "+" add-tab button.
/// Replaces the native Win32 popup menu (which stayed white in dark theme and could not show icons).
/// </summary>
internal sealed class AddWindowMenu
{
    private const string MenuClassName = "AppLock_TabGroups_AddMenu_v1";
    private const int RowHeight = 32;
    private const int PaddingV = 8;
    private const int MinWidth = 240;
    private const int MaxWidth = 560;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const int SW_SHOW = 5;
    private const int TRANSPARENT = 1;
    private const uint WM_GETICON = 0x007F;
    private const uint ICON_SMALL = 0;
    private const uint ICON_BIG = 1;
    private const uint ICON_SMALL2 = 2;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint DI_NORMAL = 0x0003;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_UP = 0x26;
    private const int VK_DOWN = 0x28;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static AddWindowMenu? _current;

    private IntPtr _owner;
    private IntPtr _hwnd;
    private IntPtr _font;
    private readonly List<CandidateWindowInfo> _items = new();
    private readonly List<IntPtr> _icons = new();
    private readonly List<bool> _ownedIcons = new();
    private int _width;
    private int _height;
    private int _hoverIndex = -1;
    private int _choiceIndex = -1;
    private bool _closed;

    public static CandidateWindowInfo? Show(
        IntPtr owner,
        int screenX,
        int screenY,
        IReadOnlyList<CandidateWindowInfo> items)
    {
        var menu = new AddWindowMenu();
        menu._owner = owner;
        foreach (var item in items) menu._items.Add(item);
        menu.ShowAt(screenX, screenY);
        return menu._choiceIndex >= 0 && menu._choiceIndex < menu._items.Count
            ? menu._items[menu._choiceIndex]
            : null;
    }

    private void ShowAt(int screenX, int screenY)
    {
        EnsureClassRegistered();

        int longest = 0;
        foreach (var item in _items)
            longest = Math.Max(longest, item.DisplayText.Length);

        _width = Math.Clamp(longest * 7 + 34 + 24, MinWidth, MaxWidth);
        int rows = Math.Max(1, _items.Count);
        _height = PaddingV * 2 + rows * RowHeight;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (screenX + _width > wa.Right) screenX = wa.Right - _width;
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
            screenX, screenY, _width, _height,
            _owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            DestroyFont();
            return;
        }

        // Rounded window region so the popup matches the rounded tab cards.
        IntPtr region = CreateRoundRectRgn(0, 0, _width + 1, _height + 1, 14, 14);
        if (region != IntPtr.Zero) SetWindowRgn(_hwnd, region, true);

        _current = this;
        for (int i = 0; i < _items.Count; i++)
        {
            IntPtr icon = ResolveIcon(_items[i].Handle, _items[i].ProcessId, out bool owned);
            _icons.Add(icon);
            _ownedIcons.Add(owned);
        }
        if (_items.Count > 0) _hoverIndex = 0;

        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        SetFocus(_hwnd);
        SetCapture(_hwnd);

        MSG msg;
        while (!_closed && GetMessage(out msg, IntPtr.Zero, 0, 0))
        {
            if (msg.message == 0x0012) // WM_QUIT
            {
                PostQuitMessage((int)msg.wParam.ToInt64());
                break;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        ReleaseCapture();
        DestroyIcons();
        DestroyFont();

        if (_hwnd != IntPtr.Zero)
        {
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            DestroyWindow(h);
        }
        if (ReferenceEquals(_current, this)) _current = null;
    }

    private void Close()
    {
        _closed = true;
    }

    private int IndexAt(int x, int y)
    {
        if (_items.Count == 0) return -1;
        if (x < 4 || x > _width - 4) return -1;
        if (y < PaddingV || y > PaddingV + _items.Count * RowHeight) return -1;
        int idx = (y - PaddingV) / RowHeight;
        return idx >= 0 && idx < _items.Count ? idx : -1;
    }

    private void SetHover(int index)
    {
        if (_hoverIndex == index) return;
        _hoverIndex = index;
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    private void OnMouseMove(int x, int y)
    {
        SetHover(IndexAt(x, y));
    }

    private void OnLeftButtonDown(int x, int y)
    {
        int idx = IndexAt(x, y);
        if (idx >= 0)
        {
            _choiceIndex = idx;
            Close();
        }
        else
        {
            Close();
        }
    }

    private void OnKeyDown(int vk)
    {
        if (vk == VK_ESCAPE)
        {
            Close();
            return;
        }
        if (_items.Count == 0) return;
        if (vk == VK_DOWN)
        {
            SetHover(Math.Min(_items.Count - 1, _hoverIndex + 1));
        }
        else if (vk == VK_UP)
        {
            SetHover(Math.Max(0, _hoverIndex - 1));
        }
        else if (vk == VK_RETURN)
        {
            if (_hoverIndex >= 0 && _hoverIndex < _items.Count)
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
            // Rounded dark background (#1E1E1E) with 1px border (#3D3D3D).
            IntPtr bgBrush = CreateSolidBrush(0x001E1E1Eu);
            IntPtr borderPen = CreatePen(0, 1, 0x003D3D3Du);
            IntPtr prevBrush = SelectObject(hdc, bgBrush);
            IntPtr prevPen = SelectObject(hdc, borderPen);
            RoundRect(hdc, 0, 0, _width, _height, 14, 14);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
            IntPtr oldFont = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
            try
            {
                if (_items.Count == 0)
                {
                    SetTextColor(hdc, 0x00888888u);
                    var textRect = new RECT { Left = 14, Top = PaddingV, Right = _width - 14, Bottom = PaddingV + RowHeight };
                    DrawTextW(hdc, "No eligible ungrouped windows", 29, ref textRect, 0x00008824);
                    return;
                }

                for (int i = 0; i < _items.Count; i++)
                {
                    bool hovered = i == _hoverIndex;
                    int rowTop = PaddingV + i * RowHeight;
                    var rowRect = new RECT { Left = 4, Top = rowTop + 2, Right = _width - 4, Bottom = rowTop + RowHeight - 2 };

                    if (hovered)
                    {
                        DrawRoundedRect(hdc, rowRect, 6, 0x002E2E2Eu, 0x00454545u);
                    }

                    IntPtr icon = i < _icons.Count ? _icons[i] : IntPtr.Zero;
                    int textLeft = rowRect.Left + 8;
                    if (icon != IntPtr.Zero)
                    {
                        int iconY = rowTop + (RowHeight - 16) / 2;
                        DrawIconEx(hdc, rowRect.Left + 8, iconY, icon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);
                        textLeft = rowRect.Left + 30;
                    }

                    string label = _items[i].DisplayText;
                    SetTextColor(hdc, hovered ? 0x00FFFFFFu : 0x00EAEAEAu);
                    var textRect = new RECT { Left = textLeft, Top = rowTop, Right = rowRect.Right - 6, Bottom = rowTop + RowHeight };
                    DrawTextW(hdc, label, label.Length, ref textRect, 0x00008824);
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

    internal static IntPtr ResolveIcon(IntPtr hwnd, int pid, out bool owned)
    {
        owned = false;
        IntPtr icon = IntPtr.Zero;

        if (hwnd != IntPtr.Zero && IsWindow(hwnd))
        {
            SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(ICON_SMALL2), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(ICON_SMALL), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(ICON_BIG), IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out icon);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(hwnd, GCLP_HICONSM);
            if (icon == IntPtr.Zero)
                icon = GetClassLongPtrW(hwnd, GCLP_HICON);
        }

        if (icon == IntPtr.Zero && hwnd != IntPtr.Zero && IsWindow(hwnd) &&
            WindowReparentingService.IsUwpFrameClass(WindowReparentingService.GetWindowClassName(hwnd)))
        {
            icon = WindowReparentingService.ResolveUwpIcon(hwnd, small: true, out owned);
            if (icon != IntPtr.Zero) return icon;
        }

        if (icon == IntPtr.Zero && pid > 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById(pid);
                string? exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    IntPtr[] small = new IntPtr[1];
                    IntPtr[] large = new IntPtr[1];
                    uint extracted = ExtractIconExW(exePath, 0, large, small, 1);
                    if (extracted > 0)
                    {
                        if (small[0] != IntPtr.Zero)
                        {
                            icon = small[0];
                            owned = true;
                            if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                        }
                        else if (large[0] != IntPtr.Zero)
                        {
                            icon = large[0];
                            owned = true;
                        }
                    }
                }
            }
            catch { }
        }

        return icon;
    }

    private void DestroyIcons()
    {
        for (int i = 0; i < _icons.Count; i++)
        {
            if (i < _ownedIcons.Count && _ownedIcons[i] && _icons[i] != IntPtr.Zero)
                DestroyIcon(_icons[i]);
        }
        _icons.Clear();
        _ownedIcons.Clear();
    }

    private void DestroyFont()
    {
        if (_font != IntPtr.Zero)
        {
            DeleteObject(_font);
            _font = IntPtr.Zero;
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
                case WM_ERASEBKGND:
                    return new IntPtr(1);
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_MOUSEMOVE:
                    self.OnMouseMove(x, y);
                    return IntPtr.Zero;
                case WM_MOUSELEAVE:
                    self.SetHover(-1);
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    self.OnLeftButtonDown(x, y);
                    return IntPtr.Zero;
                case WM_RBUTTONDOWN:
                    self.Close();
                    return IntPtr.Zero;
                case WM_KEYDOWN:
                    self.OnKeyDown((int)wParam.ToInt64());
                    return IntPtr.Zero;
                case WM_ACTIVATE:
                    if ((wParam.ToInt64() & 0xFFFF) == 0) self.Close();
                    return IntPtr.Zero;
                case WM_CLOSE:
                    self.Close();
                    return IntPtr.Zero;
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
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);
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
