using System;
using System.ComponentModel;
using System.Threading.Tasks;
using AppLock.Services;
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

        ServiceContainer.SyncDevice.StateChanged -= OnDeviceStateChanged;
        ServiceContainer.SyncDevice.StateChanged += OnDeviceStateChanged;

        ServiceContainer.SyncEngine.StateChanged -= OnSyncEngineStateChanged;
        ServiceContainer.SyncEngine.StateChanged += OnSyncEngineStateChanged;

        // First visit with a verified account links this PC; later visits only refresh the heartbeat.
        await ViewModel.LinkDeviceIfNeededAsync();
    }

    private void SyncSettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.SyncAuth.StateChanged -= OnAuthStateChanged;
        ServiceContainer.SyncDevice.StateChanged -= OnDeviceStateChanged;
        ServiceContainer.SyncEngine.StateChanged -= OnSyncEngineStateChanged;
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
        => DispatcherQueue.TryEnqueue(ViewModel.RefreshState);

    private void OnSyncEngineStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(ViewModel.RefreshState);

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
