using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace AppLock.Services
{
    /// <summary>
    /// Turns keyboard input off and on for the whole desktop.
    ///
    /// A WH_KEYBOARD_LL hook swallows keystrokes while disabled. The hook belongs to this process, so it
    /// needs no elevation, leaves the mouse working (the switch can always be turned back on), and dies
    /// with the process — a crash can never leave the keyboard dead. BlockInput was none of those things:
    /// it required administrator rights (the "BlockInput API call failed" error), blocked the mouse as
    /// well, and only lasted while the calling thread lived.
    /// </summary>
    public class KeyboardService
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_ESCAPE = 0x1B;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;

        /// <summary>How long Ctrl+Alt+Shift+Esc must be held to bring the keyboard back.</summary>
        private static readonly TimeSpan RecoveryChordHold = TimeSpan.FromSeconds(3);

        // Held in a field so the delegate is never collected while Windows is still calling it.
        private readonly LowLevelKeyboardProc _hookProc;
        private IntPtr _hookId = IntPtr.Zero;

        // Written from the UI thread, read from the hook callback.
        private volatile bool _isKeyboardBlocked;

        private Timer? _chordTimer;
        private Timer? _autoEnableTimer;

        /// <summary>Raised after the keyboard was turned back on without the switch: chord, timer or tray.</summary>
        public event EventHandler<string>? Recovered;

        public KeyboardService()
        {
            _hookProc = HookCallback;
        }

        public static bool IsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public bool IsKeyboardEnabled()
        {
            // Blocked = disabled.
            return !_isKeyboardBlocked;
        }

        public bool SetKeyboardState(bool enable)
        {
            try
            {
                // The hook has to exist before the flag can matter; installing it also proves this
                // process can intercept input, so a failure here is reported as one.
                if (!enable && !EnsureHookInstalled())
                {
                    Debug.WriteLine("[KeyboardService] Keyboard hook could not be installed");
                    LogService.LogAction("keyboard", "Error: keyboard hook could not be installed");
                    return false;
                }

                bool shouldBlock = !enable;
                if (_isKeyboardBlocked == shouldBlock)
                {
                    return true;
                }

                _isKeyboardBlocked = shouldBlock;

                Debug.WriteLine($"[KeyboardService] Keyboard {(enable ? "enabled" : "disabled")}");
                LogService.LogAction("keyboard", $"Set to {(enable ? "enabled" : "disabled")}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KeyboardService] Error setting state: {ex.Message}");
                LogService.LogAction("keyboard", $"Error: {ex.Message}");
                return false;
            }
        }

        public bool ToggleKeyboardState()
        {
            bool newState = !IsKeyboardEnabled();
            return SetKeyboardState(newState);
        }

        /// <summary>
        /// Turns the keyboard back on after the given number of minutes unless someone does it first. This is
        /// the optional timer a remote command can attach, so a forgotten disable cannot outlast the session.
        /// </summary>
        public void ScheduleAutoEnable(int minutes)
        {
            if (minutes <= 0) return;

            _autoEnableTimer?.Dispose();
            _autoEnableTimer = new Timer(_ => Recover($"{minutes}-minute timer"), null,
                TimeSpan.FromMinutes(minutes), Timeout.InfiniteTimeSpan);

            LogService.LogAction("keyboard", $"Auto re-enable in {minutes} minute(s)");
        }

        /// <summary>Turns the keyboard back on and goes through the settings so the switch never disagrees.</summary>
        private void Recover(string reason)
        {
            if (!_isKeyboardBlocked) return;

            _isKeyboardBlocked = false;
            _chordTimer?.Dispose();
            _chordTimer = null;
            _autoEnableTimer?.Dispose();
            _autoEnableTimer = null;

            LogService.LogAction("keyboard", $"Re-enabled by {reason}");

            try
            {
                // Goes through the view model so Parameters.Keyboard.Enabled and the page switch follow.
                AppLock.Services.ServiceContainer.SetKeyboardEnabled(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KeyboardService] settings update failed: {ex.Message}");
            }

            Recovered?.Invoke(this, reason);
        }

        /// <summary>
        /// Installs the keyboard hook once. It must be installed on a thread with a message loop
        /// (the UI thread), which is where the page and card switches call from.
        /// </summary>
        private bool EnsureHookInstalled()
        {
            if (_hookId != IntPtr.Zero) return true;

            try
            {
                using var process = Process.GetCurrentProcess();
                using var module = process.MainModule;
                if (module == null) return false;

                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(module.ModuleName), 0);
                if (_hookId == IntPtr.Zero)
                {
                    Debug.WriteLine($"[KeyboardService] SetWindowsHookEx failed: {Marshal.GetLastWin32Error()}");
                    return false;
                }

                Debug.WriteLine("[KeyboardService] Keyboard hook installed");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KeyboardService] Hook install error: {ex.Message}");
                return false;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isKeyboardBlocked)
            {
                int message = wParam.ToInt32();
                if (message == WM_KEYDOWN || message == WM_KEYUP ||
                    message == WM_SYSKEYDOWN || message == WM_SYSKEYUP)
                {
                    // The recovery chord is read here because the keys themselves are swallowed: holding
                    // Ctrl+Alt+Shift+Esc for three seconds brings the keyboard back without the mouse.
                    WatchRecoveryChord(message);

                    // Swallow the key: no application sees it. Windows' own secure sequences
                    // (Ctrl+Alt+Del) are handled below any hook, so they still work.
                    return (IntPtr)1;
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private void WatchRecoveryChord(int message)
        {
            try
            {
                bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                bool escape = down
                    ? (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0
                    : true;

                if (!escape) return;

                if (!down)
                {
                    // Esc released: the chord was not held long enough.
                    _chordTimer?.Dispose();
                    _chordTimer = null;
                    return;
                }

                bool modifiers = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 &&
                                 (GetAsyncKeyState(VK_MENU) & 0x8000) != 0 &&
                                 (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

                if (!modifiers)
                {
                    _chordTimer?.Dispose();
                    _chordTimer = null;
                    return;
                }

                if (_chordTimer is not null) return;

                _chordTimer = new Timer(_ => Recover("Ctrl+Alt+Shift+Esc"), null, RecoveryChordHold,
                    Timeout.InfiniteTimeSpan);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KeyboardService] chord watch failed: {ex.Message}");
            }
        }
    }
}
