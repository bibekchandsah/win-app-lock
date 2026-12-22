#include "Overlay.h"

#include <gdiplus.h>
#include <UIAutomation.h>
#include <algorithm>

#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "uiautomationcore.lib")

extern void ProviderLog(const char* stage, long value);

// Source picture from the camera. last.bmp is always 640x480 and so are the
// preview buffers the credential fills from it.
static const int kCameraWidth = 640;
static const int kCameraHeight = 480;

// Round frame size and margin at 96 dpi. The bottom margin keeps the frame above
// the network / accessibility / power icons in the bottom-right corner.
static const float kFrameSizeDip = 200.0f;
static const float kMarginRightDip = 24.0f;
static const float kMarginBottomDip = 64.0f;

static const wchar_t* kOverlayClass = L"AppLockFaceCameraFrame";
static const wchar_t* kToggleClass = L"AppLockRingToggle";
static const UINT_PTR kTimerId = 1;
static const UINT kTimerMs = 250;

CCameraOverlay::CCameraOverlay()
    : _ctx(nullptr), _shouldShow(nullptr), _shouldShowRing(nullptr), _shouldShowToggle(nullptr),
      _getRingOn(nullptr), _setRingOn(nullptr), _getAccentColor(nullptr), _copyFrame(nullptr), _thread(nullptr),
      _readyEvent(nullptr), _threadId(0), _stop(0), _parent(nullptr), _serial(0),
      _hwnd(nullptr), _windowShown(false), _x(0), _y(0), _w(0), _h(0), _scale(1.0f),
      _ringHwnd(nullptr), _ringShown(false), _rx(0), _ry(0), _rw(0), _rh(0),
      _toggleHwnd(nullptr), _toggleShown(false), _toggleOn(false), _togglePositioned(false), _tx(0), _ty(0), _tw(0), _th(0),
      _togglePosAt(0)
{
}

CCameraOverlay::~CCameraOverlay()
{
    Stop();
    if (_readyEvent) { CloseHandle(_readyEvent); _readyEvent = nullptr; }
}

void CCameraOverlay::Start(HWND parent, void* ctx, ShouldShowFn shouldShow, ShouldShowRingFn shouldShowRing,
                          CopyFrameFn copyFrame, ShouldShowToggleFn shouldShowToggle,
                          GetRingOnFn getRingOn, SetRingOnFn setRingOn, GetAccentColorFn getAccentColor)
{
    if (_thread) return;

    _parent = parent;
    _ctx = ctx;
    _shouldShow = shouldShow;
    _shouldShowRing = shouldShowRing;
    _shouldShowToggle = shouldShowToggle;
    _getRingOn = getRingOn;
    _setRingOn = setRingOn;
    _getAccentColor = getAccentColor;
    _copyFrame = copyFrame;
    _serial = 0;
    _hwnd = nullptr;
    _windowShown = false;
    _ringHwnd = nullptr;
    _ringShown = false;
    _toggleHwnd = nullptr;
    _toggleShown = false;
    _toggleOn = false;
    _togglePositioned = false;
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
    _ringHwnd = nullptr;
    _ringShown = false;
    _toggleHwnd = nullptr;
    _toggleShown = false;
    _togglePositioned = false;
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

LRESULT CALLBACK CCameraOverlay::ToggleWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    auto* self = reinterpret_cast<CCameraOverlay*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_NCCREATE)
    {
        auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
        return TRUE;
    }
    if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (msg == WM_SETCURSOR)
    {
        SetCursor(LoadCursorW(nullptr, IDC_HAND));
        return TRUE;
    }
    if (msg == WM_NCHITTEST) return HTCLIENT;
    if (msg == WM_LBUTTONDOWN && self && self->_setRingOn && self->_getRingOn)
    {
        bool next = !self->_getRingOn(self->_ctx);
        self->_setRingOn(self->_ctx, next);
        self->_toggleOn = next;
        self->PaintToggle();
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

    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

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
    _w = (int)(kFrameSizeDip * _scale + 0.5f);
    _h = _w;   // a circle: the window is square
    const int marginRight = (int)(kMarginRightDip * _scale + 0.5f);
    const int marginBottom = (int)(kMarginBottomDip * _scale + 0.5f);
    _x = mi.rcMonitor.right - _w - marginRight;
    _y = mi.rcMonitor.bottom - _h - marginBottom;

    // The ring light covers the whole monitor and is created first, so the
    // camera frame stays above it.
    _rx = mi.rcMonitor.left;
    _ry = mi.rcMonitor.top;
    _rw = mi.rcMonitor.right - mi.rcMonitor.left;
    _rh = mi.rcMonitor.bottom - mi.rcMonitor.top;
    if (_rw > 0 && _rh > 0)
    {
        _ringHwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                                    kOverlayClass, L"AppLock ring light", WS_POPUP,
                                    _rx, _ry, _rw, _rh, nullptr, nullptr, mod, this);
    }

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

    // Small ring light switch, right-aligned with the camera frame and just above it.
    WNDCLASSEXW twc = {};
    twc.cbSize = sizeof(twc);
    twc.lpfnWndProc = &CCameraOverlay::ToggleWndProc;
    twc.hInstance = mod;
    twc.hCursor = LoadCursorW(nullptr, IDC_HAND);
    twc.lpszClassName = kToggleClass;
    ATOM toggleAtom = RegisterClassExW(&twc);
    if (toggleAtom || GetLastError() == ERROR_CLASS_ALREADY_EXISTS)
    {
        _tw = (int)(172.0f * _scale + 0.5f);
        _th = (int)(38.0f * _scale + 0.5f);
        _tx = _x + _w - _tw;
        _ty = _y - _th - (int)(12.0f * _scale + 0.5f);
        if (_tx < 0) _tx = 0;
        if (_ty < 0) _ty = 0;
        _toggleHwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                                      kToggleClass, L"AppLock ring light switch", WS_POPUP,
                                      _tx, _ty, _tw, _th, nullptr, nullptr, mod, this);
        ProviderLog("ring-toggle-window", _toggleHwnd ? 1 : 0);
    }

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
    if (_ringHwnd) { DestroyWindow(_ringHwnd); _ringHwnd = nullptr; }
    if (_toggleHwnd) { DestroyWindow(_toggleHwnd); _toggleHwnd = nullptr; }
    UnregisterClassW(kToggleClass, mod);
    UnregisterClassW(kOverlayClass, mod);
    Gdiplus::GdiplusShutdown(gdiplus);
    CoUninitialize();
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

    // Ring light around the screen edges (6500 K, 100% brightness, 20% thickness,
    // 50% softness). It only needs to render once when it appears.
    bool ringWant = _shouldShowRing && _shouldShowRing(_ctx);
    if (ringWant && !_ringShown && _ringHwnd)
    {
        PaintRing();
        _ringShown = true;
        ShowWindow(_ringHwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(_ringHwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        ProviderLog("ring-light-visible", 1);
    }
    else if (!ringWant && _ringShown && _ringHwnd)
    {
        _ringShown = false;
        ShowWindow(_ringHwnd, SW_HIDE);
        ProviderLog("ring-light-visible", 0);
    }

    // Ring light switch, centered below "Use the password tile instead".
    // Keep it hidden until the link is found, so it never shows at a wrong spot first.
    bool toggleWant = _shouldShowToggle && _shouldShowToggle(_ctx);
    if (toggleWant && _toggleHwnd)
    {
        ULONGLONG now = GetTickCount64();
        bool needPos = !_toggleShown || now - _togglePosAt >= 1000;
        if (needPos)
        {
            if (UpdateTogglePosition())
            {
                _togglePositioned = true;
                _togglePosAt = now;
            }
            else
            {
                // Tile is not drawn yet: try again in about 200 ms.
                _togglePosAt = now - 800;
            }
        }

        if (_togglePositioned)
        {
            bool on = _getRingOn && _getRingOn(_ctx);
            if (!_toggleShown || on != _toggleOn)
            {
                _toggleOn = on;
                PaintToggle();
            }
            if (!_toggleShown)
            {
                _toggleShown = true;
                SetWindowPos(_toggleHwnd, HWND_TOPMOST, _tx, _ty, _tw, _th, SWP_NOACTIVATE);
                ShowWindow(_toggleHwnd, SW_SHOWNOACTIVATE);
            }
        }
    }
    else if (_toggleShown && _toggleHwnd)
    {
        _toggleShown = false;
        ShowWindow(_toggleHwnd, SW_HIDE);
    }
}

// Finds the "Use the password tile instead" link in LogonUI through UI Automation
// and places the ring light switch just below it, centered on the link.
bool CCameraOverlay::UpdateTogglePosition()
{
    if (!_toggleHwnd) return false;

    int foundX = 0, foundY = 0;
    bool found = false;
    RECT linkRect = {};
    long maxBottom = 0;
    IUIAutomation* uia = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_CUIAutomation, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_PPV_ARGS(&uia))) && uia)
    {
        HWND anchors[2] = { _parent, GetForegroundWindow() };
        for (int a = 0; a < 2 && !found; ++a)
        {
            HWND anchor = anchors[a];
            if (!anchor) continue;
            if (a == 1 && anchors[1] == anchors[0]) break;

            IUIAutomationElement* root = nullptr;
            if (FAILED(uia->ElementFromHandle(anchor, &root)) || !root) continue;

            IUIAutomationCondition* cond = nullptr;
            if (SUCCEEDED(uia->CreateTrueCondition(&cond)) && cond)
            {
                IUIAutomationElementArray* arr = nullptr;
                if (SUCCEEDED(root->FindAll(TreeScope_Descendants, cond, &arr)) && arr)
                {
                    int len = 0;
                    arr->get_Length(&len);
                    for (int i = 0; i < len && i < 400; ++i)
                    {
                        IUIAutomationElement* e = nullptr;
                        if (FAILED(arr->GetElement(i, &e)) || !e) continue;
                        BSTR name = nullptr;
                        if (SUCCEEDED(e->get_CurrentName(&name)) && name)
                        {
                            if (!found && _wcsicmp(name, L"Use the password tile instead") == 0)
                            {
                                RECT r = {};
                                if (SUCCEEDED(e->get_CurrentBoundingRectangle(&r)) &&
                                    r.right > r.left && r.bottom > r.top)
                                {
                                    linkRect = r;
                                    found = true;
                                }
                            }
                            SysFreeString(name);
                        }
                        e->Release();
                    }

                    // Find the bottom of the sign-in options row (label and icons)
                    // in the same column below the link, so the switch goes under it.
                    if (found)
                    {
                        long linkCenterX = (linkRect.left + linkRect.right) / 2;
                        long column = (long)(220.0f * _scale);
                        long maxExtra = (long)(260.0f * _scale);
                        for (int i = 0; i < len; ++i)
                        {
                            IUIAutomationElement* e = nullptr;
                            if (FAILED(arr->GetElement(i, &e)) || !e) continue;
                            RECT br = {};
                            if (SUCCEEDED(e->get_CurrentBoundingRectangle(&br)))
                            {
                                long w = br.right - br.left;
                                long h = br.bottom - br.top;
                                long cx = (br.left + br.right) / 2;
                                if (w > 0 && h > 0 && w <= (long)(450.0f * _scale) && h <= (long)(180.0f * _scale) &&
                                    br.top >= linkRect.bottom - 4 && br.bottom <= linkRect.bottom + maxExtra &&
                                    cx >= linkCenterX - column && cx <= linkCenterX + column)
                                {
                                    if (br.bottom > maxBottom) maxBottom = br.bottom;
                                }
                            }
                            e->Release();
                        }
                    }
                    arr->Release();
                }
                cond->Release();
            }
            root->Release();
        }
        uia->Release();
    }

    if (!found) return false;

    long linkCenterX = (linkRect.left + linkRect.right) / 2;
    if (maxBottom > linkRect.bottom)
        foundY = (int)maxBottom + (int)(16.0f * _scale + 0.5f);
    else
        foundY = linkRect.bottom + (int)(90.0f * _scale + 0.5f);
    foundX = (int)linkCenterX - _tw / 2;

    int minX = _rx, maxX = _rx + _rw - _tw;
    if (foundX < minX) foundX = minX;
    if (foundX > maxX) foundX = maxX;
    _tx = foundX;
    _ty = foundY;
    SetWindowPos(_toggleHwnd, HWND_TOPMOST, _tx, _ty, _tw, _th, SWP_NOACTIVATE);
    return true;
}

void CCameraOverlay::PaintToggle()
{
    if (!_toggleHwnd || _tw <= 0 || _th <= 0) return;

    HDC screen = GetDC(nullptr);
    if (!screen) return;
    HDC mem = CreateCompatibleDC(screen);

    BITMAPINFO bi = {};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = _tw;
    bi.bmiHeader.biHeight = -_th;   // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP dib = CreateDIBSection(screen, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (mem && dib && bits)
    {
        HGDIOBJ old = SelectObject(mem, dib);
        {
            Gdiplus::Bitmap canvas(_tw, _th, _tw * 4, PixelFormat32bppPARGB, static_cast<BYTE*>(bits));
            Gdiplus::Graphics g(&canvas);
            g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
            g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);
            g.Clear(Gdiplus::Color(0, 0, 0, 0));

            const float w = (float)_tw;
            const float h = (float)_th;
            const float padX = 14.0f * _scale;
            const float pillW = 40.0f * _scale;
            const float pillH = 22.0f * _scale;
            const float pillX = w - padX - pillW;
            const float pillY = (h - pillH) / 2.0f;
            const float radius = pillH / 2.0f;
            const float knob = 16.0f * _scale;
            const float knobPad = 3.0f * _scale;

            // Soft Fluent-style card behind the label and switch.
            Gdiplus::GraphicsPath card;
            float cardR = h / 2.0f;
            float cardD = cardR * 2.0f;
            card.AddArc(0.0f, 0.0f, cardD, cardD, 90.0f, 180.0f);
            card.AddArc(w - cardD, 0.0f, cardD, cardD, 270.0f, 180.0f);
            card.CloseFigure();
            Gdiplus::SolidBrush cardFill(Gdiplus::Color(120, 22, 22, 28));
            g.FillPath(&cardFill, &card);
            Gdiplus::Pen cardBorder(Gdiplus::Color(56, 255, 255, 255), 1.0f * _scale);
            g.DrawPath(&cardBorder, &card);

            // Small brightness icon, tinted with the accent color.
            unsigned accent = _getAccentColor ? _getAccentColor(_ctx) : 0x0078D4u;
            if (accent == 0) accent = 0x0078D4u;
            const float iconSize = 15.0f * _scale;
            const float iconX = padX;
            const float gapIcon = 8.0f * _scale;
            const float gapPill = 10.0f * _scale;
            Gdiplus::FontFamily iconFamily(L"Segoe Fluent Icons");
            Gdiplus::Font iconFont(&iconFamily, iconSize, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::SolidBrush iconBrush(Gdiplus::Color(245, (accent >> 16) & 0xFF, (accent >> 8) & 0xFF, accent & 0xFF));
            Gdiplus::StringFormat centered;
            centered.SetAlignment(Gdiplus::StringAlignmentCenter);
            centered.SetLineAlignment(Gdiplus::StringAlignmentCenter);
            centered.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
            g.DrawString(L"\uE706", -1, &iconFont, Gdiplus::RectF(iconX, 0.0f, iconSize, h), &centered, &iconBrush);

            // Label fills the space between the icon and the switch.
            float textX = iconX + iconSize + gapIcon;
            float textW = pillX - gapPill - textX;
            Gdiplus::FontFamily family(L"Segoe UI");
            Gdiplus::Font font(&family, 14.0f * _scale, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::SolidBrush textBrush(Gdiplus::Color(245, 255, 255, 255));
            Gdiplus::StringFormat format;
            format.SetAlignment(Gdiplus::StringAlignmentNear);
            format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
            format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
            g.DrawString(L"Ring light", -1, &font, Gdiplus::RectF(textX, 0.0f, textW, h), &format, &textBrush);

            // Pill track.
            Gdiplus::GraphicsPath track;
            float d = radius * 2.0f;
            track.AddArc(pillX, pillY, d, d, 90.0f, 180.0f);
            track.AddArc(pillX + pillW - d, pillY, d, d, 270.0f, 180.0f);
            track.CloseFigure();

            if (_toggleOn)
            {
                Gdiplus::SolidBrush fill(Gdiplus::Color(255, (accent >> 16) & 0xFF, (accent >> 8) & 0xFF, accent & 0xFF));
                g.FillPath(&fill, &track);
            }
            else
            {
                Gdiplus::SolidBrush fill(Gdiplus::Color(46, 255, 255, 255));
                g.FillPath(&fill, &track);
                Gdiplus::Pen border(Gdiplus::Color(150, 255, 255, 255), 1.3f * _scale);
                g.DrawPath(&border, &track);
            }

            // Knob.
            float knobX = _toggleOn ? pillX + pillW - knob - knobPad : pillX + knobPad;
            float knobY = pillY + (pillH - knob) / 2.0f;
            Gdiplus::SolidBrush knobBrush(Gdiplus::Color(255, 255, 255, 255));
            g.FillEllipse(&knobBrush, knobX, knobY, knob, knob);
        }

        POINT src = {0, 0};
        POINT dst = {_tx, _ty};
        SIZE size = {_tw, _th};
        BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
        UpdateLayeredWindow(_toggleHwnd, screen, &dst, &size, mem, &src, 0, &blend, ULW_ALPHA);

        SelectObject(mem, old);
    }

    if (dib) DeleteObject(dib);
    if (mem) DeleteDC(mem);
    ReleaseDC(nullptr, screen);
}

void CCameraOverlay::PaintRing()
{
    if (!_ringHwnd || _rw <= 0 || _rh <= 0) return;

    HDC screen = GetDC(nullptr);
    if (!screen) return;
    HDC mem = CreateCompatibleDC(screen);

    BITMAPINFO bi = {};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = _rw;
    bi.bmiHeader.biHeight = -_rh;   // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP dib = CreateDIBSection(screen, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (mem && dib && bits)
    {
        HGDIOBJ old = SelectObject(mem, dib);
        {
            Gdiplus::Bitmap canvas(_rw, _rh, _rw * 4, PixelFormat32bppPARGB, static_cast<BYTE*>(bits));
            Gdiplus::Graphics g(&canvas);
            g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
            g.SetPixelOffsetMode(Gdiplus::PixelOffsetModeHalf);
            g.Clear(Gdiplus::Color(0, 0, 0, 0));

            const float w = (float)_rw;
            const float h = (float)_rh;
            const float thickness = (std::max)(2.0f, (std::min)(w, h) * 0.20f);
            const float hardStop = 0.50f;   // softness 50%

            Gdiplus::Color solid(255, 255, 255);
            Gdiplus::Color clear(0, 255, 255, 255);
            Gdiplus::Color colors[3] = { solid, solid, clear };
            Gdiplus::REAL positions[3] = { 0.0f, hardStop, 1.0f };

            Gdiplus::LinearGradientBrush topBrush(Gdiplus::PointF(0, 0), Gdiplus::PointF(0, thickness), solid, clear);
            topBrush.SetInterpolationColors(colors, positions, 3);
            g.FillRectangle(&topBrush, 0.0f, 0.0f, w, thickness);

            Gdiplus::LinearGradientBrush bottomBrush(Gdiplus::PointF(0, h), Gdiplus::PointF(0, h - thickness), solid, clear);
            bottomBrush.SetInterpolationColors(colors, positions, 3);
            g.FillRectangle(&bottomBrush, 0.0f, h - thickness, w, thickness);

            Gdiplus::LinearGradientBrush leftBrush(Gdiplus::PointF(0, 0), Gdiplus::PointF(thickness, 0), solid, clear);
            leftBrush.SetInterpolationColors(colors, positions, 3);
            g.FillRectangle(&leftBrush, 0.0f, 0.0f, thickness, h);

            Gdiplus::LinearGradientBrush rightBrush(Gdiplus::PointF(w, 0), Gdiplus::PointF(w - thickness, 0), solid, clear);
            rightBrush.SetInterpolationColors(colors, positions, 3);
            g.FillRectangle(&rightBrush, w - thickness, 0.0f, thickness, h);
        }

        POINT src = {0, 0};
        POINT dst = {_rx, _ry};
        SIZE size = {_rw, _rh};
        BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
        UpdateLayeredWindow(_ringHwnd, screen, &dst, &size, mem, &src, 0, &blend, ULW_ALPHA);

        SelectObject(mem, old);
    }

    if (dib) DeleteObject(dib);
    if (mem) DeleteDC(mem);
    ReleaseDC(nullptr, screen);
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

            Gdiplus::GraphicsPath circle;
            circle.AddEllipse(0.0f, 0.0f, w, h);

            // Dark backing, so the circle is never see-through.
            Gdiplus::SolidBrush back(Gdiplus::Color(255, 18, 18, 20));
            g.FillPath(&back, &circle);

            // Camera picture, clipped to the circle. The 4:3 picture is cropped to
            // its centre square (480x480 of 640x480), so the view is not squeezed.
            g.SetClip(&circle);
            Gdiplus::Bitmap frame(kCameraWidth, kCameraHeight, kCameraWidth * 4,
                                  PixelFormat32bppRGB, _frame.data());
            const float cropX = (kCameraWidth - kCameraHeight) / 2.0f;
            g.DrawImage(&frame, Gdiplus::RectF(0.0f, 0.0f, w, h),
                        cropX, 0.0f, (float)kCameraHeight, (float)kCameraHeight, Gdiplus::UnitPixel);
            g.ResetClip();

            // Thin light ring around the circle, like the Fluent cards on the sign-in screen.
            const float penWidth = 1.6f * _scale;
            Gdiplus::Pen border(Gdiplus::Color(210, 255, 255, 255), penWidth);
            Gdiplus::GraphicsPath edge;
            edge.AddEllipse(penWidth / 2.0f, penWidth / 2.0f, w - penWidth, h - penWidth);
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
