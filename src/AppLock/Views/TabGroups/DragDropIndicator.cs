using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Services.TabGroups;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Visual hint shown while a dragged window hovers over a valid drop target.
/// "Insert into group here": translucent green overlay plus a green label tab.
/// "Integrated": small dark tab strip preview at the top of the target window.
/// </summary>
internal sealed class DragDropIndicator : IDisposable
{
    private const string IndicatorClassName = "AppLock_TabGroups_DragIndicator_v1";
    private const int LabelHeight = 30;
    private const int PreviewHeight = 34;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint LWA_ALPHA = 0x00000002;
    private const int SW_HIDE = 0;
    private const int TRANSPARENT = 1;
    private const int DI_NORMAL = 3;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint DS_LEFT = 0x00008024;
    private const uint DS_CENTER = 0x00000025;
    private const uint SPI_GETWORKAREA = 0x0030;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private enum Kind { Tint, Label, Preview }

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, (DragDropIndicator Owner, Kind Kind)> _instances = new();

    private IntPtr _tintHwnd;
    private IntPtr _labelHwnd;
    private IntPtr _previewHwnd;
    private IntPtr _fontSemibold;
    private IntPtr _fontRegular;
    private IntPtr _sourceHwnd;
    private IntPtr _sourceIcon;
    private bool _ownedIcon;
    private string _sourceTitle = string.Empty;
    private int _previewWidth = 240;
    private bool _disposed;

    public DragDropIndicator()
    {
        EnsureClassRegistered();
        _fontSemibold = CreateFontW(-13, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontRegular = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        _tintHwnd = CreateIndicatorWindow(
            Kind.Tint,
            WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE,
            WS_POPUP);
        if (_tintHwnd != IntPtr.Zero)
            SetLayeredWindowAttributes(_tintHwnd, 0, 96, LWA_ALPHA);

        _labelHwnd = CreateIndicatorWindow(
            Kind.Label,
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            WS_POPUP);

        _previewHwnd = CreateIndicatorWindow(
            Kind.Preview,
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            WS_POPUP);
    }

    private IntPtr CreateIndicatorWindow(Kind kind, uint exStyle, uint style)
    {
        IntPtr hwnd = CreateWindowExW(
            exStyle,
            IndicatorClassName,
            "",
            style,
            0, 0, 100, 30,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (hwnd != IntPtr.Zero)
            _instances[hwnd] = (this, kind);
        return hwnd;
    }

    public void ShowInsertOverlay(int x, int y, int width, int height)
    {
        if (_disposed) return;
        if (_tintHwnd == IntPtr.Zero || _labelHwnd == IntPtr.Zero) return;
        if (_previewHwnd != IntPtr.Zero) ShowWindow(_previewHwnd, SW_HIDE);

        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        SetWindowPos(_tintHwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);

        const string label = "Insert into group here";
        int labelWidth = Math.Max(190, label.Length * 7 + 30);
        int labelX = x + Math.Max(0, (w - labelWidth) / 2);
        int labelY = y - LabelHeight;
        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (labelX + labelWidth > wa.Right) labelX = wa.Right - labelWidth;
            if (labelX < wa.Left) labelX = wa.Left;
            if (labelY < wa.Top) labelY = wa.Top;
        }

        if (_labelHwnd != IntPtr.Zero)
        {
            IntPtr region = CreateRoundRectRgn(0, 0, labelWidth + 1, LabelHeight + 1, 10, 10);
            if (region != IntPtr.Zero) SetWindowRgn(_labelHwnd, region, false);
            SetWindowPos(_labelHwnd, HWND_TOPMOST, labelX, labelY, labelWidth, LabelHeight,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
            InvalidateRect(_labelHwnd, IntPtr.Zero, false);
        }
        InvalidateRect(_tintHwnd, IntPtr.Zero, false);
    }

    public void ShowIntegratedPreview(
        int x, int y, int width, int height,
        IntPtr sourceHwnd, string title, bool targetIsHost)
    {
        if (_disposed) return;
        if (_previewHwnd == IntPtr.Zero) return;
        if (_tintHwnd != IntPtr.Zero) ShowWindow(_tintHwnd, SW_HIDE);
        if (_labelHwnd != IntPtr.Zero) ShowWindow(_labelHwnd, SW_HIDE);

        if (sourceHwnd != _sourceHwnd)
        {
            _sourceHwnd = sourceHwnd;
            GetWindowThreadProcessId(sourceHwnd, out uint pid);
            IntPtr icon = AddWindowMenu.ResolveIcon(sourceHwnd, (int)pid, out bool owned);
            if (_ownedIcon && _sourceIcon != IntPtr.Zero) DestroyIcon(_sourceIcon);
            _sourceIcon = icon;
            _ownedIcon = owned;
        }

        _sourceTitle = string.IsNullOrWhiteSpace(title) ? "Window" : title;
        if (_sourceTitle.Length > 26) _sourceTitle = _sourceTitle[..23] + "...";

        int tabWidth = Math.Min(220, Math.Max(140, _sourceTitle.Length * 7 + 48));
        _previewWidth = Math.Min(Math.Max(150, width - 16), tabWidth + 80);
        if (_previewWidth < 170) _previewWidth = 170;

        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        int px = x + 8;
        int py = targetIsHost ? y + 36 : y + 8;
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (px + _previewWidth > wa.Right) px = wa.Right - _previewWidth;
            if (px < wa.Left) px = wa.Left;
            if (py + PreviewHeight > wa.Bottom) py = wa.Bottom - PreviewHeight - 4;
            if (py < wa.Top) py = wa.Top;
        }

        IntPtr previewRegion = CreateRoundRectRgn(0, 0, _previewWidth + 1, PreviewHeight + 1, 10, 10);
        if (previewRegion != IntPtr.Zero) SetWindowRgn(_previewHwnd, previewRegion, false);
        SetWindowPos(_previewHwnd, HWND_TOPMOST, px, py, _previewWidth, PreviewHeight,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(_previewHwnd, IntPtr.Zero, false);
    }

    public void Hide()
    {
        if (_tintHwnd != IntPtr.Zero) ShowWindow(_tintHwnd, SW_HIDE);
        if (_labelHwnd != IntPtr.Zero) ShowWindow(_labelHwnd, SW_HIDE);
        if (_previewHwnd != IntPtr.Zero) ShowWindow(_previewHwnd, SW_HIDE);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownedIcon && _sourceIcon != IntPtr.Zero) DestroyIcon(_sourceIcon);
        _sourceIcon = IntPtr.Zero;
        if (_fontSemibold != IntPtr.Zero) { DeleteObject(_fontSemibold); _fontSemibold = IntPtr.Zero; }
        if (_fontRegular != IntPtr.Zero) { DeleteObject(_fontRegular); _fontRegular = IntPtr.Zero; }
        DestroyWindowSafe(ref _tintHwnd);
        DestroyWindowSafe(ref _labelHwnd);
        DestroyWindowSafe(ref _previewHwnd);
    }

    private static void DestroyWindowSafe(ref IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            IntPtr h = hwnd;
            hwnd = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
    }

    private static uint ResolveAccentBgr()
    {
        try
        {
            var colors = AppLock.Services.ServiceContainer.Settings.TabGroups.AccentColors;
            if (colors.Count > 0)
            {
                string clean = (colors[0].Hex ?? string.Empty).Trim().TrimStart('#');
                if (clean.Length == 6)
                {
                    byte r = Convert.ToByte(clean[..2], 16);
                    byte g = Convert.ToByte(clean.Substring(2, 2), 16);
                    byte b = Convert.ToByte(clean.Substring(4, 2), 16);
                    return (uint)((b << 16) | (g << 8) | r);
                }
            }
        }
        catch { }
        return 0x00D47800u; // Windows Blue #0078D4
    }

    private void PaintTint(IntPtr hdc, int width, int height)
    {
        var full = new RECT { Left = 0, Top = 0, Right = width, Bottom = height };
        IntPtr brush = CreateSolidBrush(ResolveAccentBgr());
        FillRect(hdc, ref full, brush);
        DeleteObject(brush);
    }

    private void PaintLabel(IntPtr hdc, int width, int height)
    {
        var full = new RECT { Left = 0, Top = 0, Right = width, Bottom = height };
        IntPtr brush = CreateSolidBrush(ResolveAccentBgr());
        FillRect(hdc, ref full, brush);
        DeleteObject(brush);

        SetBkMode(hdc, TRANSPARENT);
        IntPtr oldFont = _fontSemibold != IntPtr.Zero ? SelectObject(hdc, _fontSemibold) : IntPtr.Zero;
        SetTextColor(hdc, 0x00FFFFFFu);
        string label = "Insert into group here";
        DrawTextW(hdc, label, label.Length, ref full, DS_CENTER);
        if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
    }

    private void PaintPreview(IntPtr hdc, int width, int height)
    {
        DrawRoundedRect(hdc, new RECT { Left = 0, Top = 0, Right = width, Bottom = height }, 10, 0x001E1E1Eu, 0x003D3D3Du);
        SetBkMode(hdc, TRANSPARENT);

        int tabLeft = 6;
        int tabRight = width - 62;
        if (tabRight < tabLeft + 70) tabRight = tabLeft + 70;
        var tabRect = new RECT { Left = tabLeft, Top = 4, Right = tabRight, Bottom = height - 4 };
        DrawRoundedRect(hdc, tabRect, 8, 0x002E2E31u, 0x00444449u);

        IntPtr oldFont = _fontRegular != IntPtr.Zero ? SelectObject(hdc, _fontRegular) : IntPtr.Zero;
        try
        {
            if (_sourceIcon != IntPtr.Zero)
                DrawIconEx(hdc, tabRect.Left + 8, tabRect.Top + (tabRect.Bottom - tabRect.Top - 16) / 2,
                    _sourceIcon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);

            if (_fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
            SetTextColor(hdc, 0x00FFFFFFu);
            var textRect = new RECT
            {
                Left = tabRect.Left + 28,
                Top = tabRect.Top,
                Right = tabRect.Right - 24,
                Bottom = tabRect.Bottom
            };
            DrawTextW(hdc, _sourceTitle, _sourceTitle.Length, ref textRect, DS_LEFT);

            if (_fontRegular != IntPtr.Zero) SelectObject(hdc, _fontRegular);
            SetTextColor(hdc, 0x00CCCCCCu);
            var closeRect = new RECT { Left = tabRect.Right - 22, Top = tabRect.Top, Right = tabRect.Right - 4, Bottom = tabRect.Bottom };
            DrawTextW(hdc, "×", 1, ref closeRect, DS_CENTER);

            int plusLeft = tabRight + 8;
            var plusRect = new RECT { Left = plusLeft, Top = 0, Right = plusLeft + 26, Bottom = height };
            DrawTextW(hdc, "+", 1, ref plusRect, DS_CENTER);

            // Divider + drop-down arrow, like the integrated tab bar.
            int lineX = plusLeft + 28;
            IntPtr linePen = CreatePen(0, 1, 0x004A4A4Eu);
            IntPtr oldPen = SelectObject(hdc, linePen);
            MoveToEx(hdc, lineX, 8, IntPtr.Zero);
            LineTo(hdc, lineX, height - 8);
            SelectObject(hdc, oldPen);
            DeleteObject(linePen);

            var arrowRect = new RECT { Left = lineX + 4, Top = 0, Right = Math.Min(width - 4, lineX + 24), Bottom = height };
            DrawTextW(hdc, "v", 1, ref arrowRect, DS_CENTER);

            // Accent underline shows that the dropped window joins this group.
            var accent = new RECT { Left = tabRect.Left + 10, Top = tabRect.Bottom - 2, Right = tabRect.Right - 10, Bottom = tabRect.Bottom };
            IntPtr accentBrush = CreateSolidBrush(ResolveAccentBgr());
            FillRect(hdc, ref accent, accentBrush);
            DeleteObject(accentBrush);
        }
        finally
        {
            if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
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
            lpszClassName = IndicatorClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // An exception that leaves a native window callback terminates the whole app.
        try
        {
            if (_instances.TryGetValue(hWnd, out var entry))
            {
                var self = entry.Owner;
                switch (msg)
                {
                    case WM_ERASEBKGND:
                        return new IntPtr(1);
                    case WM_MOUSEACTIVATE:
                        return new IntPtr(3);
                    case WM_NCHITTEST:
                        return new IntPtr(-1); // HTTRANSPARENT
                    case WM_PAINT:
                        IntPtr hdc = BeginPaint(hWnd, out var ps);
                        try
                        {
                            GetClientRect(hWnd, out var rc);
                            int w = Math.Max(1, rc.Right - rc.Left);
                            int h = Math.Max(1, rc.Bottom - rc.Top);
                            if (entry.Kind == Kind.Tint) self.PaintTint(hdc, w, h);
                            else if (entry.Kind == Kind.Label) self.PaintLabel(hdc, w, h);
                            else self.PaintPreview(hdc, w, h);
                        }
                        finally
                        {
                            EndPaint(hWnd, ref ps);
                        }
                        return IntPtr.Zero;
                    case WM_DESTROY:
                        _instances.Remove(hWnd);
                        if (entry.Kind == Kind.Tint) self._tintHwnd = IntPtr.Zero;
                        else if (entry.Kind == Kind.Label) self._labelHwnd = IntPtr.Zero;
                        else self._previewHwnd = IntPtr.Zero;
                        return IntPtr.Zero;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DragDropIndicator] WndProc error: {ex.Message}");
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
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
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
    [DllImport("gdi32.dll")] private static extern bool MoveToEx(IntPtr hdc, int x, int y, IntPtr lppt);
    [DllImport("gdi32.dll")] private static extern bool LineTo(IntPtr hdc, int x, int y);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
