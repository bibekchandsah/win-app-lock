using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services.Activity;
using AppLock.Services.SpeedMeter;
using AppLock.Services.VolumeMixer;
using AppLock.Services.WebFilter;
using AppLock.Sync.Auth;
using AppLock.Sync.Commands;
using AppLock.Sync.Crypto;
using AppLock.Sync.Devices;
using AppLock.Sync.Engine;
using AppLock.Sync.GitHub;
using AppLock.Sync.Modules;
using AppLock.Sync.Power;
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
    private static AppLock.Services.Brightness.BlurOverlayService? _blurOverlayService;
    private static AppLock.Services.EyeCare.EyeCareScheduler? _eyeCareScheduler;
    private static AppLock.Services.EyeCare.EyeCareOverlayService? _eyeCareOverlayService;
    private static ClipboardStore? _clipboardStore;
    private static ClipboardMonitor? _clipboardMonitor;
    private static ClipboardPasteService? _clipboardPasteService;
    private static ClipboardExportService? _clipboardExportService;
    private static AppLock.Services.RingLight.RingLightService? _ringLightService;
    private static AppLock.Camera.ICameraService? _cameraService;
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
                    : new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync,
                        refreshToken: SyncAuth.RefreshIdTokenAsync, bytesReceived: RecordSyncDown);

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

    private static DataUsage? _syncUsage;

    /// <summary>
    /// One byte counter shared by every Sync client, so "Data used today" covers downloads as well as
    /// uploads. It is only a display counter; Firebase's console stays the authority for quota.
    /// </summary>
    private static DataUsage SyncUsage => _syncUsage ??= new DataUsage(System.IO.Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "AppLock", "sync-usage.json"));

    private static void RecordSyncDown(long bytes) => SyncUsage.RecordDown(bytes);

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
                    ? new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync,
                        refreshToken: SyncAuth.RefreshIdTokenAsync, bytesReceived: RecordSyncDown)
                    : new UnavailableRtdbClient();

                var appData = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "AppLock");

                _syncEngine = new SyncEngine(
                    rtdb,
                    () => Settings.Sync,
                    CreateSyncModules(),
                    new UploadQueue(System.IO.Path.Combine(appData, "sync-queue.json")),
                    SyncUsage,
                    message => System.Diagnostics.Debug.WriteLine($"[Sync] {message}"),
                    dataKey: ReadDataKey);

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
                    ? new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync,
                        refreshToken: SyncAuth.RefreshIdTokenAsync, bytesReceived: RecordSyncDown)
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
                },
                (kind, delay) => PendingPower.Schedule(kind, delay, DateTimeOffset.Now),
                () => PendingPower.Cancel(),
                WindowIslandControlsService.SetBatterySaverAsync,
                () => TimeSpan.FromSeconds(Math.Clamp(Settings.Sync.ShutdownDelaySeconds, 10, 600)),
                RemoteUnlockAsync),
            [SyncCommandCatalog.DisplayClass] = new DisplayCommandExecutor(
                SetRemoteBrightnessAsync, SetRemoteBlurAsync),
            [SyncCommandCatalog.AudioClass] = new AudioCommandExecutor(
                SetRemoteVolumeAsync, SetRemoteDefaultSpeakerAsync, SetRemoteSpeakerMuteAsync, RingPcAsync),
            [SyncCommandCatalog.RadiosClass] = new RadioCommandExecutor(
                RadioPower.SetWifiAsync, RadioPower.SetBluetoothAsync, SetRemoteWifiScheduleAsync),
            [SyncCommandCatalog.ScheduleClass] = new RadioCommandExecutor(null, null, SetRemoteWifiScheduleAsync),
            [SyncCommandCatalog.KeyboardClass] = new KeyboardCommandExecutor(SetRemoteKeyboardAsync),
            [SyncCommandCatalog.MicrophoneClass] = new MicrophoneCommandExecutor(
                SetRemoteMicMutedAsync, SetRemoteMicLockAsync, SetRemoteDefaultMicrophoneAsync,
                SetRemoteMicVolumeAsync),
            [SyncCommandCatalog.CameraClass] = new CameraCommandExecutor(
                SetRemoteCameraBrightnessAsync, CaptureRemoteCameraAsync),
            [SyncCommandCatalog.MixerClass] = new MixerCommandExecutor(SetRemoteAppVolume, SetRemoteAppMute),
            [SyncCommandCatalog.MediaClass] = new MediaCommandExecutor(ControlMediaAsync),
            [SyncCommandCatalog.ClipboardClass] = new ClipboardCommandExecutor(
                SetRemoteClipboardAsync, SetRemoteClipboardItemsAsync),
            [SyncCommandCatalog.NotificationsClass] = new RemoteDndCommandExecutor(SetRemoteDnd),
            [SyncCommandCatalog.ProtectedClass] = new ProtectedCommandExecutor(
                LockProtectedApp, AddProtectedApp, RemoveProtectedApp),
            [SyncCommandCatalog.WebFilterClass] = new WebFilterCommandExecutor(EditWebList, EditWebCategory),
            [SyncCommandCatalog.BitLockerClass] = new BitLockerCommandExecutor(
                LockBitLockerDriveAsync, UnlockBitLockerDriveAsync),
            [SyncCommandCatalog.WifiPasswordClass] = new WifiPasswordCommandExecutor(ReadWifiPasswordAsync),
            [SyncCommandCatalog.WindowsClass] = new WindowCommandExecutor(ControlRemoteWindowAsync),
        };

    /// <summary>Remote unlock: one request to Face Unlock's SYSTEM service, which hands the saved
    /// sign-in to the lock screen once. AppLock never sees the password.</summary>
    private static async Task<SyncCommandOutcome> RemoteUnlockAsync(CancellationToken ct)
    {
        if (!Settings.Sync.RemoteUnlockEnabled)
        {
            return SyncCommandOutcome.Failed(
                "Remote unlock is off on this PC. Turn it on in AppLock > Sync > Remote control > Remote unlock.");
        }

        if (AppLock.Services.FaceLock.FaceLockTile.MissingStepForOn() is { } missing)
        {
            return SyncCommandOutcome.Failed("Remote unlock needs Face Unlock. " + missing);
        }

        if (!AppLock.Services.FaceLock.FaceLockTile.IsTileOn())
        {
            return SyncCommandOutcome.Failed(
                "Remote unlock needs the Face Unlock lock-screen tile. Turn it on in AppLock's Face Unlock settings.");
        }

        var result = await AppLock.Services.FaceLock.FaceLockRemoteUnlock.RequestAsync(ct).ConfigureAwait(false);
        return result.Ok ? SyncCommandOutcome.Ok(result.Message) : SyncCommandOutcome.Failed(result.Message);
    }

    // ---------------------------------------------------------------- milestone 6: power and device controls

    private static AppLock.Sync.Power.PendingPowerAction? _pendingPower;
    private static AppLock.Sync.Power.RadioPowerService? _radioPower;
    private static AppLock.Sync.Power.WifiScheduleService? _wifiSchedule;
    private static AppLock.Sync.Power.MicLockGuard? _micLockGuard;
    private static AppLock.Services.Camera.CameraBrightnessService? _syncCamera;
    private static AppLock.Services.Audio.MicrophoneVolumeService? _syncMicrophones;
    private static AppLock.Services.Audio.SpeakerVolumeService? _syncSpeakers;
    private static readonly object s_deviceGate = new();

    /// <summary>The cancel window in front of a remote restart or shutdown; one per app instance.</summary>
    public static AppLock.Sync.Power.PendingPowerAction PendingPower
    {
        get
        {
            lock (s_deviceGate)
            {
                return _pendingPower ??= new AppLock.Sync.Power.PendingPowerAction(kind =>
                {
                    if (kind == AppLock.Sync.Power.PowerActionKind.Restart)
                    {
                        WindowIslandControlsService.RestartComputer();
                    }
                    else if (kind == AppLock.Sync.Power.PowerActionKind.Shutdown)
                    {
                        WindowIslandControlsService.ShutdownComputer();
                    }
                });
            }
        }
    }

    private static AppLock.Sync.Power.RadioPowerService RadioPower
    {
        get
        {
            lock (s_deviceGate)
            {
                return _radioPower ??= new AppLock.Sync.Power.RadioPowerService(
                    () => Settings.Sync,
                    () => SettingsStore.Save(Settings),
                    () => DateTimeOffset.Now,
                    WindowIslandControlsService.Instance.SetWiFiAsync,
                    WindowIslandControlsService.Instance.SetBluetoothAsync,
                    message => System.Diagnostics.Debug.WriteLine($"[Sync] {message}"));
            }
        }
    }

    private static AppLock.Sync.Power.WifiScheduleService WifiSchedule
    {
        get
        {
            lock (s_deviceGate)
            {
                return _wifiSchedule ??= new AppLock.Sync.Power.WifiScheduleService(
                    () => Settings.Sync,
                    () => SettingsStore.Save(Settings),
                    () => DateTimeOffset.Now,
                    WindowIslandControlsService.Instance.SetWiFiAsync,
                    message => System.Diagnostics.Debug.WriteLine($"[Sync] {message}"));
            }
        }
    }

    /// <summary>The microphone lock, exposed so the settings page can read its counter.</summary>
    public static AppLock.Sync.Power.MicLockGuard MicLockGuard
        => _micLockGuard ??= new AppLock.Sync.Power.MicLockGuard(MainWindow.Instance?.DispatcherQueue);

    private static AppLock.Services.Audio.MicrophoneVolumeService SyncMicrophones
        => _syncMicrophones ??= new AppLock.Services.Audio.MicrophoneVolumeService();

    private static AppLock.Services.Audio.SpeakerVolumeService SyncSpeakers
        => _syncSpeakers ??= new AppLock.Services.Audio.SpeakerVolumeService();

    /// <summary>
    /// Starts the device guards that must run whether or not anyone is signed in: the Wi-Fi restore timer and
    /// the offline Wi-Fi schedule. The microphone lock needs nothing here, because it lives in the volume
    /// mixer's watcher, which runs from startup on its own. Called once from app startup.
    /// </summary>
    public static void InitializeDeviceGuards()
    {
        RadioPower.Start();
        WifiSchedule.Start();

        // An older build's microphone lock muted every microphone again instead of holding its level. Carry
        // that choice over to the switch the app now has, rather than leaving microphones muted behind the
        // user's back with nothing on screen showing it.
        if (Settings.Sync.MicLocked)
        {
            Settings.Sync.MicLocked = false;
            Settings.VolumeMixer.LockMicrophoneVolume = true;
            SettingsStore.Save(Settings);
        }
    }

    private static async Task<SyncPowerOutcome> SetRemoteDefaultSpeakerAsync(string deviceId,
        System.Threading.CancellationToken ct)
    {
        var service = SyncSpeakers;
        service.Initialize();

        var speaker = service.GetSpeakers().FirstOrDefault(item => Matches(item.DeviceId, deviceId) ||
                                                                   Matches(item.FriendlyName, deviceId));

        if (speaker is null) return new SyncPowerOutcome(false, "This PC has no speaker with that name or id.");

        return await Task.Run(() => service.SetDefaultSpeaker(speaker.DeviceId), ct).ConfigureAwait(false)
            ? new SyncPowerOutcome(true, $"\"{speaker.FriendlyName}\" is now the default speaker.")
            : new SyncPowerOutcome(false, "Windows refused to change the default speaker.");
    }

    private static Task<SyncPowerOutcome> SetRemoteWifiScheduleAsync(System.Text.Json.JsonElement payload)
    {
        var settings = Settings;
        var blocks = new List<WifiScheduleBlock>();

        if (payload.TryGetProperty("blocks", out var array) && array.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var block in array.EnumerateArray())
            {
                var days = new bool[7];

                if (block.TryGetProperty("days", out var flags) &&
                    flags.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var flag in flags.EnumerateArray())
                    {
                        if (index >= 7) break;
                        days[index++] = flag.ValueKind == System.Text.Json.JsonValueKind.True;
                    }
                }

                blocks.Add(new WifiScheduleBlock
                {
                    Days = days,
                    OffTime = block.TryGetProperty("offTime", out var off) ? off.GetString() ?? "23:00" : "23:00",
                    OnTime = block.TryGetProperty("onTime", out var on) ? on.GetString() ?? "07:00" : "07:00",
                });
            }
        }

        settings.Sync.WifiSchedule = blocks;
        SettingsStore.Save(settings);

        // Apply the new windows now; a radio this schedule already owns is handled by the guard itself.
        _ = WifiSchedule.EvaluateAsync();

        return Task.FromResult(new SyncPowerOutcome(true, blocks.Count == 0
            ? "The Wi-Fi schedule is cleared."
            : $"The Wi-Fi schedule now has {blocks.Count} window(s)."));
    }

    private static async Task<SyncPowerOutcome> SetRemoteKeyboardAsync(bool enabled, int autoEnableMinutes)
    {
        var changed = await RunOnUiThreadAsync(() =>
        {
            if (!SetKeyboardEnabled(enabled)) return false;
            if (!enabled && autoEnableMinutes > 0) KeyboardService.ScheduleAutoEnable(autoEnableMinutes);
            return true;
        }).ConfigureAwait(false);

        if (!changed) return new SyncPowerOutcome(false, "The keyboard hook could not be installed on this PC.");

        return new SyncPowerOutcome(true, enabled
            ? "The keyboard is on again."
            : "The keyboard is disabled. Ctrl+Alt+Shift+Esc for three seconds, the Island card or the tray switch brings it back.");
    }

    private static async Task<SyncPowerOutcome> SetRemoteMicMutedAsync(bool muted)
    {
        var mutedCount = await RunOnUiThreadAsync(() =>
        {
            var service = SyncMicrophones;
            if (service.GetMicrophones().Count == 0) service.Initialize();

            var microphones = service.GetMicrophones();
            foreach (var microphone in microphones) microphone.SetMute(muted);

            return microphones.Count;
        }).ConfigureAwait(false);

        if (mutedCount == 0) return new SyncPowerOutcome(false, "This PC has no microphone to change.");

        return new SyncPowerOutcome(true, muted
            ? $"Muted {mutedCount} microphone(s)."
            : $"Unmuted {mutedCount} microphone(s).");
    }

    private static async Task<SyncPowerOutcome> SetRemoteMicLockAsync(bool locked)
    {
        // The audio endpoints were opened on the UI thread, so the capture of the held levels happens there too.
        await RunOnUiThreadAsync(() =>
        {
            SetMicrophoneVolumeLock(locked);
            return true;
        }).ConfigureAwait(false);

        return new SyncPowerOutcome(true, locked
            ? "The microphone is locked. It stays at the volume AppLock set, and a change made anywhere else is put back."
            : "The microphone lock is off. The microphone volume can be changed anywhere again.");
    }

    private static async Task<SyncPowerOutcome> SetRemoteDefaultMicrophoneAsync(string deviceId)
    {
        var outcome = await RunOnUiThreadAsync(() =>
        {
            var service = SyncMicrophones;
            service.Initialize();

            var microphone = service.GetMicrophones().FirstOrDefault(item =>
                Matches(item.DeviceId, deviceId) || Matches(item.FriendlyName, deviceId));

            return microphone is not null && service.SetDefaultMicrophone(microphone.DeviceId);
        }).ConfigureAwait(false);

        return outcome
            ? new SyncPowerOutcome(true, "The default microphone was changed.")
            : new SyncPowerOutcome(false, "This PC has no microphone with that name or id.");
    }

    private static async Task<SyncPowerOutcome> SetRemoteCameraBrightnessAsync(int percent)
    {
        try
        {
            var camera = _syncCamera ??= new AppLock.Services.Camera.CameraBrightnessService();

            if (!camera.SupportsBrightness && !await camera.InitializeAsync().ConfigureAwait(false))
            {
                return new SyncPowerOutcome(false, "This PC has no camera that exposes image brightness.");
            }

            return camera.SetBrightness(Math.Clamp(percent, 0, 100))
                ? new SyncPowerOutcome(true, $"Camera brightness set to {Math.Clamp(percent, 0, 100)}%.")
                : new SyncPowerOutcome(false, "This camera did not accept the brightness change.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Sync] camera: {ex.Message}");
            return new SyncPowerOutcome(false, "The camera brightness change failed on this PC.");
        }
    }

    private static async Task<SyncCommandOutcome> RingPcAsync(System.Threading.CancellationToken ct)
    {
        var result = await AppLock.Services.Audio.PcRingService.RingAsync(ct).ConfigureAwait(false);
        return result.Ok ? SyncCommandOutcome.Ok(result.Message) : SyncCommandOutcome.Failed(result.Message);
    }

    private static async Task<SyncCommandOutcome> CaptureRemoteCameraAsync(System.Threading.CancellationToken ct)
    {
        if (!Settings.Sync.RemoteCameraCaptureEnabled)
        {
            return SyncCommandOutcome.Failed(
                "Remote camera capture is off on this PC. Turn it on in AppLock > Sync > Remote control > Remote camera capture.");
        }

        if (SyncAuth.Account is not { } account || !SyncDevice.IsRegistered)
        {
            return SyncCommandOutcome.Failed("This PC is not signed in and linked to Sync.");
        }

        try
        {
            // MediaCapture belongs to the WinUI thread, like the Camera page; run it there.
            var captureTask = await RunOnUiThreadAsync(
                () => new AppLock.Camera.RemoteCameraCaptureService().CaptureAsync(ct)).ConfigureAwait(false);
            var result = await captureTask.ConfigureAwait(false);
            if (!result.Ok || result.Jpeg is null) return SyncCommandOutcome.Failed(result.Message);

            var key = ReadDataKey();
            if (key is null || key.Length != 32)
            {
                return SyncCommandOutcome.Failed("Set the Sync passphrase on this PC before a photo can be sent.");
            }

            try
            {
                var path = $"users/{account.Uid}/devices/{SyncDevice.DeviceId}/live/cameraCapture";
                var plain = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["mime"] = "image/jpeg",
                    ["data"] = Convert.ToBase64String(result.Jpeg),
                });
                var envelope = SyncEnvelopeCipher.EncryptString(key, plain, path, SyncEnvelope.CurrentVersion);
                await CreateRtdb().PutAsync(path, SyncKeyPublisher.EnvelopeNode(envelope), ct).ConfigureAwait(false);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            }

            return SyncCommandOutcome.Ok("Camera photo captured. The new preview is on the dashboard.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Sync] camera capture: {ex.Message}");
            return SyncCommandOutcome.Failed("The camera photo could not be sent to the dashboard.");
        }
    }

    private static Task<bool> SetRemoteSpeakerMuteAsync(bool muted)
    {
        var mixer = SyncAudioMixer;
        if (mixer is null || !mixer.HasDefaultDevice) return Task.FromResult(false);

        mixer.SetMasterMute(muted);
        return Task.FromResult(true);
    }

    private static async Task<SyncPowerOutcome> SetRemoteMicVolumeAsync(int percent)
    {
        var changed = await RunOnUiThreadAsync(() =>
        {
            var service = SyncMicrophones;
            if (service.GetMicrophones().Count == 0) service.Initialize();

            var microphones = service.GetMicrophones();
            foreach (var microphone in microphones) microphone.SetVolume(percent);

            return microphones.Count;
        }).ConfigureAwait(false);

        return changed == 0
            ? new SyncPowerOutcome(false, "This PC has no microphone to change.")
            : new SyncPowerOutcome(true, $"Microphone volume set to {Math.Clamp(percent, 0, 100)}%.");
    }

    private static SyncPowerOutcome SetRemoteAppVolume(string sessionId, int percent)
    {
        var mixer = SyncAudioMixer;
        if (mixer is null) return new SyncPowerOutcome(false, "This PC has no volume mixer.");

        var volume = Math.Clamp(percent, 0, 100) / 100f;
        mixer.SetSessionVolume(sessionId, volume);

        return new SyncPowerOutcome(true, $"App volume set to {Math.Clamp(percent, 0, 100)}%.");
    }

    private static SyncPowerOutcome SetRemoteAppMute(string sessionId, bool muted)
    {
        var mixer = SyncAudioMixer;
        if (mixer is null) return new SyncPowerOutcome(false, "This PC has no volume mixer.");

        mixer.SetSessionMute(sessionId, muted);
        return new SyncPowerOutcome(true, muted ? "The app is muted." : "The app is unmuted.");
    }

    private static Task<SyncPowerOutcome> ControlMediaAsync(string sessionId, AppLock.Sync.Media.MediaAction action)
        => MediaSessions.ControlAsync(sessionId, action);

    private static bool Matches(string? value, string wanted)
        => !string.IsNullOrEmpty(value) &&
           (string.Equals(value, wanted, StringComparison.OrdinalIgnoreCase) ||
            value.Contains(wanted, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs a short action on the UI thread. The keyboard hook and the audio endpoints must be touched from
    /// the thread that owns the message loop, and a remote command arrives on a worker thread.
    /// </summary>
    private static Task<T> RunOnUiThreadAsync<T>(Func<T> action)
    {
        var queue = MainWindow.Instance?.DispatcherQueue;

        if (queue is null || queue.HasThreadAccess) return Task.FromResult(action());

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!queue.TryEnqueue(() =>
            {
                try
                {
                    completion.SetResult(action());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }))
        {
            return Task.FromResult(action());
        }

        return completion.Task;
    }

    /// <summary>Shows or hides the brightness page's blur overlay from the dashboard.</summary>
    private static Task<bool> SetRemoteBlurAsync(bool on)
    {
        try
        {
            var settings = Settings;
            settings.Brightness.Blur.Enabled = on;
            SettingsStore.Save(settings);

            var manager = BrightnessHotkeyManager;
            if (manager is null) return Task.FromResult(false);

            manager.SetBlurActive(on);
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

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
            EnsureAdminSlot(account.Uid);
            StartContentSync(account.Uid);
            GitHubUploads.Start(account.Uid, GitHubUploadPaths.DeviceFolder(SyncDevice.DeviceName, Environment.UserName));
            IpInfoService.Start(CreateRtdb(), account.Uid, SyncDevice.DeviceId);
        }
        else
        {
            SyncEngine.Stop();
            SyncCommands.Stop();
            _contentSync?.StopAsync();
            _gitHubUploads?.Stop();
            _ipInfoService?.Stop();
        }
    }

    private static string? _adminSlotCheckedUid;

    /// <summary>
    /// Existing accounts may have set up Sync before this PC published the admin slot. On the next
    /// signed-in start the PC adds it once, so the admin can open every account without the owner
    /// unlocking the web dashboard.
    /// </summary>
    private static void EnsureAdminSlot(string uid)
    {
        if (_adminSlotCheckedUid == uid) return;
        _adminSlotCheckedUid = uid;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!HasMasterKey) return;

                var rtdb = CreateRtdb();
                var existing = await rtdb.GetAsync(
                    AppLock.Sync.Crypto.SyncKeyPublisher.AdminSlotPath(uid)).ConfigureAwait(false);
                if (existing is not null) return;

                await AppLock.Sync.Crypto.SyncKeyPublisher.PublishAdminSlotAsync(
                    rtdb, uid, SyncCrypto.EnsureMasterKey()).ConfigureAwait(false);
            }
            catch
            {
                // Best effort; the next signed-in start tries again.
                _adminSlotCheckedUid = null;
            }
        });
    }

    private static IpInfoService? _ipInfoService;

    /// <summary>
    /// Reads this PC's public IP details and writes them to the device node, so the dashboard can
    /// show where the PC is. It uses the backend in sync.config.json when set, otherwise a local
    /// ipinfoAPI key, and is inert without either.
    /// </summary>
    public static IpInfoService IpInfoService => _ipInfoService ??= new IpInfoService(
        SyncConfigStore.Load,
        tokenProvider: ct => SyncAuth.GetIdTokenAsync(ct));

    private static GitHubUploadService? _gitHubUploads;

    /// <summary>
    /// Uploads the readable activity logs and screenshots to the GitHub repository named in
    /// sync.config.json, through the backend when backendUrl is set. It runs only while this PC is
    /// signed in and linked, and keeps a local ledger so a file is uploaded again only after it changes.
    /// </summary>
    public static GitHubUploadService GitHubUploads => _gitHubUploads ??= new GitHubUploadService(
        SyncConfigStore.Load,
        ActivityLogRootDirectory,
        placeProvider: () => IpInfoService.Place,
        tokenProvider: ct => SyncAuth.GetIdTokenAsync(ct));

    /// <summary>The log folder this PC writes to now, without creating the activity service.</summary>
    private static string ActivityLogRootDirectory()
    {
        if (_activityLog is not null) return _activityLog.Store.RootDirectory;

        return ActivityLogStore.TryNormalizeRoot(Settings.ActivityLog.CustomStoragePath, out string custom)
            ? custom
            : ActivityLogStore.DefaultRootDirectory;
    }

    private static AppLock.Sync.Content.ContentSyncService? _contentSync;
    private static AppLock.WindowIsland.Modules.WindowIslandNotesStore? _notesStoreRef;
    private static AppLock.WindowIsland.Modules.WindowIslandReminderStore? _reminderStoreRef;

    /// <summary>The Island owns the notes and reminder stores, so it hands them here for content sync.</summary>
    public static void AttachContentStores(
        AppLock.WindowIsland.Modules.WindowIslandNotesStore? notes,
        AppLock.WindowIsland.Modules.WindowIslandReminderStore? reminders,
        bool startNow = true)
    {
        _notesStoreRef = notes;
        _reminderStoreRef = reminders;

        if (notes is null || reminders is null)
        {
            _contentSync?.StopAsync();
            return;
        }

        if (startNow && SyncAuth is { CanSync: true, Account: { } account })
        {
            StartContentSync(account.Uid);
        }
    }

    private static void StartContentSync(string uid)
    {
        if (_notesStoreRef is null || _reminderStoreRef is null) return;

        _contentSync ??= new AppLock.Sync.Content.ContentSyncService(
            CreateRtdb(),
            () => Settings.Sync,
            ReadDataKey,
            () => _notesStoreRef,
            () => _reminderStoreRef,
            () => ClipboardStore,
            () => Settings.Clipboard,
            message => System.Diagnostics.Debug.WriteLine(message));

        _contentSync.Start(uid, SyncDevice.DeviceId);
    }

    public static AppLock.Sync.Content.ContentSyncService? ContentSync => _contentSync;

    public static Task SyncContentNowAsync() => _contentSync?.SyncNowAsync() ?? Task.CompletedTask;

    /// <summary>Locks one BitLocker drive (feature 25, tier 2). The OS drive is refused by the service.</summary>
    private static async Task<SyncCommandOutcome> LockBitLockerDriveAsync(string letter)
    {
        if (!BitLockerSupportService.IsElevated)
        {
            return SyncCommandOutcome.NeedsElevation("BitLocker needs AppLock to run with administrator rights.");
        }

        var normalized = letter.TrimEnd(':').ToUpperInvariant();
        var result = await BitLockerService.LockAsync(normalized).ConfigureAwait(false);

        return result.Success
            ? SyncCommandOutcome.Ok($"Drive {normalized}: is locked.")
            : SyncCommandOutcome.Failed(result.ErrorMessage ?? "The drive could not be locked.");
    }

    /// <summary>
    /// Unlocks one drive with the password the dashboard sealed for this PC (feature 25, tier 3). The
    /// password only exists in memory here; the command node is deleted by the processor afterwards.
    /// </summary>
    private static async Task<SyncCommandOutcome> UnlockBitLockerDriveAsync(string letter, SyncEnvelope envelope)
    {
        if (!BitLockerSupportService.IsElevated)
        {
            return SyncCommandOutcome.NeedsElevation("BitLocker needs AppLock to run with administrator rights.");
        }

        var key = ReadDataKey();
        if (key is null || key.Length != 32)
        {
            return SyncCommandOutcome.Rejected("Set the Sync passphrase on this PC before unlocking a drive.");
        }

        string password;
        try
        {
            password = SyncEnvelopeCipher.DecryptString(
                key, envelope, "bitlocker.unlock", SyncEnvelope.CurrentVersion);
        }
        catch
        {
            return SyncCommandOutcome.Rejected("The drive password could not be opened on this PC.");
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }

        if (password.Length is 0 or > 256)
        {
            return SyncCommandOutcome.Rejected("The drive password is not valid.");
        }

        var normalized = letter.TrimEnd(':').ToUpperInvariant();

        try
        {
            var result = await BitLockerService.UnlockWithPassphraseAsync(normalized, password).ConfigureAwait(false);

            return result.Success
                ? SyncCommandOutcome.Ok($"Drive {normalized}: is unlocked.")
                : SyncCommandOutcome.Failed(result.ErrorMessage ?? "The drive could not be unlocked.");
        }
        finally
        {
            password = string.Empty;
        }
    }

    /// <summary>
    /// Reads one saved Wi-Fi key on request (feature 30). Off unless the owner turned requests on; the
    /// result is sealed under the data key and the processor deletes it after a minute.
    /// </summary>
    private static async Task<SyncCommandOutcome> ReadWifiPasswordAsync(string ssid)
    {
        if (!Settings.Sync.WifiPasswordRequests)
        {
            return SyncCommandOutcome.Rejected("Wi-Fi password requests are switched off on this PC.");
        }

        if (!BitLockerSupportService.IsElevated)
        {
            return SyncCommandOutcome.NeedsElevation("Reading a saved Wi-Fi key needs administrator rights.");
        }

        // The existing Wi-Fi page already reads the saved profiles through netsh; reused as-is so
        // there is one implementation of this risky read.
        var networks = await WifiPasswordService.GetSavedNetworksAsync().ConfigureAwait(false);
        var network = networks.FirstOrDefault(item =>
            item.Ssid.Equals(ssid, StringComparison.Ordinal));

        if (network is null)
        {
            return SyncCommandOutcome.Failed($"{ssid} is not saved on this PC.");
        }

        if (network.IsOpen || string.IsNullOrEmpty(network.Password))
        {
            return SyncCommandOutcome.Failed($"{ssid} has no saved key (open network or no access).");
        }

        var password = network.Password;

        var key = ReadDataKey();
        if (key is null || key.Length != 32)
        {
            return SyncCommandOutcome.Rejected("Set the Sync passphrase on this PC before reading a Wi-Fi password.");
        }

        try
        {
            var secret = SyncEnvelopeCipher.EncryptString(
                key, password, $"wifi.password/{ssid}", SyncEnvelope.CurrentVersion);

            return SyncCommandOutcome.OkWithSecret($"{ssid}'s password is ready for a minute.", secret);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Locks a protected app again (feature 23, tier 2). Strengthening is always allowed.</summary>
    private static SyncPowerOutcome LockProtectedApp(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var ruleId)) return new SyncPowerOutcome(false, "That app id is not valid.");

        var rule = Settings.LockRules.FirstOrDefault(item => item.Id == ruleId);
        if (rule is null) return new SyncPowerOutcome(false, "That app is not protected on this PC.");

        rule.Mode = Models.LockRuleMode.AlwaysLocked;
        SettingsStore.Save(Settings);

        return new SyncPowerOutcome(true, $"{(string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ProcessName : rule.DisplayName)} is locked again.");
    }

    /// <summary>Protects another app (feature 23, tier 2).</summary>
    private static SyncPowerOutcome AddProtectedApp(string name, string? process)
    {
        var display = (name ?? string.Empty).Trim();
        if (display.Length == 0) return new SyncPowerOutcome(false, "The app name is empty.");

        var rule = new Models.LockRule
        {
            DisplayName = display,
            ProcessName = string.IsNullOrWhiteSpace(process) ? display : process.Trim(),
            Mode = Models.LockRuleMode.AlwaysLocked,
        };

        // LockManager rejects duplicates and saves the settings file itself.
        LockManager.AddRule(rule);

        return Settings.IsProtectionEnabled
            ? new SyncPowerOutcome(true, $"{display} is protected now.")
            : new SyncPowerOutcome(true,
                $"{display} is in the protected list. Protection is off on this PC, so it locks only after protection is turned on there.");
    }

    /// <summary>Removes protection (feature 23, tier 3). Weakening needs a step-up proof.</summary>
    private static SyncPowerOutcome RemoveProtectedApp(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var ruleId)) return new SyncPowerOutcome(false, "That app id is not valid.");

        var rule = Settings.LockRules.FirstOrDefault(item => item.Id == ruleId);
        if (rule is null) return new SyncPowerOutcome(false, "That app is not protected on this PC.");

        var display = string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ProcessName : rule.DisplayName;
        LockManager.RemoveRule(ruleId);

        return new SyncPowerOutcome(true, $"{display} is no longer protected.");
    }

    /// <summary>Turns a website category on or off (feature 29, tier 3 when turning it off).</summary>
    private static SyncPowerOutcome EditWebCategory(string id, bool on)
    {
        var settings = Settings;

        if (!settings.WebFilter.Categories.TryGetValue(id, out var category))
        {
            return new SyncPowerOutcome(false, "This PC does not know that category.");
        }

        category.Enabled = on;
        SettingsStore.Save(settings);

        try { WebFilterService.UpdatePolicy(); } catch { }
        try { WebFilterListService.Refresh(); } catch { }

        return new SyncPowerOutcome(true, $"The {id} category is {(on ? "filtered" : "no longer filtered")}.");
    }

    /// <summary>Adds or removes one domain from the website lists (feature 29).</summary>
    private static SyncPowerOutcome EditWebList(WebListEdit edit, string domain)
    {
        var value = (domain ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0) return new SyncPowerOutcome(false, "The domain is empty.");

        var settings = Settings;
        var filter = settings.WebFilter;

        switch (edit)
        {
            case WebListEdit.BlockAdd:
                if (filter.AlwaysBlock.Any(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SyncPowerOutcome(true, $"{value} is already blocked.");
                }

                filter.AlwaysAllow.RemoveAll(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase));
                filter.AlwaysBlock.Add(new Models.DomainEntry { Domain = value });
                break;

            case WebListEdit.BlockRemove:
                filter.AlwaysBlock.RemoveAll(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase));
                break;

            case WebListEdit.AllowAdd:
                if (filter.AlwaysAllow.Any(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SyncPowerOutcome(true, $"{value} is already allowed.");
                }

                filter.AlwaysBlock.RemoveAll(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase));
                filter.AlwaysAllow.Add(new Models.DomainEntry { Domain = value });
                break;

            case WebListEdit.AllowRemove:
                filter.AlwaysAllow.RemoveAll(entry => entry.Domain.Equals(value, StringComparison.OrdinalIgnoreCase));
                break;
        }

        SettingsStore.Save(settings);

        try { WebFilterService.UpdatePolicy(); } catch { }
        try { WebFilterListService.Refresh(); } catch { }

        var verb = edit switch
        {
            WebListEdit.BlockAdd => "blocked",
            WebListEdit.BlockRemove => "no longer blocked",
            WebListEdit.AllowRemove => "no longer always allowed",
            _ => "always allowed",
        };

        return new SyncPowerOutcome(true, $"{value} is {verb}.");
    }

    /// <summary>Text the dashboard asked this PC to copy (feature 21, tier 2).</summary>
    /// <summary>Changes how many clipboard rows the PC keeps and uploads.</summary>
    /// <summary>Silences or enables Window Island event cards for remote commands.</summary>
    private static SyncPowerOutcome SetRemoteDnd(bool enabled)
    {
        var settings = Settings;
        settings.Sync.ShowRemoteCards = !enabled;
        SettingsStore.Save(settings);
        _ = Task.Run(() => SyncEngine.SyncNowAsync());

        return new SyncPowerOutcome(true,
            enabled
                ? "Remote DND turned on — remote event cards are silenced on this PC."
                : "Remote DND turned off — remote event cards will appear on this PC.");
    }

    private static SyncPowerOutcome SetRemoteClipboardItemsAsync(int count)
    {
        var settings = Settings;
        settings.Sync.ClipboardItems = Math.Clamp(count, 1, 200);
        SettingsStore.Save(settings);

        return new SyncPowerOutcome(true,
            $"Clipboard history keeps the newest {settings.Sync.ClipboardItems} item(s).");
    }

    public static async Task<SyncPowerOutcome> SetRemoteClipboardAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new SyncPowerOutcome(false, "The text is empty.");
        if (System.Text.Encoding.UTF8.GetByteCount(text) > 65_536)
        {
            return new SyncPowerOutcome(false, "The text is larger than 64 KB.");
        }

        try
        {
            await RunOnUiThreadAsync(() =>
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                return true;
            }).ConfigureAwait(false);

            return new SyncPowerOutcome(true, "Text placed on the clipboard.");
        }
        catch (Exception ex)
        {
            return new SyncPowerOutcome(false, $"The clipboard could not be set: {ex.Message}");
        }
    }

    private static IReadOnlyList<ISyncModule> CreateSyncModules()
    {
        var modules = new List<ISyncModule>
        {
            new BatterySyncModule(),
            new PerfSyncModule(),
            new RadiosSyncModule(),
            new DisplaySyncModule(ReadBrightnessAsync, ReadBlurActive),
            new AudioSyncModule(SyncAudioMixer),
            new AudioDevicesSyncModule(),
            new MediaSyncModule(MediaSessions),
        };

        // The per-app list needs the one shared mixer; without it the mixer category simply never uploads.
        if (SyncAudioMixer is { } mixer) modules.Add(new AudioAppsSyncModule(mixer));

        modules.AddRange(CreateMirrorModules());

        return modules;
    }

    /// <summary>
    /// The read-only mirrors (spec features 22, 23, 27, 28 and 29). They only upload while a dashboard is
    /// open and every list is encrypted, because app names, device names and website lists are personal.
    /// </summary>
    private static IReadOnlyList<ISyncModule> CreateMirrorModules() => new ISyncModule[]
    {
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Apps,
            "data/apps",
            CollectRunningAppsAsync,
            TimeSpan.FromSeconds(10)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Protected,
            "data/protected",
            _ => Task.FromResult<object?>(AppLock.Sync.Mirrors.MirrorSnapshots.ProtectedApps(
                Settings.LockRules, Settings.IsProtectionEnabled)),
            TimeSpan.FromSeconds(30)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Lan,
            "data/lan",
            CollectLanDevicesAsync,
            TimeSpan.FromSeconds(120)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Ports,
            "data/ports",
            CollectPortsAsync,
            TimeSpan.FromSeconds(60)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.WebFilter,
            "data/webfilter",
            _ => Task.FromResult<object?>(AppLock.Sync.Mirrors.MirrorSnapshots.WebLists(Settings.WebFilter)),
            TimeSpan.FromSeconds(60)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.ScreenTime,
            "data/screentime",
            CollectScreenTimeAsync,
            TimeSpan.FromSeconds(60)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Usage,
            "data/usage",
            CollectUsageAsync,
            TimeSpan.FromSeconds(120)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.NetRules,
            "data/netrules",
            _ => Task.FromResult<object?>(AppLock.Sync.Mirrors.MirrorSnapshots.NetRules(Settings.NetworkRules)),
            TimeSpan.FromSeconds(60)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.BitLocker,
            "data/bitlocker",
            CollectBitLockerAsync,
            TimeSpan.FromSeconds(120)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.WifiPasswords,
            "data/wifipasswords",
            CollectWifiSsidsAsync,
            TimeSpan.FromSeconds(300)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Controls,
            "data/controls",
            _ => Task.FromResult<object?>(AppLock.Sync.Mirrors.MirrorSnapshots.Controls(
                Settings.Keyboard.Enabled, Settings.VolumeMixer.LockMicrophoneVolume,
                Settings.Sync.ClipboardItems, remoteDnd: !Settings.Sync.ShowRemoteCards)),
            TimeSpan.FromSeconds(15)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.PcInfo,
            "data/pcinfo",
            CollectPcInfoAsync,
            TimeSpan.FromSeconds(300)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Bandwidth,
            "data/bandwidth",
            CollectBandwidthAsync,
            TimeSpan.FromSeconds(120)),
        new AppLock.Sync.Modules.MirrorSyncModule(
            AppLock.Sync.Engine.SyncCategories.Notifications,
            "data/notifications",
            CollectNotificationsAsync,
            TimeSpan.FromSeconds(15)),
    };

    private sealed record PersistedNotificationDto(
        Guid Id,
        string? AppName,
        string? Title,
        string? Detail,
        DateTime ReceivedAt,
        bool IsPinned,
        bool IsRead);

    /// <summary>Recent Window Island notifications from local history (end-to-end encrypted).</summary>
    private static Task<object?> CollectNotificationsAsync(CancellationToken ct)
    {
        return Task.Run<object?>(() =>
        {
            try
            {
                string path = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AppLock", "island", "notifications_history.json");
                if (!System.IO.File.Exists(path)) return null;

                using var fs = new System.IO.FileStream(
                    path,
                    System.IO.FileMode.Open,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite);
                var items = System.Text.Json.JsonSerializer.Deserialize<List<PersistedNotificationDto>>(fs);
                if (items == null) return null;

                var rows = items.Select(n => new AppLock.Sync.Mirrors.MirrorSnapshots.NotificationRow(
                    n.Id.ToString("N"),
                    n.AppName ?? "Other",
                    n.Title ?? string.Empty,
                    n.Detail ?? string.Empty,
                    n.ReceivedAt,
                    n.IsPinned,
                    n.IsRead));

                return AppLock.Sync.Mirrors.MirrorSnapshots.Notifications(rows);
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>The BitLocker drive list (feature 25); a machine without BitLocker reports nothing.</summary>
    private static Task<object?> CollectBitLockerAsync(CancellationToken ct)
    {
        return Task.Run<object?>(async () =>
        {
            try
            {
                var drives = await BitLockerService.GetDrivesAsync(ct).ConfigureAwait(false);
                return AppLock.Sync.Mirrors.MirrorSnapshots.BitLockerDrives(drives);
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>
    /// Saved Wi-Fi profile names, and only while the owner enabled password requests. The list is
    /// names alone; the keys are never collected here (feature 30).
    /// </summary>
    private static Task<object?> CollectWifiSsidsAsync(CancellationToken ct)
    {
        return Task.Run<object?>(async () =>
        {
            if (!Settings.Sync.WifiPasswordRequests) return null;

            try
            {
                var networks = await WifiPasswordService.GetSavedNetworksAsync().ConfigureAwait(false);
                return AppLock.Sync.Mirrors.MirrorSnapshots.WifiSsids(networks.Select(item => item.Ssid));
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>Last seven days of per-app foreground time (spec feature 24).</summary>
    private static Task<object?> CollectScreenTimeAsync(CancellationToken ct)
    {
        return Task.Run<object?>(() =>
        {
            try
            {
                var store = ScreenTimeService.Store;
                var today = DateOnly.FromDateTime(DateTime.Now);
                var from = today.AddDays(-6);

                return AppLock.Sync.Mirrors.MirrorSnapshots.ScreenTime(
                    store.GetAppUsage(from, today), from, today, store.GetUnlocks(from, today),
                    Settings.ScreenTime.TrackingEnabled);
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>A compact PC Checker summary, collected only while a dashboard is open.</summary>
    private static Task<object?> CollectPcInfoAsync(CancellationToken ct)
    {
        return Task.Run<object?>(async () =>
        {
            try
            {
                var collector = AppLock.Services.PcChecker.InfoCollector.CreateDefault();
                var sections = await collector.CollectManyAsync(
                    new[] { "os", "firmware", "cpu", "memory", "gpu", "display", "storage", "network", "battery", "security" },
                    new AppLock.Services.PcChecker.CollectOptions
                    {
                        Level = AppLock.Models.PcChecker.DetailLevel.Basic,
                        HideIdentifiers = true,
                    },
                    null,
                    ct).ConfigureAwait(false);

                return AppLock.Sync.Mirrors.MirrorSnapshots.PcInfo(sections);
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>Daily traffic totals and today's busiest apps for the bandwidth mirror.</summary>
    private static Task<object?> CollectBandwidthAsync(CancellationToken ct)
    {
        return Task.Run<object?>(async () =>
        {
            try
            {
                var usage = SpeedMeterService?.Usage;
                var days = new List<(DateOnly Day, long Down, long Up)>();

                for (var offset = 13; offset >= 0; offset--)
                {
                    var day = DateTime.Today.AddDays(-offset);
                    var (down, up) = usage?.Total(day, day.AddDays(1)) ?? (0, 0);
                    days.Add((DateOnly.FromDateTime(day), down, up));
                }

                IReadOnlyList<AppBandwidthUsage> apps = Array.Empty<AppBandwidthUsage>();

                try
                {
                    apps = await AppBandwidthProvider.QueryAsync(
                        new DateTimeOffset(DateTime.Today), DateTimeOffset.Now, ct).ConfigureAwait(false);
                }
                catch
                {
                    // Windows may not report per-app usage yet; the daily totals still upload.
                }

                return AppLock.Sync.Mirrors.MirrorSnapshots.Bandwidth(days, apps);
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>Daily totals for the usage mirror.</summary>
    private static Task<object?> CollectUsageAsync(CancellationToken ct)
    {
        return Task.Run<object?>(() =>
        {
            try
            {
                var store = ScreenTimeService.Store;
                var today = DateOnly.FromDateTime(DateTime.Now);

                return AppLock.Sync.Mirrors.MirrorSnapshots.Usage(store.GetDayTotals(today.AddDays(-13), today));
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    /// <summary>
    /// Apps that own a visible top-level window. Window titles are deliberately not collected (feature 22).
    /// </summary>
    private static Task<object?> CollectRunningAppsAsync(CancellationToken ct)
    {
        return Task.Run<object?>(() =>
        {
            var apps = new List<(string Name, string Exe)>();
            var self = Environment.ProcessId;

            foreach (var process in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (process.Id == self || process.MainWindowHandle == IntPtr.Zero) continue;

                    apps.Add((process.ProcessName, SafeExecutablePath(process)));
                }
                catch
                {
                    // A process that exited between enumeration and inspection is simply skipped.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return AppLock.Sync.Mirrors.MirrorSnapshots.RunningApps(apps);
        }, ct);
    }

    /// <summary>Focus, maximize, minimize or close the first open window of one process.</summary>
    private static Task<SyncPowerOutcome> ControlRemoteWindowAsync(string process, RemoteWindowAction action)
    {
        return Task.Run(() =>
        {
            try
            {
                var windowAction = action switch
                {
                    RemoteWindowAction.Focus => WindowControlAction.Focus,
                    RemoteWindowAction.Maximize => WindowControlAction.Maximize,
                    RemoteWindowAction.Minimize => WindowControlAction.Minimize,
                    _ => WindowControlAction.Close,
                };

                var windows = WindowEnumerator.EnumerateWindows(includeSelf: false, loadIcons: false);

                var match = windows.FirstOrDefault(window =>
                    string.Equals(window.ProcessName, process, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(System.IO.Path.GetFileNameWithoutExtension(window.ProcessPath), process,
                        StringComparison.OrdinalIgnoreCase));

                if (match is null)
                {
                    return new SyncPowerOutcome(false, $"No open window for {process} was found on this PC.");
                }

                return AppLock.Services.WindowEnumerator.PerformWindowAction(match.Handle, windowAction)
                    ? new SyncPowerOutcome(true, $"{windowAction} sent to {match.ProcessName}.")
                    : new SyncPowerOutcome(false, $"Windows did not accept {windowAction} for {match.ProcessName}.");
            }
            catch (Exception ex)
            {
                return new SyncPowerOutcome(false, $"The window action failed: {ex.Message}");
            }
        });
    }

    /// <summary>True while the blur overlay is shown; null before the brightness service starts.</summary>
    private static bool? ReadBlurActive() => BrightnessHotkeyManager?.IsBlurActive;

    private static string SafeExecutablePath(System.Diagnostics.Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? process.ProcessName;
        }
        catch
        {
            return process.ProcessName;
        }
    }

    private static async Task<object?> CollectLanDevicesAsync(CancellationToken ct)
    {
        try
        {
            var seen = await NetworkScannerService.ScanOnceAsync(ct).ConfigureAwait(false);
            var seenByMac = seen
                .GroupBy(device => device.MacAddress, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            // The scan only returns devices that answered now. The dashboard also needs the ones that
            // have gone quiet, so start from the saved list and refresh only the devices just seen.
            var merged = new List<NetworkDeviceEntry>();
            var knownMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var known in Settings.KnownNetworkDevices)
            {
                knownMacs.Add(known.MacAddress);

                if (!seenByMac.TryGetValue(known.MacAddress, out var current))
                {
                    merged.Add(known);
                    continue;
                }

                merged.Add(new NetworkDeviceEntry
                {
                    MacAddress = known.MacAddress,
                    IpAddress = current.IpAddress,
                    FriendlyName = known.FriendlyName,
                    Hostname = string.IsNullOrWhiteSpace(current.Hostname) ? known.Hostname : current.Hostname,
                    DeviceType = current.DeviceType == NetworkDeviceType.Unknown ? known.DeviceType : current.DeviceType,
                    IsThisDevice = current.IsThisDevice,
                    FirstSeen = known.FirstSeen,
                    LastSeen = current.LastSeen,
                    IsTrusted = known.IsTrusted,
                });
            }

            foreach (var device in seen)
            {
                if (knownMacs.Add(device.MacAddress)) merged.Add(device);
            }

            return AppLock.Sync.Mirrors.MirrorSnapshots.LanDevices(
                merged, Settings.NetworkDeviceScanner.ScannerEnabled,
                Settings.NetworkDeviceScanner.ScanIntervalSeconds);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<object?> CollectPortsAsync(CancellationToken ct)
    {
        try
        {
            var service = new AppLock.Services.Firewall.ListeningPortService();
            var ports = await service.GetListeningPortsAsync(ct).ConfigureAwait(false);
            return AppLock.Sync.Mirrors.MirrorSnapshots.Ports(ports);
        }
        catch
        {
            return null;
        }
    }

    private static AppLock.Sync.Media.MediaSessionService? _mediaSessions;

    private static AppLock.Sync.Media.MediaSessionService MediaSessions
        => _mediaSessions ??= new AppLock.Sync.Media.MediaSessionService();

    /// <summary>
    /// The data key for encrypted categories. A PC without a master key uploads nothing encrypted, which
    /// is what "commit later, don't invent a key" means here: names and titles never leave in clear.
    /// </summary>
    private static byte[]? ReadDataKey()
    {
        var crypto = SyncCrypto;
        if (!crypto.IsUnlocked && !crypto.TryLoadMasterKey()) return null;

        return crypto.DeriveDataKey();
    }

    /// <summary>True once this PC has a Sync master key, so encrypted lists have something to use.</summary>
    public static bool HasMasterKey => SyncCrypto.IsUnlocked || SyncCrypto.TryLoadMasterKey();

    /// <summary>
    /// First-time Sync passphrase setup: creates the master key, wraps it into the passphrase and recovery
    /// slots and publishes only the wrapped blobs, so the dashboard can unlock the same data key.
    /// </summary>
    public static async Task<(bool Ok, string Message, string RecoveryKey)> SetUpSyncEncryptionAsync(
        string passphrase)
    {
        if (SyncAuth.Account is not { } account) return (false, "Sign in before you set a passphrase.", string.Empty);
        if (!account.EmailVerified) return (false, "Verify your email before you set a passphrase.", string.Empty);
        if ((passphrase ?? string.Empty).Trim().Length < 10)
        {
            return (false, "Use a Sync passphrase of at least 10 characters.", string.Empty);
        }

        try
        {
            var setup = SyncCrypto.CreateSetup(account.Uid, passphrase, out var recoveryKey);
            var rtdb = CreateRtdb();
            await AppLock.Sync.Crypto.SyncKeyPublisher.PublishAsync(rtdb, account.Uid, setup)
                .ConfigureAwait(false);
            try
            {
                await AppLock.Sync.Crypto.SyncKeyPublisher.PublishAdminSlotAsync(
                        rtdb, account.Uid, SyncCrypto.EnsureMasterKey())
                    .ConfigureAwait(false);
            }
            catch
            {
                // The passphrase setup already worked; the admin slot is added on the next start.
            }

            return (true, "Sync encryption is on. The dashboard can now unlock with this passphrase.", recoveryKey);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Sync] key setup failed: {ex.Message}");
            return (false, "The key slots could not be published. Check your connection and try again.", string.Empty);
        }
    }

    private static IRtdbClient CreateRtdb()
    {
        var config = SyncConfigStore.Load();
        return config.DatabaseRestUri is { } endpoint
            ? new RtdbClient(endpoint, SyncAuth.GetIdTokenAsync,
                refreshToken: SyncAuth.RefreshIdTokenAsync, bytesReceived: RecordSyncDown)
            : new UnavailableRtdbClient();
    }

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

            return await service.GetBrightnessAsync(Settings.Brightness.SelectedDisplayId).WaitAsync(System.TimeSpan.FromSeconds(5), ct);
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

    private static ActivityLogService? _activityLog;

    /// <summary>Local activity log and screenshots (log.md). Inert until the user starts a session on the Sync page.</summary>
    public static ActivityLogService ActivityLog
    {
        get
        {
            if (_activityLog == null)
            {
                string? root = ActivityLogStore.TryNormalizeRoot(Settings.ActivityLog.CustomStoragePath, out string custom)
                    ? custom
                    : null;
                _activityLog = new ActivityLogService(Settings, () => SettingsStore.Save(Settings), new ActivityLogStore(root));
            }
            return _activityLog;
        }
    }

    /// <summary>
    /// Starts a logging session when AppLock starts, if the user turned on auto-start and at least
    /// one category is on. Silent otherwise. Call on the UI thread at app startup, even when the
    /// app starts minimized in the tray, and again after the window is unlocked.
    /// </summary>
    public static void TryAutoStartActivityLog()
    {
        try
        {
            var options = Settings.ActivityLog;
            options.Clamp();
            if (!options.AutoStartLoggingEnabled) return;
            if (!options.ActiveWindowLoggingEnabled &&
                !options.SpecialKeyLoggingEnabled &&
                !options.TypedTextLoggingEnabled &&
                !options.AutomaticScreenshotsEnabled)
                return;

            var log = _activityLog;
            if (log is null || log.Status == ActivityLogStatus.Stopped)
            {
                log = ActivityLog;
                if (log.Status == ActivityLogStatus.Stopped) log.Start();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] auto-start failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Changes the folder for new activity logs and screenshots. Pass null to return to the default
    /// folder. Existing logs stay where they are. Returns false with a message when the folder is unusable.
    /// </summary>
    public static bool SetActivityLogFolder(string? path, out string error)
    {
        error = string.Empty;
        string? root = null;

        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!ActivityLogStore.TryNormalizeRoot(path, out string full))
            {
                error = "Choose an absolute folder that is not a drive root or the Windows folder.";
                return false;
            }

            try
            {
                System.IO.Directory.CreateDirectory(full);
            }
            catch (Exception ex)
            {
                error = "Cannot use that folder: " + ex.Message;
                return false;
            }

            root = full;
        }

        var log = _activityLog;
        _activityLog = null;
        log?.Shutdown();

        Settings.ActivityLog.CustomStoragePath = root ?? string.Empty;
        SettingsStore.Save(Settings);
        return true;
    }

    /// <summary>Called from the main window's exit path; stops the session without creating the service.</summary>
    public static void ShutdownActivityLog()
    {
        var log = _activityLog;
        _activityLog = null;
        log?.Shutdown();
    }

    public static void Reset()
    {
        _activityLog?.Dispose();
        _activityLog = null;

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

    /// <summary>
    /// One blur overlay for the whole app: the Brightness page, the hotkey and the dashboard
    /// all toggle, show and update the same overlay.
    /// </summary>
    public static AppLock.Services.Brightness.BlurOverlayService BlurOverlayService
    {
        get
        {
            if (_blurOverlayService == null)
            {
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                         ?? MainWindow.Instance?.DispatcherQueue;
                _blurOverlayService = new AppLock.Services.Brightness.BlurOverlayService(dq);
            }
            return _blurOverlayService;
        }
    }

    public static void InitializeBrightnessHotkeys(Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
    {
        if (_brightnessHotkeyManager == null)
        {
            var brightnessService = BrightnessService;
            var osdService = new AppLock.Services.Brightness.OsdService(dispatcherQueue);
            var blurOverlayService = BlurOverlayService;

            _brightnessHotkeyManager = new AppLock.Services.Brightness.BrightnessHotkeyManager(
                HotkeyService,
                brightnessService,
                osdService,
                blurOverlayService,
                dispatcherQueue);

            _brightnessHotkeyManager.RegisterAllHotkeys();
        }
    }

    /// <summary>
    /// Closes and disposes secondary WinUI windows (brightness OSD, blur overlay, volume overlay,
    /// eye care overlay) while the XAML host is still alive, preventing 0xC0000409 during exit teardown.
    /// </summary>
    public static void ShutdownSecondaryWindows()
    {
        try { _brightnessHotkeyManager?.Dispose(); } catch { }
        _brightnessHotkeyManager = null;

        try { _blurOverlayService?.Dispose(); } catch { }
        _blurOverlayService = null;

        try { _volumeOverlayService?.Dispose(); } catch { }
        _volumeOverlayService = null;

        try { _eyeCareScheduler?.Dispose(); } catch { }
        _eyeCareScheduler = null;
        _eyeCareOverlayService = null;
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
    public static event EventHandler? SpeedMeterWarnExcludedAppsChanged;

    public static void NotifySpeedMeterWarnExcludedAppsChanged()
        => SpeedMeterWarnExcludedAppsChanged?.Invoke(null, EventArgs.Empty);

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

    // ── Camera ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Camera enumeration and control. Property control uses DirectShow so it keeps working
    /// while another app is streaming; the preview backend arrives with the preview milestone.
    /// </summary>
    public static AppLock.Camera.ICameraService CameraService
    {
        get
        {
            if (_cameraService == null)
                _cameraService = new AppLock.Camera.CameraService();
            return _cameraService;
        }
    }

    // ── Face Lock ─────────────────────────────────────────────────────────────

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

    /// <summary>
    /// Raised (on the UI thread) after the microphone lock is switched, whatever switched it: the Island's
    /// Controls tab, the Volume Mixer page, Sync settings or the dashboard. Pages that show the switch listen
    /// instead of waiting for the next visit.
    /// </summary>
    public static event EventHandler<bool>? MicrophoneVolumeLockChanged;

    /// <summary>Re-reads settings and re-checks the held microphone levels.</summary>
    public static void RefreshMicrophoneVolumeLock() => _microphoneVolumeLockService?.Refresh();

    /// <summary>
    /// The microphone lock: hold every microphone at the level AppLock set, so a change made by Windows, a
    /// driver or a chat app is put back. The Island's Controls tab, the Volume Mixer page, Sync settings and
    /// the dashboard all flip this one switch, so each of them shows what the others did.
    /// </summary>
    public static void SetMicrophoneVolumeLock(bool locked)
    {
        var settings = Settings;
        settings.VolumeMixer.LockMicrophoneVolume = locked;

        // Whatever the microphones sit at right now is the level that should stick.
        if (locked) MicrophoneVolumeLockService?.CaptureCurrentVolumes();

        SettingsStore.Save(settings);
        RefreshMicrophoneVolumeLock();

        // Every page that shows the switch updates now rather than on its next visit.
        try { MicrophoneVolumeLockChanged?.Invoke(null, locked); } catch { }

        // The dashboard offers the same switch; it should not wait out the mirror's 15 s interval.
        _syncEngine?.RequestCollect(AppLock.Sync.Engine.SyncCategories.Controls);
    }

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
