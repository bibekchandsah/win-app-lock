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
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
        [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ActivityLogStore _store;
    private readonly object _sync = new();

    private ActivityLogStatus _status = ActivityLogStatus.Stopped;
    private DateTimeOffset? _startedAtLocal;

    private bool _keyboardSubscribed;
    private readonly HashSet<uint> _keysDown = new();

    // Typed-text logging buffer: typed characters build one line, then the line is saved.
    private readonly object _typedLock = new();
    private readonly StringBuilder _typedLine = new();
    private DateTimeOffset _typedLineStartedUtc;
    private DateTimeOffset _typedLastKeyUtc;
    private string _typedWindowSignature = string.Empty;
    private string _typedApp = string.Empty;
    private string _typedTitle = string.Empty;
    // Finished typed lines wait here for the background writer. The keyboard hook only queues,
    // so a slow disk never delays typing. Stop waits until the queue is written.
    private Task _typedWriteChain = Task.CompletedTask;

    private Timer? _windowTimer;
    private Timer? _typedFlushTimer;
    private string _lastWindowSignature = string.Empty;
    private string _pendingWindowSignature = string.Empty;

    private static readonly object _promptLock = new();
    private static readonly List<nint> _sensitivePromptWindows = new();

    /// <summary>
    /// Marks the current foreground window as an AppLock password or lock prompt. Typed
    /// characters typed in that window are never saved while the prompt is open. Every other
    /// window, also AppLock's island, Note and Text tools, still logs keys and typed text.
    /// </summary>
    public static void EnterSensitivePrompt() => EnterSensitivePrompt(GetForegroundWindow());

    /// <summary>Marks one AppLock window (by its window handle) as a password or lock prompt.</summary>
    public static void EnterSensitivePrompt(nint windowHandle)
    {
        lock (_promptLock) _sensitivePromptWindows.Add(windowHandle);
    }

    public static void ExitSensitivePrompt()
    {
        lock (_promptLock)
        {
            if (_sensitivePromptWindows.Count > 0)
            {
                _sensitivePromptWindows.RemoveAt(_sensitivePromptWindows.Count - 1);
            }
        }
    }

    public static bool IsSensitivePromptActive
    {
        get { lock (_promptLock) return _sensitivePromptWindows.Count > 0; }
    }

    private CancellationTokenSource? _screenshotCts;
    private int _screenshotBusy;
    private bool _disposed;

    /// <summary>
    /// Apps whose windows are never recorded: password managers, the sign-in desktop and UAC
    /// prompts. AppLock's own windows (the island, the app window and its lock prompts) are
    /// recorded; only typed characters in its password prompts are skipped through
    /// <see cref="EnterSensitivePrompt"/>.
    /// </summary>
    private static readonly HashSet<string> SensitiveApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "KeePass", "KeePassXC", "1Password", "Bitwarden", "LastPass", "Dashlane",
        "LockApp", "LogonUI", "Winlogon", "ConsentUI", "CredentialUIBroker"
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> ProcessNames = new();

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
            if (Options.TypedTextLoggingEnabled) names.Add("Typed text");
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
            !Options.TypedTextLoggingEnabled &&
            !Options.AutomaticScreenshotsEnabled)
        {
            return (false, "Turn on at least one category first: active window, special keys, typed text or automatic screenshots.");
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
        if (Options.SpecialKeyLoggingEnabled || Options.TypedTextLoggingEnabled) InstallKeyboardHook();
        if (Options.TypedTextLoggingEnabled) StartTypedFlushTimer();
        if (Options.ActiveWindowLoggingEnabled) StartWindowTimer();
        if (Options.AutomaticScreenshotsEnabled) StartScreenshotScheduler();
    }

    private void StopSources()
    {
        // Stop new keys and timer ticks first, then save the open typed line.
        StopTypedFlushTimer();
        RemoveKeyboardHook();
        FlushTypedLine();
        // Wait until every queued typed line is on disk, so a stop never loses text.
        DrainTypedWrites();
        StopWindowTimer();
        StopScreenshotScheduler();

        lock (_sync)
        {
            _keysDown.Clear();
            _lastWindowSignature = string.Empty;
            _pendingWindowSignature = string.Empty;
        }

        lock (_typedLock)
        {
            _typedWindowSignature = string.Empty;
            _typedApp = string.Empty;
            _typedTitle = string.Empty;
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
        if (_keyboardSubscribed) return;

        try
        {
            // Shared with the PC Checker keyboard test (log.md section 3).
            LowLevelKeyboardHook.Instance.Subscribe(OnLowLevelKeyDown, OnLowLevelKeyUp);
            _keyboardSubscribed = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ActivityLog] keyboard hook error: {ex.Message}");
        }
    }

    private void RemoveKeyboardHook()
    {
        if (!_keyboardSubscribed) return;
        _keyboardSubscribed = false;
        try { LowLevelKeyboardHook.Instance.Unsubscribe(OnLowLevelKeyDown, OnLowLevelKeyUp); } catch { }
    }

    // Runs for every keystroke, so keep it tiny and never throw. Special-key names leave this
    // function only for allow-listed keys. Printed characters are stored only when the user
    // turns on typed-text logging, and never for sensitive windows.
    private void OnLowLevelKeyDown(uint vk, uint scanCode, bool extended, bool injected)
    {
        if (injected || Status != ActivityLogStatus.Recording) return;

        try
        {
            bool specialOn = Options.SpecialKeyLoggingEnabled;
            bool typedOn = Options.TypedTextLoggingEnabled;
            if (!specialOn && !typedOn) return;

            if (typedOn) OnTypedTextKey(vk, scanCode);
            if (!specialOn) return;

            bool repeat;
            lock (_sync)
            {
                repeat = !_keysDown.Add(vk);
            }

            if (repeat) return;

            string? shortcut = ActivityKeyMapper.MapShortcut(
                vk,
                extended,
                IsKeyDown(0x11) || IsKeyDown(0xA2) || IsKeyDown(0xA3),
                IsKeyDown(0x12) || IsKeyDown(0xA4) || IsKeyDown(0xA5),
                IsKeyDown(0x10) || IsKeyDown(0xA0) || IsKeyDown(0xA1),
                IsKeyDown(0x5B) || IsKeyDown(0x5C));

            if (shortcut is not null)
            {
                // Window lookup and disk work are queued off the input thread so typing never waits.
                QueueKeyRecord(new ActivityLogEntry
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    EventType = ActivityEventType.Shortcut,
                    Shortcut = shortcut
                }, GetForegroundWindow());
                return;
            }

            string? name = ActivityKeyMapper.MapSpecialKey(vk, scanCode, extended);
            if (name is not null)
            {
                QueueKeyRecord(new ActivityLogEntry
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    EventType = ActivityEventType.SpecialKey,
                    Key = name
                }, GetForegroundWindow());
            }
        }
        catch
        {
            // A hook must never throw into the input pipeline.
        }
    }

    private void OnLowLevelKeyUp(uint vk, uint scanCode, bool extended, bool injected)
    {
        lock (_sync) _keysDown.Remove(vk);
    }

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // Adds the app and window that is in front when the key was pressed, then saves the
    // entry. Keys with no window (desktop, sign-in, sensitive app) are not saved, so each
    // row in the readable log sits under its own window block. Keys pressed at an AppLock
    // lock prompt are saved too; only typed characters there are skipped.
    private void QueueKeyRecord(ActivityLogEntry entry, nint foregroundWindow)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (!TryGetWindowInfo(foregroundWindow, out string app, out string title)) return;

            entry.Application = app;
            entry.WindowTitle = title;
            _ = RecordAsync(entry);
        });
    }

    // True only for the window that hosts an open AppLock password or lock prompt. Typed
    // characters are never saved for that window. Other AppLock windows, such as the island
    // and its Note and Text tools, are saved normally.
    private static bool IsOwnPromptWindow(nint windowHandle)
    {
        if (windowHandle == nint.Zero) return false;
        lock (_promptLock) return _sensitivePromptWindows.Contains(windowHandle);
    }

    // ------------------------------------------------------------------ typed text (opt-in)

    /// <summary>Handles one key for typed-text logging. Only text for non-sensitive windows is kept.</summary>
    private void OnTypedTextKey(uint vk, uint scanCode)
    {
        bool ctrl = IsKeyDown(0x11) || IsKeyDown(0xA2) || IsKeyDown(0xA3);
        bool alt = IsKeyDown(0x12) || IsKeyDown(0xA4) || IsKeyDown(0xA5);
        bool win = IsKeyDown(0x5B) || IsKeyDown(0x5C);

        if (vk == 0x08) // Backspace is kept as a visible marker; it does not delete logged text.
        {
            if (!ctrl && !alt && !win) AppendTyped("[Backspace]");
            return;
        }

        if (vk == 0x0D) // Enter closes the current line.
        {
            if (!ctrl && !alt && !win) FlushTypedLine();
            return;
        }

        if (vk == 0x09 || vk == 0x1B) return; // Tab and Esc do not add text.
        if (win) return;

        string? text = TranslateKeyToText(vk, scanCode);
        if (!string.IsNullOrEmpty(text)) AppendTyped(text!);
    }

    /// <summary>Turns a virtual key into the character the foreground window would receive.</summary>
    private string? TranslateKeyToText(uint vk, uint scanCode)
    {
        try
        {
            uint scan = scanCode != 0 ? scanCode : MapVirtualKeyW(vk, 0);
            byte[] state = new byte[256];

            bool shift = IsKeyDown(0x10) || IsKeyDown(0xA0) || IsKeyDown(0xA1);
            if (shift) { state[0x10] = 0x80; state[0xA0] = 0x80; state[0xA1] = 0x80; }

            bool ctrl = IsKeyDown(0x11) || IsKeyDown(0xA2) || IsKeyDown(0xA3);
            if (ctrl) { state[0x11] = 0x80; state[0xA2] = 0x80; state[0xA3] = 0x80; }

            bool alt = IsKeyDown(0x12) || IsKeyDown(0xA4) || IsKeyDown(0xA5);
            if (alt) { state[0x12] = 0x80; state[0xA4] = 0x80; state[0xA5] = 0x80; }

            if ((GetAsyncKeyState(0x14) & 1) != 0) state[0x14] = 1; // CapsLock toggled on.

            nint hwnd = GetForegroundWindow();
            uint fgThread = hwnd != nint.Zero ? GetWindowThreadProcessId(hwnd, out _) : 0;
            IntPtr layout = GetKeyboardLayout(fgThread);

            var buffer = new StringBuilder(8);
            // 0x4 = do not change the keyboard state (safe for dead keys and other apps).
            int count = ToUnicodeEx(vk, scan, state, buffer, buffer.Capacity, 0x4, layout);
            if (count <= 0) return null;

            string text = buffer.ToString(0, Math.Min(count, buffer.Length));
            foreach (char ch in text)
            {
                // Shortcuts arrive as control characters; they are not text.
                if (char.IsControl(ch)) return null;
            }
            return text;
        }
        catch
        {
            return null;
        }
    }

    private void StartTypedFlushTimer()
    {
        _typedFlushTimer ??= new Timer(OnTypedFlushTick, null, 1000, 1000);
    }

    private void StopTypedFlushTimer()
    {
        _typedFlushTimer?.Dispose();
        _typedFlushTimer = null;
    }

    // Saves a line after 5 seconds of no typing, so text is not held in memory until the
    // next key, window change or stop.
    private void OnTypedFlushTick(object? state)
    {
        if (_disposed || Status != ActivityLogStatus.Recording) return;

        try
        {
            lock (_typedLock)
            {
                if (_typedLine.Length > 0 && DateTimeOffset.UtcNow - _typedLastKeyUtc >= TimeSpan.FromSeconds(5))
                {
                    FlushTypedLineLocked();
                }
            }
        }
        catch
        {
            // The timer must never crash the app.
        }
    }

    private void AppendTyped(string token)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (!EnsureTypedWindow()) return;

        var now = DateTimeOffset.UtcNow;
        lock (_typedLock)
        {
            // A pause of 5 seconds starts a new line, so old text is not mixed with new text.
            if (_typedLine.Length > 0 && now - _typedLastKeyUtc > TimeSpan.FromSeconds(5))
            {
                FlushTypedLineLocked();
            }

            if (_typedLine.Length == 0) _typedLineStartedUtc = now;
            _typedLine.Append(token);
            _typedLastKeyUtc = now;

            if (_typedLine.Length >= 500) FlushTypedLineLocked();
        }
    }

    /// <summary>
    /// Finds the app and window title for typed text. Returns false for sensitive windows
    /// (password managers, sign-in, UAC) and for AppLock's own password prompt; nothing is
    /// saved for those. Typing in other apps keeps logging while a prompt is open.
    /// </summary>
    private bool EnsureTypedWindow()
    {
        nint hwnd = GetForegroundWindow();
        if (!TryGetWindowInfo(hwnd, out string app, out string title))
        {
            FlushTypedLine();
            return false;
        }

        if (IsOwnPromptWindow(hwnd))
        {
            FlushTypedLine();
            return false;
        }

        string signature = app + "\u001F" + title;
        lock (_typedLock)
        {
            if (!string.Equals(signature, _typedWindowSignature, StringComparison.Ordinal))
            {
                // The window changed: close the old line and start a new one for this window.
                FlushTypedLineLocked();
                _typedWindowSignature = signature;
                _typedApp = app;
                _typedTitle = title;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns the app name and window title for a window handle. Returns false when there is
    /// no window, the process is gone, or the app is on the sensitive list.
    /// </summary>
    private static bool TryGetWindowInfo(nint hwnd, out string app, out string title)
    {
        app = string.Empty;
        title = string.Empty;
        if (hwnd == nint.Zero) return false;

        uint pid;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0) return false;

        if (!TryGetProcessName(pid, out string name)) return false;
        if (string.IsNullOrWhiteSpace(name) || SensitiveApps.Contains(name)) return false;

        var buffer = new StringBuilder(512);
        int length = GetWindowTextW(hwnd, buffer, buffer.Capacity);
        string windowTitle = length > 0 ? buffer.ToString(0, length).Trim() : string.Empty;
        if (windowTitle.Length > 200) windowTitle = windowTitle[..200];
        if (windowTitle.Length == 0) windowTitle = name;

        app = name;
        title = windowTitle;
        return true;
    }

    // Process names rarely change, so the name is cached per process id. This keeps the
    // work off the input thread cheap when a key or window change is sampled.
    private static bool TryGetProcessName(uint pid, out string name)
    {
        if (ProcessNames.TryGetValue(pid, out string? cached) && cached.Length > 0)
        {
            name = cached;
            return true;
        }

        try
        {
            name = Process.GetProcessById((int)pid).ProcessName;
        }
        catch
        {
            name = string.Empty;
            return false;
        }

        if (string.IsNullOrWhiteSpace(name)) return false;
        if (ProcessNames.Count > 256) ProcessNames.Clear();
        ProcessNames[pid] = name;
        return true;
    }

    private void FlushTypedLine()
    {
        lock (_typedLock) FlushTypedLineLocked();
    }

    // Caller holds _typedLock. Writes the finished line synchronously so a stop never loses text.
    private void FlushTypedLineLocked()
    {
        if (_typedLine.Length == 0) return;

        string text = _typedLine.ToString().TrimEnd();
        _typedLine.Clear();
        if (text.Length == 0 || string.IsNullOrEmpty(_typedApp)) return;

        var entry = new ActivityLogEntry
        {
            TimestampUtc = _typedLineStartedUtc,
            EventType = ActivityEventType.TypedText,
            Application = _typedApp,
            WindowTitle = _typedTitle,
            Text = text.Length > 2000 ? text[..2000] : text
        };

        if (!ActivityKeyAllowList.IsValid(entry)) return;

        // The hook thread only queues the entry. One background write at a time keeps the
        // same order as typing, and the disk work stays off the input thread.
        _typedWriteChain = _typedWriteChain.ContinueWith(
            _ => WriteTypedEntry(entry),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    // Runs on a background thread. Appends one finished typed line to the log files.
    private void WriteTypedEntry(ActivityLogEntry entry)
    {
        try
        {
            // AppendSync writes the JSONL entry and the readable day file in one place.
            _store.AppendSync(entry);
            EntryAdded?.Invoke(this, entry);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ActivityLog] typed text write failed: {ex.Message}");
        }
    }

    // Waits until every queued typed line is written. Caller must hold no lock.
    private void DrainTypedWrites()
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            Task pending;
            lock (_typedLock) pending = _typedWriteChain;

            TimeSpan left = deadline - DateTime.UtcNow;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            try { pending.Wait(left); } catch { }

            lock (_typedLock)
            {
                if (ReferenceEquals(pending, _typedWriteChain) && pending.IsCompleted) return;
            }

            if (DateTime.UtcNow >= deadline) return;
        }
    }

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
            if (!TryGetWindowInfo(GetForegroundWindow(), out string app, out string title)) return;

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
    /// Takes one screenshot of all connected displays in one image and saves it locally.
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

                    using Bitmap bitmap = ScreenCapture.CaptureAllDisplays();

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

            if (!TryGetProcessName(pid, out string app)) return false;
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
