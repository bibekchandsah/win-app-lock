using System;
using System.Threading.Tasks;
using AppLock.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace AppLock.Views;

public sealed partial class VerifyAdminPasswordDialog : ContentDialog
{
    private readonly AuthService _authService;
    public bool IsVerified { get; private set; }

    public VerifyAdminPasswordDialog(AuthService authService)
    {
        _authService = authService;
        InitializeComponent();

        ApplyTheme();
        Loaded += async (s, e) =>
        {
            ApplyTheme();
            PasswordBox.Focus(FocusState.Programmatic);
            await ShowHelloIfAvailableAsync();
        };
    }

    private void ApplyTheme()
    {
        if (this.XamlRoot?.Content is FrameworkElement rootFe && rootFe.ActualTheme != ElementTheme.Default)
        {
            this.RequestedTheme = rootFe.ActualTheme;
        }
        else
        {
            this.RequestedTheme = ServiceContainer.CurrentTheme;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        ValidateAndVerify();
    }

    /// <summary>Shows the Windows Hello button only when the setting is on and Hello is ready.</summary>
    private async Task ShowHelloIfAvailableAsync()
    {
        if (!ServiceContainer.Settings.WindowsHelloEnabled) return;

        try
        {
            if (await ServiceContainer.HelloService.IsAvailableAsync())
                HelloButton.Visibility = Visibility.Visible;
        }
        catch
        {
            // No Hello on this PC: the password still works.
        }
    }

    private async void HelloButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        HelloButton.IsEnabled = false;

        try
        {
            if (await ServiceContainer.HelloService.RequestVerificationAsync("Verify your identity"))
            {
                IsVerified = true;
                Hide();
            }
            else
            {
                ErrorText.Text = "Windows Hello verification was cancelled or failed.";
                ErrorText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = "Windows Hello is unavailable. Please use your password. " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            HelloButton.IsEnabled = true;
        }
    }

    private void PasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ValidateAndVerify();
        }
    }

    private void ValidateAndVerify()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string password = PasswordBox.Password;

        if (string.IsNullOrWhiteSpace(password))
        {
            ErrorText.Text = "Please enter your admin password.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            if (_authService.VerifyPassword(password))
            {
                IsVerified = true;
                Hide();
            }
            else
            {
                ErrorText.Text = "Incorrect password. Please try again.";
                ErrorText.Visibility = Visibility.Visible;
                PasswordBox.SelectAll();
                PasswordBox.Focus(FocusState.Programmatic);
                ServiceContainer.NotificationService.ShowError("Verification Failed", "Incorrect admin password.");
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            ServiceContainer.NotificationService.ShowError("Verification Error", ex.Message);
        }
    }
}
