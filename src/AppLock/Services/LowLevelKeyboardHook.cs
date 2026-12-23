using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AppLock.Services;

/// <summary>
/// One low-level keyboard hook (WH_KEYBOARD_LL) shared by every AppLock feature that needs raw
/// key events: the PC Checker keyboard test and the activity log (log.md section 3).
///
/// The hook is installed on the first subscriber and removed when the last subscriber leaves.
/// Subscribe from a thread that pumps messages (the UI thread). Handlers run on that same thread,
/// so they must be short and must never throw. A handler decides itself which keys it accepts;
/// this class only reports the key data and never stores anything.
/// </summary>
public sealed class LowLevelKeyboardHook
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_EXTENDED = 0x00000001;
    private const uint LLKHF_INJECTED = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    private delegate nint LowLevelProc(int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookExW(int idHook, LowLevelProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    public static LowLevelKeyboardHook Instance { get; } = new();

    /// <summary>Raised for a key press: (virtual key, scan code, extended key, injected).</summary>
    public event Action<uint, uint, bool, bool>? KeyDown;

    /// <summary>Raised for a key release: (virtual key, scan code, extended key, injected).</summary>
    public event Action<uint, uint, bool, bool>? KeyUp;

    private readonly object _sync = new();
    private nint _hook;
    private LowLevelProc? _proc;
    private int _subscribers;

    private LowLevelKeyboardHook() { }

    public bool IsInstalled
    {
        get { lock (_sync) return _hook != nint.Zero; }
    }

    public void Subscribe(Action<uint, uint, bool, bool> onKeyDown, Action<uint, uint, bool, bool> onKeyUp)
    {
        lock (_sync)
        {
            KeyDown += onKeyDown;
            KeyUp += onKeyUp;
            _subscribers++;

            if (_subscribers == 1) InstallLocked();
        }
    }

    public void Unsubscribe(Action<uint, uint, bool, bool> onKeyDown, Action<uint, uint, bool, bool> onKeyUp)
    {
        lock (_sync)
        {
            KeyDown -= onKeyDown;
            KeyUp -= onKeyUp;
            if (_subscribers > 0) _subscribers--;

            if (_subscribers == 0) UninstallLocked();
        }
    }

    private void InstallLocked()
    {
        if (_hook != nint.Zero) return;

        try
        {
            _proc ??= HookProc;
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
            if (_hook == nint.Zero)
            {
                Debug.WriteLine($"[KeyboardHook] install failed: {Marshal.GetLastWin32Error()}");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[KeyboardHook] install error: {ex.Message}");
        }
    }

    private void UninstallLocked()
    {
        if (_hook == nint.Zero) return;

        try { UnhookWindowsHookEx(_hook); } catch { }
        _hook = nint.Zero;
    }

    private nint HookProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int message = (int)wParam;
                bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = message is WM_KEYUP or WM_SYSKEYUP;

                if (down || up)
                {
                    var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    bool injected = (info.flags & LLKHF_INJECTED) != 0;
                    bool extended = (info.flags & LLKHF_EXTENDED) != 0;

                    if (down) KeyDown?.Invoke(info.vkCode, info.scanCode, extended, injected);
                    else KeyUp?.Invoke(info.vkCode, info.scanCode, extended, injected);
                }
            }
            catch
            {
                // A hook must never throw into the input pipeline.
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
