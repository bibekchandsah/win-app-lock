using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using AppLock.Models.Vault;

namespace AppLock.Services.Vault;

/// <summary>
/// Monitors triggers that require automatic vault locking:
/// - System and user idle timeout (IdleService)
/// - PC lock and remote disconnect (SessionSwitch)
/// - System suspend/sleep/hibernate (PowerModeChanged)
/// - Window minimized/hidden for N minutes
/// - Application exit
/// - Emergency hotkey (Ctrl+Alt+L)
/// - Vault volume / drive disconnection
/// </summary>
public sealed class VaultAutoLockService : IDisposable
{
    private readonly VaultSessionManager _sessionManager;
    private Timer? _checkTimer;
    private long _minimizedStartTicks;
    private bool _isDisposed;

    public VaultAutoLockService(VaultSessionManager sessionManager)
    {
        _sessionManager = sessionManager;
    }

    public void Start()
    {
        if (_checkTimer != null) return;

        // Check triggers every 5 seconds
        _checkTimer = new Timer(OnCheckTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        try
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"Could not hook SystemEvents: {ex.Message}");
        }

        LogService.LogAction("Vault", "VaultAutoLockService started.");
    }

    public void Stop()
    {
        _checkTimer?.Dispose();
        _checkTimer = null;

        try
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
        catch { }

        LogService.LogAction("Vault", "VaultAutoLockService stopped.");
    }

    public void OnWindowMinimized()
    {
        Interlocked.CompareExchange(ref _minimizedStartTicks, Environment.TickCount64, 0);
    }

    public void OnWindowRestored()
    {
        Interlocked.Exchange(ref _minimizedStartTicks, 0);
    }

    /// <summary>
    /// Called directly from MainWindow's Win32 message loop (WM_WTSSESSION_CHANGE) because
    /// SystemEvents.SessionSwitch does not always fire reliably in WinUI 3 apps.
    /// </summary>
    public void NotifySessionLock(string reason = "session lock")
    {
        if (!ServiceContainer.Settings.Vault.LockOnPcLock) return;
        if (_sessionManager.GetAllSessions().Count == 0) return;

        LogService.LogAction("Vault", $"PC lock/disconnect detected ({reason}). Locking all vaults.");
        try { _ = TempOpenService.CloseAllSessionsAsync(); } catch { }
        _sessionManager.LockAll();
    }

    /// <summary>
    /// Called directly from MainWindow's Win32 message loop (WM_POWERBROADCAST / PBT_APMSUSPEND).
    /// </summary>
    public void NotifySystemSuspend()
    {
        if (!ServiceContainer.Settings.Vault.LockOnPcLock) return;
        if (_sessionManager.GetAllSessions().Count == 0) return;

        LogService.LogAction("Vault", "System entering suspend/sleep. Locking all vaults.");
        try { _ = TempOpenService.CloseAllSessionsAsync(); } catch { }
        _sessionManager.LockAll();
    }

    public async Task EmergencyLockAllAsync()
    {
        LogService.LogAction("Vault", "Emergency lock triggered: wiping temp files and locking all vaults immediately.");

        // 1. Close and wipe all active temp sessions
        await TempOpenService.CloseAllSessionsAsync();

        // 2. Lock all vault sessions (which zeroes keys, closes lock files)
        _sessionManager.LockAll();
    }

    public void OnAppExit()
    {
        var settings = ServiceContainer.Settings.Vault;
        if (settings.LockOnExit)
        {
            try
            {
                // Run on a threadpool thread with a bounded timeout to avoid deadlocking
                // the UI SynchronizationContext during MainWindow_ActualClose.
                Task.Run(async () =>
                {
                    try { await TempOpenService.CloseAllSessionsAsync().ConfigureAwait(false); } catch { }
                }).Wait(TimeSpan.FromSeconds(2));
            }
            catch { }

            try { _sessionManager.LockAll(); } catch { }
            try { LogService.LogAction("Vault", "All vaults locked on application exit."); } catch { }
        }
    }

    private void OnCheckTick(object? state)
    {
        if (_isDisposed) return;

        try
        {
            var openSessions = _sessionManager.GetAllSessions();
            if (openSessions.Count == 0) return;

            var settings = ServiceContainer.Settings.Vault;

            // 1. Sync minimized/hidden state directly from MainWindow (catches minimize-to-tray
            //    where Win32 sends SW_HIDE instead of WM_SIZE/SIZE_MINIMIZED).
            if (App.MainWindowInstance is MainWindow mainWin)
            {
                if (mainWin.IsMinimizedOrHidden)
                    OnWindowMinimized();
                else
                    OnWindowRestored();
            }

            long minStart = Interlocked.Read(ref _minimizedStartTicks);
            if (minStart > 0 && settings.LockOnMinimizeMinutes > 0)
            {
                var minMinutes = (Environment.TickCount64 - minStart) / 60000.0;
                if (minMinutes >= settings.LockOnMinimizeMinutes)
                {
                    LogService.LogAction("Vault", $"Auto-locking all vaults after {minMinutes:F1} min minimized/hidden.");
                    Interlocked.Exchange(ref _minimizedStartTicks, 0);
                    _sessionManager.LockAll();
                    return;
                }
            }

            // 2. Check idle time and drive reachability per vault
            double currentIdleMinutes = IdleService.CurrentIdleMinutes;

            foreach (var session in openSessions)
            {
                // Drive disconnected check
                if (!Directory.Exists(session.VaultPath))
                {
                    LogService.LogAction("Vault", $"Auto-locking vault '{session.VaultName}' because vault path is missing or disconnected.");
                    _sessionManager.Lock(session.VaultId);
                    continue;
                }

                // Idle timeout check
                var reg = settings.Vaults.FirstOrDefault(v => v.Id == session.VaultId);
                int thresholdMinutes = reg?.AutoLockMinutes ?? settings.DefaultAutoLockMinutes;

                if (thresholdMinutes > 0 && currentIdleMinutes >= thresholdMinutes)
                {
                    LogService.LogAction("Vault", $"Auto-locking vault '{session.VaultName}' after {currentIdleMinutes:F1}m idle (threshold: {thresholdMinutes}m).");
                    _sessionManager.Lock(session.VaultId);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"AutoLock check error: {ex.Message}");
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        var settings = ServiceContainer.Settings.Vault;
        if (!settings.LockOnPcLock) return;

        if (e.Reason == SessionSwitchReason.SessionLock ||
            e.Reason == SessionSwitchReason.RemoteDisconnect ||
            e.Reason == SessionSwitchReason.ConsoleDisconnect)
        {
            LogService.LogAction("Vault", $"PC lock/disconnect detected ({e.Reason}). Locking all vaults.");
            _sessionManager.LockAll();
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        var settings = ServiceContainer.Settings.Vault;
        if (!settings.LockOnPcLock) return;

        if (e.Mode == PowerModes.Suspend)
        {
            LogService.LogAction("Vault", "System entering suspend/sleep. Locking all vaults.");
            _sessionManager.LockAll();
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Stop();
    }
}
