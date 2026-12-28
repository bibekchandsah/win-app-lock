using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Services;
using AppLock.Services.FaceLock;
using AppLock.Sync.Commands;
using AppLock.Sync.Devices;
using AppLock.ViewModels.Sync;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppLock.Views;

/// <summary>
/// Account section of the Sync settings page. The window-level concerns live here (confirmation
/// dialog, verification polling, password box plumbing); the state lives in the view model.
/// </summary>
public sealed partial class SyncSettingsPage : Page
{
    private DispatcherQueueTimer? _verificationTimer;

    public SyncSettingsViewModel ViewModel { get; }

    public SyncSettingsPage()
    {
        ViewModel = new SyncSettingsViewModel(ServiceContainer.SyncAuth, ServiceContainer.SyncDevice);
        InitializeComponent();

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += SyncSettingsPage_Loaded;
        Unloaded += SyncSettingsPage_Unloaded;
    }

    private async void SyncSettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.SyncAuth.StateChanged -= OnAuthStateChanged;
        ServiceContainer.SyncAuth.StateChanged += OnAuthStateChanged;

        try
        {
            // Best effort: restores a saved session and re-reads the verification flag.
            await ServiceContainer.SyncAuth.TryRestoreSessionAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SyncSettingsPage] restore failed: {ex.Message}");
        }

        ViewModel.RefreshState();
        UpdateVerificationPolling();
        RefreshRemoteUi();

        ServiceContainer.SyncDevice.StateChanged -= OnDeviceStateChanged;
        ServiceContainer.SyncDevice.StateChanged += OnDeviceStateChanged;

        ServiceContainer.SyncEngine.StateChanged -= OnSyncEngineStateChanged;
        ServiceContainer.SyncEngine.StateChanged += OnSyncEngineStateChanged;

        ServiceContainer.SyncCommands.StateChanged -= OnSyncCommandsStateChanged;
        ServiceContainer.SyncCommands.StateChanged += OnSyncCommandsStateChanged;

        // The microphone lock is one switch shared with the Volume Mixer page, the Island and the dashboard.
        ServiceContainer.MicrophoneVolumeLockChanged -= OnMicrophoneVolumeLockChanged;
        ServiceContainer.MicrophoneVolumeLockChanged += OnMicrophoneVolumeLockChanged;

        // First visit with a verified account links this PC; later visits only refresh the heartbeat.
        await ViewModel.LinkDeviceIfNeededAsync();
        RefreshRemoteUi();

        InitActivityLogUi();
    }

    private void SyncSettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.SyncAuth.StateChanged -= OnAuthStateChanged;
        ServiceContainer.SyncDevice.StateChanged -= OnDeviceStateChanged;
        ServiceContainer.SyncEngine.StateChanged -= OnSyncEngineStateChanged;
        ServiceContainer.SyncCommands.StateChanged -= OnSyncCommandsStateChanged;
        ServiceContainer.MicrophoneVolumeLockChanged -= OnMicrophoneVolumeLockChanged;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        StopVerificationPolling();
        ShutdownActivityLogUi();
    }

    private void OnAuthStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.RefreshState();
            UpdateVerificationPolling();
        });

    private void OnDeviceStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.RefreshState();
            RefreshRemoteUi();
        });

    private void OnSyncEngineStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.RefreshState();
            RefreshRemoteUi();
        });

    private void OnSyncCommandsStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.RefreshState();
            RefreshRemoteUi();
        });

    private async void UnlinkDevice_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Unlink this PC?",
            Content = "This removes this PC from your account, so it disappears from the web dashboard and " +
                      "stops sending status. Everything already synced under your account stays until you delete " +
                      "it. You can link this PC again at any time.",
            PrimaryButtonText = "Unlink this PC",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.UnlinkDeviceAsync();
        }
    }

    /// <summary>Reads ipinfo.io again and shows the short details; the dialog offers More details.</summary>
    private async void IpInfo_Click(object sender, RoutedEventArgs e)
    {
        var text = await ViewModel.RefreshIpInfoTextAsync();
        var details = ServiceContainer.IpInfoService.LatestDetails;
        var dialog = new ContentDialog
        {
            Title = "Public IP details",
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = BuildIpInfoContent(details, text),
            },
            PrimaryButtonText = "More details",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ShowIpLocateAsync();
        }
    }

    /// <summary>One iplocate.io lookup (1000 a day on the free key) and the full details.</summary>
    private async void IpMoreDetails_Click(object sender, RoutedEventArgs e) => await ShowIpLocateAsync();

    private async Task ShowIpLocateAsync()
    {
        var text = await ViewModel.LoadIpLocateTextAsync();
        var details = ServiceContainer.IpInfoService.LatestLocateDetails;
        var dialog = new ContentDialog
        {
            Title = "Full IP details from iplocate.io",
            Content = new ScrollViewer
            {
                MaxHeight = 480,
                Content = BuildIpLocateContent(details, text),
            },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme,
        };

        await dialog.ShowAsync();
    }

    private static string JoinParts(params string?[] parts)
    {
        var kept = parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()).ToArray();
        return kept.Length == 0 ? string.Empty : string.Join(", ", kept);
    }

    private static UIElement BuildIpInfoContent(IpDetails? details, string fallback)
    {
        var panel = new StackPanel { Spacing = 14 };
        if (details is null)
        {
            panel.Children.Add(new TextBlock { Text = fallback, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            return panel;
        }

        var place = JoinParts(details.City, details.Region, details.Country);
        panel.Children.Add(BuildIpHeader(details.Ip, place));
        AddInfoSection(panel, "Location & network",
            ("Provider", details.Org),
            ("Coordinates", details.Loc),
            ("Time zone", details.Timezone),
            ("Postal code", details.Postal),
            ("Host name", details.Hostname));
        return panel;
    }

    private static UIElement BuildIpLocateContent(IpLocateDetails? details, string fallback)
    {
        var panel = new StackPanel { Spacing = 14 };
        if (details is null)
        {
            panel.Children.Add(new TextBlock { Text = fallback, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            return panel;
        }

        var place = JoinParts(details.City, details.Subdivision, details.Country);
        var coordinates = details.Latitude is { } lat && details.Longitude is { } lon
            ? $"{lat:0.####}, {lon:0.####}"
            : string.Empty;

        panel.Children.Add(BuildIpHeader(details.Ip, place));

        AddInfoSection(panel, "General",
            ("Country", details.Country),
            ("Country code", details.CountryCode),
            ("Continent", details.Continent),
            ("City / region", JoinParts(details.City, details.Subdivision)),
            ("Coordinates", coordinates),
            ("Time zone", details.TimeZone),
            ("Postal code", details.PostalCode),
            ("Currency", details.CurrencyCode),
            ("Calling code", details.CallingCode),
            ("European Union", details.IsEu ? "Yes" : "No"),
            ("Anycast", details.IsAnycast ? "Yes" : "No"),
            ("Satellite", details.IsSatellite ? "Yes" : "No"));

        if (details.Asn is { } asn)
        {
            AddInfoSection(panel, "Network",
                ("ASN", asn.Asn),
                ("Route", asn.Route),
                ("Network name", asn.Netname),
                ("Organization", asn.Name),
                ("Country code", asn.CountryCode),
                ("Domain", asn.Domain),
                ("Type", asn.Type),
                ("RIR", asn.Rir));
        }

        if (details.Company is { } company)
        {
            AddInfoSection(panel, "Company",
                ("Name", company.Name),
                ("Domain", company.Domain),
                ("Country code", company.CountryCode),
                ("Type", company.Type));
        }

        if (details.Privacy is { } privacy)
        {
            AddInfoSection(panel, "Privacy",
                ("VPN", privacy.IsVpn ? "Yes" : "No"),
                ("Proxy", privacy.IsProxy ? "Yes" : "No"),
                ("Tor", privacy.IsTor ? "Yes" : "No"),
                ("Hosting", privacy.IsHosting ? "Yes" : "No"),
                ("Anonymous", privacy.IsAnonymous ? "Yes" : "No"),
                ("Abuser", privacy.IsAbuser ? "Yes" : "No"),
                ("Bogon", privacy.IsBogon ? "Yes" : "No"),
                ("iCloud relay", privacy.IsIcloudRelay ? "Yes" : "No"));
        }

        if (details.Abuse is { } abuse)
        {
            AddInfoSection(panel, "Abuse contact",
                ("Name", abuse.Name),
                ("Email", abuse.Email),
                ("Phone", abuse.Phone),
                ("Address", abuse.Address),
                ("Country code", abuse.CountryCode),
                ("Network", abuse.Network));
        }

        return panel;
    }

    private static UIElement BuildIpHeader(string ip, string place)
    {
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock
        {
            Text = ip,
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            IsTextSelectionEnabled = true,
        });
        if (!string.IsNullOrWhiteSpace(place))
        {
            header.Children.Add(new TextBlock
            {
                Text = place,
                FontSize = 13,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }
        return header;
    }

    private static void AddInfoSection(StackPanel parent, string title, params (string Label, string Value)[] rows)
    {
        var kept = rows.Where(row => !string.IsNullOrWhiteSpace(row.Value)).ToList();
        if (kept.Count == 0) return;

        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });

        foreach (var (label, value) in kept)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var labelText = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(labelText, 0);
            row.Children.Add(labelText);

            var valueText = new TextBlock
            {
                Text = value.Trim(),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            Grid.SetColumn(valueText, 1);
            row.Children.Add(valueText);

            section.Children.Add(row);
        }

        parent.Children.Add(section);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The view model clears Password after a successful sign-in; keep the box in step.
        if (e.PropertyName == nameof(SyncSettingsViewModel.Password) &&
            string.IsNullOrEmpty(ViewModel.Password) &&
            PasswordInput.Password.Length > 0)
        {
            PasswordInput.Password = string.Empty;
        }
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box) ViewModel.Password = box.Password;
    }

    // ---------------------------------------------------------------- remote control (milestone 5)

    private bool _refreshingRemote;

    /// <summary>Puts every remote-control control back in step with the saved local policy.</summary>
    private void RefreshRemoteUi()
    {
        if (RemoteControlSwitch is null) return;

        _refreshingRemote = true;

        try
        {
            RemoteControlSwitch.IsOn = ViewModel.RemoteControlEnabled;
            RemoteUnlockSwitch.IsOn = ViewModel.RemoteUnlockEnabled;
            RemoteCameraCaptureSwitch.IsOn = ViewModel.RemoteCameraCaptureEnabled;
            PauseRemoteButton.Content = ViewModel.RemotePaused ? "Resume remote control" : "Pause remote control";
            PauseRemoteButton.IsEnabled = ViewModel.RemoteControlEnabled;
            RemoteStatusText.Text = ViewModel.RemoteStatusText;
            LastRemoteCommandText.Text = ViewModel.LastCommandText;
            RemoteClassesPanel.IsHitTestVisible = ViewModel.RemoteControlEnabled;
            RemoteClassesPanel.Opacity = ViewModel.RemoteControlEnabled ? 1 : 0.5;

            PowerClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.PowerClass);
            DisplayClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.DisplayClass);
            AudioClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.AudioClass);
            RadiosClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.RadiosClass);
            ScheduleClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.ScheduleClass);
            KeyboardClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.KeyboardClass);
            MicrophoneClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.MicrophoneClass);
            CameraClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.CameraClass);
            MixerClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.MixerClass);
            MediaClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.MediaClass);
            ClipboardClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.ClipboardClass);
            WindowsClassSwitch.IsOn = ViewModel.IsClassEnabled(SyncCommandCatalog.WindowsClass);

            PowerTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.PowerClass) - 1;
            DisplayTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.DisplayClass) - 1;
            AudioTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.AudioClass) - 1;
            RadiosTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.RadiosClass) - 1;
            ScheduleTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.ScheduleClass) - 1;
            KeyboardTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.KeyboardClass) - 1;
            MicrophoneTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.MicrophoneClass) - 1;
            CameraTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.CameraClass) - 1;
            MixerTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.MixerClass) - 1;
            MediaTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.MediaClass) - 1;
            ClipboardTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.ClipboardClass) - 1;
            WindowsTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.WindowsClass) - 1;

            var sync = ServiceContainer.Settings.Sync;
            ShutdownDelayBox.Value = Math.Clamp(sync.ShutdownDelaySeconds, 10, 600);
            WifiRestoreBox.Value = Math.Clamp(sync.WifiOffAutoRestoreMinutes, 1, 720);
            MicLockSwitch.IsOn = ServiceContainer.Settings.VolumeMixer.LockMicrophoneVolume;
        }
        finally
        {
            _refreshingRemote = false;
        }

        RefreshRemoteUnlockHint();
        if (RemoteCameraCaptureHintText is not null)
        {
            RemoteCameraCaptureHintText.Text = ViewModel.RemoteCameraCaptureEnabled
                ? "On. The dashboard can take one photo from this PC's camera."
                : "Off. The dashboard cannot take camera photos.";
        }
        RefreshEncryptedListsUi();
    }

    /// <summary>What Face Unlock still needs before remote unlock can be turned on; null when ready.</summary>
    private static string? FaceUnlockSetupProblem()
    {
        if (!FaceLockTile.IsPasswordStored())
            return "Face Unlock has no saved Windows password yet.";
        if (FaceLockTile.FaceCount() == 0)
            return "Face Unlock has no face added yet.";
        if (!FaceLockTile.IsTileOn())
            return "The Face Unlock lock-screen tile is off.";
        return null;
    }

    private void RefreshRemoteUnlockHint()
    {
        if (RemoteUnlockHintText is null) return;

        var setupProblem = FaceUnlockSetupProblem();
        RemoteUnlockHintText.Text = setupProblem is not null
            ? "Off. Set up Face Unlock first: " + setupProblem +
              " Open Face Unlock settings, save your Windows password, add a face and turn on the lock-screen tile."
            : ViewModel.RemoteUnlockEnabled
                ? "On. The dashboard can unlock this PC at the lock screen with Face Unlock's saved sign-in."
                : "Off. The dashboard cannot unlock this PC. Face Unlock is ready to use.";
    }

    private bool _refreshingCategories;

    /// <summary>The three encrypted lists are opt-in, so the page has to show and store their state.</summary>
    private void RefreshEncryptedListsUi()
    {
        if (AudioDevicesSwitch is null) return;

        var sync = ServiceContainer.Settings.Sync;

        _refreshingCategories = true;

        try
        {
            AudioDevicesSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.AudioDevices);
            AudioAppsSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.AudioApps);
            MediaSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Media);
            NotesSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Notes);
            RemindersSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Reminders);
            ClipboardSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Clipboard);

            AppsMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Apps);
            ProtectedMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Protected);
            LanMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Lan);
            PortsMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Ports);
            WebFilterMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.WebFilter);
            ScreenTimeMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.ScreenTime);
            UsageMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Usage);
            BandwidthMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Bandwidth);
            PcInfoMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.PcInfo);
            NetRulesMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.NetRules);
            BitLockerMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.BitLocker);
            WifiMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.WifiPasswords);
            ControlsMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Controls);
            NotificationsMirrorSwitch.IsOn = AppLock.Sync.Engine.SyncCategories.IsEnabled(
                sync, AppLock.Sync.Engine.SyncCategories.Notifications);
            WifiPasswordSwitch.IsOn = sync.WifiPasswordRequests;

            ClipboardItemsBox.Value = Math.Clamp(sync.ClipboardItems, 1, 200);
            ClipboardTtlBox.Value = Math.Clamp(sync.ClipboardTtlDays, 1, 90);
            ClipboardPauseSwitch.IsOn = sync.ClipboardSyncPaused;

            if (string.IsNullOrEmpty(PassphraseStatusText.Text))
            {
                PassphraseStatusText.Text = ServiceContainer.HasMasterKey
                    ? "This PC has a Sync key. Set a passphrase so the dashboard can unlock it."
                    : "No Sync key on this PC yet, so the encrypted lists stay empty on the web.";
            }
        }
        finally
        {
            _refreshingCategories = false;
        }
    }

    private void ClipboardSetting_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshingCategories) return;

        var settings = ServiceContainer.Settings;

        if (ReferenceEquals(sender, ClipboardItemsBox))
        {
            settings.Sync.ClipboardItems = (int)Math.Clamp(args.NewValue, 1, 200);
        }
        else
        {
            settings.Sync.ClipboardTtlDays = (int)Math.Clamp(args.NewValue, 1, 90);
        }

        ServiceContainer.SettingsStore.Save(settings);
    }

    private void ClipboardPause_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingCategories) return;

        var settings = ServiceContainer.Settings;
        settings.Sync.ClipboardSyncPaused = ClipboardPauseSwitch.IsOn;
        ServiceContainer.SettingsStore.Save(settings);
    }

    /// <summary>
    /// Wi-Fi password requests are the highest-risk switch in the app (spec feature 30), so turning
    /// them on asks for the AppLock password first. Turning them off never asks.
    /// </summary>
    private async void WifiPassword_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingCategories) return;

        var settings = ServiceContainer.Settings;

        if (!WifiPasswordSwitch.IsOn)
        {
            settings.Sync.WifiPasswordRequests = false;
            ServiceContainer.SettingsStore.Save(settings);
            return;
        }

        if (!await VerifyAdminAsync())
        {
            _refreshingCategories = true;
            WifiPasswordSwitch.IsOn = false;
            _refreshingCategories = false;
            return;
        }

        settings.Sync.WifiPasswordRequests = true;
        ServiceContainer.SettingsStore.Save(settings);
    }

    private void EncryptedList_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingCategories || sender is not ToggleSwitch toggle || toggle.Tag is not string category) return;

        var settings = ServiceContainer.Settings;
        AppLock.Sync.Engine.SyncCategories.SetEnabled(settings.Sync, category, toggle.IsOn);
        ServiceContainer.SettingsStore.Save(settings);
    }

    private async Task<bool> VerifyAdminAsync()
    {
        var dialog = new VerifyAdminPasswordDialog(ServiceContainer.AuthService)
        {
            XamlRoot = XamlRoot,
        };

        await dialog.ShowAsync();
        await Task.Delay(150);
        return dialog.IsVerified;
    }

    private async void RemoteControl_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote) return;

        if (RemoteControlSwitch.IsOn && !await VerifyAdminAsync())
        {
            _refreshingRemote = true;
            RemoteControlSwitch.IsOn = false;
            _refreshingRemote = false;
            return;
        }

        ViewModel.SetRemoteControl(RemoteControlSwitch.IsOn);
        RefreshRemoteUi();
    }

    private async void RemoteUnlock_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote || sender is not ToggleSwitch toggle) return;

        if (toggle.IsOn)
        {
            var setupProblem = FaceUnlockSetupProblem();
            if (setupProblem is not null)
            {
                _refreshingRemote = true;
                try { toggle.IsOn = false; } finally { _refreshingRemote = false; }

                var setup = new ContentDialog
                {
                    Title = "Set up Face Unlock first",
                    Content = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = setupProblem + " Remote unlock uses the saved Face Unlock sign-in at the Windows lock screen. " +
                               "Open Face Unlock settings, save your Windows password, add a face, and turn on the lock-screen tile. " +
                               "Then come back here to turn on Remote unlock.",
                    },
                    PrimaryButtonText = "Open Face Unlock settings",
                    CloseButtonText = "Close",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot,
                    RequestedTheme = ServiceContainer.CurrentTheme,
                };

                if (await setup.ShowAsync() == ContentDialogResult.Primary)
                    Frame.Navigate(typeof(FaceLockPage));
                return;
            }

            if (!await VerifyAdminAsync())
            {
                _refreshingRemote = true;
                try { toggle.IsOn = false; } finally { _refreshingRemote = false; }
                return;
            }
        }

        ViewModel.SetRemoteUnlockEnabled(toggle.IsOn);
        RefreshRemoteUi();
    }

    private async void RemoteCameraCapture_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote || sender is not ToggleSwitch toggle) return;

        if (toggle.IsOn && !await VerifyAdminAsync())
        {
            _refreshingRemote = true;
            try { toggle.IsOn = false; } finally { _refreshingRemote = false; }
            return;
        }

        ViewModel.SetRemoteCameraCaptureEnabled(toggle.IsOn);
        RefreshRemoteUi();
    }

    private async void PauseRemote_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.RemotePaused)
        {
            // Resuming widens access again, so it needs authentication.
            if (!await VerifyAdminAsync()) return;
            ViewModel.SetPaused(false);
        }
        else
        {
            // Pausing only strengthens local safety, so it never asks for a password (spec 5.3).
            ViewModel.SetPaused(true);
        }

        RefreshRemoteUi();
    }

    private async void CommandClass_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote || sender is not ToggleSwitch toggle || toggle.Tag is not string classId) return;

        if (toggle.IsOn && !await VerifyAdminAsync())
        {
            _refreshingRemote = true;
            toggle.IsOn = false;
            _refreshingRemote = false;
            return;
        }

        ViewModel.SetClassEnabled(classId, toggle.IsOn);
        RefreshRemoteUi();
    }

    private async void CommandTier_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingRemote || sender is not ComboBox box || box.Tag is not string classId) return;

        var wanted = Math.Clamp(box.SelectedIndex + 1, 1, 3);
        if (wanted == ViewModel.ClassTier(classId)) return;

        if (!await VerifyAdminAsync())
        {
            RefreshRemoteUi();
            return;
        }

        ViewModel.SetClassTier(classId, wanted);
        RefreshRemoteUi();
    }

    // ---------------------------------------------------------------- sync passphrase (milestone 7)

    /// <summary>
    /// Creates the Sync master key, wraps it into the passphrase and recovery slots and publishes the
    /// wrapped blobs. The recovery key is shown once, in a dialog with a copy button, and never stored.
    /// </summary>
    private async void SetUpPassphrase_Click(object sender, RoutedEventArgs e)
    {
        var passphrase = SyncPassphraseBox.Password;
        var confirmation = SyncPassphraseConfirmBox.Password;

        if (passphrase.Trim().Length < 10)
        {
            PassphraseStatusText.Text = "Use at least 10 characters.";
            return;
        }

        if (!string.Equals(passphrase, confirmation, StringComparison.Ordinal))
        {
            PassphraseStatusText.Text = "The two passphrases do not match.";
            return;
        }

        SetUpPassphraseButton.IsEnabled = false;
        PassphraseProgress.IsActive = true;
        PassphraseStatusText.Text = "Deriving the key with Argon2id…";

        try
        {
            var (ok, message, recoveryKey) = await ServiceContainer.SetUpSyncEncryptionAsync(passphrase);

            PassphraseStatusText.Text = message;
            if (!ok) return;

            SyncPassphraseBox.Password = string.Empty;
            SyncPassphraseConfirmBox.Password = string.Empty;

            await ShowRecoveryKeyAsync(recoveryKey);
        }
        finally
        {
            PassphraseProgress.IsActive = false;
            SetUpPassphraseButton.IsEnabled = true;
            ViewModel.RefreshState();
        }
    }

    private async Task ShowRecoveryKeyAsync(string recoveryKey)
    {
        var box = new TextBox
        {
            Text = recoveryKey,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            Margin = new Thickness(0, 8, 0, 0),
        };

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "Write this recovery key down and keep it somewhere safe. It is shown once and never " +
                   "stored on this PC or in the cloud. Without the passphrase and this key, encrypted cloud " +
                   "data cannot be recovered.",
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(box);

        var dialog = new ContentDialog
        {
            Title = "Your recovery key",
            Content = content,
            PrimaryButtonText = "Copy and close",
            CloseButtonText = "I wrote it down",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(recoveryKey);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    // ---------------------------------------------------------------- device controls (milestone 6)

    private void ShutdownDelay_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshingRemote || double.IsNaN(args.NewValue)) return;

        var settings = ServiceContainer.Settings;
        var seconds = (int)Math.Clamp(args.NewValue, 10, 600);
        if (seconds == settings.Sync.ShutdownDelaySeconds) return;

        settings.Sync.ShutdownDelaySeconds = seconds;
        ServiceContainer.SettingsStore.Save(settings);
    }

    private void WifiRestore_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshingRemote || double.IsNaN(args.NewValue)) return;

        var settings = ServiceContainer.Settings;
        var minutes = (int)Math.Clamp(args.NewValue, 1, 720);
        if (minutes == settings.Sync.WifiOffAutoRestoreMinutes) return;

        settings.Sync.WifiOffAutoRestoreMinutes = minutes;
        ServiceContainer.SettingsStore.Save(settings);
    }

    private void OnMicrophoneVolumeLockChanged(object? sender, bool locked)
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (MicLockSwitch == null || MicLockSwitch.IsOn == locked) return;

            // Guarded like the other mirrored switches, so this is not mistaken for the user flipping it.
            _refreshingRemote = true;
            try { MicLockSwitch.IsOn = locked; }
            finally { _refreshingRemote = false; }
        });

    private async void MicLock_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote) return;

        if (!MicLockSwitch.IsOn)
        {
            // Turning the lock off weakens protection, so it asks for the AppLock password (spec feature 11).
            if (!await VerifyAdminAsync())
            {
                _refreshingRemote = true;
                MicLockSwitch.IsOn = true;
                _refreshingRemote = false;
                return;
            }
        }

        // One switch with the Volume Mixer page, the Island's Controls tab and the dashboard.
        ServiceContainer.SetMicrophoneVolumeLock(MicLockSwitch.IsOn);
        RefreshRemoteUi();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
        else
        {
            Frame.Navigate(typeof(OthersPage));
        }
    }

    private async void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        var email = ServiceContainer.SyncAuth.Account?.Email ?? "this account";

        var dialog = new ContentDialog
        {
            Title = "Delete this account?",
            Content = $"This deletes the Firebase account for {email} and signs this PC out. " +
                      "It cannot be undone. Encrypted cloud data is removed by the later data milestones; " +
                      "until then you can also delete it from the web dashboard once it exists.",
            PrimaryButtonText = "Delete account",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteAccountAsync();
        }
    }

    /// <summary>
    /// Polls the verification flag while the page is open and the address is unverified. This is the
    /// "poll accounts:lookup" step from the spec; it stops as soon as the badge turns green.
    /// </summary>
    private void UpdateVerificationPolling()
    {
        if (ServiceContainer.SyncAuth.NeedsEmailVerification)
        {
            StartVerificationPolling();
        }
        else
        {
            StopVerificationPolling();
        }
    }

    private void StartVerificationPolling()
    {
        if (_verificationTimer is not null) return;

        _verificationTimer = DispatcherQueue.CreateTimer();
        _verificationTimer.Interval = TimeSpan.FromSeconds(10);
        _verificationTimer.Tick += VerificationTimer_Tick;
        _verificationTimer.Start();
    }

    private void StopVerificationPolling()
    {
        if (_verificationTimer is null) return;

        _verificationTimer.Stop();
        _verificationTimer.Tick -= VerificationTimer_Tick;
        _verificationTimer = null;
    }

    private async void VerificationTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!ServiceContainer.SyncAuth.NeedsEmailVerification)
        {
            StopVerificationPolling();
            return;
        }

        try
        {
            await ServiceContainer.SyncAuth.RefreshAccountAsync();
        }
        catch (Exception ex)
        {
            // Offline while waiting for the email is normal; the next tick tries again.
            System.Diagnostics.Debug.WriteLine($"[SyncSettingsPage] verification poll failed: {ex.Message}");
        }

        ViewModel.RefreshState();
        UpdateVerificationPolling();
    }
}
