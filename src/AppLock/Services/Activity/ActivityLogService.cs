using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Island.Modules;
using AppLock.Models;

namespace AppLock.Services.Activity;

public enum ActivityLogStatus
{
    Stopped,
    Recording,
    Paused
}

public sealed record ActivityScreenshotResult(bool Ok, string? FileName, string? Error);

/// <summary>
/// Local activity logging (log.md). It coordinates the session lifecycle, the allow-listed
/// special-key hook, the active-window sampler and the screenshot scheduler. It stores only
/// permitted metadata and images under the local log folder, and it never uploads anything.
/// </summary>
public sealed class ActivityLogService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x00000010;
    private const uint LLKHF_EXTENDED = 0x00000001;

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

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ActivityLogStore _store;
    private readonly object _sync = new();

    private ActivityLogStatus _status = ActivityLogStatus.Stopped;
    private DateTimeOffset? _startedAtLocal;

    private nint _keyboardHook;
    private LowLevelProc? _keyboardProc;
    private readonly HashSet<uint> _keysDown = new();

    private Timer? _windowTimer;
    private string _lastWindowSignature = string.Empty;
    private string _pendingWindowSignature = string.Empty;

    private CancellationTokenSource? _screenshotCts;
    private int _screenshotBusy;
    private bool _disposed;

    /// <summary>Apps whose windows are never recorded: password managers and the sign-in desktop.</summary>
    private static readonly HashSet<string> SensitiveApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "KeePass", "KeePassXC", "1Password", "Bitwarden", "LastPass", "Dashlane",
        "LockApp", "LogonUI", "Winlogon"
    };

    public event EventHandler? StateChanged;
    public event EventHandler<ActivityLogEntry>? EntryAdded;
    public event EventHandler? ScreenshotsChanged;

    public ActivityLogStore Store => _store;

    public ActivityLogService(AppSettings settings, Action save, ActivityLogStore? store = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _store = store ?? new ActivityLogStore();
        _settings.ActivityLog.Clamp();
        _ = _store.LoadRecentAsync();
    }

    private ActivityLogSettings Options => _settings.ActivityLog;

    public ActivityLogStatus Status
    {
        get { lock (_sync) return _status; }
    }

    public DateTimeOffset? StartedAtLocal
    {
        get { lock (_sync) return _startedAtLocal; }
    }

    public bool IsCapturingScreenshotBusy => Volatile.Read(ref _screenshotBusy) != 0;

    /// <summary>Names of the categories that are on, for the status line.</summary>
    public string ActiveCategoriesText
    {
        get
        {
            var names = new List<string>();
            if (Options.ActiveWindowLoggingEnabled) names.Add("Active window");
            if (Options.SpecialKeyLoggingEnabled) names.Add("Special keys");
            if (Options.AutomaticScreenshotsEnabled) names.Add("Automatic screenshots");
            return names.Count == 0 ? "No category is enabled" : string.Join(", ", names);
        }
    }

    // ------------------------------------------------------------------ session lifecycle

    public (bool Started, string? Error) Start()
    {
        lock (_sync)
        {
            if (_status != ActivityLogStatus.Stopped) return (false, "A logging session is already running.");
        }

        if (!Options.ActiveWindowLoggingEnabled &&
            !Options.SpecialKeyLoggingEnabled &&
            !Options.AutomaticScreenshotsEnabled)
        {
            return (false, "Turn on at least one category first: active window, special keys or automatic screenshots.");
        }

        lock (_sync)
        {
            _status = ActivityLogStatus.Recording;
            _startedAtLocal = DateTimeOffset.Now;
        }

        Options.ActivityLoggingEnabled = true;
        SafeSave();

        _ = RecordAsync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            EventType = ActivityEventType.SessionStarted
        });

        StartSources();
        StateChanged?.Invoke(this, EventArgs.Empty);

        if (Options.AutomaticCleanupEnabled && Options.RetentionDays > 0)
        {
            _ = RunCleanupAsync();
        }

        return (true, null);
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_status != ActivityLogStatus.Recording) return;
            _status = ActivityLogStatus.Paused;
        }

        StopSources();

        _ = RecordAsync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            EventType = ActivityEventType.SessionPaused
        });

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_status != ActivityLogStatus.Paused) return;
            _status = ActivityLogStatus.Recording;
        }

        _ = RecordAsync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            EventType = ActivityEventType.SessionResumed
        });

        StartSources();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (_status == ActivityLogStatus.Stopped) return;
            _status = ActivityLogStatus.Stopped;
            _startedAtLocal = null;
        }

        StopSources();

        Options.ActivityLoggingEnabled = false;
        SafeSave();

        _ = RecordAsync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            EventType = ActivityEventType.SessionStopped
        });

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Re-reads the category switches and interval after the page saves a setting.</summary>
    public void ApplySettingsChanged()
    {
        if (Status == ActivityLogStatus.Recording)
        {
            StopSources();
            StartSources();
        }
    }

    private void StartSources()
    {
        if (Options.SpecialKeyLoggingEnabled) InstallKeyboardHook();
        if (Options.ActiveWindowLoggingEnabled) StartWindowTimer();
        if (Options.AutomaticScreenshotsEnabled) StartScreenshotScheduler();
    }

    private void StopSources()
    {
        RemoveKeyboardHook();
        StopWindowTimer();
        StopScreenshotScheduler();

        lock (_sync)
        {
            _keysDown.Clear();
            _lastWindowSignature = string.Empty;
            _pendingWindowSignature = string.Empty;
        }
    }

    private void SafeSave()
    {
        try { _save(); }
        catch (Exception ex) { Debug.WriteLine($"[ActivityLog] settings save failed: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ keyboard metadata

    private void InstallKeyboardHook()
    {
        if (_keyboardHook != nint.Zero) return;

        try
        {
            _keyboardProc = KeyboardHookProc;
            _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandleW(null), 0);
            if (_keyboardHook == nint.Zero)
            {
                Debug.WriteLine($"[ActivityLog] keyboard hook failed: {Marshal.GetLastWin32Error()}");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ActivityLog] keyboard hook error: {ex.Message}");
        }
    }

    private void RemoveKeyboardHook()
    {
        if (_keyboardHook == nint.Zero) return;
        try { UnhookWindowsHookEx(_keyboardHook); } catch { }
        _keyboardHook = nint.Zero;
    }

    private nint KeyboardHookProc(int nCode, nint wParam, nint lParam)
    {
        // Runs for every keystroke, so keep it tiny and never throw. Only allow-listed key names
        // leave this function; printable characters are dropped here and never stored.
        if (nCode >= 0 && Status == ActivityLogStatus.Recording && Options.SpecialKeyLoggingEnabled)
        {
            try
            {
                int message = (int)wParam;
                bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = message is WM_KEYUP or WM_SYSKEYUP;

                if (down || up)
                {
                    var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if ((info.flags & LLKHF_INJECTED) == 0)
                    {
                        uint vk = info.vkCode;

                        if (up)
                        {
                            lock (_sync) _keysDown.Remove(vk);
                        }
                        else
                        {
                            bool repeat;
                            lock (_sync)
                            {
                                repeat = !_keysDown.Add(vk);
                            }

                            if (!repeat)
                            {
                                string? shortcut = ActivityKeyMapper.MapAllowedShortcut(
                                    vk,
                                    IsKeyDown(0x11) || IsKeyDown(0xA2) || IsKeyDown(0xA3),
                                    IsKeyDown(0x12) || IsKeyDown(0xA4) || IsKeyDown(0xA5),
                                    IsKeyDown(0x10) || IsKeyDown(0xA0) || IsKeyDown(0xA1),
                                    IsKeyDown(0x5B) || IsKeyDown(0x5C));
                                if (shortcut is not null)
                                {
                                    // Disk work is queued off the hook thread so typing never waits for it.
                                    QueueRecord(new ActivityLogEntry
                                    {
                                        TimestampUtc = DateTimeOffset.UtcNow,
                                        EventType = ActivityEventType.Shortcut,
                                        Shortcut = shortcut
                                    });
                                }
                                else
                                {
                                    string? name = ActivityKeyMapper.MapSpecialKey(
                                        vk, info.scanCode, (info.flags & LLKHF_EXTENDED) != 0);
                                    if (name is not null)
                                    {
                                        QueueRecord(new ActivityLogEntry
                                        {
                                            TimestampUtc = DateTimeOffset.UtcNow,
                                            EventType = ActivityEventType.SpecialKey,
                                            Key = name
                                        });
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // A hook must never throw into the input pipeline.
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void QueueRecord(ActivityLogEntry entry)
        => ThreadPool.QueueUserWorkItem(_ => _ = RecordAsync(entry));

    // ------------------------------------------------------------------ active window metadata

    private void StartWindowTimer()
    {
        _windowTimer ??= new Timer(OnWindowTick, null, 1000, 1000);
    }

    private void StopWindowTimer()
    {
        _windowTimer?.Dispose();
        _windowTimer = null;
    }

    private void OnWindowTick(object? state)
    {
        if (_disposed || Status != ActivityLogStatus.Recording || !Options.ActiveWindowLoggingEnabled) return;

        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == nint.Zero) return;

            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return;

            string app;
            try { app = Process.GetProcessById((int)pid).ProcessName; }
            catch { return; }

            if (string.IsNullOrWhiteSpace(app) || SensitiveApps.Contains(app)) return;

            var buffer = new StringBuilder(512);
            int length = GetWindowTextW(hwnd, buffer, buffer.Capacity);
            string title = length > 0 ? buffer.ToString(0, length).Trim() : string.Empty;
            if (title.Length > 200) title = title[..200];
            if (string.IsNullOrEmpty(title)) title = app;

            string signature = app + "\u001F" + title;

            lock (_sync)
            {
                if (signature == _lastWindowSignature)
                {
                    _pendingWindowSignature = signature;
                    return;
                }

                // Debounce: a new window must stay in front for two samples before it is written.
                if (signature != _pendingWindowSignature)
                {
                    _pendingWindowSignature = signature;
                    return;
                }

                _lastWindowSignature = signature;
                _pendingWindowSignature = string.Empty;
            }

            _ = RecordAsync(new ActivityLogEntry
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                EventType = ActivityEventType.ActiveWindowChanged,
                Application = app,
                WindowTitle = title
            });
        }
        catch
        {
            // Sampling must never crash the app.
        }
    }

    // ------------------------------------------------------------------ screenshots

    private void StartScreenshotScheduler()
    {
        StopScreenshotScheduler();

        var cts = new CancellationTokenSource();
        _screenshotCts = cts;
        CancellationToken token = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                int seconds = Math.Clamp(Options.ScreenshotIntervalSeconds, 5, 86400);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (token.IsCancellationRequested) break;
                if (Status != ActivityLogStatus.Recording) continue;

                await CaptureScreenshotAsync(manual: false).ConfigureAwait(false);
            }
        }, token);
    }

    private void StopScreenshotScheduler()
    {
        var cts = _screenshotCts;
        _screenshotCts = null;
        if (cts is null) return;

        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    /// <summary>
    /// Takes one screenshot of the monitor under the cursor and saves it locally.
    /// Manual capture works while the session is stopped; automatic capture only while recording.
    /// </summary>
    public async Task<ActivityScreenshotResult> CaptureScreenshotAsync(bool manual)
    {
        if (Interlocked.CompareExchange(ref _screenshotBusy, 1, 0) != 0)
        {
            return new ActivityScreenshotResult(false, null, "A screenshot is already being taken.");
        }

        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    if (IsSignInOrLockScreenActive())
                    {
                        return new ActivityScreenshotResult(false, null, "Not captured: the sign-in or lock screen is active.");
                    }

                    var bounds = ScreenCapture.MonitorUnderCursor();
                    using Bitmap bitmap = ScreenCapture.Capture(bounds);

                    var capturedLocal = DateTimeOffset.Now;
                    string fileName = _store.SaveScreenshotImage(bitmap, capturedLocal);

                    _ = RecordAsync(new ActivityLogEntry
                    {
                        TimestampUtc = DateTimeOffset.UtcNow,
                        EventType = ActivityEventType.ScreenshotSaved,
                        FileName = fileName
                    });

                    ScreenshotsChanged?.Invoke(this, EventArgs.Empty);
                    return new ActivityScreenshotResult(true, fileName, null);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ActivityLog] screenshot failed: {ex.Message}");
                    return new ActivityScreenshotResult(false, null, "Screenshot failed: " + ex.Message);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _screenshotBusy, 0);
        }
    }

    private static bool IsSignInOrLockScreenActive()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == nint.Zero) return false;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;

            string app = Process.GetProcessById((int)pid).ProcessName;
            return app.Equals("LockApp", StringComparison.OrdinalIgnoreCase) ||
                   app.Equals("LogonUI", StringComparison.OrdinalIgnoreCase) ||
                   app.Equals("Winlogon", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ entries, cleanup, export

    private async Task RecordAsync(ActivityLogEntry entry)
    {
        if (!ActivityKeyAllowList.IsValid(entry)) return;

        try
        {
            await _store.AppendAsync(entry).ConfigureAwait(false);
            EntryAdded?.Invoke(this, entry);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ActivityLog] record failed: {ex.Message}");
        }
    }

    public IReadOnlyList<ActivityLogEntry> GetRecentEntries() => _store.GetRecent();

    public async Task<int> RunCleanupAsync()
    {
        int removed = await _store.RunRetentionCleanupAsync(Options.RetentionDays).ConfigureAwait(false);
        if (removed > 0)
        {
            await RecordAsync(new ActivityLogEntry
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                EventType = ActivityEventType.RetentionCleanup
            }).ConfigureAwait(false);
        }

        return removed;
    }

    public Task<string?> ExportAsync(IReadOnlyList<ActivityLogEntry> entries) => _store.ExportAsync(entries);

    /// <summary>
    /// Stops the session for application shutdown (log.md section 11): releases the hook, timer and
    /// scheduler, and writes the closing session entry synchronously so no data is lost on exit.
    /// </summary>
    public void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;

        var previous = Status;
        StopSources();

        if (previous == ActivityLogStatus.Stopped) return;

        lock (_sync)
        {
            _status = ActivityLogStatus.Stopped;
            _startedAtLocal = null;
        }

        Options.ActivityLoggingEnabled = false;
        SafeSave();

        try
        {
            _store.AppendSync(new ActivityLogEntry
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                EventType = ActivityEventType.SessionStopped
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ActivityLog] shutdown entry failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopSources();
    }
}
