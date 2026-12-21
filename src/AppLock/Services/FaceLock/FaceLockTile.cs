using System;
using System.IO;
using System.Threading.Tasks;
using AppLock.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppLock.Services.FaceLock;

/// <summary>Outcome of a tile change, so a page and a card can show the same words.</summary>
public sealed record FaceLockTileResult(bool Ok, bool IsOn, string Message);

/// <summary>
/// State and changes for the Face Lock tile at the Windows lock screen.
/// The Face Lock page and the Others card both use this class, so the two switches
/// always read and write the same installed tile.
/// </summary>
public static class FaceLockTile
{
    /// <summary>State files the face helper writes for the app to read (no admin needed).</summary>
    public static string PublicDir => Path.GetFullPath(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "..", "AppLock"));

    /// <summary>The face helper is installed for the lock screen, not next to the app.</summary>
    public static string HelperPath
    {
        get
        {
            string beside = Path.Combine(AppContext.BaseDirectory, "AppLock.FaceSpikeFaces.exe");
            if (File.Exists(beside)) return beside;
            string installed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppLock", "FaceLock", "AppLock.FaceSpikeFaces.exe");
            return File.Exists(installed) ? installed : beside;
        }
    }

    public static bool IsElevated => ServiceContainer.BitLockerSupportService.IsElevated;

    /// <summary>Follows the installed tile, not only the saved setting.</summary>
    public static bool IsTileOn()
    {
        try
        {
            string path = Path.Combine(PublicDir, "tile.state");
            return File.Exists(path) && File.ReadAllText(path).Trim().TrimStart('\uFEFF') == "on";
        }
        catch { return false; }
    }

    public static bool IsPasswordStored()
    {
        try
        {
            string path = Path.Combine(PublicDir, "password.state");
            return File.Exists(path) && File.ReadAllText(path).Trim().TrimStart('\uFEFF') == "stored";
        }
        catch { return false; }
    }

    /// <summary>Number of faces the helper listed for the lock screen.</summary>
    public static int FaceCount()
    {
        try
        {
            string path = Path.Combine(PublicDir, "faces.public");
            if (!File.Exists(path)) return 0;
            int count = 0;
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string[] parts = rawLine.TrimStart('\uFEFF').Split('\t');
                if (parts.Length >= 3) count++;
            }
            return count;
        }
        catch { return 0; }
    }

    public static string LimitText()
    {
        try
        {
            string path = Path.Combine(PublicDir, "policy.state");
            if (!File.Exists(path)) return string.Empty;
            string policy = File.ReadAllText(path).Trim().TrimStart('\uFEFF');
            if (policy.Contains("threshold=", StringComparison.Ordinal))
                return " Face limit: " + policy.Split("threshold=")[1].Split(' ')[0] + ".";
        }
        catch { }
        return string.Empty;
    }

    public static string StatusText(bool on) => on
        ? "On. The Face Unlock tile shows at the Windows lock screen." + LimitText() + " The password tile always works."
        : "Off. Turn this on to show the Face Unlock tile at the lock screen.";

    /// <summary>What the user must do first, or null when the tile can be turned on.</summary>
    public static string? MissingStepForOn()
    {
        if (!IsPasswordStored()) return "Save your Windows password in Face Unlock settings first.";
        if (FaceCount() == 0) return "Add a face in Face Unlock settings first.";
        return null;
    }

    private static double Threshold(FaceSensitivity sensitivity) => sensitivity switch
    {
        FaceSensitivity.Strict => 0.78,
        FaceSensitivity.Lenient => 0.65,
        _ => 0.72
    };

    // One path for both switches: check the steps, ask for the warning once, run the helper,
    // then record the saved settings.
    public static async Task<FaceLockTileResult> SetAsync(bool on, XamlRoot? xamlRoot)
    {
        if (!IsElevated)
            return new FaceLockTileResult(false, IsTileOn(), "Administrator rights are needed. Open Face Unlock settings and restart AppLock as administrator.");

        if (!File.Exists(HelperPath))
            return new FaceLockTileResult(false, IsTileOn(), "The face tool is not installed. Run the app installer again.");

        if (on && MissingStepForOn() is string missing)
            return new FaceLockTileResult(false, IsTileOn(), missing);

        var su = ServiceContainer.Settings.FaceLock.ScreenUnlock;

        if (on && !su.AcknowledgedPasswordReleaseWarning)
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
                XamlRoot = xamlRoot
            };

            var answer = await dialog.ShowAsync();
            if (answer != ContentDialogResult.Primary || accept.IsChecked != true)
                return new FaceLockTileResult(false, IsTileOn(), "Canceled. Face sign-in stays off.");

            su.AcknowledgedPasswordReleaseWarning = true;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        }

        try
        {
            var args = new System.Collections.Generic.List<string> { on ? "--on" : "--off" };

            if (on)
            {
                // The saved settings become the service policy in the same step.
                args.Add("--threshold");
                args.Add(Threshold(su.Sensitivity).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                args.Add("--tile-disable");
                args.Add(su.FailuresBeforeTileDisabled.ToString());
                args.Add("--cooldown");
                args.Add(su.CooldownSeconds.ToString());
                args.Add("--after");
                args.Add(su.FailuresBeforeCooldown.ToString());
            }

            var start = new System.Diagnostics.ProcessStartInfo(HelperPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);

            using var process = System.Diagnostics.Process.Start(start);
            if (process != null) await process.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            return new FaceLockTileResult(false, IsTileOn(), "The lock-screen tile was not changed: " + ex.Message);
        }

        bool nowOn = IsTileOn();
        su.Enabled = nowOn;

        // The settings model records what the service now uses.
        if (nowOn)
        {
            su.MachineScopedEmbeddingPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "AppLock", "FaceLock", "faces.json");
            su.ProvisionedUtc = DateTimeOffset.UtcNow;
        }
        else
        {
            su.MachineScopedEmbeddingPath = string.Empty;
            su.ProvisionedUtc = null;
        }
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

        return new FaceLockTileResult(true, nowOn, StatusText(nowOn));
    }
}
