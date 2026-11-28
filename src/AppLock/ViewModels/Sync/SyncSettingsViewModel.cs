using System;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Auth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppLock.ViewModels.Sync;

/// <summary>
/// State and commands for the Sync settings page's Account section. It owns no window, so the page
/// decides how to ask for confirmation (delete account) and shows the messages this VM collects.
/// </summary>
public partial class SyncSettingsViewModel : ObservableObject
{
    private readonly SyncAuthService _auth;

    public SyncSettingsViewModel(SyncAuthService auth)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        RefreshState();
    }

    public SyncConfig Config => _auth.Config;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedIn))]
    [NotifyPropertyChangedFor(nameof(NeedsVerification))]
    [NotifyPropertyChangedFor(nameof(VerificationBadge))]
    [NotifyPropertyChangedFor(nameof(AccountInitial))]
    [NotifyPropertyChangedFor(nameof(SignedInVisibility))]
    [NotifyPropertyChangedFor(nameof(SignedOutVisibility))]
    [NotifyPropertyChangedFor(nameof(UnverifiedVisibility))]
    private SyncAccountInfo? _account;

    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private bool _showPassword;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private string _error = string.Empty;
    [ObservableProperty] private int _passwordStrength;
    [ObservableProperty] private string _passwordHint = string.Empty;

    public bool IsSignedIn => Account is not null;
    public bool NeedsVerification => Account is { EmailVerified: false };
    public bool IsConfigured => Config.IsConfigured;
    public bool GoogleAvailable => Config.GoogleSignInAvailable;

    public string VerificationBadge => NeedsVerification ? "Email not verified" : "Email verified";

    /// <summary>The avatar is just the first character of the email, never a remote image.</summary>
    public string AccountInitial => Account is { Email.Length: > 0 } account
        ? account.Email[..1].ToUpperInvariant()
        : "?";

    public string ProjectLabel => Config.UseEmulator
        ? $"Emulator · {Config.EmulatorHost}:{Config.AuthEmulatorPort}"
        : string.IsNullOrWhiteSpace(Config.ProjectId) ? "Not configured" : Config.ProjectId;

    public string PasswordRevealText => ShowPassword ? "Hide" : "Show";

    public PasswordRevealMode PasswordRevealMode =>
        ShowPassword ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;

    public Visibility SignedInVisibility => IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SignedOutVisibility => IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
    public Visibility UnverifiedVisibility => NeedsVerification ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GoogleVisibility => GoogleAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GoogleMissingVisibility => GoogleAvailable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PasswordVisibility => string.IsNullOrEmpty(Password) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConfigMissingVisibility => IsConfigured ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConfigPresentVisibility => IsConfigured ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ErrorVisibility => string.IsNullOrEmpty(Error) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility MessageVisibility => string.IsNullOrEmpty(Message) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IdleVisibility => IsBusy ? Visibility.Collapsed : Visibility.Visible;

    partial void OnShowPasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordRevealMode));
        OnPropertyChanged(nameof(PasswordRevealText));
    }

    partial void OnPasswordChanged(string value)
    {
        // Strength is advice, not a gate: only the 10-character/common-password rule blocks.
        PasswordStrength = SyncPasswordPolicy.Strength(value);
        PasswordHint = string.IsNullOrEmpty(value)
            ? string.Empty
            : SyncPasswordPolicy.Check(value).Message;
        OnPropertyChanged(nameof(PasswordVisibility));
    }

    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(ErrorVisibility));

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(MessageVisibility));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(BusyVisibility));
        OnPropertyChanged(nameof(IdleVisibility));
    }

    /// <summary>Re-reads the session; the page calls this on StateChanged so the UI matches the service.</summary>
    public void RefreshState()
    {
        Account = _auth.Account;
        if (Account is not null)
        {
            Email = Account.Email;
            Password = string.Empty;
        }

        if (!string.IsNullOrEmpty(_auth.LastError) && string.IsNullOrEmpty(Error))
        {
            Error = _auth.LastError;
        }
    }

    [RelayCommand]
    private Task SignInAsync() => RunAsync(
        () => _auth.SignInAsync(Email, Password),
        "Signed in.");

    [RelayCommand]
    private Task CreateAccountAsync() => RunAsync(
        () => _auth.CreateAccountAsync(Email, Password),
        "Account created. Check your inbox for the verification email.");

    [RelayCommand]
    private Task GoogleSignInAsync() => RunAsync(
        () => _auth.SignInWithGoogleAsync(),
        "Signed in with Google.");

    [RelayCommand]
    private Task ForgotPasswordAsync() => RunAsync(
        () => _auth.SendPasswordResetAsync(Email),
        "Password reset email sent.");

    [RelayCommand]
    private Task ResendVerificationAsync() => RunAsync(
        () => _auth.ResendVerificationEmailAsync(),
        "Verification email sent. Open it, then press Check again.");

    [RelayCommand]
    private Task CheckVerificationAsync() => RunAsync(async () =>
    {
        var account = await _auth.RefreshAccountAsync();
        if (account is { EmailVerified: true })
        {
            Message = "Email verified. Sync can now be turned on.";
        }
        else
        {
            Error = "Still not verified. Open the link in the email, then press Check again.";
        }
    });

    [RelayCommand]
    private Task SignOutAsync() => RunAsync(
        () => _auth.SignOutAsync(),
        "Signed out on this PC.");

    /// <summary>Called by the page after its confirmation dialog.</summary>
    public async Task<bool> DeleteAccountAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        Error = string.Empty;
        Message = string.Empty;

        try
        {
            await _auth.DeleteAccountAsync();
            Message = "Account deleted.";
            return true;
        }
        catch (SyncAuthException ex)
        {
            Error = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Error = "Could not reach Firebase. Nothing was deleted.";
            return false;
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    private async Task RunAsync(Func<Task> action, string successMessage = "")
    {
        if (IsBusy) return;

        IsBusy = true;
        Error = string.Empty;
        Message = string.Empty;

        try
        {
            await action();
            if (!string.IsNullOrEmpty(successMessage)) Message = successMessage;
        }
        catch (SyncAuthException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Error = "Could not reach Firebase. Check your internet connection and try again.";
        }
        catch (Exception ex)
        {
            Error = $"Something went wrong: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }
}
