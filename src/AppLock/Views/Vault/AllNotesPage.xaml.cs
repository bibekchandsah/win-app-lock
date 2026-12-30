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
            var secondaryBrush = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sb) && sb is Microsoft.UI.Xaml.Media.Brush b1 ? b1 : null;
            var tertiaryBrush = Application.Current.Resources.TryGetValue("TextFillColorTertiaryBrush", out var tb) && tb is Microsoft.UI.Xaml.Media.Brush b2 ? b2 : null;
            var badgeBg = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bb) && bb is Microsoft.UI.Xaml.Media.Brush b3 ? b3 : null;
            var accentBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var ab) && ab is Microsoft.UI.Xaml.Media.Brush b4 ? b4 : null;

            var list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single,
                MaxHeight = 320,
                MinWidth = 380
            };

            foreach (var reg in lockedRegs)
            {
                var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                headerRow.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(reg.Name) ? "Unnamed vault" : reg.Name,
                    FontSize = 13.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (reg.IsPasswordless)
                {
                    headerRow.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 1, 6, 1),
                        Background = badgeBg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "No password", FontSize = 10.5, Foreground = secondaryBrush }
                    });
                }

                string lastOpened = reg.LastOpened.Year > 1
                    ? (reg.LastOpened.ToLocalTime().Date == DateTime.Today
                        ? $"Last opened: Today, {reg.LastOpened.ToLocalTime():h:mm tt}"
                        : $"Last opened: {reg.LastOpened.ToLocalTime():MMM d, yyyy}")
                    : "Never opened";

                var textStack = new StackPanel { Spacing = 2 };
                textStack.Children.Add(headerRow);
                textStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(reg.Path) ? "(No path)" : reg.Path,
                    FontSize = 11.5,
                    Foreground = secondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = lastOpened,
                    FontSize = 10.5,
                    Foreground = tertiaryBrush
                });

                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(4, 6, 4, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var icon = new FontIcon
                {
                    Glyph = reg.IsPasswordless ? "\uE785" : "\uE72E",
                    FontSize = 16,
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(icon, 0);
                Grid.SetColumn(textStack, 1);
                row.Children.Add(icon);
                row.Children.Add(textStack);

                var item = new ListViewItem
                {
                    Content = row,
                    Tag = reg,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                ToolTipService.SetToolTip(item, string.IsNullOrWhiteSpace(reg.Path) ? reg.Name : $"{reg.Name}\n{reg.Path}");
                list.Items.Add(item);
            }

            list.SelectedIndex = 0;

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
            targetReg = (list.SelectedItem as ListViewItem)?.Tag as VaultRegistration;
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
