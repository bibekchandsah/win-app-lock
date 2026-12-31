using Microsoft.UI.Xaml;

namespace AppLock;

public partial class App : Application
{
    /// <summary>Static reference to the main window — used by RestartAsAdminButton_Click to hide before Environment.Exit.</summary>
    public static Window? MainWindowInstance { get; private set; }

    private MainWindow? _mainWindow;

    public App()
    {
        this.UnhandledException += (s, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[CRITICAL] Unhandled Exception: {e.Message}");
            System.Diagnostics.Debug.WriteLine(e.Exception);

            // A crash must not close grouped windows with the app.
            try { AppLock.Services.TabGroups.TabGroupManager.Shared.RestoreAllAndStop(); } catch { }

            // Handled exceptions would otherwise leave the window half-built with no trace of why.
            try
            {
                var dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "Logs");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Message}\r\n{e.Exception}\r\n\r\n");
            }
            catch { }

            e.Handled = true;
        };
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Window Island (Native Composition) spike: no main window, runs native composition notch
        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--window-island-spike", StringComparison.OrdinalIgnoreCase)))
        {
            WindowIsland.Host.WindowIslandHost.Instance.Start(ignoreEnabledSetting: true, useDedicatedThread: false);
            return;
        }

        // Refresh a Run entry written by an older build so the next sign-in opens in the tray.
        AppLock.Services.ServiceContainer.StartupService.UpdateStartupCommandLine();

        // Recover any windows left reparented by a previous unclean shutdown.
        AppLock.Services.TabGroups.PanicRestoreService.Shared.RecoverFromCrashManifestIfPresent();

        // Start Tab Groups right away when it was left enabled in the last session.
        AppLock.Services.TabGroups.TabGroupManager.Shared.EnsureStarted();

        // Always restore reparented windows on clean exit or unhandled crash.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { AppLock.Services.TabGroups.PanicRestoreService.Shared.RestoreAllWindows(); } catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            try { AppLock.Services.TabGroups.PanicRestoreService.Shared.RestoreAllWindows(); } catch { }
        };

        // Check for command-line arguments (--minimized for startup)
        var cmdArgs = Environment.GetCommandLineArgs();
        var startMinimized = cmdArgs.Any(arg => arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase) || 
                                                  arg.Equals("--startup", StringComparison.OrdinalIgnoreCase));

        _mainWindow = new MainWindow(startMinimized);
        MainWindowInstance = _mainWindow;

        // Activate so the XAML tree is realized, then hide before the message loop runs — an
        // autostart launch ends up showing only the tray icon.
        _mainWindow.Activate();

        // Activating before the services below start left a large black window on screen until
        // the first XAML frame was composed. Keep it hidden and reveal it once startup is done.
        _mainWindow.HideImmediately();

        // Auto-start logging must run at launch. The app often starts minimized in the tray, so
        // it must not wait for the unlock prompt.
        AppLock.Services.ServiceContainer.TryAutoStartActivityLog();

        if (startMinimized)
        {
            System.Diagnostics.Debug.WriteLine("[App] Started minimized (startup mode)");
        }

        // Apply process tamper protection & launch independent watchdog after window is up
        AppLock.Services.ProcessProtectionService.ProtectCurrentProcess();
        AppLock.Services.ProcessProtectionService.StartWatchdog();

        // Publish every virtual camera at startup. They use system lifetime, so other apps
        // (WhatsApp, browsers, meeting apps) can open them even when AppLock is closed.
        _ = AppLock.Camera.Virtual.VirtualCameraHostService.Instance.PublishAllCamerasAsync();

        // Start clipboard monitor if enabled
        if (AppLock.Services.ServiceContainer.Settings.Clipboard.Enabled)
        {
            AppLock.Services.ServiceContainer.ClipboardMonitor.Start();
        }

        // Wire clipboard global hotkey to popup window
        AppLock.Services.ServiceContainer.ClipboardMonitor.HotkeyTriggered += (s, e) =>
        {
            if (AppLock.Services.ServiceContainer.ClipboardMonitor.IsSessionLocked)
            {
                return;
            }

            _mainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                AppLock.Views.ClipboardPopupWindow.Toggle();
            });
        };

        // Initialize Volume Mixer overlay
        if (_mainWindow?.DispatcherQueue != null)
        {
            // First and on its own: the auto-mute schedule must run from startup, whether or not the overlay
            // can be created and whether or not the user ever opens the Volume Mixer page.
            try
            {
                AppLock.Services.ServiceContainer.InitializeMuteSchedule(_mainWindow.DispatcherQueue);
            }
            catch (Exception muteEx)
            {
                System.Diagnostics.Debug.WriteLine($"[App] Mute schedule init failed: {muteEx.Message}");
            }

            // Milestone 6: the Wi-Fi restore timer, the offline Wi-Fi schedule and the microphone lock run
            // from startup, so a remote time limit or a locked microphone never depends on an open page.
            try
            {
                AppLock.Services.ServiceContainer.InitializeDeviceGuards();
            }
            catch (Exception guardEx)
            {
                System.Diagnostics.Debug.WriteLine($"[App] Device guard init failed: {guardEx.Message}");
            }

            AppLock.Services.ServiceContainer.InitializeVolumeMixer(_mainWindow.DispatcherQueue);
            AppLock.Services.ServiceContainer.InitializeNotificationCustomizer();
            AppLock.Services.ServiceContainer.InitializeLockKeyIndicator(_mainWindow.DispatcherQueue);
            AppLock.Services.ServiceContainer.InitializeSpeedMeter(_mainWindow.DispatcherQueue);
            AppLock.Services.ServiceContainer.PortWatchService.SetDispatcherQueue(_mainWindow.DispatcherQueue);
            if (AppLock.Services.ServiceContainer.Settings.ListeningPorts.WatchNewPorts)
            {
                AppLock.Services.ServiceContainer.PortWatchService.Start();
            }

            // Run Web Filter startup check / fail-safe repair
            try
            {
                AppLock.Services.ServiceContainer.WebFilterService.CheckStartupRepair();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[App] WebFilter startup check failed: {ex.Message}");
            }
        }

        // Wire session lock change to dismiss popup immediately on lock screen
        AppLock.Services.ServiceContainer.ClipboardMonitor.SessionLockChanged += (s, isLocked) =>
        {
            if (isLocked)
            {
                _mainWindow?.DispatcherQueue.TryEnqueue(() =>
                {
                    AppLock.Views.ClipboardPopupWindow.Instance.HidePopup();
                });
            }
        };

        // Wire clipboard UIPI fallback toast
        AppLock.Services.ServiceContainer.ClipboardPasteService.FallbackToastRequested += (s, msg) =>
        {
            _mainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                AppLock.Views.ClipboardToastWindow.ShowToast(msg);
            });
        };

        // Automatically apply tamper & delete protection to all existing vaults that have it enabled
        _ = Task.Run(() =>
        {
            try
            {
                AppLock.Services.Vault.VaultProtectionService.ApplyProtectionToAllEnabledVaults();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Startup] Vault tamper protection apply failed: {ex.Message}");
            }
        });

        // Automatically repair BitLocker scheduled task path if app was updated or moved
        if (AppLock.Services.ServiceContainer.BitLockerSupportService.IsSupported &&
            AppLock.Services.ServiceContainer.BitLockerSupportService.IsElevated)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var repaired = await AppLock.Services.ServiceContainer.StartupTaskService.RepairIfNeededAsync();
                    if (repaired)
                    {
                        AppLock.Services.BitLocker.BitLockerLogger.Log("Auto-repaired BitLocker startup task executable path.");
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Startup] BitLocker task auto-repair failed: {ex.Message}");
                }
            });
        }

        // BitLocker auto-unlock on launch if enabled
        if (AppLock.Services.ServiceContainer.Settings.BitLockerAutoUnlockOnAppOpen &&
            AppLock.Services.ServiceContainer.BitLockerSupportService.IsSupported)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);

                var bitLocker = AppLock.Services.ServiceContainer.BitLockerService;
                var drives = await bitLocker.GetDrivesAsync();
                var savedPasswords = await AppLock.Services.ServiceContainer.SavedPasswordStore.GetAllAsync();
                var settings = AppLock.Services.ServiceContainer.Settings;

                bool hasLocked = drives.Any(d =>
                    d.LockStatus == AppLock.Models.LockStatus.Locked &&
                    (settings.BitLockerAutoUnlockVolumeGuids.Count == 0 ||
                     (!string.IsNullOrEmpty(d.VolumeGuid) && settings.BitLockerAutoUnlockVolumeGuids.Contains(d.VolumeGuid, StringComparer.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(d.DriveLetter) && settings.BitLockerAutoUnlockVolumeGuids.Contains(d.DriveLetter, StringComparer.OrdinalIgnoreCase))) &&
                    savedPasswords.Any(p => p.IsValid && (
                        (!string.IsNullOrEmpty(d.VolumeGuid) && string.Equals(p.VolumeGuid, d.VolumeGuid, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(d.DriveLetter) && string.Equals(p.DriveLetter, d.DriveLetter, StringComparison.OrdinalIgnoreCase)))));

                if (!hasLocked) return;

                if (AppLock.Services.ServiceContainer.Settings.BitLockerRequireHelloOnAppStart)
                {
                    _mainWindow?.DispatcherQueue.TryEnqueue(async () =>
                    {
                        int retries = 0;
                        while (_mainWindow?.Content?.XamlRoot == null && retries++ < 25)
                        {
                            await Task.Delay(200);
                        }

                        if (_mainWindow?.Content?.XamlRoot != null)
                        {
                            var auth = await AppLock.Services.BitLocker.BitLockerSecurityGate.EnsureAuthenticatedAsync(_mainWindow.Content.XamlRoot);
                            if (auth)
                            {
                                await AppLock.Services.ServiceContainer.AutoUnlockService.UnlockEligibleDrivesAsync(showNotifications: true);
                            }
                        }
                    });
                }
                else
                {
                    await AppLock.Services.ServiceContainer.AutoUnlockService.UnlockEligibleDrivesAsync(showNotifications: true);
                }
            });
        }

        // Everything is created; let the message loop paint the first frame before showing again.
        if (!startMinimized)
        {
            _mainWindow?.DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => _mainWindow.RevealAfterStartup());
        }
    }

    public Window? FindMainWindow()
    {
        return _mainWindow;
    }
}
