#include "Overlay.h"

#include <gdiplus.h>
#include <algorithm>

#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")

extern void ProviderLog(const char* stage, long value);

// Source picture from the camera. last.bmp is always 640x480 and so are the
// preview buffers the credential fills from it.
static const int kCameraWidth = 640;
static const int kCameraHeight = 480;

// Card size and margin at 96 dpi. The bottom margin keeps the card above the
// network / accessibility / power icons in the bottom-right corner.
static const float kCardWidthDip = 240.0f;
static const float kCardHeightDip = 180.0f;
static const float kMarginRightDip = 24.0f;
static const float kMarginBottomDip = 64.0f;
static const float kCornerRadiusDip = 14.0f;

static const wchar_t* kOverlayClass = L"AppLockFaceCameraFrame";
static const UINT_PTR kTimerId = 1;
static const UINT kTimerMs = 250;

// Adds a rounded rectangle to a path with four quarter arcs.
static void AddRoundRect(Gdiplus::GraphicsPath& path, const Gdiplus::RectF& r, float radius)
{
    float d = radius * 2.0f;
    if (d > r.Width) d = r.Width;
    if (d > r.Height) d = r.Height;
    if (d <= 0.5f)
    {
        path.AddRectangle(r);
        return;
    }

    path.AddArc(r.X, r.Y, d, d, 180.0f, 90.0f);
    path.AddArc(r.X + r.Width - d, r.Y, d, d, 270.0f, 90.0f);
    path.AddArc(r.X + r.Width - d, r.Y + r.Height - d, d, d, 0.0f, 90.0f);
    path.AddArc(r.X, r.Y + r.Height - d, d, d, 90.0f, 90.0f);
    path.CloseFigure();
}

CCameraOverlay::CCameraOverlay()
    : _ctx(nullptr), _shouldShow(nullptr), _copyFrame(nullptr), _thread(nullptr),
      _readyEvent(nullptr), _threadId(0), _stop(0), _parent(nullptr), _serial(0),
      _hwnd(nullptr), _windowShown(false), _x(0), _y(0), _w(0), _h(0), _scale(1.0f)
{
}

CCameraOverlay::~CCameraOverlay()
{
    Stop();
    if (_readyEvent) { CloseHandle(_readyEvent); _readyEvent = nullptr; }
}

void CCameraOverlay::Start(HWND parent, void* ctx, ShouldShowFn shouldShow, CopyFrameFn copyFrame)
{
    if (_thread) return;

    _parent = parent;
    _ctx = ctx;
    _shouldShow = shouldShow;
    _copyFrame = copyFrame;
    _serial = 0;
    _hwnd = nullptr;
    _windowShown = false;
    _threadId = 0;
    InterlockedExchange(&_stop, 0);
    _frame.assign((size_t)kCameraWidth * kCameraHeight * 4, 0);

    if (!_readyEvent) _readyEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    else ResetEvent(_readyEvent);

    _thread = CreateThread(nullptr, 0, ThreadProc, this, 0, nullptr);
    if (!_thread)
    {
        ProviderLog("camera-frame-thread-failed", (long)GetLastError());
        return;
    }
    if (_readyEvent) WaitForSingleObject(_readyEvent, 1500);
    ProviderLog("camera-frame-started", 1);
}

void CCameraOverlay::Stop()
{
    if (!_thread) return;
    InterlockedExchange(&_stop, 1);
    if (_threadId) PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
    // The timer also ends the loop when the posted quit is missed.
    WaitForSingleObject(_thread, 4000);
    CloseHandle(_thread);
    _thread = nullptr;
    _threadId = 0;
    _hwnd = nullptr;
    _windowShown = false;
}

DWORD WINAPI CCameraOverlay::ThreadProc(LPVOID param)
{
    auto* self = static_cast<CCameraOverlay*>(param);
    self->_threadId = GetCurrentThreadId();
    if (self->_readyEvent) SetEvent(self->_readyEvent);
    self->Run();
    return 0;
}

LRESULT CALLBACK CCameraOverlay::WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    auto* self = reinterpret_cast<CCameraOverlay*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_NCCREATE)
    {
        auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
        return TRUE;
    }
    if (msg == WM_NCHITTEST) return HTTRANSPARENT;   // never takes a mouse click
    if (msg == WM_TIMER && self)
    {
        self->Tick();
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void CCameraOverlay::Run()
{
    // Draw on the same desktop as the sign-in UI (the secure Winlogon desktop on
    // the lock screen). The thread is new, so it has no window yet.
    DWORD parentPid = 0;
    DWORD parentTid = _parent ? GetWindowThreadProcessId(_parent, &parentPid) : 0;
    if (HDESK desktop = parentTid ? GetThreadDesktop(parentTid) : nullptr)
        SetThreadDesktop(desktop);

    Gdiplus::GdiplusStartupInput input;
    ULONG_PTR gdiplus = 0;
    if (Gdiplus::GdiplusStartup(&gdiplus, &input, nullptr) != Gdiplus::Ok)
    {
        ProviderLog("camera-frame-gdiplus-failed", 0);
        return;
    }

    HMODULE mod = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&CCameraOverlay::WndProc), &mod);

    WNDCLASSEXW wc = {};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = &CCameraOverlay::WndProc;
    wc.hInstance = mod;
    wc.lpszClassName = kOverlayClass;
    ATOM atom = RegisterClassExW(&wc);
    if (!atom && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
    {
        ProviderLog("camera-frame-class-failed", (long)GetLastError());
        Gdiplus::GdiplusShutdown(gdiplus);
        return;
    }

    MONITORINFO mi = {};
    mi.cbSize = sizeof(mi);
    HMONITOR mon = MonitorFromWindow(_parent, MONITOR_DEFAULTTOPRIMARY);
    if (!GetMonitorInfoW(mon, &mi))
    {
        mi.rcMonitor.left = 0;
        mi.rcMonitor.top = 0;
        mi.rcMonitor.right = GetSystemMetrics(SM_CXSCREEN);
        mi.rcMonitor.bottom = GetSystemMetrics(SM_CYSCREEN);
    }

    UINT dpi = 0;
    if (_parent) dpi = GetDpiForWindow(_parent);
    if (!dpi)
    {
        HDC screen = GetDC(nullptr);
        if (screen)
        {
            dpi = (UINT)GetDeviceCaps(screen, LOGPIXELSX);
            ReleaseDC(nullptr, screen);
        }
    }
    if (!dpi) dpi = 96;

    _scale = dpi / 96.0f;
    _w = (int)(kCardWidthDip * _scale + 0.5f);
    _h = (int)(kCardHeightDip * _scale + 0.5f);
    const int marginRight = (int)(kMarginRightDip * _scale + 0.5f);
    const int marginBottom = (int)(kMarginBottomDip * _scale + 0.5f);
    _x = mi.rcMonitor.right - _w - marginRight;
    _y = mi.rcMonitor.bottom - _h - marginBottom;

    _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                            kOverlayClass, L"AppLock camera frame", WS_POPUP,
                            _x, _y, _w, _h, nullptr, nullptr, mod, this);
    if (!_hwnd)
    {
        ProviderLog("camera-frame-window-failed", (long)GetLastError());
        UnregisterClassW(kOverlayClass, mod);
        Gdiplus::GdiplusShutdown(gdiplus);
        return;
    }
    ProviderLog("camera-frame-window", (long)_w);

    SetTimer(_hwnd, kTimerId, kTimerMs, nullptr);
    Tick();

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0)
    {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    KillTimer(_hwnd, kTimerId);
    DestroyWindow(_hwnd);
    _hwnd = nullptr;
    UnregisterClassW(kOverlayClass, mod);
    Gdiplus::GdiplusShutdown(gdiplus);
}

void CCameraOverlay::Tick()
{
    if (_stop)
    {
        PostQuitMessage(0);
        return;
    }
    if (!_hwnd) return;

    bool want = _shouldShow && _shouldShow(_ctx);
    unsigned serial = _serial;
    if (want)
    {
        if (!_copyFrame || _frame.empty() ||
            !_copyFrame(_ctx, _frame.data(), kCameraWidth, kCameraHeight, &serial))
            want = false;
    }

    if (want && (serial != _serial || !_windowShown))
    {
        _serial = serial;
        Paint();
    }
    if (want != _windowShown) Show(want);
}

void CCameraOverlay::Show(bool show)
{
    if (!_hwnd) return;
    _windowShown = show;
    ShowWindow(_hwnd, show ? SW_SHOWNOACTIVATE : SW_HIDE);
    if (show)
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    ProviderLog("camera-frame-visible", show ? 1 : 0);
}

void CCameraOverlay::Paint()
{
    if (!_hwnd || _frame.empty()) return;

    HDC screen = GetDC(nullptr);
    if (!screen) return;
    HDC mem = CreateCompatibleDC(screen);

    BITMAPINFO bi = {};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = _w;
    bi.bmiHeader.biHeight = -_h;   // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP dib = CreateDIBSection(screen, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (mem && dib && bits)
    {
        HGDIOBJ old = SelectObject(mem, dib);
        {
            // 32 bpp premultiplied alpha, as UpdateLayeredWindow expects.
            Gdiplus::Bitmap canvas(_w, _h, _w * 4, PixelFormat32bppPARGB, static_cast<BYTE*>(bits));
            Gdiplus::Graphics g(&canvas);
            g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
            g.SetPixelOffsetMode(Gdiplus::PixelOffsetModeHalf);
            g.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBicubic);
            g.SetCompositingQuality(Gdiplus::CompositingQualityHighQuality);
            g.Clear(Gdiplus::Color(0, 0, 0, 0));

            const float w = (float)_w;
            const float h = (float)_h;
            const float radius = kCornerRadiusDip * _scale;

            Gdiplus::GraphicsPath panel;
            AddRoundRect(panel, Gdiplus::RectF(0.0f, 0.0f, w, h), radius);

            // Dark backing, so the card is never see-through.
            Gdiplus::SolidBrush back(Gdiplus::Color(255, 18, 18, 20));
            g.FillPath(&back, &panel);

            // Camera picture, clipped to the rounded shape.
            g.SetClip(&panel);
            Gdiplus::Bitmap frame(kCameraWidth, kCameraHeight, kCameraWidth * 4,
                                  PixelFormat32bppRGB, _frame.data());
            g.DrawImage(&frame, Gdiplus::RectF(0.0f, 0.0f, w, h),
                        0.0f, 0.0f, (float)kCameraWidth, (float)kCameraHeight, Gdiplus::UnitPixel);
            g.ResetClip();

            // Thin light border, like the Fluent cards on the sign-in screen.
            const float penWidth = 1.6f * _scale;
            Gdiplus::Pen border(Gdiplus::Color(210, 255, 255, 255), penWidth);
            border.SetLineJoin(Gdiplus::LineJoinRound);
            Gdiplus::GraphicsPath edge;
            AddRoundRect(edge, Gdiplus::RectF(penWidth / 2.0f, penWidth / 2.0f, w - penWidth, h - penWidth),
                         radius - penWidth / 2.0f);
            g.DrawPath(&border, &edge);
        }

        POINT src = {0, 0};
        POINT dst = {_x, _y};
        SIZE size = {_w, _h};
        BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
        UpdateLayeredWindow(_hwnd, screen, &dst, &size, mem, &src, 0, &blend, ULW_ALPHA);

        SelectObject(mem, old);
    }

    if (dib) DeleteObject(dib);
    if (mem) DeleteDC(mem);
    ReleaseDC(nullptr, screen);
}
