using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private bool _isLoading = true;

    public FaceLockPage()
    {
        InitializeComponent();
        Loaded += FaceLockPage_Loaded;
    }

    private bool _loadingScreenUnlock;
    private bool _loadingPreview;
    private bool _loadingConfirm;
    private bool _loadingRing;
    private bool _loadingRingSchedule;
    private bool _isAdmin;
    private bool _passwordStored;
    private int _faceCount;

    // Helpers run as a child of this app, so they need no UAC prompt and no console window.
    // The app must already run as administrator; otherwise the page disables the controls.
    private static System.Diagnostics.ProcessStartInfo HelperStart(string exe, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    // Follows the BitLocker page: no per-action UAC prompts, one restart as administrator.
    private void UpdateSetupState()
    {
        _isAdmin = ServiceContainer.BitLockerSupportService.IsElevated;
        AdminInfoBar.IsOpen = !_isAdmin;

        bool faceReady = _faceCount > 0;

        FaceSpikePasswordBox.IsEnabled = _isAdmin;
        FaceSpikeSavePasswordButton.IsEnabled = _isAdmin;
        FaceSpikeRemovePasswordButton.IsEnabled = _isAdmin && _passwordStored;

        FaceSpikeNameBox.IsEnabled = _isAdmin && _passwordStored;
        FaceSpikeAddButton.IsEnabled = _isAdmin && _passwordStored;
        FaceSpikeTestButton.IsEnabled = _isAdmin && faceReady;
        FaceSpikeRefreshButton.IsEnabled = _isAdmin;
        FaceSpikePreviewToggle.IsEnabled = _isAdmin && faceReady;
        FaceSpikeConfirmToggle.IsEnabled = _isAdmin && faceReady;
        FaceSpikeRingToggle.IsEnabled = _isAdmin && faceReady;
        FaceSpikeRingScheduleToggle.IsEnabled = _isAdmin && faceReady && FaceSpikeRingToggle.IsOn;
        FaceSpikeRingSchedulePanel.Visibility = FaceSpikeRingScheduleToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        FaceSpikeRingStartPicker.IsEnabled = _isAdmin && faceReady && FaceSpikeRingToggle.IsOn && FaceSpikeRingScheduleToggle.IsOn;
        FaceSpikeRingEndPicker.IsEnabled = FaceSpikeRingStartPicker.IsEnabled;

        ScreenUnlockToggle.IsEnabled = _isAdmin && _passwordStored && faceReady;

        Step1DoneText.Text = _passwordStored ? "Done" : "To do";
        UpdateSavePasswordButtonLabel();
        Step2DoneText.Text = faceReady ? "Done" : "To do";
        Step3DoneText.Text = ScreenUnlockToggle.IsOn ? "On" : "Off";
        Step2LockedText.Visibility = _passwordStored ? Visibility.Collapsed : Visibility.Visible;

        SetStepBadge(Step1Badge, Step1BadgeText, _passwordStored);
        SetStepBadge(Step2Badge, Step2BadgeText, faceReady);
        SetStepBadge(Step3Badge, Step3BadgeText, ScreenUnlockToggle.IsOn);
    }

    // A finished step gets the accent colour, a pending step stays neutral.
    private static void SetStepBadge(Border badge, TextBlock number, bool done)
    {
        badge.Background = (Brush)Application.Current.Resources[done ? "AccentFillColorDefaultBrush" : "ControlFillColorSecondaryBrush"];
        badge.BorderBrush = (Brush)Application.Current.Resources[done ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush"];
        number.Foreground = (Brush)Application.Current.Resources[done ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];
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

    // Uses the same restart path as the tray menu: start the elevated copy, then run the full exit teardown.
    // Calling Window.Close() here instead was cancelled by the app's normal close guard, so the old window
    // stayed open and the new copy gave up waiting for the single-instance lock.
    private void RestartAsAdminButton_Click(object sender, RoutedEventArgs e)
    {
        if (ServiceContainer.BitLockerSupportService.IsElevated) return;

        if (App.MainWindowInstance is MainWindow mainWindow)
        {
            if (!mainWindow.TryRestartAsAdministrator())
            {
                FaceSpikeMessageText.Text = "AppLock did not restart. Choose Yes on the administrator prompt.";
                AdminInfoBar.IsOpen = true;
            }
            return;
        }

        // No main window to hand the restart to: start the elevated copy and end this process.
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            var psi = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = System.IO.Path.GetDirectoryName(exe)
            };

            ProcessProtectionService.SignalAuthorizedExit();
            ProcessProtectionService.UnprotectCurrentProcess();

            if (System.Diagnostics.Process.Start(psi) == null) return;

            ServiceContainer.Reset();
            Environment.Exit(0);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            FaceSpikeMessageText.Text = "AppLock did not restart. Choose Yes on the administrator prompt.";
            AdminInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "AppLock was not restarted: " + ex.Message;
            AdminInfoBar.IsOpen = true;
        }
    }

    // The shared controller reads the installed tile, so this page and the Others card always agree.
    private void RefreshScreenUnlockUi()
    {
        bool tileOn = FaceLockTile.IsTileOn();

        _loadingScreenUnlock = true;
        try { ScreenUnlockToggle.IsOn = tileOn; } finally { _loadingScreenUnlock = false; }

        ScreenUnlockStatusText.Text = FaceLockTile.StatusText(tileOn);
    }

    private async void ScreenUnlockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingScreenUnlock) return;

        var result = await FaceLockTile.SetAsync(ScreenUnlockToggle.IsOn, XamlRoot);

        _loadingScreenUnlock = true;
        try { ScreenUnlockToggle.IsOn = result.IsOn; } finally { _loadingScreenUnlock = false; }

        RefreshScreenUnlockUi();
        ScreenUnlockStatusText.Text = result.Message;
        UpdateSetupState();
    }

    // The helper writes a name-only list to C:\Users\Public\AppLock, so this page reads it without admin.
    private static string FaceSpikePublicDir => FaceLockTile.PublicDir;

    private static string FaceSpikeHelper => FaceLockTile.HelperPath;

    private void FaceSpikeRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshFaceSpikeFaces();
        RefreshFaceSpikePasswordState();
        RefreshFaceSpikePreviewState();
        RefreshFaceSpikeConfirmState();
        RefreshFaceSpikeRingState();
        RefreshFaceSpikeRingScheduleState();
    }

    private void RefreshFaceSpikeRingState()
    {
        bool on = false;
        try
        {
            string path = System.IO.Path.Combine(FaceSpikePublicDir, "ring.state");
            on = System.IO.File.Exists(path) &&
                 System.IO.File.ReadAllText(path).Trim().TrimStart('\uFEFF') == "on";
        }
        catch { }

        _loadingRing = true;
        try { FaceSpikeRingToggle.IsOn = on; } finally { _loadingRing = false; }
        UpdateSetupState();
    }

    private void RefreshFaceSpikeRingScheduleState()
    {
        bool on = false;
        TimeSpan start = new(20, 0, 0);
        TimeSpan end = new(7, 0, 0);
        try
        {
            string path = System.IO.Path.Combine(FaceSpikePublicDir, "ring.schedule.state");
            string text = System.IO.File.Exists(path)
                ? System.IO.File.ReadAllText(path).Trim().TrimStart('\uFEFF')
                : string.Empty;
            string[] parts = text.Split('-');
            if (parts.Length == 2 &&
                TimeSpan.TryParse(parts[0], out TimeSpan s) &&
                TimeSpan.TryParse(parts[1], out TimeSpan e))
            {
                on = true;
                start = s;
                end = e;
            }
        }
        catch { }

        _loadingRingSchedule = true;
        try
        {
            FaceSpikeRingScheduleToggle.IsOn = on;
            FaceSpikeRingStartPicker.Time = start;
            FaceSpikeRingEndPicker.Time = end;
        }
        finally { _loadingRingSchedule = false; }
        UpdateSetupState();
    }

    private async void FaceSpikeRing_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingRing) return;
        if (!await CanChangeFaceSettingAsync()) return;

        bool on = FaceSpikeRingToggle.IsOn;
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--ring", on ? "on" : "off"));
            if (process != null) await process.WaitForExitAsync();

            FaceSpikeMessageText.Text = on
                ? "The ring light shows at the lock screen while Face Unlock looks at you. It uses 6500 K light at 100% brightness, 20% edge thickness and 50% softness. You can turn it off on the lock-screen tile."
                : "The ring light is off.";
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The ring light setting was not changed: " + ex.Message;
        }

        RefreshFaceSpikeRingState();
    }

    private async void FaceSpikeRingSchedule_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingRingSchedule) return;
        if (!await CanChangeFaceSettingAsync()) return;
        await SaveRingScheduleAsync(FaceSpikeRingScheduleToggle.IsOn);
    }

    private async void FaceSpikeRingTime_Changed(object sender, TimePickerValueChangedEventArgs e)
    {
        if (_loadingRingSchedule || !FaceSpikeRingScheduleToggle.IsOn) return;
        await SaveRingScheduleAsync(true);
    }

    private async System.Threading.Tasks.Task<bool> CanChangeFaceSettingAsync()
    {
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again.";
            return false;
        }
        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            RefreshFaceSpikeRingState();
            RefreshFaceSpikeRingScheduleState();
            return false;
        }
        return true;
    }

    private async System.Threading.Tasks.Task SaveRingScheduleAsync(bool on)
    {
        TimeSpan start = FaceSpikeRingStartPicker.Time;
        TimeSpan end = FaceSpikeRingEndPicker.Time;
        string range = $"{start.Hours:00}:{start.Minutes:00}-{end.Hours:00}:{end.Minutes:00}";
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--ring-schedule", on ? range : "off"));
            if (process != null) await process.WaitForExitAsync();

            FaceSpikeMessageText.Text = on
                ? $"The ring light shows only from {start.Hours:00}:{start.Minutes:00} to {end.Hours:00}:{end.Minutes:00}."
                : "The ring light can show at any time.";
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The ring light schedule was not changed: " + ex.Message;
        }

        RefreshFaceSpikeRingScheduleState();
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

        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            _loadingPreview = true;
            try { FaceSpikePreviewToggle.IsOn = false; } finally { _loadingPreview = false; }
            UpdateSetupState();
            return;
        }

        bool on = FaceSpikePreviewToggle.IsOn;
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--preview", on ? "on" : "off"));
            if (process != null) await process.WaitForExitAsync();

            FaceSpikeMessageText.Text = on
                ? "The camera stays on while the screen is locked. A small round camera frame shows at the bottom right. The tile shows the newest picture when Windows draws it."
                : "The camera is used only when you click the tile.";
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The preview setting was not changed: " + ex.Message;
        }

        RefreshFaceSpikePreviewState();
    }

    private void RefreshFaceSpikeConfirmState()
    {
        bool on = false;
        try
        {
            string path = System.IO.Path.Combine(FaceSpikePublicDir, "confirm.state");
            on = System.IO.File.Exists(path) &&
                 System.IO.File.ReadAllText(path).Trim().TrimStart('\uFEFF') == "on";
        }
        catch { }

        _loadingConfirm = true;
        try { FaceSpikeConfirmToggle.IsOn = on; } finally { _loadingConfirm = false; }
    }

    private async void FaceSpikeConfirm_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingConfirm) return;
        if (!System.IO.File.Exists(FaceSpikeHelper))
        {
            FaceSpikeMessageText.Text = "The face tool is not installed. Run the app installer again.";
            return;
        }

        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            _loadingConfirm = true;
            try { FaceSpikeConfirmToggle.IsOn = false; } finally { _loadingConfirm = false; }
            UpdateSetupState();
            return;
        }

        bool on = FaceSpikeConfirmToggle.IsOn;
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--confirm", on ? "on" : "off"));
            if (process != null) await process.WaitForExitAsync();

            FaceSpikeMessageText.Text = on
                ? "After a face match, the lock screen stays. Press Enter or click 'Go to screen' within 10 seconds. If you do not, the face match ends and the PC stays locked."
                : "A face match goes to the screen at once.";
        }
        catch (Exception ex)
        {
            FaceSpikeMessageText.Text = "The confirm setting was not changed: " + ex.Message;
        }

        RefreshFaceSpikeConfirmState();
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

            _passwordStored = state == "stored";
            FaceSpikePasswordStateText.Text = _passwordStored
                ? "Saved. Face sign-in has a password copy for this PC. You can remove it at any time."
                : "Not saved yet. Save your Windows password to continue.";
        }
        catch
        {
            _passwordStored = false;
            FaceSpikePasswordStateText.Text = "The password state could not be read.";
        }

        UpdateSetupState();
    }

    // "Update password" once a copy is stored, so the button never claims to save it a second time.
    private void UpdateSavePasswordButtonLabel()
    {
        FaceSpikeSavePasswordButton.Content = _passwordStored ? "Update password" : "Save password";
    }

    private void FaceSpikePasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        UpdateSavePasswordButtonLabel();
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
        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            FaceSpikePasswordMessageText.Text = "Restart AppLock as administrator first. Use the button at the top of this page.";
            UpdateSetupState();
            return;
        }

        FaceSpikeSavePasswordButton.IsEnabled = false;
        string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "facespike-password.tmp");
        try
        {
            System.IO.File.WriteAllText(temp, password, new System.Text.UTF8Encoding(false));

            using var process = System.Diagnostics.Process.Start(HelperStart(
                FaceSpikeProvisionHelper,
                "--set", "--user", Environment.UserName, "--password-file", temp));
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
        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            FaceSpikePasswordMessageText.Text = "Restart AppLock as administrator first. Use the button at the top of this page.";
            UpdateSetupState();
            return;
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeProvisionHelper, "--remove"));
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

            var name = new TextBlock
            {
                Text = row.Name,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            var addedText = new TextBlock
            {
                Text = "Added " + added,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"]
            };
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(name);
            text.Children.Add(addedText);

            var remove = new Button
            {
                Content = "Remove",
                Tag = row.Id,
                VerticalAlignment = VerticalAlignment.Center
            };
            remove.Click += FaceSpikeRemove_Click;

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 0);
            Grid.SetColumn(remove, 1);
            grid.Children.Add(text);
            grid.Children.Add(remove);

            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Child = grid
            };
            FaceSpikeFacesPanel.Children.Add(card);
        }

        FaceSpikeEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _faceCount = rows.Count;
        UpdateSetupState();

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
        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            FaceSpikeMessageText.Text = "Restart AppLock as administrator first. Use the button at the top of this page.";
            UpdateSetupState();
            return;
        }
        if (!_passwordStored)
        {
            FaceSpikeMessageText.Text = "Save your password in step 1 first.";
            return;
        }

        FaceSpikeAddButton.IsEnabled = false;
        FaceSpikeMessageText.Text = "Look at the camera. The camera light turns off when the picture is taken.";
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--add", "--name", name));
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

        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            FaceSpikeMessageText.Text = "Restart AppLock as administrator first. Use the button at the top of this page.";
            UpdateSetupState();
            return;
        }
        if (_faceCount == 0)
        {
            FaceSpikeMessageText.Text = "Add a face first.";
            return;
        }

        FaceSpikeTestButton.IsEnabled = false;
        FaceSpikeMessageText.Text = "Look at the camera. Two pictures are taken.";
        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--test"));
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
        if (!ServiceContainer.BitLockerSupportService.IsElevated)
        {
            FaceSpikeMessageText.Text = "Restart AppLock as administrator first. Use the button at the top of this page.";
            UpdateSetupState();
            return;
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(
                HelperStart(FaceSpikeHelper, "--remove", "--id", id));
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

        RefreshScreenUnlockUi();
        RefreshFaceSpikeFaces();
        RefreshFaceSpikePasswordState();
        RefreshFaceSpikePreviewState();
        RefreshFaceSpikeConfirmState();
        RefreshFaceSpikeRingState();
        RefreshFaceSpikeRingScheduleState();

        UpdateSetupState();
        _isLoading = false;
    }
}
