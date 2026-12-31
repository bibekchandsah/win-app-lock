using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

internal sealed class TabActionItem
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Shortcut { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
    public bool IsSeparator { get; init; }
    public IReadOnlyList<TabActionItem>? SubItems { get; init; }

    public static TabActionItem Separator() => new() { IsSeparator = true, Enabled = false };
}

/// <summary>
/// Dark, theme-matched popup menu supporting separators, hover submenus (›),
/// clickable parent rows that also open a submenu, and scrollable overflow cap.
/// </summary>
internal sealed class TabActionsMenu
{
    private const string MenuClassName = "AppLock_TabGroups_ActionsMenu_v2";
    private const int RowHeight = 32;
    private const int SeparatorHeight = 9;
    private const int PaddingV = 6;
    private const int MainWidth = 286;
    private const int SubWidth = 248;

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
    private const uint WS_EX_TOPMOST = 0x00000008;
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
    private const uint DT_END_ELLIPSIS = 0x00008000;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, TabActionsMenu> _instances = new();

    private IntPtr _owner;
    private IntPtr _hwnd;
    private IntPtr _subHwnd;
    private IntPtr _font;
    private readonly List<TabActionItem> _items = new();
    private readonly List<int> _itemTops = new();
    private readonly List<int> _itemHeights = new();
    private readonly List<int> _subTops = new();
    private readonly List<int> _subHeights = new();
    private IReadOnlyList<TabActionItem>? _activeSubItems;
    private int _width = MainWidth;
    private int _height;
    private int _subWidth = SubWidth;
    private int _subHeight;
    private int _subParentIndex = -1;
    private int _hoverIndex = -1;
    private int _subHoverIndex = -1;
    private int _winX;
    private int _winY;
    private int _subX;
    private int _subY;
    private string? _chosenId;
    private bool _closed;

    public static string? Show(IntPtr owner, int screenX, int screenY, IReadOnlyList<TabActionItem> items)
    {
        var menu = new TabActionsMenu { _owner = owner };
        foreach (var item in items) menu._items.Add(item);
        menu.ShowAt(screenX, screenY);
        return menu._chosenId;
    }

    private static int MeasureItems(IReadOnlyList<TabActionItem> items, List<int> tops, List<int> heights)
    {
        tops.Clear();
        heights.Clear();
        int y = PaddingV;
        foreach (var item in items)
        {
            int h = item.IsSeparator ? SeparatorHeight : RowHeight;
            tops.Add(y);
            heights.Add(h);
            y += h;
        }
        return y + PaddingV;
    }

    private void ShowAt(int screenX, int screenY)
    {
        EnsureClassRegistered();
        _height = MeasureItems(_items, _itemTops, _itemHeights);

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (screenX + _width > wa.Right) screenX = wa.Right - _width;
            if (screenY + _height > wa.Bottom) screenY = wa.Bottom - _height;
            if (screenX < wa.Left) screenX = wa.Left;
            if (screenY < wa.Top) screenY = wa.Top;
        }

        _winX = screenX;
        _winY = screenY;
        _font = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            MenuClassName,
            "",
            WS_POPUP,
            _winX, _winY, _width, _height,
            _owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
            return;
        }

        _instances[_hwnd] = this;
        ApplyRoundedRegion(_hwnd, _width, _height);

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
        CloseSubmenu();
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
    }

    private void OpenSubmenu(int parentIndex)
    {
        if (parentIndex < 0 || parentIndex >= _items.Count) { CloseSubmenu(); return; }
        var subItems = _items[parentIndex].SubItems;
        if (subItems == null || subItems.Count == 0) { CloseSubmenu(); return; }
        if (_subParentIndex == parentIndex && _subHwnd != IntPtr.Zero) return;

        CloseSubmenu();
        _activeSubItems = subItems;
        _subParentIndex = parentIndex;
        _subHeight = MeasureItems(subItems, _subTops, _subHeights);

        int x = _winX + _width - 2;
        int y = _winY + _itemTops[parentIndex] - PaddingV;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + _subWidth > wa.Right) x = _winX - _subWidth + 2;
            if (y + _subHeight > wa.Bottom) y = wa.Bottom - _subHeight;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
        }

        _subX = x;
        _subY = y;
        _subHoverIndex = -1;
        _subHwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            MenuClassName,
            "",
            WS_POPUP,
            _subX, _subY, _subWidth, _subHeight,
            _hwnd, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (_subHwnd != IntPtr.Zero)
        {
            _instances[_subHwnd] = this;
            ApplyRoundedRegion(_subHwnd, _subWidth, _subHeight);
            ShowWindow(_subHwnd, SW_SHOW);
        }
    }

    private void CloseSubmenu()
    {
        _activeSubItems = null;
        _subParentIndex = -1;
        _subHoverIndex = -1;
        if (_subHwnd != IntPtr.Zero)
        {
            IntPtr h = _subHwnd;
            _subHwnd = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
    }

    private static void ApplyRoundedRegion(IntPtr hWnd, int w, int h)
    {
        IntPtr region = CreateRoundRectRgn(0, 0, w + 1, h + 1, 14, 14);
        if (region != IntPtr.Zero) SetWindowRgn(hWnd, region, true);
    }

    private static int HitTestIndex(int localX, int localY, int width, IReadOnlyList<TabActionItem> items, List<int> tops, List<int> heights)
    {
        if (localX < 4 || localX > width - 4) return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].IsSeparator) continue;
            if (localY >= tops[i] && localY < tops[i] + heights[i])
                return i;
        }
        return -1;
    }

    private void HandleMouseMoveScreen()
    {
        GetCursorPos(out var pt);

        // Check submenu first if open
        if (_subHwnd != IntPtr.Zero && _activeSubItems != null &&
            pt.X >= _subX && pt.X < _subX + _subWidth && pt.Y >= _subY && pt.Y < _subY + _subHeight)
        {
            int si = HitTestIndex(pt.X - _subX, pt.Y - _subY, _subWidth, _activeSubItems, _subTops, _subHeights);
            if (si >= 0 && !_activeSubItems[si].Enabled) si = -1;
            if (si != _subHoverIndex)
            {
                _subHoverIndex = si;
                InvalidateRect(_subHwnd, IntPtr.Zero, false);
            }
            return;
        }

        // Check main menu
        if (pt.X >= _winX && pt.X < _winX + _width && pt.Y >= _winY && pt.Y < _winY + _height)
        {
            if (_subHoverIndex != -1 && _subHwnd != IntPtr.Zero)
            {
                _subHoverIndex = -1;
                InvalidateRect(_subHwnd, IntPtr.Zero, false);
            }

            int idx = HitTestIndex(pt.X - _winX, pt.Y - _winY, _width, _items, _itemTops, _itemHeights);
            if (idx >= 0 && !_items[idx].Enabled) idx = -1;

            if (idx != _hoverIndex)
            {
                _hoverIndex = idx;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                if (idx >= 0 && _items[idx].SubItems is { Count: > 0 })
                    OpenSubmenu(idx);
                else
                    CloseSubmenu();
            }
        }
    }

    private void HandleLeftButtonDownScreen()
    {
        GetCursorPos(out var pt);

        // Submenu click
        if (_subHwnd != IntPtr.Zero && _activeSubItems != null &&
            pt.X >= _subX && pt.X < _subX + _subWidth && pt.Y >= _subY && pt.Y < _subY + _subHeight)
        {
            int si = HitTestIndex(pt.X - _subX, pt.Y - _subY, _subWidth, _activeSubItems, _subTops, _subHeights);
            if (si >= 0 && _activeSubItems[si].Enabled)
            {
                _chosenId = _activeSubItems[si].Id;
                _closed = true;
            }
            return;
        }

        // Main menu click (parent rows with an Id are clickable even when they have a submenu!)
        if (pt.X >= _winX && pt.X < _winX + _width && pt.Y >= _winY && pt.Y < _winY + _height)
        {
            int idx = HitTestIndex(pt.X - _winX, pt.Y - _winY, _width, _items, _itemTops, _itemHeights);
            if (idx >= 0 && _items[idx].Enabled)
            {
                if (!string.IsNullOrEmpty(_items[idx].Id))
                {
                    _chosenId = _items[idx].Id;
                    _closed = true;
                }
                else if (_items[idx].SubItems is { Count: > 0 })
                {
                    OpenSubmenu(idx);
                }
            }
            return;
        }

        // Click outside both menus dismisses.
        _closed = true;
    }

    private void OnKeyDown(int vk)
    {
        if (vk == VK_ESCAPE) { _closed = true; return; }
        if (_items.Count == 0) return;

        if (vk == VK_DOWN)
        {
            for (int i = _hoverIndex + 1; i < _items.Count; i++)
                if (_items[i].Enabled && !_items[i].IsSeparator) { _hoverIndex = i; InvalidateRect(_hwnd, IntPtr.Zero, false); break; }
        }
        else if (vk == VK_UP)
        {
            for (int i = Math.Max(0, _hoverIndex) - 1; i >= 0; i--)
                if (_items[i].Enabled && !_items[i].IsSeparator) { _hoverIndex = i; InvalidateRect(_hwnd, IntPtr.Zero, false); break; }
        }
        else if (vk == VK_RETURN && _hoverIndex >= 0 && _hoverIndex < _items.Count && _items[_hoverIndex].Enabled)
        {
            if (!string.IsNullOrEmpty(_items[_hoverIndex].Id))
            {
                _chosenId = _items[_hoverIndex].Id;
                _closed = true;
            }
        }
    }

    private void PaintMenuWindow(IntPtr hWnd, int width, int height, IReadOnlyList<TabActionItem> items, List<int> tops, List<int> heights, int hoverIndex)
    {
        IntPtr hdc = BeginPaint(hWnd, out var ps);
        try
        {
            IntPtr bgBrush = CreateSolidBrush(0x001E1E1Eu);
            IntPtr borderPen = CreatePen(0, 1, 0x003D3D3Du);
            IntPtr prevBrush = SelectObject(hdc, bgBrush);
            IntPtr prevPen = SelectObject(hdc, borderPen);
            RoundRect(hdc, 0, 0, width, height, 14, 14);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
            IntPtr oldFont = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    int rowTop = tops[i];
                    int rowH = heights[i];

                    if (item.IsSeparator)
                    {
                        var sepRect = new RECT { Left = 12, Top = rowTop + rowH / 2, Right = width - 12, Bottom = rowTop + rowH / 2 + 1 };
                        IntPtr sepBrush = CreateSolidBrush(0x003A3A3Au);
                        FillRect(hdc, ref sepRect, sepBrush);
                        DeleteObject(sepBrush);
                        continue;
                    }

                    bool hovered = i == hoverIndex && item.Enabled;
                    var rowRect = new RECT { Left = 4, Top = rowTop + 1, Right = width - 4, Bottom = rowTop + rowH - 1 };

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

                    bool hasSub = item.SubItems is { Count: > 0 };
                    uint textColor = !item.Enabled ? 0x007A7A7Au : (hovered ? 0x00FFFFFFu : 0x00EAEAEAu);
                    SetTextColor(hdc, textColor);

                    int rightReserve = hasSub ? 28 : (!string.IsNullOrEmpty(item.Shortcut) ? 104 : 12);
                    var textRect = new RECT { Left = rowRect.Left + 12, Top = rowTop, Right = rowRect.Right - rightReserve, Bottom = rowTop + rowH };
                    DrawTextW(hdc, item.Label, item.Label.Length, ref textRect, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);

                    if (hasSub)
                    {
                        SetTextColor(hdc, !item.Enabled ? 0x00666666u : 0x00AAAAAAu);
                        var arrowRect = new RECT { Left = rowRect.Right - 22, Top = rowTop, Right = rowRect.Right - 8, Bottom = rowTop + rowH };
                        DrawTextW(hdc, "›", 1, ref arrowRect, DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
                    }
                    else if (!string.IsNullOrEmpty(item.Shortcut))
                    {
                        SetTextColor(hdc, 0x009A9A9Au);
                        var scRect = new RECT { Left = rowRect.Right - 104, Top = rowTop, Right = rowRect.Right - 12, Bottom = rowTop + rowH };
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
            EndPaint(hWnd, ref ps);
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
        if (_instances.TryGetValue(hWnd, out var self))
        {
            bool isSub = hWnd == self._subHwnd;
            switch (msg)
            {
                case WM_ERASEBKGND:
                    return new IntPtr(1);
                case WM_PAINT:
                    if (isSub && self._activeSubItems != null)
                        self.PaintMenuWindow(hWnd, self._subWidth, self._subHeight, self._activeSubItems, self._subTops, self._subHeights, self._subHoverIndex);
                    else
                        self.PaintMenuWindow(hWnd, self._width, self._height, self._items, self._itemTops, self._itemHeights, self._hoverIndex);
                    return IntPtr.Zero;
                case WM_MOUSEMOVE:
                    if (!isSub) self.HandleMouseMoveScreen();
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    if (!isSub) self.HandleLeftButtonDownScreen();
                    return IntPtr.Zero;
                case WM_RBUTTONDOWN:
                    self._closed = true;
                    return IntPtr.Zero;
                case WM_KEYDOWN:
                    if (!isSub) self.OnKeyDown(wParam.ToInt32());
                    return IntPtr.Zero;
                case WM_ACTIVATE:
                    if (!isSub && (wParam.ToInt64() & 0xFFFF) == 0 && lParam != self._subHwnd)
                        self._closed = true;
                    return IntPtr.Zero;
                case WM_CLOSE:
                    self._closed = true;
                    return IntPtr.Zero;
                case WM_DESTROY:
                    _instances.Remove(hWnd);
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
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern bool GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
