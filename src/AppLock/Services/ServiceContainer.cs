using System.Collections.Generic;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services.VolumeMixer;
using AppLock.Services.WebFilter;
using AppLock.Sync.Auth;
using AppLock.Sync.Commands;
using AppLock.Sync.Crypto;
using AppLock.Sync.Devices;
using AppLock.Sync.Engine;
using AppLock.Sync.Modules;
using AppLock.Sync.Rtdb;
using AppLock.WindowIsland.Modules.Controls;

namespace AppLock.Services;

/// <summary>
/// Simple service container to share service instances across the app
/// </summary>
public static class ServiceContainer
{
    private static SettingsStore? _settingsStore;
    private static AppSettings? _settings;
    private static AuthService? _authService;
    private static LockManager? _lockManager;
    private static OverlayManager? _overlayManager;
    private static WindowEnumerator? _windowEnumerator;
    private static WindowPicker? _windowPicker;
    private static HotkeyService? _hotkeyService;
    private static IdleService? _idleService;
    private static StartupService? _startupService;
    private static HelloService? _helloService;
    private static TrayService? _trayService;
    private static ThumbnailService? _thumbnailService;
    private static UwpWindowResolver? _uwpWindowResolver;
    private static DisplayHelper? _displayHelper;
    private static WindowEventMonitor? _windowEventMonitor;
    private static LocalizationService? _localizationService;
    private static NotificationService? _notificationService;
    private static SelfDisciplineService? _selfDisciplineService;
    private static AppLock.Services.ScreenTime.ScreenTimeService? _screenTimeService;
    private static AppLock.Services.BitLocker.BitLockerSupportService? _bitLockerSupportService;
    private static AppLock.Services.BitLocker.BitLockerService? _bitLockerService;
    private static AppLock.Services.BitLocker.VolumeWatcher? _volumeWatcher;
    private static AppLock.Services.BitLocker.SavedPasswordStore? _savedPasswordStore;
    private static AppLock.Services.BitLocker.StartupTaskService? _startupTaskService;
    private static AppLock.Services.BitLocker.BitLockerAutoUnlockService? _autoUnlockService;
    private static AppLock.Services.Brightness.BrightnessHotkeyManager? _brightnessHotkeyManager;
    private static AppLock.Services.Brightness.BrightnessService? _brightnessService;
    private static AppLock.Services.EyeCare.EyeCareScheduler? _eyeCareScheduler;
    private static AppLock.Services.EyeCare.EyeCareOverlayService? _eyeCareOverlayService;
    private static ClipboardStore? _clipboardStore;
    private static ClipboardMonitor? _clipboardMonitor;
    private static ClipboardPasteService? _clipboardPasteService;
    private static ClipboardExportService? _clipboardExportService;
    private static AppLock.Services.RingLight.RingLightService? _ringLightService;
    private static AppLock.Services.VolumeMixer.VolumeOverlayService? _volumeOverlayService;
    private static AppLock.Services.VolumeMixer.VolumeMixerHotkeyManager? _volumeMixerHotkeyManager;
    private static AppLock.Services.VolumeMixer.MuteScheduleService? _muteScheduleService;
    private static AppLock.Services.VolumeMixer.MicrophoneVolumeLockService? _microphoneVolumeLockService;
    private static AppLock.Services.Notifications.NotificationCustomizerService? _notificationCustomizerService;
    private static KeyboardService? _keyboardService;
    private static ViewModels.KeyboardViewModel? _keyboardViewModel;
    private static LockKeyIndicatorService? _lockKeyIndicatorService;
    private static AppLock.Services.SpeedMeter.SpeedMeterService? _speedMeterService;
    private static AppLock.Services.Network.NetworkScannerService? _networkScannerService;
    private static AppLock.Services.Firewall.PortWatchService? _portWatchService;
    private static AppLock.Services.Vault.VaultSessionManager? _vaultSessionManager;
    private static AppLock.Services.Vault.VaultAutoLockService? _vaultAutoLockService;
    private static WebFilterListService? _webFilterListService;
    private static WebFilterLogService? _webFilterLogService;
    private static WebFilterFirewallService? _webFilterFirewallService;
    private static BrowserPolicyService? _browserPolicyService;
    private static VpnAndProxyDetector? _vpnAndProxyDetector;
    private static WebFilterService? _webFilterService;
    private static SyncAuthService? _syncAuth;

    public static AppLock.Services.Vault.VaultSessionManager VaultSessionManager
    {
        get
        {
            if (_vaultSessionManager == null)
            {
                _vaultSessionManager = new AppLock.Services.Vault.VaultSessionManager();
            }
            return _vaultSessionManager;
        }
    }

    public static AppLock.Services.Vault.VaultAutoLockService VaultAutoLockService
    {
        get
        {
            if (_vaultAutoLockService == null)
            {
                _vaultAutoLockService = new AppLock.Services.Vault.VaultAutoLockService(VaultSessionManager);
                _vaultAutoLockService.Start();
            }
            return _vaultAutoLockService;
        }
    }

    public static NotificationService NotificationService
    {
        get
        {
            if (_notificationService == null)
            {
                _notificationService = new NotificationService();
            }
            return _notificationService;
        }
    }

    public static LocalizationService LocalizationService
    {
        get
        {
            if (_localizationService == null)
            {
                _localizationService = new LocalizationService(Settings.Language);
            }
            return _localizationService;
        }
    }

    public static SettingsStore SettingsStore
    {
        get
        {
            if (_settingsStore == null)
            {
                _settingsStore = new SettingsStore();
            }
            return _settingsStore;
        }
    }

    /// <summary>
    /// The Web Filter block-list pipeline. Created on first use so loading and compiling the bundled
    /// lists never slows down app startup.
    /// </summary>
    public static WebFilterListService WebFilterListService
    {
        get
        {
            if (_webFilterListService == null)
            {
                _webFilterListService = new WebFilterListService(Settings, SettingsStore.Save);
            }
            return _webFilterListService;
        }
    }

    public static WebFilterLogService WebFilterLogService
    {
        get
        {
            if (_webFilterLogService == null)
            {
                _webFilterLogService = new WebFilterLogService(Settings);
            }
            return _webFilterLogService;
        }
    }

    public static WebFilterFirewallService WebFilterFirewallService =>
        _webFilterFirewallService ??= new WebFilterFirewallService();

    public static BrowserPolicyService BrowserPolicyService =>
        _browserPolicyService ??= new BrowserPolicyService();

    public static VpnAndProxyDetector VpnAndProxyDetector =>
        _vpnAndProxyDetector ??= new VpnAndProxyDetector();

    public static WebFilterService WebFilterService
    {
        get
        {
            if (_webFilterService == null)
            {
                _webFilterService = new WebFilterService(
                    Settings,
                    SettingsStore.Save,
                    WebFilterListService,
                    logService: WebFilterLogService,
                    firewallService: WebFilterFirewallService,
                    browserPolicyService: BrowserPolicyService,
                    vpnDetector: VpnAndProxyDetector);
            }
            return _webFilterService;
        }
    }

    public static AppSettings Settings
    {
        get
        {
            if (_settings == null)
            {
                _settings = SettingsStore.Load();
            }
            return _settings;
        }
    }

    /// <summary>
    /// The Sync add-on's Firebase session. Created on first use; reading the DPAPI blob is cheap and
    /// happens in the constructor, so the Others card can show the saved account immediately.
    /// The refresh token is never written to settings.json.
    /// </summary>
    public static SyncAuthService SyncAuth
    {
        get
        {
            if (_syncAuth == null)
            {
                _syncAuth = new SyncAuthService(
                    SyncConfigStore.Load(),
                    persistDisplay: (signedIn, email, uid) =>
                    {
                        Settings.Sync.SignedIn = signedIn;
                        Settings.Sync.AccountEmail = email;
                        Settings.Sync.AccountUid = uid;
                        SettingsStore.Save(Settings);
                    });
            }
            return _syncAuth;
        }
    }

    private static SyncDeviceService? _syncDevice;
    private static SyncCryptoService? _syncCrypto;

    /// <summary>
    /// The Sync Master Key store. The key is protected with DPAPI and created on first use; nothing is
    /// uploaded here, so reading it is safe.
    /// </summary>
    public static SyncCryptoService SyncCrypto => _syncCrypto ??= new SyncCryptoService();

    /// <summary>
    /// Device registration and presence. It reuses the auth service's ID token for every request and is
    /// inert while signed out or when no Firebase project is configured.
    /// </summary>
    public static SyncDeviceService SyncDevice
    {
        get
        {
            if (_syncDevice == null)
            {
                var config = SyncConfigStore.Load();
                var endpoint = config.DatabaseRestUri;

                IRtdbClient rtdb = endpoint is null
                    ? new UnavailableRtdbClient()
                    : new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync);

                _syncDevice = new SyncDeviceService(
                    rtdb,
                    Settings.Sync,
                    () => SettingsStore.Save(Settings),
                    (path, name) => SyncEnvelopeCipher.EncryptString(
                        SyncCrypto.DeriveDataKey(), name, path, SyncEnvelope.CurrentVersion));

                SyncAuth.StateChanged += (_, _) => _syncDevice?.SetPresenceFor(SyncAuth);
            }

            return _syncDevice;
        }
    }

    private static SyncEngine? _syncEngine;

    /// <summary>
    /// Plain-state sync: battery, performance (only while a dashboard is open), radios, brightness and
    /// speaker volume. Created once and started or stopped whenever the account or the linked device
    /// changes, so it is always inert while signed out.
    /// </summary>
    public static SyncEngine SyncEngine
    {
        get
        {
            if (_syncEngine == null)
            {
                var config = SyncConfigStore.Load();
                IRtdbClient rtdb = config.DatabaseRestUri is { } endpoint
                    ? new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync)
                    : new UnavailableRtdbClient();

                var appData = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "AppLock");

                _syncEngine = new SyncEngine(
                    rtdb,
                    () => Settings.Sync,
                    CreateSyncModules(),
                    new UploadQueue(System.IO.Path.Combine(appData, "sync-queue.json")),
                    new DataUsage(System.IO.Path.Combine(appData, "sync-usage.json")),
                    message => System.Diagnostics.Debug.WriteLine($"[Sync] {message}"));

                SyncAuth.StateChanged += (_, _) => ApplySyncState();
                SyncDevice.StateChanged += (_, _) => ApplySyncState();
            }

            return _syncEngine;
        }
    }

    private static CommandProcessor? _syncCommands;

    /// <summary>
    /// The command pipeline (spec 9). It listens whenever this PC is signed in and linked; the master
    /// switch, Pause, per-class policy, tiers, proofs, rate limits and replay protection all live on
    /// this PC and are re-read for every command.
    /// </summary>
    public static CommandProcessor SyncCommands
    {
        get
        {
            if (_syncCommands == null)
            {
                var config = SyncConfigStore.Load();
                IRtdbClient rtdb = config.DatabaseRestUri is { } endpoint
                    ? new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync)
                    : new UnavailableRtdbClient();

                SyncCommandCatalog.EnsureDefaults(Settings.Sync);

                _syncCommands = new CommandProcessor(
                    rtdb,
                    () => Settings.Sync,
                    () => SettingsStore.Save(Settings),
                    ReadCommandKey,
                    SyncDevice.Clock,
                    CreateCommandExecutors(),
                    message => System.Diagnostics.Debug.WriteLine($"[Sync] {message}"));

                SyncAuth.StateChanged += (_, _) => ApplySyncState();
                SyncDevice.StateChanged += (_, _) => ApplySyncState();
            }

            return _syncCommands;
        }
    }

    /// <summary>
    /// The command key exists only once the Sync passphrase has created the master key. Until then a
    /// T2/T3 command is refused instead of quietly trusted.
    /// </summary>
    private static byte[]? ReadCommandKey()
    {
        var crypto = SyncCrypto;
        if (!crypto.IsUnlocked && !crypto.TryLoadMasterKey()) return null;

        return crypto.DeriveCommandKey();
    }

    private static IReadOnlyDictionary<string, ICommandExecutor> CreateCommandExecutors() =>
        new Dictionary<string, ICommandExecutor>
        {
            [SyncCommandCatalog.PowerClass] = new PowerCommandExecutor(
                () =>
                {
                    WindowIslandControlsService.LockComputer();
                    return Task.CompletedTask;
                },
                () =>
                {
                    WindowIslandControlsService.SleepComputer();
                    return Task.CompletedTask;
                }),
            [SyncCommandCatalog.DisplayClass] = new DisplayCommandExecutor(SetRemoteBrightnessAsync),
            [SyncCommandCatalog.AudioClass] = new AudioCommandExecutor(SetRemoteVolumeAsync),
        };

    private static async Task<bool> SetRemoteBrightnessAsync(int percent, System.Threading.CancellationToken ct)
    {
        try
        {
            var service = BrightnessService;
            if (service.GetDisplays().Count == 0) return false;

            return await service
                .SetBrightnessAsync(percent, Settings.Brightness.SelectedDisplayId, debounce: false)
                .WaitAsync(System.TimeSpan.FromSeconds(5), ct);
        }
        catch
        {
            return false;
        }
    }

    private static Task<bool> SetRemoteVolumeAsync(int percent, System.Threading.CancellationToken ct)
    {
        var mixer = SyncAudioMixer;
        if (mixer is null || !mixer.HasDefaultDevice) return Task.FromResult(false);

        mixer.SetMasterVolume(System.Math.Clamp(percent, 0, 100) / 100f);
        return Task.FromResult(true);
    }

    /// <summary>Starts or stops the engine and the command pipeline to match the signed-in, linked state.</summary>
    public static void ApplySyncState()
    {
        if (SyncAuth is { CanSync: true, Account: { } account } && SyncDevice.IsRegistered)
        {
            SyncEngine.Start(account.Uid, SyncDevice.DeviceId);
            SyncCommands.Start(account.Uid, SyncDevice.DeviceId);
        }
        else
        {
            SyncEngine.Stop();
            SyncCommands.Stop();
        }
    }

    private static IReadOnlyList<ISyncModule> CreateSyncModules() => new ISyncModule[]
    {
        new BatterySyncModule(),
        new PerfSyncModule(),
        new RadiosSyncModule(),
        new DisplaySyncModule(ReadBrightnessAsync),
        new AudioSyncModule(SyncAudioMixer),
    };

    private static AudioMixerService? _syncAudioMixer;

    /// <summary>
    /// One mixer for both directions: the engine reads it and a remote volume command writes through
    /// it. A second instance would fight over the endpoint callbacks.
    /// </summary>
    private static AudioMixerService? SyncAudioMixer
    {
        get
        {
            if (_syncAudioMixer != null) return _syncAudioMixer;

            var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                        ?? MainWindow.Instance?.DispatcherQueue;

            if (queue is null) return null;

            try
            {
                var mixer = new AudioMixerService(queue);
                mixer.Start();
                _syncAudioMixer = mixer;
            }
            catch
            {
                // No audio service: volume simply stays unsupported.
                return null;
            }

            return _syncAudioMixer;
        }
    }

    private static async Task<int?> ReadBrightnessAsync(System.Threading.CancellationToken ct)
    {
        try
        {
            var service = BrightnessService;
            if (service.GetDisplays().Count == 0) return null;

            return await service.GetBrightnessAsync().WaitAsync(System.TimeSpan.FromSeconds(5), ct);
        }
        catch
        {
            // No controllable display: the dashboard hides the brightness row.
            return null;
        }
    }

    public static AuthService AuthService
    {
        get
        {
            if (_authService == null)
            {
                _authService = new AuthService(SettingsStore, Settings);
            }
            return _authService;
        }
    }

    public static WindowEnumerator WindowEnumerator
    {
        get
        {
            if (_windowEnumerator == null)
            {
                _windowEnumerator = new WindowEnumerator();
            }
            return _windowEnumerator;
        }
    }

    public static WindowPicker WindowPicker
    {
        get
        {
            if (_windowPicker == null)
            {
                _windowPicker = new WindowPicker();
            }
            return _windowPicker;
        }
    }

    public static LockManager LockManager
    {
        get
        {
            if (_lockManager == null)
            {
                _lockManager = new LockManager(SettingsStore, Settings);
            }
            return _lockManager;
        }
    }

    public static OverlayManager OverlayManager
    {
        get
        {
            if (_overlayManager == null)
            {
                _overlayManager = new OverlayManager(LockManager, AuthService);
            }
            return _overlayManager;
        }
    }

    public static HotkeyService HotkeyService
    {
        get
        {
            if (_hotkeyService == null)
            {
                _hotkeyService = new HotkeyService();
            }
            return _hotkeyService;
        }
    }

    public static IdleService IdleService
    {
        get
        {
            if (_idleService == null)
            {
                _idleService = new IdleService();
            }
            return _idleService;
        }
    }

    public static StartupService StartupService
    {
        get
        {
            if (_startupService == null)
            {
                _startupService = new StartupService();
            }
            return _startupService;
        }
    }

    public static HelloService HelloService
    {
        get
        {
            if (_helloService == null)
            {
                _helloService = new HelloService();
            }
            return _helloService;
        }
    }

    public static TrayService TrayService
    {
        get
        {
            if (_trayService == null)
            {
                _trayService = new TrayService(SettingsStore, AuthService, LockManager);
            }
            return _trayService;
        }
    }

    public static ThumbnailService ThumbnailService
    {
        get
        {
            if (_thumbnailService == null)
            {
                _thumbnailService = new ThumbnailService();
            }
            return _thumbnailService;
        }
    }

    public static UwpWindowResolver UwpWindowResolver
    {
        get
        {
            if (_uwpWindowResolver == null)
            {
                _uwpWindowResolver = new UwpWindowResolver();
            }
            return _uwpWindowResolver;
        }
    }

    public static Microsoft.UI.Xaml.ElementTheme CurrentTheme
    {
        get
        {
            return Settings.Theme switch
            {
                "Light" => Microsoft.UI.Xaml.ElementTheme.Light,
                "Dark" => Microsoft.UI.Xaml.ElementTheme.Dark,
                _ => Microsoft.UI.Xaml.ElementTheme.Default
            };
        }
    }

    public static DisplayHelper DisplayHelper
    {
        get
        {
            if (_displayHelper == null)
            {
                _displayHelper = new DisplayHelper();
            }
            return _displayHelper;
        }
    }

    public static WindowEventMonitor WindowEventMonitor
    {
        get
        {
            if (_windowEventMonitor == null)
            {
                _windowEventMonitor = new WindowEventMonitor();
            }
            return _windowEventMonitor;
        }
    }

    public static void Reset()
    {
        // Stop and dispose services that need cleanup
        _selfDisciplineService?.Dispose(); // flushes quota on exit
        if (_screenTimeService != null)
        {
            _screenTimeService.Sampler.Dispose();
            _ = _screenTimeService.Store.DisposeAsync();
            _screenTimeService = null;
        }
        _webFilterService?.Dispose();
        _webFilterService = null;
        _webFilterListService?.Dispose();
        _webFilterListService = null;
        _webFilterLogService?.Dispose();
        _webFilterLogService = null;
        _vpnAndProxyDetector?.Dispose();
        _vpnAndProxyDetector = null;
        _webFilterFirewallService = null;
        _browserPolicyService = null;

        _overlayManager?.Dispose();
        _hotkeyService?.Dispose();
        _idleService?.Dispose();
        _trayService?.Dispose();
        _thumbnailService?.Dispose();
        _windowEventMonitor?.Dispose();
        _brightnessHotkeyManager?.Dispose();
        _volumeMixerHotkeyManager?.Dispose();
        _speedMeterService?.Dispose();
        _networkScannerService?.Dispose();
        _portWatchService?.Dispose();

        _speedMeterService = null;
        _networkScannerService = null;
        _portWatchService = null;
        _settingsStore = null;
        _settings = null;
        _authService = null;
        _lockManager = null;
        _windowEnumerator = null;
        _overlayManager = null;
        _windowPicker = null;
        _hotkeyService = null;
        _idleService = null;
        _startupService = null;
        _helloService = null;
        _trayService = null;
        _thumbnailService = null;
        _uwpWindowResolver = null;
        _displayHelper = null;
        _windowEventMonitor = null;
        _localizationService = null;
        _notificationService = null;        _selfDisciplineService = null;
        _bitLockerSupportService = null;
        _bitLockerService = null;
        _volumeWatcher?.Dispose();
        _volumeWatcher = null;
        _savedPasswordStore = null;
        _startupTaskService = null;
        _autoUnlockService = null;
        _brightnessHotkeyManager = null;
        _volumeMixerHotkeyManager = null;
        _eyeCareScheduler?.Dispose();
        _eyeCareScheduler = null;
        _eyeCareOverlayService = null;
        _volumeOverlayService?.Dispose();
        _volumeOverlayService = null;
    }

    public static SelfDisciplineService GetOrCreateSelfDisciplineService(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_selfDisciplineService == null)
        {
            _selfDisciplineService = new SelfDisciplineService(
                LockManager, OverlayManager, SettingsStore, Settings, dispatcherQueue, ScreenTimeService.Sampler);
        }
        return _selfDisciplineService;
    }

    public static SelfDisciplineService? SelfDisciplineService => _selfDisciplineService;

    /// <summary>
    /// One store and one foreground sampler for the whole app. Created on first use, which happens
    /// when Self-Discipline starts, so history is recorded before the Screen Time tab is opened.
    /// </summary>
    public static AppLock.Services.ScreenTime.ScreenTimeService ScreenTimeService
    {
        get
        {
            if (_screenTimeService == null)
            {
                _screenTimeService = new AppLock.Services.ScreenTime.ScreenTimeService(SettingsStore, Settings);
            }
            return _screenTimeService;
        }
    }

    public static AppLock.Services.BitLocker.BitLockerSupportService BitLockerSupportService
    {
        get
        {
            if (_bitLockerSupportService == null)
                _bitLockerSupportService = new AppLock.Services.BitLocker.BitLockerSupportService();
            return _bitLockerSupportService;
        }
    }

    public static AppLock.Services.BitLocker.BitLockerService BitLockerService
    {
        get
        {
            if (_bitLockerService == null)
                _bitLockerService = new AppLock.Services.BitLocker.BitLockerService(BitLockerSupportService);
            return _bitLockerService;
        }
    }

    public static AppLock.Services.BitLocker.VolumeWatcher VolumeWatcher
    {
        get
        {
            if (_volumeWatcher == null)
                _volumeWatcher = new AppLock.Services.BitLocker.VolumeWatcher();
            return _volumeWatcher;
        }
    }

    public static AppLock.Services.BitLocker.SavedPasswordStore SavedPasswordStore
    {
        get
        {
            if (_savedPasswordStore == null)
                _savedPasswordStore = new AppLock.Services.BitLocker.SavedPasswordStore();
            return _savedPasswordStore;
        }
    }

    public static AppLock.Services.BitLocker.StartupTaskService StartupTaskService
    {
        get
        {
            if (_startupTaskService == null)
                _startupTaskService = new AppLock.Services.BitLocker.StartupTaskService();
            return _startupTaskService;
        }
    }

    public static AppLock.Services.BitLocker.BitLockerAutoUnlockService AutoUnlockService
    {
        get
        {
            if (_autoUnlockService == null)
            {
                _autoUnlockService = new AppLock.Services.BitLocker.BitLockerAutoUnlockService(
                    BitLockerSupportService,
                    BitLockerService,
                    SavedPasswordStore,
                    Settings,
                    s => SettingsStore.Save(s),
                    (t, m) => NotificationService.ShowSuccess(t, m),
                    (t, m) => NotificationService.ShowWarning(t, m));
            }
            return _autoUnlockService;
        }
    }

    public static AppLock.Services.Brightness.BrightnessHotkeyManager? BrightnessHotkeyManager => _brightnessHotkeyManager;

    public static AppLock.Services.Brightness.BrightnessService BrightnessService
    {
        get
        {
            if (_brightnessService == null)
            {
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                         ?? MainWindow.Instance?.DispatcherQueue;
                _brightnessService = new AppLock.Services.Brightness.BrightnessService(dq);
            }
            return _brightnessService;
        }
    }

    public static void InitializeBrightnessHotkeys(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_brightnessHotkeyManager == null)
        {
            var brightnessService = BrightnessService;
            var osdService = new AppLock.Services.Brightness.OsdService(dispatcherQueue);
            var blurOverlayService = new AppLock.Services.Brightness.BlurOverlayService(dispatcherQueue);

            _brightnessHotkeyManager = new AppLock.Services.Brightness.BrightnessHotkeyManager(
                HotkeyService,
                brightnessService,
                osdService,
                blurOverlayService,
                dispatcherQueue);

            _brightnessHotkeyManager.RegisterAllHotkeys();
        }
    }

    public static AppLock.Services.EyeCare.EyeCareOverlayService? EyeCareOverlayService => _eyeCareOverlayService;
    public static AppLock.Services.EyeCare.EyeCareScheduler? EyeCareScheduler => _eyeCareScheduler;

    public static ClipboardStore ClipboardStore
    {
        get
        {
            if (_clipboardStore == null)
            {
                _clipboardStore = new ClipboardStore();
            }
            return _clipboardStore;
        }
    }

    public static ClipboardMonitor ClipboardMonitor
    {
        get
        {
            if (_clipboardMonitor == null)
            {
                _clipboardMonitor = new ClipboardMonitor();
            }
            return _clipboardMonitor;
        }
    }

    public static ClipboardPasteService ClipboardPasteService
    {
        get
        {
            if (_clipboardPasteService == null)
            {
                _clipboardPasteService = new ClipboardPasteService();
            }
            return _clipboardPasteService;
        }
    }

    public static ClipboardExportService ClipboardExportService
    {
        get
        {
            if (_clipboardExportService == null)
            {
                _clipboardExportService = new ClipboardExportService();
            }
            return _clipboardExportService;
        }
    }

    public static event EventHandler<bool>? ClipboardEnabledChanged;

    public static void SetClipboardEnabled(bool enabled)
    {
        Settings.Clipboard.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            ClipboardMonitor.Start();
        }
        else
        {
            ClipboardMonitor.Stop();
        }

        ClipboardEnabledChanged?.Invoke(null, enabled);
    }

    public static event EventHandler<bool>? EyeCareEnabledChanged;
    public static event EventHandler<int>? EyeCareIntervalChanged;

    public static void SetEyeCareEnabled(bool enabled)
    {
        Settings.EyeCare.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            EyeCareScheduler?.Start();
        }
        else
        {
            EyeCareScheduler?.Stop();
        }

        EyeCareEnabledChanged?.Invoke(null, enabled);
    }

    public static void SetEyeCareInterval(int minutes)
    {
        if (minutes < 1 || minutes > 1440) return;

        Settings.EyeCare.IntervalMinutes = minutes;
        SettingsStore.Save(Settings);

        if (Settings.EyeCare.Enabled)
        {
            EyeCareScheduler?.Start();
        }

        EyeCareIntervalChanged?.Invoke(null, minutes);
    }

    // ── Ring Light ────────────────────────────────────────────────────────────

    public static AppLock.Services.RingLight.RingLightService RingLightService
    {
        get
        {
            if (_ringLightService == null)
                _ringLightService = new AppLock.Services.RingLight.RingLightService();
            return _ringLightService;
        }
    }

    public static event EventHandler<bool>? RingLightEnabledChanged;

    public static void SetRingLightEnabled(bool enabled)
    {
        RingLightService.SetEnabled(enabled, "user");
        RingLightEnabledChanged?.Invoke(null, enabled);
    }

    // ── Speed Meter ───────────────────────────────────────────────────────────

    public static AppLock.Services.SpeedMeter.SpeedMeterService? SpeedMeterService => _speedMeterService;

    // ── Network Device Scanner ─────────────────────────────────────────────────

    public static AppLock.Services.Network.NetworkScannerService NetworkScannerService
    {
        get
        {
            if (_networkScannerService == null)
                _networkScannerService = new AppLock.Services.Network.NetworkScannerService(SettingsStore);
            return _networkScannerService;
        }
    }

    // ── Port Watch ────────────────────────────────────────────────────────────

    public static AppLock.Services.Firewall.PortWatchService PortWatchService
    {
        get
        {
            if (_portWatchService == null)
            {
                var portService = new AppLock.Services.Firewall.ListeningPortService();
                _portWatchService = new AppLock.Services.Firewall.PortWatchService(portService, new AppLock.Services.Firewall.WindowsFirewallService())
                {
                    SettingsProvider = () => Settings,
                    SettingsSaver = s => SettingsStore.Save(s)
                };
            }
            return _portWatchService;
        }
    }

    public static event EventHandler<bool>? SpeedMeterEnabledChanged;

    /// <summary>
    /// Creates the speed meter once and restores the widget when it was left enabled at exit.
    /// </summary>
    public static void InitializeSpeedMeter(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_speedMeterService != null) return;

        _speedMeterService = new AppLock.Services.SpeedMeter.SpeedMeterService(dispatcherQueue);

        // The shortcut works even when the widget is off, so it can switch it back on.
        _speedMeterService.RegisterHotkey();

        // "Show speed meter" is the only switch: when it is on the widget comes back with AppLock.
        if (Settings.SpeedMeter.Enabled)
        {
            _speedMeterService.Start();
        }
    }

    public static void SetSpeedMeterEnabled(bool enabled)
    {
        Settings.SpeedMeter.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            _speedMeterService?.Start();
        }
        else
        {
            _speedMeterService?.Stop();
        }

        SpeedMeterEnabledChanged?.Invoke(null, enabled);
    }

    // ── Window Island (Windows Native WinUI 3 + Composition) ──────────────────

    public static event EventHandler<bool>? WindowIslandEnabledChanged;

    public static void SetWindowIslandEnabled(bool enabled)
    {
        Settings.WindowIsland.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            AppLock.WindowIsland.Host.WindowIslandHost.Instance.Start();
        }
        else
        {
            AppLock.WindowIsland.Host.WindowIslandHost.Instance.Stop();
        }

        WindowIslandEnabledChanged?.Invoke(null, enabled);
    }

    // ── Volume Mixer ──────────────────────────────────────────────────────────

    public static AppLock.Services.VolumeMixer.VolumeOverlayService? VolumeOverlayService => _volumeOverlayService;

    public static event EventHandler<bool>? VolumeMixerEnabledChanged;
    public static event EventHandler<string>? VolumeMixerPositionChanged;

    public static void SetVolumeMixerEnabled(bool enabled)
    {
        Settings.VolumeMixer.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            _volumeOverlayService?.Start();
        }
        else
        {
            _volumeOverlayService?.Stop();
        }
        
        // Update tray menu
        TrayService?.UpdateVolumeMixerMenuItem();
        
        VolumeMixerEnabledChanged?.Invoke(null, enabled);
    }

    /// <summary>
    /// Sets the volume mixer icon position, persists settings, refreshes the overlay,
    /// and raises <see cref="VolumeMixerPositionChanged"/> so both the settings page
    /// and the tray menu update in real-time.
    /// </summary>
    public static void SetVolumeMixerPosition(string positionId, double? customX = null, double? customY = null)
    {
        Settings.VolumeMixer.IconPosition = positionId;
        Settings.VolumeMixer.CustomX = customX;
        Settings.VolumeMixer.CustomY = customY;
        Settings.VolumeMixer.CustomAnchorRight = false; // presets are named positions, not edge anchors
        SettingsStore.Save(Settings);

        _volumeOverlayService?.RefreshSettings();

        // Sync tray checkmarks
        TrayService?.UpdateVolumeMixerPositionSubItem();

        // Notify all subscribers (settings page, etc.)
        VolumeMixerPositionChanged?.Invoke(null, positionId);
    }

    public static AppLock.Services.VolumeMixer.VolumeMixerHotkeyManager? VolumeMixerHotkeyManager => _volumeMixerHotkeyManager;

    public static AppLock.Services.VolumeMixer.MuteScheduleService? MuteScheduleService => _muteScheduleService;

    /// <summary>Re-applies the auto-mute schedule after it was edited in settings.</summary>
    public static void RefreshMuteSchedule() => _muteScheduleService?.Refresh();

    public static AppLock.Services.VolumeMixer.MicrophoneVolumeLockService? MicrophoneVolumeLockService => _microphoneVolumeLockService;

    /// <summary>Re-reads settings and re-checks the held microphone levels.</summary>
    public static void RefreshMicrophoneVolumeLock() => _microphoneVolumeLockService?.Refresh();

    public static void InitializeVolumeMixer(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        // Independent of the overlay: the held microphone levels apply whether or not the mixer is shown.
        InitializeMicrophoneVolumeLock(dispatcherQueue);

        if (_volumeOverlayService == null)
        {
            _volumeOverlayService = new AppLock.Services.VolumeMixer.VolumeOverlayService(dispatcherQueue);

            // Auto-start if enabled
            if (Settings.VolumeMixer.Enabled)
            {
                _volumeOverlayService.Start();
            }
        }

        // The auto-mute schedule runs whenever AppLock runs, even if the overlay itself is turned off.
        InitializeMuteSchedule(dispatcherQueue);
    }

    /// <summary>
    /// Starts the microphone volume watcher. Like the mute schedule it stands on its own, so a problem creating
    /// the overlay cannot stop the levels from being held.
    /// </summary>
    public static void InitializeMicrophoneVolumeLock(Microsoft.UI.Dispatching.DispatcherQueue? dispatcherQueue)
    {
        if (_microphoneVolumeLockService != null) return;

        try
        {
            _microphoneVolumeLockService = new AppLock.Services.VolumeMixer.MicrophoneVolumeLockService(dispatcherQueue);
            _microphoneVolumeLockService.Start();

            try
            {
                if (App.MainWindowInstance is { } window)
                {
                    window.Closed += (_, _) => _microphoneVolumeLockService?.Stop();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ServiceContainer] Mic volume lock shutdown hook failed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ServiceContainer] Mic volume lock init failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Starts the auto-mute schedule. Deliberately separate from <see cref="InitializeVolumeMixer"/>: the
    /// schedule has to run on its own so a problem creating the overlay can never leave the schedule dead, and
    /// the user never has to open the Volume Mixer page for muting to happen.
    /// </summary>
    public static void InitializeMuteSchedule(Microsoft.UI.Dispatching.DispatcherQueue? dispatcherQueue)
    {
        if (_muteScheduleService != null) return;

        _muteScheduleService = new AppLock.Services.VolumeMixer.MuteScheduleService(dispatcherQueue);
        _muteScheduleService.Start();

        // Give the audio back if the app is closed while a range is active.
        try
        {
            if (App.MainWindowInstance is { } window)
            {
                window.Closed += (_, _) => _muteScheduleService?.Stop();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ServiceContainer] Mute schedule shutdown hook failed: {ex.Message}");
        }
    }

    public static void InitializeVolumeMixerHotkeys(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        System.Diagnostics.Debug.WriteLine("[ServiceContainer] InitializeVolumeMixerHotkeys called");
        
        if (_volumeMixerHotkeyManager == null)
        {
            System.Diagnostics.Debug.WriteLine("[ServiceContainer] Creating VolumeMixerHotkeyManager...");
            
            _volumeMixerHotkeyManager = new AppLock.Services.VolumeMixer.VolumeMixerHotkeyManager(
                HotkeyService,
                dispatcherQueue);
            
            System.Diagnostics.Debug.WriteLine("[ServiceContainer] Calling RegisterHotkey...");
            _volumeMixerHotkeyManager.RegisterHotkey();
            
            System.Diagnostics.Debug.WriteLine("[ServiceContainer] Volume Mixer hotkeys initialized");
        }
        else
        {
            System.Diagnostics.Debug.WriteLine("[ServiceContainer] VolumeMixerHotkeyManager already exists");
        }
    }

    // ── Notifications ──────────────────────────────────────────────────────────

    public static AppLock.Services.Notifications.NotificationCustomizerService? NotificationCustomizerService => _notificationCustomizerService;

    public static event EventHandler<bool>? NotificationCustomizerEnabledChanged;
    public static event EventHandler<string>? NotificationAnchorChanged;

    public static void SetNotificationCustomizerEnabled(bool enabled)
    {
        Settings.NotificationCustom.Enabled = enabled;
        SettingsStore.Save(Settings);
        
        if (enabled)
        {
            _notificationCustomizerService?.Start();
        }
        else
        {
            _notificationCustomizerService?.Stop();
        }
        
        NotificationCustomizerEnabledChanged?.Invoke(null, enabled);
    }

    public static void SetNotificationAnchor(string anchor)
    {
        Settings.NotificationCustom.Anchor = anchor;
        SettingsStore.Save(Settings);
        _notificationCustomizerService?.ReapplyPositionToActiveToasts();
        NotificationAnchorChanged?.Invoke(null, anchor);
    }

    public static void SetNotificationCustomPosition(float percentX, float percentY)
    {
        Settings.NotificationCustom.CustomPercentX = percentX;
        Settings.NotificationCustom.CustomPercentY = percentY;
        Settings.NotificationCustom.Anchor = "Custom";
        SettingsStore.Save(Settings);
        _notificationCustomizerService?.ReapplyPositionToActiveToasts();
        NotificationAnchorChanged?.Invoke(null, "Custom");
    }

    /// <summary>
    /// Stops the notification customizer and hands the shell's toast windows back in their native
    /// state. Called on shutdown so a toast that was mid-animation cannot leave a hidden or
    /// transparent banner window behind after AppLock is gone.
    /// </summary>
    public static void ShutdownNotificationCustomizer()
    {
        try
        {
            _notificationCustomizerService?.Dispose();
        }
        catch { }
        finally
        {
            _notificationCustomizerService = null;
        }
    }

    public static void InitializeNotificationCustomizer()
    {
        if (_notificationCustomizerService == null)
        {
            _notificationCustomizerService = new AppLock.Services.Notifications.NotificationCustomizerService(
                Settings.NotificationCustom);
            
            // Auto-start if enabled
            if (Settings.NotificationCustom.Enabled)
            {
                _notificationCustomizerService.Start();
            }
        }
    }

    public static void InitializeEyeCare(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_eyeCareOverlayService == null)
        {
            _eyeCareOverlayService = new AppLock.Services.EyeCare.EyeCareOverlayService(
                dispatcherQueue,
                () => Settings.EyeCare);
        }

        if (_eyeCareScheduler == null)
        {
            _eyeCareScheduler = new AppLock.Services.EyeCare.EyeCareScheduler(
                _eyeCareOverlayService,
                dispatcherQueue,
                () => Settings.EyeCare,
                s => SettingsStore.Save(s));

            // Auto-start if enabled
            if (Settings.EyeCare.Enabled)
            {
                _eyeCareScheduler.Start();
            }
        }
    }

    // ── Keyboard ──────────────────────────────────────────────────────────────

    public static KeyboardService KeyboardService
    {
        get
        {
            if (_keyboardService == null)
            {
                _keyboardService = new KeyboardService();
            }
            return _keyboardService;
        }
    }

    public static ViewModels.KeyboardViewModel KeyboardViewModel
    {
        get
        {
            if (_keyboardViewModel == null)
            {
                _keyboardViewModel = new ViewModels.KeyboardViewModel(KeyboardService, Settings);
            }
            return _keyboardViewModel;
        }
    }

    // ── Lock Key Indicator ────────────────────────────────────────────────────

    public static LockKeyIndicatorService? LockKeyIndicatorService => _lockKeyIndicatorService;

    public static void InitializeLockKeyIndicator(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_lockKeyIndicatorService == null)
        {
            _lockKeyIndicatorService = new LockKeyIndicatorService(dispatcherQueue);
            
            // Auto-start if enabled
            if (Settings.LockKeyIndicator.Enabled)
            {
                _lockKeyIndicatorService.Start();
            }
        }
    }

    public static event EventHandler<bool>? LockKeyIndicatorEnabledChanged;

    public static event EventHandler<bool>? KeyboardEnabledChanged;

    /// <summary>
    /// Applies the keyboard/mouse input state once and tells every listening surface about it, so
    /// the quick-settings switch on the Others page and the Keyboard page never disagree.
    /// </summary>
    public static bool SetKeyboardEnabled(bool enabled)
    {
        if (!KeyboardViewModel.SetEnabled(enabled)) return false;

        Settings.Keyboard.Enabled = enabled;
        SettingsStore.Save(Settings);

        // Publish the state that was actually applied (the API can refuse), not the requested one.
        KeyboardEnabledChanged?.Invoke(null, KeyboardViewModel.Enabled);
        return true;
    }

    public static void SetLockKeyIndicatorEnabled(bool enabled)
    {
        Settings.LockKeyIndicator.Enabled = enabled;
        SettingsStore.Save(Settings);

        if (enabled)
        {
            _lockKeyIndicatorService?.Start();
        }
        else
        {
            _lockKeyIndicatorService?.Stop();
        }

        LockKeyIndicatorEnabledChanged?.Invoke(null, enabled);
    }
}
