using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Tracks top-level and reparented window lifecycle events via SetWinEventHook:
/// foreground changes, move/resize end, live title updates, and external destroy/exit.
/// </summary>
public sealed class WindowTrackingService : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_DESTROY = 0x8001;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

    private readonly object _lock = new();
    private readonly HashSet<IntPtr> _trackedHandles = new();
    private readonly WinEventDelegate _callback;
    private IntPtr _foregroundHook;
    private IntPtr _moveSizeHook;
    private IntPtr _minimizeHook;
    private IntPtr _objectHook;
    private bool _disposed;

    public event EventHandler<IntPtr>? ForegroundChanged;
    public event EventHandler<IntPtr>? MoveSizeStarted;
    public event EventHandler<IntPtr>? MoveSizeEnded;
    public event EventHandler<IntPtr>? WindowLocationChanged;
    public event EventHandler<IntPtr>? WindowMinimizeStarted;
    public event EventHandler<(IntPtr Handle, string NewTitle)>? WindowTitleChanged;
    public event EventHandler<IntPtr>? WindowDestroyed;
    public event EventHandler<IntPtr>? WindowShown;

    public bool IsRunning => _foregroundHook != IntPtr.Zero || _objectHook != IntPtr.Zero;

    public WindowTrackingService()
    {
        _callback = OnWinEvent;
    }

    public void Start()
    {
        if (_disposed || IsRunning) return;
        // Do not skip our own process: the group host window belongs to it,
        // and its foreground events are needed to show or hide the tab strip.
        uint flags = WINEVENT_OUTOFCONTEXT;
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _callback, 0, 0, flags);
        _moveSizeHook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _callback, 0, 0, flags);
        _minimizeHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _callback, 0, 0, flags);
        _objectHook = SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_NAMECHANGE, IntPtr.Zero, _callback, 0, 0, flags);
    }

    public void Stop()
    {
        if (_foregroundHook != IntPtr.Zero) { UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
        if (_moveSizeHook != IntPtr.Zero) { UnhookWinEvent(_moveSizeHook); _moveSizeHook = IntPtr.Zero; }
        if (_minimizeHook != IntPtr.Zero) { UnhookWinEvent(_minimizeHook); _minimizeHook = IntPtr.Zero; }
        if (_objectHook != IntPtr.Zero) { UnhookWinEvent(_objectHook); _objectHook = IntPtr.Zero; }
    }

    public void Track(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return;
        lock (_lock) _trackedHandles.Add(hWnd);
    }

    public void Untrack(IntPtr hWnd)
    {
        lock (_lock) _trackedHandles.Remove(hWnd);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero) return;

        switch (eventType)
        {
            case EVENT_SYSTEM_FOREGROUND:
                ForegroundChanged?.Invoke(this, hwnd);
                break;

            case EVENT_SYSTEM_MOVESIZESTART:
                if (idObject == OBJID_WINDOW)
                    MoveSizeStarted?.Invoke(this, hwnd);
                break;

            case EVENT_SYSTEM_MOVESIZEEND:
                if (idObject == OBJID_WINDOW)
                    MoveSizeEnded?.Invoke(this, hwnd);
                break;

            case EVENT_SYSTEM_MINIMIZESTART:
            {
                if (idObject != OBJID_WINDOW) return;
                bool minTracked;
                lock (_lock) minTracked = _trackedHandles.Contains(hwnd);
                if (minTracked)
                    WindowMinimizeStarted?.Invoke(this, hwnd);
                break;
            }

            case EVENT_OBJECT_LOCATIONCHANGE:
            {
                if (idObject != OBJID_WINDOW || idChild != 0) return;
                bool locTracked;
                lock (_lock) locTracked = _trackedHandles.Contains(hwnd);
                if (locTracked)
                    WindowLocationChanged?.Invoke(this, hwnd);
                break;
            }

            case EVENT_OBJECT_SHOW:
                if (idObject == OBJID_WINDOW && idChild == 0)
                    WindowShown?.Invoke(this, hwnd);
                break;

            case EVENT_OBJECT_DESTROY:
                if (idObject != OBJID_WINDOW) return;
                bool wasTracked;
                lock (_lock) wasTracked = _trackedHandles.Remove(hwnd);
                if (wasTracked)
                    WindowDestroyed?.Invoke(this, hwnd);
                break;

            case EVENT_OBJECT_NAMECHANGE:
                if (idObject != OBJID_WINDOW) return;
                bool tracked;
                lock (_lock) tracked = _trackedHandles.Contains(hwnd);
                if (tracked)
                {
                    string title = WindowReparentingService.GetWindowTitle(hwnd);
                    WindowTitleChanged?.Invoke(this, (hwnd, title));
                }
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        lock (_lock) _trackedHandles.Clear();
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
}
