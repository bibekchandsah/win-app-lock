using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using AppLock.Models;
using AppLock.Services;

namespace AppLock.Views;

/// <summary>
/// Settings page behind Others → Custom Notification. It owns the same options the quick-settings
/// card used to show inline, but as a full page like the Notifications card does. Every change is
/// saved immediately, so the next notification uses the new look.
/// </summary>
public sealed partial class CustomNotificationPage : Page
{
    // True while saved settings are being pushed into the controls; the XAML defaults would
    // otherwise be written back over the user's values as InitializeComponent runs.
    private bool _loading;

    public CustomNotificationPage()
    {
        _loading = true;
        this.InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        LoadSettings();
    }

    private static CustomNotificationSettings Settings => ServiceContainer.Settings.CustomNotification;

    private static void Persist() => ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

    private void LoadSettings()
    {
        var settings = Settings;

        _loading = true;
        try
        {
            EnableToggle.IsOn = settings.Enabled;
            SelectRadio(AnchorPanel, settings.Anchor, "BottomRight");
            SelectRadio(IconPanel, settings.IconKind, "Severity");
            SelectRadio(ThemePanel, settings.Theme, "FollowSystem");
            SelectRadio(LayoutPanel, settings.Layout, "Pile");
            UpdateIconPath();

            OpacitySlider.Value = Math.Clamp(settings.OpacityPercent, 40, 100);
            DurationSlider.Value = Math.Clamp(settings.DurationSeconds, 2, 20);
            OpacityValueText.Text = $"{settings.OpacityPercent}%";
            DurationValueText.Text = $"{settings.DurationSeconds} s";

            SoundCheckBox.IsChecked = settings.SoundEnabled;
            DndCheckBox.IsChecked = settings.RespectDoNotDisturb;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Checks the radio whose Tag matches, falling back so the group is never empty.</summary>
    private static void SelectRadio(Panel panel, string? tag, string fallbackTag)
    {
        if (string.IsNullOrWhiteSpace(tag)) tag = fallbackTag;

        foreach (var child in panel.Children)
        {
            if (child is RadioButton button &&
                string.Equals(button.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                if (button.IsChecked != true) button.IsChecked = true;
                return;
            }
        }

        if (!string.Equals(tag, fallbackTag, StringComparison.OrdinalIgnoreCase))
            SelectRadio(panel, fallbackTag, fallbackTag);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    private void EnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Enabled = EnableToggle.IsOn;
        Persist();
    }

    private void AnchorRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string tag } && !string.IsNullOrEmpty(tag))
        {
            Settings.Anchor = tag;
            Persist();
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string tag } && !string.IsNullOrEmpty(tag))
        {
            Settings.Theme = tag;
            Persist();
        }
    }

    private void IconRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string tag } && !string.IsNullOrEmpty(tag))
        {
            Settings.IconKind = tag;
            Persist();
        }
    }

    private void UpdateIconPath()
    {
        var path = Settings.CustomIconPath;
        IconPathText.Text = string.IsNullOrWhiteSpace(path)
            ? "No image chosen"
            : System.IO.Path.GetFileName(path);
    }

    /// <summary>Picks the image shown when the icon is set to Custom. Win32 dialog: the WinRT
    /// picker needs a packaged identity this app does not have.</summary>
    private void ChooseIcon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Choose notification icon",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            Settings.CustomIconPath = dialog.FileName;
            Settings.IconKind = "Custom";
            Persist();

            _loading = true;
            try
            {
                SelectRadio(IconPanel, Settings.IconKind, "Severity");
            }
            finally
            {
                _loading = false;
            }

            UpdateIconPath();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Icon pick failed: {ex.Message}");
        }
    }

    private void OpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        // Setting Minimum/Maximum in the markup coerces Value, so this runs while the page is still
        // being built and the label below the slider does not exist yet.
        if (OpacityValueText is not null)
            OpacityValueText.Text = $"{(int)e.NewValue}%";

        if (_loading) return;
        Settings.OpacityPercent = (int)e.NewValue;
        Persist();
    }

    private void DurationSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (DurationValueText is not null)
            DurationValueText.Text = $"{(int)e.NewValue} s";

        if (_loading) return;
        Settings.DurationSeconds = (int)e.NewValue;
        Persist();
    }

    private void SoundCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.SoundEnabled = SoundCheckBox.IsChecked == true;
        Persist();
    }

    private void DndCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.RespectDoNotDisturb = DndCheckBox.IsChecked == true;
        Persist();
    }

    private void LayoutRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string tag } && !string.IsNullOrWhiteSpace(tag))
        {
            Settings.Layout = tag;
            Persist();
            CustomNotificationService.Rearrange();
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        // Five samples (the maximum) so the pile is visible at once. An explicit preview is shown
        // even while the feature is off (or DND is on), so the look can be judged before committing
        // to it; the newest sample is shown last and takes the top spot.
        CustomNotificationService.Show(
            "Background scan finished",
            "AppLock checked your protected apps. Everything is up to date.",
            NotificationSeverity.Success,
            force: true,
            iconBadgeGlyph: "\uE73E",
            badges: new[] { new CustomNotificationBadge("Disk", "\uE7F4") });

        CustomNotificationService.Show(
            "New device on Wi-Fi",
            "A device joined your network. Review it if you do not recognise it.",
            NotificationSeverity.Warning,
            force: true,
            iconBadgeGlyph: "\uE7BA",
            badges: new[] { new CustomNotificationBadge("Wi-Fi", "\uE701") });

        CustomNotificationService.Show(
            "Clipboard cleared",
            "Clipboard history was cleared on the PC.",
            NotificationSeverity.Informational,
            force: true,
            badges: new[] { new CustomNotificationBadge("Clipboard", "\uE77F") });

        CustomNotificationService.Show(
            "Protected app blocked",
            "A protected app was stopped from opening.",
            NotificationSeverity.Warning,
            force: true,
            iconBadgeGlyph: "\uE72E",
            badges: new[] { new CustomNotificationBadge("App lock", "\uE72E") });

        CustomNotificationService.Show(
            "Sample Port Alert",
            "App · TCP Port 8080 (All interfaces)",
            NotificationSeverity.Warning,
            force: true,
            iconBadgeGlyph: "\uE7BA",
            badges: new[]
            {
                new CustomNotificationBadge("TCP 8080", "\uE968"),
                new CustomNotificationBadge("All interfaces", "\uE774")
            },
            actions: new[]
            {
                new CustomNotificationAction("Block", glyph: "\uE711"),
                new CustomNotificationAction("Allow", glyph: "\uE73E"),
                new CustomNotificationAction("Details", glyph: "\uE946")
            });
    }
}
