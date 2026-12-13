using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Media.Imaging;
using AppLock.Services;
using AppLock.Services.FaceLock;
using AppLock.Models;
using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using Windows.System;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Media.FaceAnalysis;
using Windows.Graphics.Imaging;

namespace AppLock.Views;

public sealed partial class FaceLockPage : Page
{
    private FaceLockService _faceLockService;
    private BasicRgbService? _basicRgbService;
    private MediaCapture? _mediaCapture;
    private MediaFrameReader? _frameReader;
    private WriteableBitmap? _writeableBitmap;
    private bool _isLoading = true;
    private bool _isEnrolling = false;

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

    private async void FaceLockPage_Loaded(object sender, RoutedEventArgs e)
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
        LivenessToggle.IsOn = settings.LivenessRequired;
        SensitivityComboBox.SelectedIndex = (int)settings.Sensitivity;

        // Check Windows Hello status
        await RefreshWindowsHelloStatusAsync();

        // Always show Basic Face Unlock option, regardless of Windows Hello availability
        // Users can choose to use webcam-based face unlock even if they have Windows Hello
        BasicFaceUnlockCard.Visibility = Visibility.Visible;
        await InitializeBasicFaceUnlockAsync();

        // Load activity log
        RefreshActivityLog();

        // Load per-app opt-in list
        LoadPerAppOptIn();

        _isLoading = false;
    }

    private async System.Threading.Tasks.Task InitializeBasicFaceUnlockAsync()
    {
        try
        {
            _basicRgbService = new BasicRgbService();
            var initialized = await _basicRgbService.InitializeAsync();
            
            if (!initialized)
            {
                BasicFaceStatusText.Text = "Failed to initialize face recognition. Camera or model not available.";
                BasicFaceStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                EnrollButton.IsEnabled = false;
                return;
            }

            // Check if already enrolled
            var settings = ServiceContainer.Settings.FaceLock;
            if (!string.IsNullOrEmpty(settings.EncryptedEmbeddingPath) && 
                File.Exists(settings.EncryptedEmbeddingPath))
            {
                BasicFaceStatusText.Text = $"Enrolled on {settings.SetupCompletedUtc?.ToLocalTime():yyyy-MM-dd HH:mm}";
                BasicFaceStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green);
                DeleteFaceDataButton.Visibility = Visibility.Visible;
                TestBasicFaceButton.Visibility = Visibility.Visible;
            }
            else
            {
                BasicFaceStatusText.Text = "Not enrolled - click 'Enroll Face' to set up";
            }
        }
        catch (Exception ex)
        {
            BasicFaceStatusText.Text = $"Initialization error: {ex.Message}";
            BasicFaceStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
            EnrollButton.IsEnabled = false;
        }
    }

    private async System.Threading.Tasks.Task RefreshWindowsHelloStatusAsync()
    {
        HelloStatusText.Text = "Checking Windows Hello...";

        var status = await _faceLockService.CheckWindowsHelloStatusAsync();

        HelloStatusText.Text = status.StatusMessage;

        if (status.IsAvailable)
        {
            HelloStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green);
            StatusText.Text = "Using Windows Hello";
            TestHelloButton.Visibility = Visibility.Visible;
            SetupHelloButton.Visibility = Visibility.Collapsed;

            // Auto-configure backend if not set
            if (ServiceContainer.Settings.FaceLock.Backend == Models.FaceLockBackend.None)
            {
                ServiceContainer.Settings.FaceLock.Backend = Models.FaceLockBackend.WindowsHello;
                ServiceContainer.Settings.FaceLock.SetupCompletedUtc = DateTimeOffset.UtcNow;
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            }
        }
        else if (status.CanSetupNow)
        {
            HelloStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);
            StatusText.Text = "Windows Hello not set up";
            SetupHelloButton.Visibility = Visibility.Visible;
            TestHelloButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            HelloStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
            StatusText.Text = "Windows Hello not available";
            SetupHelloButton.Visibility = Visibility.Collapsed;
            TestHelloButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void SetupHelloButton_Click(object sender, RoutedEventArgs e)
    {
        // Deep link to Windows Hello enrollment
        await Launcher.LaunchUriAsync(new Uri("ms-settings:signinoptions-launchfaceenrollment"));
    }

    private async void TestHelloButton_Click(object sender, RoutedEventArgs e)
    {
        TestHelloButton.IsEnabled = false;
        TestHelloButton.Content = "Testing...";

        var result = await _faceLockService.VerifyAsync("Test verification", ServiceContainer.Settings.FaceLock);

        var dialog = new ContentDialog
        {
            Title = result.Success ? "Success" : "Failed",
            Content = result.Reason,
            CloseButtonText = "OK",
            XamlRoot = this.XamlRoot
        };

        await dialog.ShowAsync();

        TestHelloButton.Content = "Test Windows Hello";
        TestHelloButton.IsEnabled = true;

        RefreshActivityLog();
    }

    private void EnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        ServiceContainer.Settings.FaceLock.Enabled = EnabledToggle.IsOn;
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

    // ── Basic Face Unlock Handlers ────────────────────────────────────────────

    private async void EnrollButton_Click(object sender, RoutedEventArgs e)
    {
        if (_basicRgbService == null || _isEnrolling) return;

        _isEnrolling = true;
        EnrollButton.IsEnabled = false;
        CameraPreviewBorder.Visibility = Visibility.Visible;
        PreviewInstructionText.Text = "Starting camera...";

        try
        {
            // Initialize camera
            _mediaCapture = new MediaCapture();
            await _mediaCapture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video
            });

            // Start frame reader for live preview
            var frameSource = _mediaCapture.FrameSources.FirstOrDefault(fs => fs.Value.Info.MediaStreamType == MediaStreamType.VideoPreview).Value
                           ?? _mediaCapture.FrameSources.FirstOrDefault(fs => fs.Value.Info.MediaStreamType == MediaStreamType.VideoRecord).Value;

            if (frameSource != null)
            {
                _frameReader = await _mediaCapture.CreateFrameReaderAsync(frameSource);
                _frameReader.FrameArrived += FrameReader_FrameArrived;
                await _frameReader.StartAsync();
            }

            PreviewInstructionText.Text = "Look straight at the camera";
            await System.Threading.Tasks.Task.Delay(1500);

            // Capture first frame
            var frame1 = await CaptureFrameAsync();
            if (frame1 == null)
            {
                await ShowErrorAsync("Failed to capture image from camera");
                return;
            }

            // Liveness check if enabled
            var settings = ServiceContainer.Settings.FaceLock;
            if (settings.LivenessRequired)
            {
                PreviewInstructionText.Text = "Please blink naturally...";
                await System.Threading.Tasks.Task.Delay(1500);

                // Capture second frame for liveness
                var frame2 = await CaptureFrameAsync();
                if (frame2 == null)
                {
                    await ShowErrorAsync("Failed to capture second frame");
                    return;
                }

                PreviewInstructionText.Text = "Checking liveness...";
                var faceDetector = await FaceDetector.CreateAsync();
                var livenessDetector = new LivenessDetector(faceDetector);
                var livenessResult = await livenessDetector.DetectBlinkAsync(frame1, frame2);

                if (!livenessResult.Success)
                {
                    // Show warning but allow to continue if face was detected in at least one frame
                    var livenessDialog = new ContentDialog
                    {
                        Title = "Liveness Check Failed",
                        Content = $"{livenessResult.Reason}\n\nYou can:\n- Try again and blink naturally\n- Continue without liveness (less secure)\n- Disable liveness check in settings",
                        PrimaryButtonText = "Continue Anyway",
                        SecondaryButtonText = "Try Again",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Secondary,
                        XamlRoot = this.XamlRoot
                    };

                    var result = await livenessDialog.ShowAsync();
                    if (result == ContentDialogResult.Secondary)
                    {
                        // User wants to try again
                        await CleanupCameraAsync();
                        CameraPreviewBorder.Visibility = Visibility.Collapsed;
                        EnrollButton.IsEnabled = true;
                        _isEnrolling = false;
                        return;
                    }
                    else if (result == ContentDialogResult.None)
                    {
                        // User cancelled
                        await CleanupCameraAsync();
                        CameraPreviewBorder.Visibility = Visibility.Collapsed;
                        EnrollButton.IsEnabled = true;
                        _isEnrolling = false;
                        return;
                    }
                    // Otherwise continue anyway
                }
                else
                {
                    PreviewInstructionText.Text = $"✓ Liveness confirmed ({livenessResult.Confidence:P0})";
                    await System.Threading.Tasks.Task.Delay(800);
                }
            }

            PreviewInstructionText.Text = "Detecting face...";
            await System.Threading.Tasks.Task.Delay(500);

            // Detect face (use first frame)
            var detection = await _basicRgbService.DetectFacesAsync(frame1);
            if (!detection.Success || detection.FaceCount == 0)
            {
                await ShowErrorAsync("No face detected. Please ensure your face is visible and try again.");
                return;
            }

            if (detection.FaceCount > 1)
            {
                await ShowErrorAsync("Multiple faces detected. Please ensure only your face is in view.");
                return;
            }

            PreviewInstructionText.Text = "Generating face embedding...";
            await System.Threading.Tasks.Task.Delay(500);

            // Generate embedding
            var embeddingResult = await _basicRgbService.GenerateEmbeddingAsync(frame1);
            if (!embeddingResult.Success || embeddingResult.Embedding == null)
            {
                await ShowErrorAsync($"Failed to generate face embedding: {embeddingResult.ErrorMessage}");
                return;
            }

            // Save encrypted embedding
            PreviewInstructionText.Text = "Saving...";
            var saved = await SaveEncryptedEmbeddingAsync(embeddingResult.Embedding);
            if (!saved)
            {
                await ShowErrorAsync("Failed to save face data");
                return;
            }

            // Update settings
            ServiceContainer.Settings.FaceLock.Backend = FaceLockBackend.BasicRgb;
            ServiceContainer.Settings.FaceLock.SetupCompletedUtc = DateTimeOffset.UtcNow;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            PreviewInstructionText.Text = "✓ Enrollment complete!";
            await System.Threading.Tasks.Task.Delay(1500);

            BasicFaceStatusText.Text = $"Enrolled on {DateTime.Now:yyyy-MM-dd HH:mm}";
            BasicFaceStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green);
            DeleteFaceDataButton.Visibility = Visibility.Visible;
            TestBasicFaceButton.Visibility = Visibility.Visible;

            var successMessage = settings.LivenessRequired
                ? "Your face has been enrolled successfully with liveness detection. Remember: this is less secure than Windows Hello and should only be used for convenience."
                : "Your face has been enrolled successfully. Liveness detection is disabled - this provides minimal security. Enable liveness detection in settings for better (but still not secure) protection.";

            var dialog = new ContentDialog
            {
                Title = "Enrollment Complete",
                Content = successMessage,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Enrollment failed: {ex.Message}");
        }
        finally
        {
            await CleanupCameraAsync();
            CameraPreviewBorder.Visibility = Visibility.Collapsed;
            EnrollButton.IsEnabled = true;
            _isEnrolling = false;
        }
    }

    private async void DeleteFaceDataButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Delete Face Data",
            Content = "Are you sure you want to delete your enrolled face data? You'll need to re-enroll to use Basic Face Unlock.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        try
        {
            var settings = ServiceContainer.Settings.FaceLock;
            if (!string.IsNullOrEmpty(settings.EncryptedEmbeddingPath) && 
                File.Exists(settings.EncryptedEmbeddingPath))
            {
                File.Delete(settings.EncryptedEmbeddingPath);
            }

            settings.EncryptedEmbeddingPath = string.Empty;
            settings.Backend = FaceLockBackend.None;
            settings.SetupCompletedUtc = null;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

            BasicFaceStatusText.Text = "Not enrolled - click 'Enroll Face' to set up";
            BasicFaceStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
            DeleteFaceDataButton.Visibility = Visibility.Collapsed;
            TestBasicFaceButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Failed to delete face data: {ex.Message}");
        }
    }

    private async void TestBasicFaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_basicRgbService == null) return;

        TestBasicFaceButton.IsEnabled = false;
        CameraPreviewBorder.Visibility = Visibility.Visible;
        PreviewInstructionText.Text = "Look at the camera...";

        try
        {
            // Initialize camera
            _mediaCapture = new MediaCapture();
            await _mediaCapture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video
            });

            // Camera preview removed for simplicity
            await System.Threading.Tasks.Task.Delay(1500);

            // Capture and test
            var frame = await CaptureFrameAsync();
            if (frame == null)
            {
                await ShowErrorAsync("Failed to capture image");
                return;
            }

            PreviewInstructionText.Text = "Testing...";
            var detection = await _basicRgbService.DetectFacesAsync(frame);
            
            if (!detection.Success || detection.FaceCount == 0)
            {
                await ShowErrorAsync("No face detected");
                return;
            }

            if (detection.FaceCount > 1)
            {
                await ShowErrorAsync("Multiple faces detected");
                return;
            }

            var embeddingResult = await _basicRgbService.GenerateEmbeddingAsync(frame);
            if (!embeddingResult.Success || embeddingResult.Embedding == null)
            {
                await ShowErrorAsync($"Failed to generate embedding: {embeddingResult.ErrorMessage}");
                return;
            }

            // Load saved embedding and compare
            var savedEmbedding = await LoadEncryptedEmbeddingAsync();
            if (savedEmbedding == null)
            {
                await ShowErrorAsync("Failed to load enrolled face data");
                return;
            }

            var similarity = _basicRgbService.CompareFaces(savedEmbedding, embeddingResult.Embedding);
            var settings = ServiceContainer.Settings.FaceLock;
            var isMatch = _basicRgbService.IsMatch(similarity, settings.Sensitivity);

            PreviewInstructionText.Text = isMatch ? "✓ Match!" : "✗ No match";
            await System.Threading.Tasks.Task.Delay(1500);

            var resultDialog = new ContentDialog
            {
                Title = isMatch ? "Match" : "No Match",
                Content = $"Similarity: {similarity:P1}\nThreshold: {settings.Sensitivity}\nResult: {(isMatch ? "Recognized" : "Not recognized")}",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot
            };
            await resultDialog.ShowAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Test failed: {ex.Message}");
        }
        finally
        {
            await CleanupCameraAsync();
            CameraPreviewBorder.Visibility = Visibility.Collapsed;
            TestBasicFaceButton.IsEnabled = true;
        }
    }

    private void LivenessToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        ServiceContainer.Settings.FaceLock.LivenessRequired = LivenessToggle.IsOn;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    private void SensitivityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        ServiceContainer.Settings.FaceLock.Sensitivity = (FaceSensitivity)SensitivityComboBox.SelectedIndex;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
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

    // ── Helper Methods ─────────────────────────────────────────────────────────

    private async System.Threading.Tasks.Task<SoftwareBitmap?> CaptureFrameAsync()
    {
        if (_mediaCapture == null) return null;

        try
        {
            var lowLagCapture = await _mediaCapture.PrepareLowLagPhotoCaptureAsync(
                ImageEncodingProperties.CreateUncompressed(MediaPixelFormat.Bgra8));

            var capturedPhoto = await lowLagCapture.CaptureAsync();
            var softwareBitmap = capturedPhoto.Frame.SoftwareBitmap;

            await lowLagCapture.FinishAsync();

            return softwareBitmap;
        }
        catch
        {
            return null;
        }
    }

    private async System.Threading.Tasks.Task<bool> SaveEncryptedEmbeddingAsync(float[] embedding)
    {
        try
        {
            var embeddingData = new FaceEmbeddingData
            {
                Embedding = embedding,
                EnrolledUtc = DateTimeOffset.UtcNow,
                Version = 1
            };

            var json = JsonSerializer.Serialize(embeddingData);
            var jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);

            // Encrypt with DPAPI
            var encryptedBytes = ProtectedData.Protect(jsonBytes, null, DataProtectionScope.CurrentUser);

            // Save to protected location
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var faceLockDir = Path.Combine(appDataPath, "AppLock", "FaceLock");
            Directory.CreateDirectory(faceLockDir);

            var embeddingPath = Path.Combine(faceLockDir, "embedding.dat");
            await File.WriteAllBytesAsync(embeddingPath, encryptedBytes);

            ServiceContainer.Settings.FaceLock.EncryptedEmbeddingPath = embeddingPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async System.Threading.Tasks.Task<float[]?> LoadEncryptedEmbeddingAsync()
    {
        try
        {
            var settings = ServiceContainer.Settings.FaceLock;
            if (string.IsNullOrEmpty(settings.EncryptedEmbeddingPath) || 
                !File.Exists(settings.EncryptedEmbeddingPath))
            {
                return null;
            }

            var encryptedBytes = await File.ReadAllBytesAsync(settings.EncryptedEmbeddingPath);
            var jsonBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
            var json = System.Text.Encoding.UTF8.GetString(jsonBytes);

            var embeddingData = JsonSerializer.Deserialize<FaceEmbeddingData>(json);
            return embeddingData?.Embedding;
        }
        catch
        {
            return null;
        }
    }

    private System.Threading.Tasks.Task CleanupCameraAsync()
    {
        if (_frameReader != null)
        {
            try
            {
                _frameReader.FrameArrived -= FrameReader_FrameArrived;
                _frameReader.Dispose();
            }
            catch { }
            _frameReader = null;
        }

        if (_mediaCapture != null)
        {
            try
            {
                _mediaCapture.Dispose();
            }
            catch { }
            _mediaCapture = null;
        }

        _writeableBitmap = null;
        return System.Threading.Tasks.Task.CompletedTask;
    }

    private void FrameReader_FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var frame = sender.TryAcquireLatestFrame();
        if (frame?.VideoMediaFrame?.SoftwareBitmap == null) return;

        var bmp = frame.VideoMediaFrame.SoftwareBitmap;
        if (bmp.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || bmp.BitmapAlphaMode != BitmapAlphaMode.Premultiplied)
        {
            bmp = SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (_writeableBitmap == null || _writeableBitmap.PixelWidth != bmp.PixelWidth || _writeableBitmap.PixelHeight != bmp.PixelHeight)
                {
                    _writeableBitmap = new WriteableBitmap(bmp.PixelWidth, bmp.PixelHeight);
                    PreviewImage.Source = _writeableBitmap;
                }

                bmp.CopyToBuffer(_writeableBitmap.PixelBuffer);
                _writeableBitmap.Invalidate();
            }
            catch { }
        });
    }

    private async System.Threading.Tasks.Task ShowErrorAsync(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "Error",
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = this.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private void FaceLockPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _ = CleanupCameraAsync();
        _basicRgbService?.Dispose();
        _faceLockService?.Dispose();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _faceLockService?.Dispose();
    }
}

/// <summary>Encrypted face embedding storage format.</summary>
internal class FaceEmbeddingData
{
    public float[] Embedding { get; set; } = Array.Empty<float>();
    public DateTimeOffset EnrolledUtc { get; set; }
    public int Version { get; set; }
}

