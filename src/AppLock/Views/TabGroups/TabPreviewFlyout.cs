using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Browser-style hover preview for an inactive tab: a rounded card with a small
/// thumbnail of the tab's window, its icon, full title and process name.
/// Falls back to a compact card when no thumbnail can be captured.
/// </summary>
internal sealed class TabPreviewFlyout : IDisposable
{
    private const string FlyoutClassName = "AppLock_TabGroups_PreviewFlyout_v1";
    private const int Width = 320;
    private const int CompactHeight = 54;
    private const int FullHeight = 204;
    private const int ThumbLeft = 12;
    private const int ThumbTop = 12;
    private const int ThumbWidth = Width - ThumbLeft * 2;
    private const int ThumbHeight = 136;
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
    private const uint PRINTWINDOW_FULL = 2;
    private const int SRCCOPY = 0x00CC0020;
    private const int HALFTONE = 4;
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
    private IntPtr _previewDc;
    private IntPtr _previewBmp;
    private int _previewWidth;
    private int _previewHeight;
    private IntPtr _dwmThumb;
    private bool _dwmRegistered;
    private int _height = CompactHeight;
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
            0, 0, Width, CompactHeight,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd != IntPtr.Zero)
        {
            ApplyRegion();
            _instances[_hwnd] = this;
        }
    }

    public void ShowFor(int screenX, int screenY, IntPtr windowHandle, string title, string processName, IntPtr icon)
    {
        if (_hwnd == IntPtr.Zero) return;
        _title = string.IsNullOrWhiteSpace(title) ? "(Untitled)" : title;
        if (_title.Length > 44) _title = _title[..41] + "...";
        _processName = string.IsNullOrWhiteSpace(processName) ? string.Empty : processName;
        _icon = icon;

        CapturePreview(windowHandle);
        _height = _previewBmp != IntPtr.Zero ? FullHeight : CompactHeight;
        ApplyRegion();

        int x = screenX;
        int y = screenY;
        var wa = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref wa, 0);
        if (wa.Right > wa.Left && wa.Bottom > wa.Top)
        {
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (x < wa.Left) x = wa.Left;
            if (y + _height > wa.Bottom) y = wa.Bottom - _height;
            if (y < wa.Top) y = wa.Top;
        }

        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, Width, _height, SWP_NOACTIVATE | SWP_SHOWWINDOW);

        // When the window cannot be captured (common for hidden tabs), ask DWM for a live
        // thumbnail instead. It works for many apps that PrintWindow cannot capture.
        if (_previewBmp == IntPtr.Zero && windowHandle != IntPtr.Zero && IsWindow(windowHandle))
        {
            if (DwmRegisterThumbnail(_hwnd, windowHandle, out IntPtr thumb) == 0 && thumb != IntPtr.Zero)
            {
                _dwmRegistered = true;
                _dwmThumb = thumb;
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x00000001 | 0x00000004 | 0x00000008 | 0x00000010,
                    rcDestination = new RECT { Left = ThumbLeft, Top = ThumbTop, Right = ThumbLeft + ThumbWidth, Bottom = ThumbTop + ThumbHeight },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                if (DwmUpdateThumbnailProperties(thumb, ref props) == 0)
                {
                    _height = FullHeight;
                    ApplyRegion();
                    SetWindowPos(_hwnd, HWND_TOPMOST, x, y, Width, _height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
                else
                {
                    DwmUnregisterThumbnail(thumb);
                    _dwmRegistered = false;
                    _dwmThumb = IntPtr.Zero;
                }
            }
        }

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
        ReleasePreview();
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

    private void ApplyRegion()
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr region = CreateRoundRectRgn(0, 0, Width + 1, _height + 1, 16, 16);
        if (region != IntPtr.Zero) SetWindowRgn(_hwnd, region, false);
    }

    private void CapturePreview(IntPtr windowHandle)
    {
        ReleasePreview();
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle) || !GetClientRect(windowHandle, out var rc))
            return;

        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < 32 || h < 32) return;

        // Cap the capture size to keep memory small; the card scales it down.
        const int maxW = 640;
        const int maxH = 400;
        if (w > maxW) { h = Math.Max(1, h * maxW / w); w = maxW; }
        if (h > maxH) { w = Math.Max(1, w * maxH / h); h = maxH; }

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        _previewDc = CreateCompatibleDC(screenDc);
        _previewBmp = CreateCompatibleBitmap(screenDc, w, h);
        ReleaseDC(IntPtr.Zero, screenDc);
        if (_previewDc == IntPtr.Zero || _previewBmp == IntPtr.Zero)
        {
            ReleasePreview();
            return;
        }

        IntPtr old = SelectObject(_previewDc, _previewBmp);
        bool ok = PrintWindow(windowHandle, _previewDc, PRINTWINDOW_FULL);
        if (!ok)
            ok = PrintWindow(windowHandle, _previewDc, 0);
        if (!ok)
        {
            ReleasePreview();
            return;
        }

        // A hidden or non-painting window can return an empty black bitmap. Skip it.
        uint p1 = GetPixel(_previewDc, w / 4, h / 4);
        uint p2 = GetPixel(_previewDc, w / 2, h / 2);
        uint p3 = GetPixel(_previewDc, w * 3 / 4, h * 3 / 4);
        bool hasPixels = (p1 != 0 && p1 != 0xFFFFFFFF) ||
                         (p2 != 0 && p2 != 0xFFFFFFFF) ||
                         (p3 != 0 && p3 != 0xFFFFFFFF);
        if (!hasPixels)
        {
            ReleasePreview();
            return;
        }

        _previewWidth = w;
        _previewHeight = h;
        // Keep our bitmap selected in the memory DC until ReleasePreview.
        _ = old;
    }

    private void ReleasePreview()
    {
        if (_dwmRegistered && _dwmThumb != IntPtr.Zero)
        {
            try { DwmUnregisterThumbnail(_dwmThumb); } catch { }
        }
        _dwmRegistered = false;
        _dwmThumb = IntPtr.Zero;
        if (_previewDc != IntPtr.Zero)
        {
            DeleteDC(_previewDc);
            _previewDc = IntPtr.Zero;
        }
        if (_previewBmp != IntPtr.Zero)
        {
            DeleteObject(_previewBmp);
            _previewBmp = IntPtr.Zero;
        }
        _previewWidth = 0;
        _previewHeight = 0;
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
            RoundRect(hdc, 0, 0, Width, _height, 14, 14);
            SelectObject(hdc, prevBrush);
            SelectObject(hdc, prevPen);
            DeleteObject(bgBrush);
            DeleteObject(borderPen);

            SetBkMode(hdc, TRANSPARENT);
            int textTop;

            if ((_previewBmp != IntPtr.Zero && _previewDc != IntPtr.Zero) || _dwmRegistered)
            {
                var thumb = new RECT { Left = ThumbLeft, Top = ThumbTop, Right = ThumbLeft + ThumbWidth, Bottom = ThumbTop + ThumbHeight };
                IntPtr thumbBrush = CreateSolidBrush(0x0018181Au);
                FillRect(hdc, ref thumb, thumbBrush);
                DeleteObject(thumbBrush);

                if (_previewBmp != IntPtr.Zero && _previewDc != IntPtr.Zero)
                {
                    int saved = SetStretchBltMode(hdc, HALFTONE);
                    StretchBlt(hdc, thumb.Left, thumb.Top, ThumbWidth, ThumbHeight,
                        _previewDc, 0, 0, _previewWidth, _previewHeight, SRCCOPY);
                    SetStretchBltMode(hdc, saved);
                }

                var thumbBorder = CreatePen(0, 1, 0x003A3A3Eu);
                IntPtr oldPen = SelectObject(hdc, thumbBorder);
                IntPtr oldBrush = SelectObject(hdc, GetStockObject(5 /* HOLLOW_BRUSH */));
                RoundRect(hdc, thumb.Left, thumb.Top, thumb.Right, thumb.Bottom, 10, 10);
                SelectObject(hdc, oldBrush);
                SelectObject(hdc, oldPen);
                DeleteObject(thumbBorder);

                textTop = ThumbTop + ThumbHeight + 8;
            }
            else
            {
                textTop = 8;
            }

            if (_icon != IntPtr.Zero)
                DrawIconEx(hdc, 12, textTop + 2, _icon, 16, 16, 0, IntPtr.Zero, DI_NORMAL);

            if (_fontSemibold != IntPtr.Zero) SelectObject(hdc, _fontSemibold);
            SetTextColor(hdc, 0x00FFFFFFu);
            var titleRect = new RECT { Left = 36, Top = textTop, Right = Width - 12, Bottom = textTop + 21 };
            DrawTextW(hdc, _title, _title.Length, ref titleRect, DS_LEFT);

            if (_fontSmall != IntPtr.Zero) SelectObject(hdc, _fontSmall);
            SetTextColor(hdc, 0x00A8A8A8u);
            var procRect = new RECT { Left = 36, Top = textTop + 19, Right = Width - 12, Bottom = textTop + 35 };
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
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);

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
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision,
        uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int i);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int x, int y);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
