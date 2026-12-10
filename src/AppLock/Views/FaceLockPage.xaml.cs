using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using AppLock.Services;
using AppLock.Services.FaceLock;
using System;
using System.Linq;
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
    }

    private async void FaceLockPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;

        // Load current settings
        var settings = ServiceContainer.Settings.FaceLock;
        EnabledToggle.IsOn = settings.Enabled;
        FailuresBeforeCooldownBox.Value = settings.FailuresBeforeCooldown;
        CooldownSecondsBox.Value = settings.CooldownSeconds;
        FailuresBeforeDisableBox.Value = settings.FailuresBeforeDisable;

        // Check Windows Hello status
        await RefreshWindowsHelloStatusAsync();

        // Load activity log
        RefreshActivityLog();

        _isLoading = false;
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

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _faceLockService?.Dispose();
    }
}
