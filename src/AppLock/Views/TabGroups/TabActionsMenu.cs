using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

internal sealed class TabActionItem
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Shortcut { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = string.Empty;
    public IntPtr IconHandle { get; init; }
    public string? Tooltip { get; init; }
    public bool Enabled { get; init; } = true;
    public bool IsSeparator { get; init; }
    public IReadOnlyList<TabActionItem>? SubItems { get; init; }

    public static TabActionItem Separator() => new() { IsSeparator = true, Enabled = false };
}

/// <summary>
/// Dark, theme-matched popup menu supporting icons (HICON or Segoe Fluent Icons glyph),
/// separators, hover submenus (›), clickable parent rows, and hover tooltips.
/// </summary>
internal sealed class TabActionsMenu
{
    private const string MenuClassName = "AppLock_TabGroups_ActionsMenu_v3";
    private const string TipClassName = "AppLock_TabGroups_MenuTooltip_v1";
    private const int RowHeight = 32;
    private const int SeparatorHeight = 9;
    private const int PaddingV = 6;
    private const int MainWidth = 312;
    private const int SubWidth = 252;
    private const int IconSize = 16;
    private const int TextLeftOffset = 34;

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
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const int SW_SHOW = 5;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;
    private const int TRANSPARENT = 1;
    private const uint DI_NORMAL = 0x0003;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_UP = 0x26;
    private const int VK_DOWN = 0x28;
    private const uint DT_VCENTER = 0x00000004;
    private const uint DT_CENTER = 0x00000001;
    private const uint DT_RIGHT = 0x00000002;
    private const uint DT_SINGLELINE = 0x00000020;
    private const uint DT_LEFT = 0x00000000;
    private const uint DT_NOPREFIX = 0x00000800;
    private const uint DT_END_ELLIPSIS = 0x00008000;
    private const uint DT_WORDBREAK = 0x00000010;
    private const uint DT_CALCRECT = 0x00000400;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, TabActionsMenu> _instances = new();

    private IntPtr _owner;
    private IntPtr _hwnd;
    private IntPtr _subHwnd;
    private IntPtr _tipHwnd;
    private IntPtr _font;
    private IntPtr _iconFont;
    private IntPtr _tipFont;
    private readonly List<TabActionItem> _items = new();
    private readonly List<int> _itemTops = new();
    private readonly List<int> _itemHeights = new();
    private readonly List<int> _subTops = new();
    private readonly List<int> _subHeights = new();
    private IReadOnlyList<TabActionItem>? _activeSubItems;
    private string _tipText = string.Empty;
    private int _tipWidth;
    private int _tipHeight;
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
        _iconFont = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe Fluent Icons");
        _tipFont = CreateFontW(-12, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            MenuClassName,
            "",
            WS_POPUP,
            _winX, _winY, _width, _height,
            _owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            CleanupFonts();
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
        HideTooltip();
        DestroyTooltip();
        CloseSubmenu();
        CleanupFonts();
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
    }

    private void CleanupFonts()
    {
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
        if (_iconFont != IntPtr.Zero) { DeleteObject(_iconFont); _iconFont = IntPtr.Zero; }
        if (_tipFont != IntPtr.Zero) { DeleteObject(_tipFont); _tipFont = IntPtr.Zero; }
    }

    private void UpdateTooltipFor(string? text, int anchorX, int anchorY, int anchorW, int anchorH)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            HideTooltip();
            return;
        }

        if (_tipHwnd == IntPtr.Zero)
        {
            _tipHwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
                TipClassName,
                "",
                WS_POPUP,
                0, 0, 200, 32,
                _hwnd, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_tipHwnd == IntPtr.Zero) return;
            _instances[_tipHwnd] = this;
        }

        _tipText = text;
        IntPtr hdc = GetDC(_tipHwnd);
        int calcW = 360;
        var calcRect = new RECT { Left = 0, Top = 0, Right = calcW - 20, Bottom = 0 };
        if (hdc != IntPtr.Zero)
        {
            IntPtr oldF = _tipFont != IntPtr.Zero ? SelectObject(hdc, _tipFont) : IntPtr.Zero;
            DrawTextW(hdc, _tipText, _tipText.Length, ref calcRect, DT_LEFT | DT_WORDBREAK | DT_NOPREFIX | DT_CALCRECT);
            if (oldF != IntPtr.Zero) SelectObject(hdc, oldF);
            ReleaseDC(_tipHwnd, hdc);
        }

        _tipWidth = Math.Clamp(calcRect.Right + 22, 120, 420);
        _tipHeight = Math.Clamp(calcRect.Bottom + 14, 28, 180);

        int x = anchorX + anchorW + 8;
        int y = anchorY + (anchorH - _tipHeight) / 2;
        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + _tipWidth > wa.Right) x = anchorX - _tipWidth - 8;
            if (x < wa.Left) x = wa.Left;
            if (y + _tipHeight > wa.Bottom) y = wa.Bottom - _tipHeight;
            if (y < wa.Top) y = wa.Top;
        }

        ApplyRoundedRegion(_tipHwnd, _tipWidth, _tipHeight);
        SetWindowPos(_tipHwnd, new IntPtr(-1), x, y, _tipWidth, _tipHeight, 0x0010 | 0x0040); // SWP_NOACTIVATE | SWP_SHOWWINDOW
        InvalidateRect(_tipHwnd, IntPtr.Zero, false);
    }

    private void HideTooltip()
    {
        if (_tipHwnd != IntPtr.Zero)
            ShowWindow(_tipHwnd, SW_HIDE);
        _tipText = string.Empty;
    }

    private void DestroyTooltip()
    {
        if (_tipHwnd != IntPtr.Zero)
        {
            IntPtr h = _tipHwnd;
            _tipHwnd = IntPtr.Zero;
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

        int x = _winX + _width - 4;
        int y = _winY + _itemTops[parentIndex] - PaddingV;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + _subWidth > wa.Right) x = _winX - _subWidth + 4;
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
        IntPtr region = CreateRoundRectRgn(0, 0, w + 1, h + 1, 12, 12);
        if (region != IntPtr.Zero) SetWindowRgn(hWnd, region, true);
    }

    private static int HitTestIndex(int localX, int localY, int width, IReadOnlyList<TabActionItem> items, List<int> tops, List<int> heights)
    {
        if (localX < 0 || localX > width) return -1;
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
                if (si >= 0)
                    UpdateTooltipFor(_activeSubItems[si].Tooltip, _subX, _subY + _subTops[si], _subWidth, _subHeights[si]);
                else
                    HideTooltip();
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

            // Keep the open submenu while the cursor moves near the boundary
            // between the parent row and the submenu. This prevents the menu
            // from closing on a small diagonal move toward the arrow.
            if (_subHwnd != IntPtr.Zero && _subParentIndex >= 0 && _subParentIndex < _items.Count &&
                idx != _subParentIndex &&
                pt.Y >= _subY && pt.Y < _subY + _subHeight)
            {
                bool subOnRight = _subX >= _winX + _width - 16;
                bool nearEdge = subOnRight
                    ? pt.X >= _winX + _width - 48
                    : pt.X <= _winX + 48;
                if (nearEdge) return;
            }

            if (idx != _hoverIndex)
            {
                _hoverIndex = idx;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                if (idx >= 0 && _items[idx].SubItems is { Count: > 0 })
                {
                    HideTooltip();
                    OpenSubmenu(idx);
                }
                else
                {
                    CloseSubmenu();
                    if (idx >= 0)
                        UpdateTooltipFor(_items[idx].Tooltip, _winX, _winY + _itemTops[idx], _width, _itemHeights[idx]);
                    else
                        HideTooltip();
                }
            }
        }
        else
        {
            HideTooltip();
        }
    }

    private void HandleLeftButtonDownScreen()
    {
        GetCursorPos(out var pt);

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

    private void PaintTooltip(IntPtr hWnd)
    {
        IntPtr hdc = BeginPaint(hWnd, out var ps);
        try
        {
            IntPtr bg = CreateSolidBrush(0x00242426u);
            IntPtr pen = CreatePen(0, 1, 0x004A4A4Eu);
            IntPtr ob = SelectObject(hdc, bg);
            IntPtr op = SelectObject(hdc, pen);
            RoundRect(hdc, 0, 0, _tipWidth, _tipHeight, 12, 12);
            SelectObject(hdc, ob);
            SelectObject(hdc, op);
            DeleteObject(bg);
            DeleteObject(pen);

            SetBkMode(hdc, TRANSPARENT);
            SetTextColor(hdc, 0x00F2F2F2u);
            IntPtr oldFont = _tipFont != IntPtr.Zero ? SelectObject(hdc, _tipFont) : IntPtr.Zero;
            var tr = new RECT { Left = 11, Top = 7, Right = _tipWidth - 11, Bottom = _tipHeight - 7 };
            DrawTextW(hdc, _tipText, _tipText.Length, ref tr, DT_LEFT | DT_WORDBREAK | DT_NOPREFIX);
            if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
        }
        finally
        {
            EndPaint(hWnd, ref ps);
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
            RoundRect(hdc, 0, 0, width, height, 12, 12);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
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

                uint textColor = !item.Enabled ? 0x007A7A7Au : (hovered ? 0x00FFFFFFu : 0x00EAEAEAu);

                // Draw app HICON or Segoe Fluent Icons glyph
                if (item.IconHandle != IntPtr.Zero)
                {
                    int iconY = rowTop + (rowH - IconSize) / 2;
                    DrawIconEx(hdc, rowRect.Left + 9, iconY, item.IconHandle, IconSize, IconSize, 0, IntPtr.Zero, DI_NORMAL);
                }
                else if (!string.IsNullOrEmpty(item.IconGlyph))
                {
                    IntPtr oldIf = _iconFont != IntPtr.Zero ? SelectObject(hdc, _iconFont) : IntPtr.Zero;
                    SetTextColor(hdc, !item.Enabled ? 0x00666666u : (hovered ? 0x00FFFFFFu : 0x00CCCCCCu));
                    var iconRect = new RECT { Left = rowRect.Left + 8, Top = rowTop, Right = rowRect.Left + 28, Bottom = rowTop + rowH };
                    DrawTextW(hdc, item.IconGlyph, item.IconGlyph.Length, ref iconRect, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
                    if (oldIf != IntPtr.Zero) SelectObject(hdc, oldIf);
                }

                IntPtr oldFont = _font != IntPtr.Zero ? SelectObject(hdc, _font) : IntPtr.Zero;
                bool hasSub = item.SubItems is { Count: > 0 };
                SetTextColor(hdc, textColor);

                int rightReserve = hasSub ? 28 : (!string.IsNullOrEmpty(item.Shortcut) ? 104 : 12);
                var textRect = new RECT { Left = rowRect.Left + TextLeftOffset, Top = rowTop, Right = rowRect.Right - rightReserve, Bottom = rowTop + rowH };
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
        IntPtr hInst = GetModuleHandleW(null);
        IntPtr cursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512));

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcRef,
            hInstance = hInst,
            hCursor = cursor,
            lpszClassName = MenuClassName
        };
        RegisterClassExW(ref wc);

        var tipWc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcRef,
            hInstance = hInst,
            hCursor = cursor,
            lpszClassName = TipClassName
        };
        RegisterClassExW(ref tipWc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            if (hWnd == self._tipHwnd)
            {
                if (msg == WM_ERASEBKGND) return new IntPtr(1);
                if (msg == WM_PAINT) { self.PaintTooltip(hWnd); return IntPtr.Zero; }
                if (msg == WM_DESTROY) { _instances.Remove(hWnd); return IntPtr.Zero; }
                return DefWindowProcW(hWnd, msg, wParam, lParam);
            }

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
                    // Use screen coordinates, so hover works even when the mouse
                    // capture moves from the main menu to the submenu.
                    self.HandleMouseMoveScreen();
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    self.HandleLeftButtonDownScreen();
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
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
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
