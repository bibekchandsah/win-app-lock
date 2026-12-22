#pragma once

#include <windows.h>
#include <vector>

// Draws the camera frame for Face Lock in the bottom-right corner of the sign-in
// screen: a small circle with a thin light ring.
//
// The window belongs to LogonUI's desktop (the secure Winlogon desktop on the
// lock screen). It is layered, topmost, click-through and never takes focus, so
// the sign-in controls keep working as before. It lives on its own UI thread and
// is destroyed in Stop() (called from UnAdvise or the credential destructor).
class CCameraOverlay
{
public:
    // Called on the overlay thread from its timer, about four times a second.
    using ShouldShowFn = bool (*)(void* ctx);
    // Return true while the ring light should show around the screen edges.
    using ShouldShowRingFn = bool (*)(void* ctx);
    // Copies the newest 640x480 camera frame (32 bpp, top-down, B,G,R,unused)
    // into dst. Sets *serial to a value that changes with every new frame.
    using CopyFrameFn = bool (*)(void* ctx, void* dst, int width, int height, unsigned* serial);

    CCameraOverlay();
    ~CCameraOverlay();

    // parent: LogonUI's window, from ICredentialProviderCredentialEvents::OnCreatingWindow.
    // It may be null; the primary monitor and 96 dpi are used then.
    void Start(HWND parent, void* ctx, ShouldShowFn shouldShow, ShouldShowRingFn shouldShowRing,
               CopyFrameFn copyFrame);
    void Stop();

private:
    static DWORD WINAPI ThreadProc(LPVOID param);
    static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);
    void Run();
    void Tick();
    void Paint();
    void PaintRing();
    void Show(bool show);

    void* _ctx;
    ShouldShowFn _shouldShow;
    ShouldShowRingFn _shouldShowRing;
    CopyFrameFn _copyFrame;
    HANDLE _thread;
    HANDLE _readyEvent;
    DWORD _threadId;
    volatile LONG _stop;

    HWND _parent;
    std::vector<BYTE> _frame;
    unsigned _serial;

    // Overlay thread only.
    HWND _hwnd;
    bool _windowShown;
    int _x, _y, _w, _h;
    float _scale;

    // Full-screen ring light window, under the camera frame.
    HWND _ringHwnd;
    bool _ringShown;
    int _rx, _ry, _rw, _rh;
};
