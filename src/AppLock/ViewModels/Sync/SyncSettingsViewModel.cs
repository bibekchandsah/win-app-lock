using System;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Auth;
using AppLock.Sync.Commands;
using AppLock.Sync.Devices;
using AppLock.Sync.Engine;
using AppLock.Sync.Rtdb;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppLock.ViewModels.Sync;

/// <summary>
/// State and commands for the Sync settings page's Account section. It owns no window, so the page
/// decides how to ask for confirmation (delete account) and shows the messages this VM collects.
/// </summary>
public partial class SyncSettingsViewModel : ObservableObject
{
    private readonly SyncAuthService _auth;
    private readonly SyncDeviceService _device;

    public SyncSettingsViewModel(SyncAuthService auth, SyncDeviceService device)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        RefreshState();
    }

    public SyncConfig Config => _auth.Config;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedIn))]
    [NotifyPropertyChangedFor(nameof(DeviceSignedInVisibility))]
    [NotifyPropertyChangedFor(nameof(DeviceNotLinkedVisibility))]
    [NotifyPropertyChangedFor(nameof(DeviceLinkedVisibility))]
    [NotifyPropertyChangedFor(nameof(NeedsVerification))]
    [NotifyPropertyChangedFor(nameof(VerificationBadge))]
    [NotifyPropertyChangedFor(nameof(AccountInitial))]
    [NotifyPropertyChangedFor(nameof(SignedInVisibility))]
    [NotifyPropertyChangedFor(nameof(SignedOutVisibility))]
    [NotifyPropertyChangedFor(nameof(UnverifiedVisibility))]
    private SyncAccountInfo? _account;

    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private bool _showPassword;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private string _error = string.Empty;
    [ObservableProperty] private int _passwordStrength;
    [ObservableProperty] private string _passwordHint = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeviceLinkedVisibility))]
    [NotifyPropertyChangedFor(nameof(DeviceNotLinkedVisibility))]
    [NotifyPropertyChangedFor(nameof(DeviceIdLabel))]
    private bool _isDeviceLinked;

    [ObservableProperty] private string _deviceName = string.Empty;
    [ObservableProperty] private string _deviceStatus = string.Empty;
    [ObservableProperty] private bool _canLinkDevice;
    [ObservableProperty] private string _ipInfoText = string.Empty;
    [ObservableProperty] private string _ipAddressText = string.Empty;
    [ObservableProperty] private string _ipPlaceText = string.Empty;
    [ObservableProperty] private string _ipProviderText = string.Empty;
    [ObservableProperty] private string _ipUpdatedText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IpDetailsVisibility))]
    [NotifyPropertyChangedFor(nameof(IpPlaceholderVisibility))]
    private bool _hasIpDetails;

    public Visibility IpDetailsVisibility => HasIpDetails ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IpPlaceholderVisibility => HasIpDetails ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty] private string _syncStatusText = string.Empty;
    [ObservableProperty] private string _dataUsedToday = string.Empty;
    [ObservableProperty] private string _queueText = string.Empty;
    [ObservableProperty] private string _lastSyncText = string.Empty;
    [ObservableProperty] private string _cadenceText = string.Empty;

    [ObservableProperty] private bool _batterySyncEnabled;
    [ObservableProperty] private bool _perfSyncEnabled;
    [ObservableProperty] private bool _radiosSyncEnabled;
    [ObservableProperty] private bool _displaySyncEnabled;
    [ObservableProperty] private bool _audioSyncEnabled;

    private bool _loadingCategories;

    public bool IsSignedIn => Account is not null;
    public bool NeedsVerification => Account is { EmailVerified: false };
    public bool IsConfigured => Config.IsConfigured;
    public bool GoogleAvailable => Config.GoogleSignInAvailable;

    public string VerificationBadge => NeedsVerification ? "Email not verified" : "Email verified";

    /// <summary>The avatar is just the first character of the email, never a remote image.</summary>
    public string AccountInitial => Account is { Email.Length: > 0 } account
        ? account.Email[..1].ToUpperInvariant()
        : "?";

    public string ProjectLabel => Config.UseEmulator
        ? $"Emulator · {Config.EmulatorHost}:{Config.AuthEmulatorPort}"
        : string.IsNullOrWhiteSpace(Config.ProjectId) ? "Not configured" : Config.ProjectId;

    public string PasswordRevealText => ShowPassword ? "Hide" : "Show";

    public PasswordRevealMode PasswordRevealMode =>
        ShowPassword ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;

    public Visibility DeviceSignedInVisibility => IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DeviceLinkedVisibility => IsSignedIn && IsDeviceLinked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DeviceNotLinkedVisibility => IsSignedIn && !IsDeviceLinked ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The short id is the only identifier the page shows; there is no secret in it.</summary>
    public string DeviceIdLabel => IsDeviceLinked ? $"Device id {_device.DeviceIdShort}" : string.Empty;

    public Visibility SignedInVisibility => IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SignedOutVisibility => IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
    public Visibility UnverifiedVisibility => NeedsVerification ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GoogleVisibility => GoogleAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GoogleMissingVisibility => GoogleAvailable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PasswordVisibility => string.IsNullOrEmpty(Password) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConfigMissingVisibility => IsConfigured ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConfigPresentVisibility => IsConfigured ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ErrorVisibility => string.IsNullOrEmpty(Error) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility MessageVisibility => string.IsNullOrEmpty(Message) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IdleVisibility => IsBusy ? Visibility.Collapsed : Visibility.Visible;

    partial void OnShowPasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordRevealMode));
        OnPropertyChanged(nameof(PasswordRevealText));
    }

    partial void OnPasswordChanged(string value)
    {
        // Strength is advice, not a gate: only the 10-character/common-password rule blocks.
        PasswordStrength = SyncPasswordPolicy.Strength(value);
        PasswordHint = string.IsNullOrEmpty(value)
            ? string.Empty
            : SyncPasswordPolicy.Check(value).Message;
        OnPropertyChanged(nameof(PasswordVisibility));
    }

    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(ErrorVisibility));

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(MessageVisibility));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(BusyVisibility));
        OnPropertyChanged(nameof(IdleVisibility));
    }

    /// <summary>Re-reads the session; the page calls this on StateChanged so the UI matches the service.</summary>
    public void RefreshState()
    {
        Account = _auth.Account;
        if (Account is not null)
        {
            Email = Account.Email;
            Password = string.Empty;
        }

        if (!string.IsNullOrEmpty(_auth.LastError) && string.IsNullOrEmpty(Error))
        {
            Error = _auth.LastError;
        }

        DeviceName = _device.DeviceName;
        IsDeviceLinked = _device.IsRegistered;
        CanLinkDevice = IsSignedIn && _auth.CanSync && Config.IsConfigured;
        DeviceStatus = DescribeDevice();
        UpdateIpSummary();
        RefreshSyncState();
        RefreshRemoteState();
    }

    /// <summary>Copies the category switches and the engine counters into bindable strings.</summary>
    private void RefreshSyncState()
    {
        _loadingCategories = true;
        var settings = AppLock.Services.ServiceContainer.Settings.Sync;
        BatterySyncEnabled = SyncCategories.IsEnabled(settings, SyncCategories.Battery);
        PerfSyncEnabled = SyncCategories.IsEnabled(settings, SyncCategories.Perf);
        RadiosSyncEnabled = SyncCategories.IsEnabled(settings, SyncCategories.Radios);
        DisplaySyncEnabled = SyncCategories.IsEnabled(settings, SyncCategories.Display);
        AudioSyncEnabled = SyncCategories.IsEnabled(settings, SyncCategories.Audio);
        _loadingCategories = false;

        var engine = AppLock.Services.ServiceContainer.SyncEngine;
        DataUsedToday = engine.DataUsedToday;
        QueueText = engine.QueueDepth == 0 ? "empty" : $"{engine.QueueDepth} pending";
        LastSyncText = engine.LastUpload is { } upload ? upload.LocalDateTime.ToString("HH:mm:ss") : "not yet";
        CadenceText = engine.HasViewer ? "Dashboard open · fast" : "Changes only";
        SyncStatusText = !IsDeviceLinked
            ? "Link this PC to start syncing."
            : engine.IsRunning
                ? string.IsNullOrEmpty(engine.LastError) ? "Running" : engine.LastError
                : "Stopped";
    }

    partial void OnBatterySyncEnabledChanged(bool value) => SetCategory(SyncCategories.Battery, value);

    partial void OnPerfSyncEnabledChanged(bool value) => SetCategory(SyncCategories.Perf, value);

    partial void OnRadiosSyncEnabledChanged(bool value) => SetCategory(SyncCategories.Radios, value);

    partial void OnDisplaySyncEnabledChanged(bool value) => SetCategory(SyncCategories.Display, value);

    partial void OnAudioSyncEnabledChanged(bool value) => SetCategory(SyncCategories.Audio, value);

    private void SetCategory(string id, bool enabled)
    {
        if (_loadingCategories) return;

        var settings = AppLock.Services.ServiceContainer.Settings;
        SyncCategories.SetEnabled(settings.Sync, id, enabled);
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        RefreshSyncState();
    }

    // ---------------------------------------------------------------- remote control (milestone 5)

    [ObservableProperty] private string _remoteStatusText = string.Empty;
    [ObservableProperty] private string _lastCommandText = string.Empty;
    [ObservableProperty] private bool _showRemoteCards;
    [ObservableProperty] private bool _remoteDndEnabled;

    private bool _loadingRemote;

    private static SyncSettings RemoteSettings => AppLock.Services.ServiceContainer.Settings.Sync;

    public bool RemoteControlEnabled => RemoteSettings.RemoteControlEnabled;

    public bool RemotePaused => RemoteSettings.RemotePaused;

    public bool RemoteUnlockEnabled => RemoteSettings.RemoteUnlockEnabled;

    public bool RemoteCameraCaptureEnabled => RemoteSettings.RemoteCameraCaptureEnabled;

    public bool IsClassEnabled(string classId)
        => SyncCommandCatalog.IsClassEnabled(RemoteSettings, classId);

    /// <summary>The tier this PC requires for one command class (1–3), for the settings combo box.</summary>
    public int ClassTier(string classId)
    {
        SyncCommandCatalog.EnsureDefaults(RemoteSettings);

        return RemoteSettings.Classes.TryGetValue(classId, out var policy)
            ? System.Math.Clamp(policy.MinTier, 1, 3)
            : 1;
    }

    /// <summary>Turning remote control on is the page's job to authenticate; this only stores it.</summary>
    public void SetRemoteControl(bool enabled)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.RemoteControlEnabled = enabled;
        if (!enabled) settings.Sync.RemotePaused = false;

        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        AppLock.Services.ServiceContainer.ApplySyncState();
        RefreshState();
    }

    /// <summary>The page checks Face Unlock setup and authentication before it calls this.</summary>
    public void SetRemoteUnlockEnabled(bool enabled)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.RemoteUnlockEnabled = enabled;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        RefreshRemoteState();
    }

    /// <summary>The page checks authentication before it calls this.</summary>
    public void SetRemoteCameraCaptureEnabled(bool enabled)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.RemoteCameraCaptureEnabled = enabled;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        RefreshRemoteState();
    }

    public void SetPaused(bool paused)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.RemotePaused = paused;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);

        RefreshRemoteState();
    }

    public void SetClassEnabled(string classId, bool enabled)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        SyncCommandCatalog.EnsureDefaults(settings.Sync);

        if (!settings.Sync.Classes.TryGetValue(classId, out var policy))
        {
            policy = new CommandClassPolicy();
            settings.Sync.Classes[classId] = policy;
        }

        policy.Enabled = enabled;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        RefreshRemoteState();
    }

    public void SetClassTier(string classId, int tier)
    {
        var settings = AppLock.Services.ServiceContainer.Settings;
        SyncCommandCatalog.EnsureDefaults(settings.Sync);

        if (settings.Sync.Classes.TryGetValue(classId, out var policy))
        {
            policy.MinTier = System.Math.Clamp(tier, 1, 3);
            AppLock.Services.ServiceContainer.SettingsStore.Save(settings);
        }

        RefreshRemoteState();
    }

    partial void OnShowRemoteCardsChanged(bool value)
    {
        if (_loadingRemote) return;

        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.ShowRemoteCards = value;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);

        _loadingRemote = true;
        RemoteDndEnabled = !value;
        _loadingRemote = false;

        AppLock.WindowIsland.Host.WindowIslandHost.Instance.NotifyRemoteDndChanged(!value);
        _ = System.Threading.Tasks.Task.Run(() => AppLock.Services.ServiceContainer.SyncEngine.SyncNowAsync());
    }

    partial void OnRemoteDndEnabledChanged(bool value)
    {
        if (_loadingRemote) return;

        var settings = AppLock.Services.ServiceContainer.Settings;
        settings.Sync.ShowRemoteCards = !value;
        AppLock.Services.ServiceContainer.SettingsStore.Save(settings);

        _loadingRemote = true;
        ShowRemoteCards = !value;
        _loadingRemote = false;

        AppLock.WindowIsland.Host.WindowIslandHost.Instance.NotifyRemoteDndChanged(value);
        _ = System.Threading.Tasks.Task.Run(() => AppLock.Services.ServiceContainer.SyncEngine.SyncNowAsync());
    }

    /// <summary>Copies the master switch, Pause and the pipeline counters into the page's labels.</summary>
    private void RefreshRemoteState()
    {
        _loadingRemote = true;
        ShowRemoteCards = RemoteSettings.ShowRemoteCards;
        RemoteDndEnabled = !RemoteSettings.ShowRemoteCards;
        _loadingRemote = false;

        var processor = AppLock.Services.ServiceContainer.SyncCommands;

        RemoteStatusText = !RemoteSettings.RemoteControlEnabled
            ? "Off. Nothing can be done to this PC from the web."
            : RemoteSettings.RemotePaused
                ? "Paused. Commands are rejected until you resume."
                : !IsDeviceLinked
                    ? "Waiting for this PC to be linked."
                    : processor.IsRunning
                        ? string.IsNullOrEmpty(processor.LastError)
                            ? $"Listening · {processor.HandledCount} command(s) handled"
                            : $"Listening · {processor.LastError}"
                        : "Stopped until you sign in and verify your email.";

        LastCommandText = processor.Audit.Last is { } entry
            ? $"{entry.At.ToLocalTime():HH:mm:ss} · {entry.Type} · {entry.Status}" +
              (entry.SecurityEvent ? " · security event" : string.Empty)
            : "No remote command has arrived yet.";
    }

    /// <summary>Copies the newest ipinfo.io answer into the card's rows.</summary>
    private void UpdateIpSummary()
    {
        var service = AppLock.Services.ServiceContainer.IpInfoService;
        var details = IsDeviceLinked ? service.LatestDetails : null;
        HasIpDetails = details is not null;

        if (details is null)
        {
            IpAddressText = string.Empty;
            IpPlaceText = string.Empty;
            IpProviderText = string.Empty;
            IpUpdatedText = string.Empty;
            IpInfoText = IsDeviceLinked ? "Press Info to read this PC's public IP details." : string.Empty;
            return;
        }

        IpAddressText = details.Ip;
        var place = string.Join(", ", new[] { details.City, details.Region, details.Country }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part.Trim()));
        IpPlaceText = string.IsNullOrEmpty(place) ? "—" : place;
        IpProviderText = string.IsNullOrWhiteSpace(details.Org) ? "—" : details.Org.Trim();
        IpUpdatedText = service.LastSuccessUtc is { } at
            ? $"Updated {at.ToLocalTime():HH:mm:ss}"
            : string.Empty;
        IpInfoText = service.SummaryText;
    }

    /// <summary>Info button: asks ipinfo.io again and returns the short details as text.</summary>
    public async Task<string> RefreshIpInfoTextAsync()
    {
        IsBusy = true;
        try
        {
            var text = await AppLock.Services.ServiceContainer.IpInfoService.RefreshInfoTextAsync();
            UpdateIpSummary();
            return text;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>More details button: one iplocate.io lookup and the full details as text.</summary>
    public Task<string> LoadIpLocateTextAsync()
        => AppLock.Services.ServiceContainer.IpInfoService.LoadMoreDetailsTextAsync();

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        await AppLock.Services.ServiceContainer.SyncEngine.SyncNowAsync();
        RefreshSyncState();
    }

    private string DescribeDevice()
    {
        if (!IsSignedIn) return "Sign in to link this PC to your account.";
        if (_auth.NeedsEmailVerification) return "Verify your email before this PC can be linked.";
        if (!Config.IsConfigured) return "Firebase is not configured, so this PC cannot be linked yet.";
        if (!IsDeviceLinked) return "Not linked yet. Link this PC to see it on the web dashboard.";
        if (!string.IsNullOrEmpty(_device.LastError)) return $"Linked · {_device.LastError}";

        return _device.IsRunning
            ? "Linked · online, sending a presence heartbeat every minute."
            : "Linked · presence starts when you are signed in and the email is verified.";
    }

    [RelayCommand]
    private Task SignInAsync() => RunAsync(
        () => _auth.SignInAsync(Email, Password),
        "Signed in.");

    [RelayCommand]
    private Task CreateAccountAsync() => RunAsync(
        () => _auth.CreateAccountAsync(Email, Password),
        "Account created. Check your inbox for the verification email.");

    [RelayCommand]
    private Task GoogleSignInAsync() => RunAsync(
        () => _auth.SignInWithGoogleAsync(),
        "Signed in with Google.");

    [RelayCommand]
    private Task ForgotPasswordAsync() => RunAsync(
        () => _auth.SendPasswordResetAsync(Email),
        "Password reset email sent.");

    [RelayCommand]
    private Task ResendVerificationAsync() => RunAsync(
        () => _auth.ResendVerificationEmailAsync(),
        "Verification email sent. Open it, then press Check again.");

    [RelayCommand]
    private Task CheckVerificationAsync() => RunAsync(async () =>
    {
        var account = await _auth.RefreshAccountAsync();
        if (account is { EmailVerified: true })
        {
            Message = "Email verified. Sync can now be turned on.";
        }
        else
        {
            Error = "Still not verified. Open the link in the email, then press Check again.";
        }
    });

    [RelayCommand]
    private Task SignOutAsync() => RunAsync(
        () => _auth.SignOutAsync(),
        "Signed out on this PC.");

    /// <summary>Links this PC the first time the page opens with a verified account.</summary>
    public async Task LinkDeviceIfNeededAsync()
    {
        if (IsDeviceLinked || !_auth.CanSync || _auth.Account is not { } account || !Config.IsConfigured) return;

        await RunAsync(async () =>
        {
            _device.SetDeviceName(DeviceName);
            await _device.RegisterAsync(account.Uid);
            _device.StartPresence(account.Uid);
        });
    }

    [RelayCommand]
    private Task LinkThisPcAsync() => LinkDeviceIfNeededAsync();

    [RelayCommand]
    private Task SaveDeviceNameAsync() => RunAsync(async () =>
    {
        _device.SetDeviceName(DeviceName);
        if (_auth.Account is { } account && _device.IsRegistered) await _device.RegisterAsync(account.Uid);
    }, "Device name saved.");

    /// <summary>Called by the page after its confirmation dialog.</summary>
    public async Task UnlinkDeviceAsync()
    {
        await RunAsync(
            () => _device.UnlinkAsync(_auth.Account?.Uid ?? string.Empty),
            "This PC is unlinked. Its cloud data is gone and nothing is uploading.");
    }

    /// <summary>Called by the page after its confirmation dialog.</summary>
    public async Task<bool> DeleteAccountAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        Error = string.Empty;
        Message = string.Empty;

        try
        {
            await _auth.DeleteAccountAsync();
            Message = "Account deleted.";
            return true;
        }
        catch (SyncAuthException ex)
        {
            Error = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Error = "Could not reach Firebase. Nothing was deleted.";
            return false;
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    private async Task RunAsync(Func<Task> action, string successMessage = "")
    {
        if (IsBusy) return;

        IsBusy = true;
        Error = string.Empty;
        Message = string.Empty;

        try
        {
            await action();
            if (!string.IsNullOrEmpty(successMessage)) Message = successMessage;
        }
        catch (SyncAuthException ex)
        {
            Error = ex.Message;
        }
        catch (RtdbException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Error = "Could not reach Firebase. Check your internet connection and try again.";
        }
        catch (Exception ex)
        {
            Error = $"Something went wrong: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }
}
