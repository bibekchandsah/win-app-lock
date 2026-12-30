using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Models.Vault;
using AppLock.Services;
using AppLock.Services.Vault;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AppLock.Views.Vault;

public sealed partial class AllNotesPage : Page
{
    public AllNotesPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = ServiceContainer.VaultAutoLockService;
        ServiceContainer.VaultSessionManager.VaultLocked += OnVaultLocked;
        LoadAllUnlockedVaults();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceContainer.VaultSessionManager.VaultLocked -= OnVaultLocked;
        _ = AllNotesTabControl.FlushPendingSaveAsync();
        AllNotesTabControl.ClearSession();
    }

    private void OnVaultLocked(object? sender, Guid lockedVaultId)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            AllNotesTabControl.CancelPendingSave();
            LoadAllUnlockedVaults();
        });
    }

    private void LoadAllUnlockedVaults()
    {
        var sessions = ServiceContainer.VaultSessionManager.GetAllSessions();
        var allRegs = ServiceContainer.Settings.Vault.Vaults ?? new List<VaultRegistration>();
        int lockedCount = allRegs.Count(r => !sessions.Any(s => s.VaultId == r.Id));

        UnlockVaultButton.Visibility = lockedCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (sessions.Count == 0)
        {
            SubtitleText.Text = lockedCount > 0
                ? $"0 unlocked vaults ({lockedCount} locked)"
                : "No vaults created yet";
            NoUnlockedVaultsState.Visibility = Visibility.Visible;
            AllNotesTabControl.Visibility = Visibility.Collapsed;
            AllNotesTabControl.ClearSession();
            return;
        }

        SubtitleText.Text = lockedCount > 0
            ? $"{sessions.Count} unlocked vault{(sessions.Count == 1 ? "" : "s")} • {lockedCount} locked"
            : $"{sessions.Count} unlocked vault{(sessions.Count == 1 ? "" : "s")}";

        NoUnlockedVaultsState.Visibility = Visibility.Collapsed;
        AllNotesTabControl.Visibility = Visibility.Visible;
        AllNotesTabControl.AttachSessions(sessions);
    }

    private async void UnlockVaultButton_Click(object sender, RoutedEventArgs e)
    {
        var sessions = ServiceContainer.VaultSessionManager.GetAllSessions();
        var lockedRegs = (ServiceContainer.Settings.Vault.Vaults ?? new List<VaultRegistration>())
            .Where(r => !sessions.Any(s => s.VaultId == r.Id))
            .ToList();
        if (lockedRegs.Count == 0) return;

        VaultRegistration? targetReg = lockedRegs.Count == 1 ? lockedRegs[0] : null;
        if (targetReg == null)
        {
        var list = new ListView
        {
            ItemsSource = lockedRegs,
            DisplayMemberPath = nameof(VaultRegistration.Name),
            SelectedIndex = 0,
            MaxHeight = 260,
            MinWidth = 280
        };
            var pickDlg = new ContentDialog
            {
                Title = "Select vault to unlock",
                Content = list,
                PrimaryButtonText = "Unlock",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            if (await pickDlg.ShowAsync() != ContentDialogResult.Primary) return;
            targetReg = list.SelectedItem as VaultRegistration;
            if (targetReg == null) return;
        }

        if (targetReg.IsPasswordless)
        {
            try
            {
                var session = await ServiceContainer.VaultSessionManager.TryUnlockPasswordlessAsync(targetReg);
                if (session != null)
                {
                    _ = ServiceContainer.VaultAutoLockService;
                    targetReg.LastOpened = DateTime.UtcNow;
                    if (session.Index.Revision > targetReg.HighestIndexRevision)
                        targetReg.HighestIndexRevision = session.Index.Revision;
                    ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

                    await AllNotesTabControl.FlushPendingSaveAsync();
                    LoadAllUnlockedVaults();
                }
            }
            catch (Exception ex)
            {
                var errDlg = new ContentDialog
                {
                    Title = "Unable to unlock vault",
                    Content = ex.Message,
                    CloseButtonText = "OK",
                    XamlRoot = this.XamlRoot
                };
                await errDlg.ShowAsync();
            }
            return;
        }

        var unlockDlg = new UnlockVaultDialog(targetReg) { XamlRoot = this.XamlRoot };
        await unlockDlg.ShowAsync();
        if (unlockDlg.UnlockedSession != null)
        {
            _ = ServiceContainer.VaultAutoLockService;
            await AllNotesTabControl.FlushPendingSaveAsync();
            LoadAllUnlockedVaults();
        }
    }

    private async void BackButton_Click(object sender, RoutedEventArgs e)
    {
        await AllNotesTabControl.FlushPendingSaveAsync();
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(VaultPage));
    }
}
