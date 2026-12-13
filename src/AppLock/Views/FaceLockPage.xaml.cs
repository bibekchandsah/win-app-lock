using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using AppLock.Services;
using AppLock.Services.FaceLock;
using AppLock.Models;
using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using Windows.System;

namespace AppLock.Views;

public sealed partial class FaceLockPage : Page
{
    private FaceLockService _faceLockService;
    private bool _isLoading = true;

    public FaceLockPage()
    {
        InitializeComponent();
        _faceLockService = new FaceLockService();
        Loaded += FaceLockPage_Loaded;
        Unloaded += FaceLockPage_Unloaded;
    }

    private bool _loadingScreenUnlock;
    private bool _loadingPreview;

    // Stricter than the in-app face gate, as the sign-in screen is the whole PC.
    private static double SensitivityThreshold(FaceSensitivity sensitivity) => sensitivity switch
    {
        FaceSensitivity.Strict => 0.78,
        FaceSensitivity.Lenient => 0.65,
        _ => 0.72
    };

    private void RefreshScreenUnlockUi()
    {
        var su = ServiceContainer.Settings.FaceLock.ScreenUnlock;
        bool enrolled = !string.IsNullOrEmpty(ServiceContainer.Settings.FaceLock.EncryptedEmbeddingPath);

        // The switch follows the installed tile, not only the saved setting.
        bool tileOn = false;
        try
        {
            string statePath = System.IO.Path.Combine(FaceSpikePublicDir, "tile.state");
            tileOn = System.IO.File.Exists(statePath) &&
                     System.IO.File.ReadAllText(statePath).Trim().TrimStart('\uFEFF') == "on";
        }
        catch { }

        _loadingScreenUnlock = true;
        try { ScreenUnlockToggle.IsOn = tileOn; } finally { _loadingScreenUnlock = false; }

        string limit = string.Empty;
        try
        {
            string policyPath = System.IO.Path.Combine(FaceSpikePublicDir, "policy.state");
            if (System.IO.File.Exists(policyPath))
            {
                string policy = System.IO.File.ReadAllText(policyPath).Trim().TrimStart('\uFEFF');
                if (policy.Contains("threshold=", StringComparison.Ordinal))
                    limit = " Face limit: " + policy.Split("threshold=")[1].Split(' ')[0] + ".";
            }
        }
        catch { }

        ScreenUnlockStatusText.Text = tileOn
            ? "On. The Face Lock tile shows at the Windows lock screen." + limit + " The password tile always works."
            : "Off. Turn this on to show the Face Lock tile at the lock screen.";
        ProvisionScreenUnlockButton.IsEnabled = enrolled;
        RemoveScreenUnlockButton.IsEnabled = su.IsProvisioned || su.Enabled;
    }

    private async void ScreenUnlockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingScreenUnlock) return;
        var settings = ServiceContainer.Settings.FaceLock;
        var su = settings.ScreenUnlock;

        if (!ScreenUnlockToggle.IsOn)
        {
            su.Enabled = false;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            await RunTileCommandAsync(false);
            RefreshScreenUnlockUi();
            return;
        }

        if (!su.AcknowledgedPasswordReleaseWarning)
        {
            var accept = new CheckBox
            {
                Content = "I understand that AppLock will keep a copy of my Windows password on this PC, and that a local administrator can recover it."
            };
            var dialog = new ContentDialog
            {
                Title = "Turn on face sign-in?",
                Content = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = "This is not Windows Hello. Your face only unlocks a stored copy of your Windows password. Anyone with administrator or SYSTEM access to this PC can take that copy. Your password and PIN tiles always stay and always work."
                        },
                        accept
                    }
                },
                PrimaryButtonText = "I understand",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary || accept.IsChecked != true)
            {
                _loadingScreenUnlock = true;
                try { ScreenUnlockToggle.IsOn = false; } finally { _loadingScreenUnlock = false; }
                return;
            }

            su.AcknowledgedPasswordReleaseWarning = true;
        }

        su.Enabled = true;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        await RunTileCommandAsync(true);
        RefreshScreenUnlockUi();
    }

    // Turns the installed lock-screen tile on or off through the helper.
    private async System.Threading.Tasks.Task RunTileCommandAsync(bool on)
    {
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            ScreenUnlockStatusText.Text = "The face tool is not installed. Run the app installer again.";
            return;
        }

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add(on ? "--on" : "--off");

            if (on)
            {
                // The saved settings become the service policy in the same elevated step.
                var su = ServiceContainer.Settings.FaceLock.ScreenUnlock;
                start.ArgumentList.Add("--threshold");
                start.ArgumentList.Add(SensitivityThreshold(su.Sensitivity).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                start.ArgumentList.Add("--tile-disable");
                start.ArgumentList.Add(su.FailuresBeforeTileDisabled.ToString());
                start.ArgumentList.Add("--cooldown");
                start.ArgumentList.Add(su.CooldownSeconds.ToString());
                start.ArgumentList.Add("--after");
                start.ArgumentList.Add(su.FailuresBeforeCooldown.ToString());
            }

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();

            // The settings model records what the service now uses.
            var screenSettings = ServiceContainer.Settings.FaceLock.ScreenUnlock;
            if (on)
            {
                screenSettings.MachineScopedEmbeddingPath = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "AppLock", "FaceLock", "faces.json");
                screenSettings.ProvisionedUtc = DateTimeOffset.UtcNow;
            }
            else
            {
                screenSettings.MachineScopedEmbeddingPath = string.Empty;
                screenSettings.ProvisionedUtc = null;
            }
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }
        catch (Exception ex)
        {
            ScreenUnlockStatusText.Text = "The lock-screen tile was not changed: " + ex.Message;
        }
    }

    private async void ProvisionScreenUnlock_Click(object sender, RoutedEventArgs e)
    {
        var settings = ServiceContainer.Settings.FaceLock;
        string source = settings.EncryptedEmbeddingPath;
        if (string.IsNullOrEmpty(source) || !System.IO.File.Exists(source))
        {
            ScreenUnlockStatusText.Text = "Enroll your face in Basic Face Unlock first.";
            return;
        }

        string helper = System.IO.Path.Combine(AppContext.BaseDirectory, "AppLock.FaceUnlockSetup.exe");
        if (!System.IO.File.Exists(helper))
        {
            ScreenUnlockStatusText.Text = "Setup file missing: " + helper;
            return;
        }

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(
                helper, $"--provision \"{source}\" --sensitivity {settings.ScreenUnlock.Sensitivity}")
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();

            string path = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "AppLock", "FaceUnlock", "embedding.dat");
            if (System.IO.File.Exists(path))
            {
                settings.ScreenUnlock.MachineScopedEmbeddingPath = path;
                settings.ScreenUnlock.ProvisionedUtc = DateTimeOffset.UtcNow;
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            }
        }
        catch (Exception ex)
        {
            ScreenUnlockStatusText.Text = "Sign-in copy was not made: " + ex.Message;
            return;
        }
        RefreshScreenUnlockUi();
    }

    private async void RemoveScreenUnlock_Click(object sender, RoutedEventArgs e)
    {
        string helper = System.IO.Path.Combine(AppContext.BaseDirectory, "AppLock.FaceUnlockSetup.exe");
        if (System.IO.File.Exists(helper))
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(helper, "--remove") { UseShellExecute = true, Verb = "runas" };
                using var process = System.Diagnostics.Process.Start(start);
                if (process != null) await process.WaitForExitAsync();
            }
            catch (Exception ex)
            {
                ScreenUnlockStatusText.Text = "Sign-in copy was not removed: " + ex.Message;
                return;
            }
        }

        var su = ServiceContainer.Settings.FaceLock.ScreenUnlock;
        su.Enabled = false;
        su.MachineScopedEmbeddingPath = string.Empty;
        su.ProvisionedUtc = null;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        RefreshScreenUnlockUi();
    }

    // Face list for the lock-screen spike. The helper writes a name-only list to C:\Users\Public\AppLock
    // so this page can read it without administrator rights.
    private static string FaceSpikePublicDir => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "..", "AppLock");

    // The helper is installed for the lock screen, not next to the app.
    private static string FaceSpikeHelper
    {
        get
        {
            string beside = System.IO.Path.Combine(AppContext.BaseDirectory, "AppLock.FaceSpikeFaces.exe");
            if (System.IO.File.Exists(beside)) return beside;
            string installed = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppLock", "FaceLock", "AppLock.FaceSpikeFaces.exe");
            return System.IO.File.Exists(installed) ? installed : beside;
        }
    }

    private void FaceSpikeRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshFaceSpikeFaces();
        RefreshFaceSpikePasswordState();
        RefreshFaceSpikePreviewState();
    }

    private void RefreshFaceSpikePreviewState()
    {
        bool on = false;
        try
        {
            string path = System.IO.Path.Combine(FaceSpikePublicDir, "preview.state");
            on = System.IO.File.Exists(path) &&
                 System.IO.File.ReadAllText(path).Trim().TrimStart('\uFEFF') == "on";
        }
        catch { }

        _loadingPreview = true;
        try { FaceSpikePreviewToggle.IsOn = on; } finally { _loadingPreview = false; }
    }

    private async void FaceSpikePreview_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingPreview) return;
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again.";
            return;
        }

        bool on = FaceSpikePreviewToggle.IsOn;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--preview");
            start.ArgumentList.Add(on ? "on" : "off");

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();

            FaceSpikeMessageText.Text = on
                ? "The camera stays on while the screen is locked and the tile shows a new picture about once a second."
                : "The camera is used only when you click the tile.";
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The preview setting was not changed: " + ex.Message;
        }

        RefreshFaceSpikePreviewState();
    }

    private static string FaceSpikeProvisionHelper => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppLock", "FaceLock", "AppLock.FaceSpikeProvision.exe");

    private void RefreshFaceSpikePasswordState()
    {
        try
        {
            string statePath = System.IO.Path.Combine(FaceSpikePublicDir, "password.state");
            string state = System.IO.File.Exists(statePath)
                ? System.IO.File.ReadAllText(statePath).Trim().TrimStart('\uFEFF')
                : string.Empty;

            bool stored = state == "stored";
            FaceSpikePasswordStateText.Text = stored
                ? "A password is stored for face sign-in. You can remove it at any time."
                : "No password is stored, so the face tile cannot sign you in yet.";
            FaceSpikeRemovePasswordButton.IsEnabled = stored;
        }
        catch
        {
            FaceSpikePasswordStateText.Text = "The password state could not be read.";
        }
    }

    private async void FaceSpikeSavePassword_Click(object sender, RoutedEventArgs e)
    {
        string password = FaceSpikePasswordBox.Password;
        if (password.Length == 0)
        {
            FaceSpikePasswordMessageText.Text = "Type your Windows password first.";
            return;
        }
        if (!System.IO.File.Exists(FaceSpikeProvisionHelper))
        {
            FaceSpikePasswordMessageText.Text = "The password tool is not installed: " + FaceSpikeProvisionHelper;
            return;
        }

        FaceSpikeSavePasswordButton.IsEnabled = false;
        string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "facespike-password.tmp");
        try
        {
            System.IO.File.WriteAllText(temp, password, new System.Text.UTF8Encoding(false));

            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeProvisionHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--set");
            start.ArgumentList.Add("--user");
            start.ArgumentList.Add(Environment.UserName);
            start.ArgumentList.Add("--password-file");
            start.ArgumentList.Add(temp);

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();

            FaceSpikePasswordBox.Password = string.Empty;
            FaceSpikePasswordMessageText.Text = "Password saved for this PC.";
        }
        catch (Exception ex)
        {
            FaceSpikePasswordMessageText.Text = "The password was not saved: " + ex.Message;
        }
        finally
        {
            try { System.IO.File.Delete(temp); } catch { }
            FaceSpikeSavePasswordButton.IsEnabled = true;
        }

        RefreshFaceSpikePasswordState();
    }

    private async void FaceSpikeRemovePassword_Click(object sender, RoutedEventArgs e)
    {
        if (!System.IO.File.Exists(FaceSpikeProvisionHelper))
        {
            FaceSpikePasswordMessageText.Text = "The password tool is not installed: " + FaceSpikeProvisionHelper;
            return;
        }

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeProvisionHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--remove");

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();

            FaceSpikePasswordMessageText.Text = "The saved password is removed. The password tile always works.";
        }
        catch (Exception ex)
        {
            FaceSpikePasswordMessageText.Text = "The password was not removed: " + ex.Message;
        }

        RefreshFaceSpikePasswordState();
    }

    private void RefreshFaceSpikeFaces()
    {
        FaceSpikeFacesPanel.Children.Clear();
        var rows = new System.Collections.Generic.List<(string Id, string Name, string Created)>();

        try
        {
            string listPath = System.IO.Path.Combine(FaceSpikePublicDir, "faces.public");
            if (System.IO.File.Exists(listPath))
                foreach (string rawLine in System.IO.File.ReadAllLines(listPath))
                {
                    string[] parts = rawLine.TrimStart('\uFEFF').Split('\t');
                    if (parts.Length >= 3) rows.Add((parts[0], parts[1], parts[2]));
                }
        }
        catch { }

        foreach (var row in rows)
        {
            string added = DateTimeOffset.TryParse(row.Created, out var when)
                ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : row.Created;

            var info = new TextBlock
            {
                Text = $"{row.Name}  ·  added {added}",
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            var remove = new Button { Content = "Remove", Tag = row.Id };
            remove.Click += FaceSpikeRemove_Click;

            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(info);
            line.Children.Add(remove);
            FaceSpikeFacesPanel.Children.Add(line);
        }

        FaceSpikeEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = rows.Count == 0 ? "Not set up" : "Using Face Lock face sign-in";

        try
        {
            string lastPath = System.IO.Path.Combine(FaceSpikePublicDir, "faces.last");
            FaceSpikeMessageText.Text = System.IO.File.Exists(lastPath)
                ? System.IO.File.ReadAllText(lastPath).Trim().TrimStart('\uFEFF')
                : string.Empty;
        }
        catch { }
    }

    private async void FaceSpikeAdd_Click(object sender, RoutedEventArgs e)
    {
        string name = FaceSpikeNameBox.Text.Trim();
        if (name.Length == 0) name = Environment.UserName;

        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again, then open this page.";
            return;
        }

        FaceSpikeAddButton.IsEnabled = false;
        FaceSpikeMessageText.Text = "Look at the camera. Accept the Windows administrator prompt if it appears.";
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--add");
            start.ArgumentList.Add("--name");
            start.ArgumentList.Add(name);

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "Add face failed: " + ex.Message;
        }
        finally
        {
            FaceSpikeAddButton.IsEnabled = true;
        }

        RefreshFaceSpikeFaces();
    }

    // Takes two pictures now and reports what the lock screen would decide.
    private async void FaceSpikeTest_Click(object sender, RoutedEventArgs e)
    {
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again, then open this page.";
            return;
        }

        FaceSpikeTestButton.IsEnabled = false;
        FaceSpikeMessageText.Text = "Look at the camera. Two pictures are taken.";
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--test");

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The test did not run: " + ex.Message;
        }
        finally
        {
            FaceSpikeTestButton.IsEnabled = true;
        }

        try
        {
            string testPath = System.IO.Path.Combine(FaceSpikePublicDir, "test.last");
            if (System.IO.File.Exists(testPath))
                FaceSpikeMessageText.Text = System.IO.File.ReadAllText(testPath).Trim().TrimStart('\uFEFF');
        }
        catch { }
    }

    private async void FaceSpikeRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id || id.Length == 0) return;
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again, then open this page.";
            return;
        }

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(FaceSpikeHelper)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add("--remove");
            start.ArgumentList.Add("--id");
            start.ArgumentList.Add(id);

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "Remove face failed: " + ex.Message;
        }

        RefreshFaceSpikeFaces();
    }

    private void FaceLockPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;

        // Load current settings
        var settings = ServiceContainer.Settings.FaceLock;
        RefreshScreenUnlockUi();
        RefreshFaceSpikeFaces();
        RefreshFaceSpikePasswordState();
        RefreshFaceSpikePreviewState();
        EnabledToggle.IsOn = settings.Enabled;
        FailuresBeforeCooldownBox.Value = settings.FailuresBeforeCooldown;
        CooldownSecondsBox.Value = settings.CooldownSeconds;
        FailuresBeforeDisableBox.Value = settings.FailuresBeforeDisable;

        // Load activity log
        RefreshActivityLog();

        // Load per-app opt-in list
        LoadPerAppOptIn();

        _isLoading = false;
    }

    private void EnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        var settings = ServiceContainer.Settings.FaceLock;
        settings.Enabled = EnabledToggle.IsOn;
        // The lock-screen face check is the only backend now.
        settings.Backend = EnabledToggle.IsOn ? FaceLockBackend.ScreenFace : FaceLockBackend.None;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void FailuresBeforeCooldownBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;

        ServiceContainer.Settings.FaceLock.FailuresBeforeCooldown = (int)args.NewValue;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void CooldownSecondsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;

        ServiceContainer.Settings.FaceLock.CooldownSeconds = (int)args.NewValue;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void FailuresBeforeDisableBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;

        ServiceContainer.Settings.FaceLock.FailuresBeforeDisable = (int)args.NewValue;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void RefreshActivityLog()
    {
        var entries = _faceLockService.GetRecentAttempts(50);

        if (entries.Any())
        {
            ActivityLogList.ItemsSource = entries;
            ActivityLogList.Visibility = Visibility.Visible;
            NoLogEntriesText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ActivityLogList.Visibility = Visibility.Collapsed;
            NoLogEntriesText.Visibility = Visibility.Visible;
        }
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        _faceLockService.ClearLog();
        RefreshActivityLog();
    }

    // ── Per-App Opt-In ─────────────────────────────────────────────────────────

    private void LoadPerAppOptIn()
    {
        OptInAppsPanel.Children.Clear();

        // Get all protected apps from Settings.LockRules
        var protectedApps = ServiceContainer.Settings.LockRules
            .Where(r => r.Type == LockRuleType.ProcessName && !string.IsNullOrWhiteSpace(r.DisplayName))
            .OrderBy(r => r.DisplayName)
            .ToList();
        
        if (!protectedApps.Any())
        {
            NoProtectedAppsText.Visibility = Visibility.Visible;
            OptInAppsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        NoProtectedAppsText.Visibility = Visibility.Collapsed;
        OptInAppsPanel.Visibility = Visibility.Visible;

        var settings = ServiceContainer.Settings.FaceLock;

        foreach (var app in protectedApps)
        {
            var checkBox = new CheckBox
            {
                Content = app.DisplayName,
                IsChecked = settings.OptedInAppIds.Contains(app.Id.ToString()),
                Tag = app.Id.ToString(),
                Margin = new Thickness(0, 4, 0, 4)
            };

            checkBox.Checked += OptInCheckBox_Changed;
            checkBox.Unchecked += OptInCheckBox_Changed;

            OptInAppsPanel.Children.Add(checkBox);
        }

        // Show the card if Face Lock is enabled
        if (settings.Enabled && settings.Backend != FaceLockBackend.None)
        {
            PerAppOptInCard.Visibility = Visibility.Visible;
        }
    }

    private void OptInCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.Tag is not string appId)
            return;

        var settings = ServiceContainer.Settings.FaceLock;

        if (checkBox.IsChecked == true)
        {
            if (!settings.OptedInAppIds.Contains(appId))
            {
                settings.OptedInAppIds.Add(appId);
            }
        }
        else
        {
            settings.OptedInAppIds.Remove(appId);
        }

        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void FaceLockPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _faceLockService?.Dispose();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _faceLockService?.Dispose();
    }
}

