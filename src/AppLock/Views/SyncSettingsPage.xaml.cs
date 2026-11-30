using System;
using System.ComponentModel;
using System.Threading.Tasks;
using AppLock.Services;
using AppLock.Sync.Commands;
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

        // First visit with a verified account links this PC; later visits only refresh the heartbeat.
        await ViewModel.LinkDeviceIfNeededAsync();
        RefreshRemoteUi();
    }

    private void SyncSettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.SyncAuth.StateChanged -= OnAuthStateChanged;
        ServiceContainer.SyncDevice.StateChanged -= OnDeviceStateChanged;
        ServiceContainer.SyncEngine.StateChanged -= OnSyncEngineStateChanged;
        ServiceContainer.SyncCommands.StateChanged -= OnSyncCommandsStateChanged;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        StopVerificationPolling();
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

            PowerTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.PowerClass) - 1;
            DisplayTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.DisplayClass) - 1;
            AudioTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.AudioClass) - 1;
            RadiosTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.RadiosClass) - 1;
            ScheduleTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.ScheduleClass) - 1;
            KeyboardTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.KeyboardClass) - 1;
            MicrophoneTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.MicrophoneClass) - 1;
            CameraTierBox.SelectedIndex = ViewModel.ClassTier(SyncCommandCatalog.CameraClass) - 1;

            var sync = ServiceContainer.Settings.Sync;
            ShutdownDelayBox.Value = Math.Clamp(sync.ShutdownDelaySeconds, 10, 600);
            WifiRestoreBox.Value = Math.Clamp(sync.WifiOffAutoRestoreMinutes, 1, 720);
            MicLockSwitch.IsOn = sync.MicLocked;
        }
        finally
        {
            _refreshingRemote = false;
        }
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

    private async void MicLock_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingRemote) return;

        var settings = ServiceContainer.Settings;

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

        settings.Sync.MicLocked = MicLockSwitch.IsOn;
        ServiceContainer.SettingsStore.Save(settings);

        if (settings.Sync.MicLocked)
        {
            ServiceContainer.MicLockGuard.ResetCounters();
            ServiceContainer.MicLockGuard.Start();
        }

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
