using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using AppLock.Models.Vault;
using AppLock.ViewModels.Vault;
using AppLock.Services;
using AppLock.Services.Vault;
using AppLock.Views.Vault;
using WinRT.Interop;

namespace AppLock.Views;

public sealed partial class VaultPage : Page
{
    public VaultListViewModel ViewModel { get; }

    private ElementTheme CurrentActualTheme =>
        (XamlRoot?.Content as FrameworkElement)?.ActualTheme ?? ServiceContainer.CurrentTheme;

    public VaultPage()
    {
        ViewModel = new VaultListViewModel();
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.LoadVaults();

        // Subscribe to vault lock/unlock events to refresh cards
        ServiceContainer.VaultSessionManager.VaultLocked   -= OnVaultStateChanged;
        ServiceContainer.VaultSessionManager.VaultUnlocked -= OnVaultStateChanged;
        ServiceContainer.VaultSessionManager.VaultLocked   += OnVaultStateChanged;
        ServiceContainer.VaultSessionManager.VaultUnlocked += OnVaultStateChanged;

        CheckCrashRecovery();
    }

    private async void CheckCrashRecovery()
    {
        try
        {
            var leftovers = TempOpenService.ScanCrashRecoverySessions();
            if (leftovers.Count > 0)
            {
                var dialog = new TempSessionRecoveryDialog(leftovers) { XamlRoot = this.XamlRoot };
                await dialog.ShowAsync();
                ViewModel.LoadVaults();
            }
        }
        catch { }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceContainer.VaultSessionManager.VaultLocked   -= OnVaultStateChanged;
        ServiceContainer.VaultSessionManager.VaultUnlocked -= OnVaultStateChanged;
    }

    private void OnVaultStateChanged(object? sender, Guid vaultId)
    {
        DispatcherQueue.TryEnqueue(() => ViewModel.LoadVaults());
    }

    // ---- All Notes ----------------------------------------------------

    private async void AllNotesButton_Click(object sender, RoutedEventArgs e)
    {
        var authDlg = new AuthDialog(ServiceContainer.AuthService)
        {
            XamlRoot = this.XamlRoot,
            IntroText = "Enter your admin password to view all notes."
        };
        await authDlg.ShowAsync();
        if (!authDlg.IsAuthenticated) return;

        Frame.Navigate(typeof(AllNotesPage));
    }

    // ---- Password Manager ---------------------------------------------

    private void PasswordManagerButton_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(PasswordManagerPage));
    }

    // ---- Create Vault -------------------------------------------------

    private async void CreateVaultButton_Click(object sender, RoutedEventArgs e)
    {
        var wizard = new CreateVaultWizardDialog
        {
            XamlRoot = this.XamlRoot
        };

        var result = await wizard.ShowAsync();

        // If the user completed creation, reload the vault list
        if (wizard.CreatedRegistration != null)
        {
            ViewModel.LoadVaults();

            // Show success infobar or navigate to vault browser
            // (Vault browser is Milestone 4 — for now just show a success toast)
            var successBar = new InfoBar
            {
                Severity  = InfoBarSeverity.Success,
                IsOpen    = true,
                IsClosable = true,
                Title     = "Vault created",
                Message   = $"'{wizard.CreatedRegistration.Name}' is ready. Click Open to browse its files."
            };
        }
    }

    // ---- Open Existing Vault ------------------------------------------

    private async void OpenExistingVaultButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            var configPath = Path.Combine(folder.Path, "vault.config");
            var configBakPath = Path.Combine(folder.Path, "vault.config.bak");

            if (!File.Exists(configPath) && !File.Exists(configBakPath))
            {
                var errDlg = new ContentDialog
                {
                    Title = "Invalid Vault Folder",
                    Content = "The selected folder does not contain an AppLock vault (missing vault.config).",
                    CloseButtonText = "OK",
                    XamlRoot = this.XamlRoot,
                    RequestedTheme = CurrentActualTheme
                };
                await errDlg.ShowAsync();
                return;
            }

            var config = VaultStorage.LoadConfig(folder.Path, fallbackToBak: true);

            // Check if already registered
            var existing = ServiceContainer.Settings.Vault.Vaults.FirstOrDefault(v =>
                v.Id == config.VaultId || string.Equals(v.Path, folder.Path, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                var existsDlg = new ContentDialog
                {
                    Title = "Vault Already Added",
                    Content = $"The vault '{existing.Name}' is already registered in your vaults list.",
                    CloseButtonText = "OK",
                    XamlRoot = this.XamlRoot,
                    RequestedTheme = CurrentActualTheme
                };
                await existsDlg.ShowAsync();
                return;
            }

            var reg = new VaultRegistration
            {
                Id = config.VaultId,
                Name = config.Name,
                Path = folder.Path,
                LastOpened = DateTime.UtcNow
            };

            ServiceContainer.Settings.Vault.Vaults.Add(reg);
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            ViewModel.LoadVaults();

            var successDlg = new ContentDialog
            {
                Title = "Vault Added",
                Content = $"Vault '{reg.Name}' has been added to your vaults list.",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await successDlg.ShowAsync();
        }
        catch (Exception ex)
        {
            var errDlg = new ContentDialog
            {
                Title = "Failed to Open Vault",
                Content = $"Could not open vault from folder: {ex.Message}",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await errDlg.ShowAsync();
        }
    }

    // ---- Lock All -----------------------------------------------------

    private void LockAllButton_Click(object sender, RoutedEventArgs e)
    {
        ServiceContainer.VaultSessionManager.LockAll();
        ViewModel.LoadVaults();
    }

    // ---- Global vault settings ----------------------------------------

    private async void VaultSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new GlobalVaultSettingsDialog { XamlRoot = this.XamlRoot };
        await dlg.ShowAsync();
        ViewModel.LoadVaults();
    }

    private void AddUnregisteredVault_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not UnregisteredVaultItem item) return;

        var existing = ServiceContainer.Settings.Vault.Vaults.FirstOrDefault(v =>
            v.Id == item.Id || string.Equals(v.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            ServiceContainer.Settings.Vault.Vaults.Add(new VaultRegistration
            {
                Id = item.Id,
                Name = item.Name,
                Path = item.Path,
                LastOpened = DateTime.UtcNow
            });
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }

        ViewModel.LoadVaults();
    }

    // ---- Help dialog --------------------------------------------------

    private async void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        Border BuildCard(string glyph, Windows.UI.Color iconBg, Windows.UI.Color iconFg, string title, string[] bullets)
        {
            var cardBrush = Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var cb) && cb is Microsoft.UI.Xaml.Media.Brush b1
                ? b1 : null;
            var strokeBrush = Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var sb) && sb is Microsoft.UI.Xaml.Media.Brush b2
                ? b2 : null;
            var primaryBrush = Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var pb) && pb is Microsoft.UI.Xaml.Media.Brush b3
                ? b3 : null;
            var secondaryBrush = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var scb) && scb is Microsoft.UI.Xaml.Media.Brush b4
                ? b4 : null;

            var bulletStack = new StackPanel { Spacing = 5 };
            foreach (var line in bullets)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new TextBlock
                {
                    Text = "•",
                    FontSize = 12.5,
                    Foreground = secondaryBrush,
                    VerticalAlignment = VerticalAlignment.Top
                };
                var tb = new TextBlock
                {
                    Text = line,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = secondaryBrush,
                    LineHeight = 18
                };
                Grid.SetColumn(dot, 0);
                Grid.SetColumn(tb, 1);
                row.Children.Add(dot);
                row.Children.Add(tb);
                bulletStack.Children.Add(row);
            }

            var header = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var badge = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(iconBg),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 14,
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(iconFg),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var titleTb = new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = primaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(titleTb, 1);
            header.Children.Add(badge);
            header.Children.Add(titleTb);

            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(header);
            content.Children.Add(bulletStack);

            return new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = strokeBrush,
                Background = cardBrush,
                Padding = new Thickness(14, 12, 14, 12),
                Child = content
            };
        }

        var root = new StackPanel { Spacing = 10, MinWidth = 420, MaxWidth = 480 };
        root.Children.Add(new TextBlock
        {
            Text = "A quick overview of what AppLock Vault encrypts and the trade-offs to keep in mind.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 2),
            Foreground = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sb0) && sb0 is Microsoft.UI.Xaml.Media.Brush bb0
                ? bb0 : null
        });

        root.Children.Add(BuildCard(
            "\uE72E",
            Windows.UI.Color.FromArgb(40, 16, 185, 129),
            Windows.UI.Color.FromArgb(255, 16, 185, 129),
            "What is protected",
            new[]
            {
                "File contents, file names, and folder structure are encrypted with AES-256-GCM while the vault is locked.",
                "Only someone with your vault password or recovery key can decrypt them."
            }));

        root.Children.Add(BuildCard(
            "\uE7BA",
            Windows.UI.Color.FromArgb(40, 245, 158, 11),
            Windows.UI.Color.FromArgb(255, 245, 158, 11),
            "What is not protected",
            new[]
            {
                "Metadata such as the fact that a vault exists, its object count, and approximate file sizes.",
                "Files while the vault is unlocked — malware running as your Windows user could read them.",
                "Temporary decrypted copies while a file is open in another app.",
                "Original files deleted from SSDs until overwritten (use BitLocker for full-drive protection).",
                "Any files you explicitly export outside the vault."
            }));

        root.Children.Add(BuildCard(
            "\uE8D7",
            Windows.UI.Color.FromArgb(40, 239, 68, 68),
            Windows.UI.Color.FromArgb(255, 239, 68, 68),
            "No recovery without your key",
            new[]
            {
                "AppLock cannot reset your vault password. If you lose both your password and recovery key, your files are permanently unreadable."
            }));

        root.Children.Add(BuildCard(
            "\uE73E",
            Windows.UI.Color.FromArgb(40, 96, 165, 250),
            Windows.UI.Color.FromArgb(255, 96, 165, 250),
            "Password strength matters",
            new[]
            {
                "Anyone who copies the vault folder can test passwords offline. Use a long, unique passphrase for sensitive data."
            }));

        var dialog = new ContentDialog
        {
            Title = "How the vault protects you",
            Content = new ScrollViewer
            {
                Content = root,
                MaxHeight = 460,
                Padding = new Thickness(0, 2, 4, 2)
            },
            CloseButtonText = "Got it",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };
        await dialog.ShowAsync();
    }

    // ---- BitLocker shortcut -------------------------------------------

    private void GoToBitLockerButton_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(BitLockerPage));
    }

    // ---- Card buttons -------------------------------------------------

    private void CardBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not VaultCardViewModel card) return;

        var session = ServiceContainer.VaultSessionManager.GetSession(card.Id);
        if (session != null)
        {
            Frame.Navigate(typeof(VaultBrowserPage), session);
        }
    }

    private async void CardOpenLock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not VaultCardViewModel card) return;

        var mgr = ServiceContainer.VaultSessionManager;

        if (mgr.IsUnlocked(card.Id))
        {
            // Lock it
            mgr.Lock(card.Id);
            ViewModel.LoadVaults();
            return;
        }

        // Show unlock dialog (or open directly if passwordless)
        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == card.Id);
        if (reg == null) return;

        if (reg.IsPasswordless)
        {
            try
            {
                var session = await mgr.TryUnlockPasswordlessAsync(reg);
                if (session != null)
                {
                    _ = ServiceContainer.VaultAutoLockService; // ensure auto-lock service is started
                    reg.LastOpened = DateTime.UtcNow;
                    if (session.Index.Revision > reg.HighestIndexRevision)
                        reg.HighestIndexRevision = session.Index.Revision;
                    ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

                    ViewModel.LoadVaults();
                    Frame.Navigate(typeof(VaultBrowserPage), session);
                    return;
                }
            }
            catch (Exception ex)
            {
                LogService.LogAction("Vault", $"Passwordless unlock failed for '{reg.Name}', falling back to dialog: {ex.Message}");
            }
        }

        var dialog = new UnlockVaultDialog(reg) { XamlRoot = this.XamlRoot };
        var result = await dialog.ShowAsync();

        if (dialog.UnlockedSession != null)
        {
            ViewModel.LoadVaults();
            Frame.Navigate(typeof(VaultBrowserPage), dialog.UnlockedSession);
        }
    }

    private async void CardSettings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not VaultCardViewModel card) return;

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == card.Id);
        if (reg == null) return;

        var dlg = new PerVaultSettingsDialog(reg) { XamlRoot = this.XamlRoot };
        await dlg.ShowAsync();
        ViewModel.LoadVaults();
    }

    private async void CardBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not VaultCardViewModel card) return;

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == card.Id);
        if (reg == null) return;

        // Require authentication before allowing backup.
        var session = ServiceContainer.VaultSessionManager.GetSession(card.Id);
        if (session == null)
        {
            var unlockDlg = new UnlockVaultDialog(reg) { XamlRoot = this.XamlRoot };
            await unlockDlg.ShowAsync();
            if (unlockDlg.UnlockedSession == null) return;
        }

        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            var backupDest = Path.Combine(folder.Path, $"{card.Name}_Backup_{DateTime.Now:yyyyMMdd_HHmmss}");
            Directory.CreateDirectory(backupDest);

            await VaultManager.BackupVaultAsync(card.Path, backupDest);

            var successDlg = new ContentDialog
            {
                Title = "Backup Complete",
                Content = $"Encrypted backup of '{card.Name}' was saved to:\n{backupDest}",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await successDlg.ShowAsync();
        }
        catch (Exception ex)
        {
            var errDlg = new ContentDialog
            {
                Title = "Backup Failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await errDlg.ShowAsync();
        }
    }

    private async void CardVerify_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not VaultCardViewModel card) return;

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == card.Id);
        if (reg == null) return;

        var session = ServiceContainer.VaultSessionManager.GetSession(card.Id);
        if (session == null)
        {
            var unlockDlg = new UnlockVaultDialog(reg) { XamlRoot = this.XamlRoot };
            await unlockDlg.ShowAsync();
            session = unlockDlg.UnlockedSession;
            if (session == null) return;
        }

        var verifyDlg = new VerifyVaultDialog(session) { XamlRoot = this.XamlRoot };
        await verifyDlg.ShowAsync();
    }

    private void CardShowExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not VaultCardViewModel card) return;

        if (Directory.Exists(card.Path))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName        = "explorer.exe",
                Arguments       = $"\"{card.Path}\"",
                UseShellExecute = true
            });
        }
    }

    private void CardRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not VaultCardViewModel card) return;

        // Lock first if open
        if (ServiceContainer.VaultSessionManager.IsUnlocked(card.Id))
            ServiceContainer.VaultSessionManager.Lock(card.Id);

        ServiceContainer.Settings.Vault.Vaults.RemoveAll(v => v.Id == card.Id);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        ViewModel.LoadVaults();
    }

    private async void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not VaultCardViewModel card) return;
        var reg = ServiceContainer.Settings.Vault.Vaults.FirstOrDefault(v => v.Id == card.Id);
        if (reg == null) return;

        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = InfoBarSeverity.Warning,
            Title = "Back up important files first",
            Message = "Deleting this vault permanently removes all encrypted files from disk and cannot be undone. Back up or export any useful content before continuing."
        });

        var pwdBox = new PasswordBox
        {
            Header = reg.IsPasswordless
                ? "Enter AppLock password to confirm deletion"
                : "Enter vault password to confirm deletion",
            PlaceholderText = reg.IsPasswordless ? "AppLock password" : "Vault password",
            CornerRadius = new CornerRadius(4)
        };
        var errText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = Application.Current.Resources.TryGetValue("SystemErrorTextColor", out var ec) && ec is Windows.UI.Color c
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(c)
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.OrangeRed)
        };
        panel.Children.Add(pwdBox);
        panel.Children.Add(errText);

        var confirmDlg = new ContentDialog
        {
            Title = $"Permanently Delete '{card.Name}'?",
            Content = panel,
            PrimaryButtonText = "Delete permanently",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };

        void DeleteVaultNow(string reason)
        {
            if (ServiceContainer.VaultSessionManager.IsUnlocked(reg.Id))
                ServiceContainer.VaultSessionManager.Lock(reg.Id);

            if (Directory.Exists(reg.Path))
                Directory.Delete(reg.Path, recursive: true);

            ServiceContainer.Settings.Vault.Vaults.RemoveAll(v => v.Id == reg.Id);
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            LogService.LogAction("Vault", $"Vault '{reg.Name}' deleted ({reason}).");
            ViewModel.LoadVaults();
        }

        if (ServiceContainer.Settings.WindowsHelloEnabled)
        {
            var helloBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(4),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE928",
                            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                            FontSize = 15
                        },
                        new TextBlock { Text = "Verify with Windows Hello & delete" }
                    }
                }
            };
            helloBtn.Click += async (_, _) =>
            {
                helloBtn.IsEnabled = false;
                errText.Visibility = Visibility.Collapsed;
                try
                {
                    var hello = new HelloService();
                    if (await hello.RequestVerificationAsync($"Confirm deleting vault '{reg.Name}'"))
                    {
                        DeleteVaultNow("verified via Windows Hello");
                        confirmDlg.Hide();
                    }
                    else
                    {
                        errText.Text = "Windows Hello verification was cancelled or failed.";
                        errText.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex)
                {
                    errText.Text = $"Failed to delete vault: {ex.Message}";
                    errText.Visibility = Visibility.Visible;
                }
                finally
                {
                    helloBtn.IsEnabled = true;
                }
            };
            panel.Children.Add(helloBtn);
        }

        confirmDlg.PrimaryButtonClick += async (s, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errText.Visibility = Visibility.Collapsed;
                string pw = pwdBox.Password;
                if (string.IsNullOrEmpty(pw))
                {
                    errText.Text = reg.IsPasswordless
                        ? "Please enter your AppLock password to confirm deletion."
                        : "Please enter the vault password to confirm deletion.";
                    errText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                if (reg.IsPasswordless)
                {
                    bool ok = ServiceContainer.AuthService.VerifyPassword(pw);
                    pwdBox.Password = string.Empty;
                    if (!ok)
                    {
                        errText.Text = "Incorrect AppLock password. Deletion cancelled.";
                        errText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    DeleteVaultNow("verified via AppLock password");
                    return;
                }

                if (ServiceContainer.VaultSessionManager.IsUnlocked(reg.Id))
                    ServiceContainer.VaultSessionManager.Lock(reg.Id);

                try
                {
                    await ServiceContainer.VaultSessionManager.UnlockWithPasswordAsync(
                        reg, pw, forceTakeOver: true, System.Threading.CancellationToken.None);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    pwdBox.Password = string.Empty;
                    errText.Text = "Incorrect vault password. Deletion cancelled.";
                    errText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                finally
                {
                    pwdBox.Password = string.Empty;
                }

                DeleteVaultNow("verified via vault password");
            }
            catch (Exception ex)
            {
                errText.Text = $"Failed to delete vault files: {ex.Message}";
                errText.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await confirmDlg.ShowAsync();
    }
}
