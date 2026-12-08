using System;
using System.Linq;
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

    // Picture chosen in the composer; it belongs to this page session, not the saved settings.
    private string _composeImagePath = string.Empty;

    public CustomNotificationPage()
    {
        _loading = true;
        this.InitializeComponent();

        AddComboItem(AnchorCombo, "TopLeft", "Top left");
        AddComboItem(AnchorCombo, "TopCenter", "Top center");
        AddComboItem(AnchorCombo, "TopRight", "Top right");
        AddComboItem(AnchorCombo, "MiddleLeft", "Middle left");
        AddComboItem(AnchorCombo, "Center", "Middle center");
        AddComboItem(AnchorCombo, "MiddleRight", "Middle right");
        AddComboItem(AnchorCombo, "BottomLeft", "Bottom left");
        AddComboItem(AnchorCombo, "BottomCenter", "Bottom center");
        AddComboItem(AnchorCombo, "BottomRight", "Bottom right");

        AddComboItem(StyleCombo, "AppLockToast", "AppLock toast");
        AddComboItem(StyleCombo, "Windows", "Windows notification");

        AddComboItem(ThemeCombo, "FollowSystem", "Follow system");
        AddComboItem(ThemeCombo, "Light", "Light");
        AddComboItem(ThemeCombo, "Dark", "Dark");

        AddComboItem(AnimationCombo, "Auto", "Auto (nearest edge)");
        AddComboItem(AnimationCombo, "SlideTop", "Slide from top");
        AddComboItem(AnimationCombo, "SlideBottom", "Slide from bottom");
        AddComboItem(AnimationCombo, "SlideLeft", "Slide from left");
        AddComboItem(AnimationCombo, "SlideRight", "Slide from right");
        AddComboItem(AnimationCombo, "Zoom", "Zoom and fade");
        AddComboItem(AnimationCombo, "Fade", "Fade");
        AddComboItem(AnimationCombo, "None", "None");

        AddComboItem(ComposeSeverityCombo, "Informational", "Info");
        AddComboItem(ComposeSeverityCombo, "Success", "Success");
        AddComboItem(ComposeSeverityCombo, "Warning", "Warning");
        AddComboItem(ComposeSeverityCombo, "Error", "Error");
        ComposeSeverityCombo.SelectedIndex = 0;

        MarginBox.Minimum = 0;
        MarginBox.Maximum = 200;
        MarginBox.SmallChange = 2;
        MarginBox.LargeChange = 8;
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
            SelectComboByTag(AnchorCombo, settings.Anchor, "BottomRight");
            SelectRadio(IconPanel, settings.IconKind, "Severity");
            SelectComboByTag(ThemeCombo, settings.Theme, "FollowSystem");
            SelectRadio(LayoutPanel, settings.Layout, "Pile");
            SelectComboByTag(StyleCombo, settings.Style, "AppLockToast");
            SelectComboByTag(AnimationCombo, settings.Animation, "SlideTop");
            UpdateIconPath();
            UpdateStyleAvailability();

            OpacitySlider.Value = Math.Clamp(settings.OpacityPercent, 40, 100);
            DurationSlider.Value = Math.Clamp(settings.DurationSeconds, 2, 20);
            MarginBox.Value = Math.Clamp(settings.MarginPx, 0, 200);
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

    private static void AddComboItem(ComboBox combo, string tag, string label)
        => combo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });

    /// <summary>Selects the item whose Tag matches, falling back so the box is never empty.</summary>
    private static void SelectComboByTag(ComboBox combo, string? tag, string fallbackTag)
    {
        if (string.IsNullOrWhiteSpace(tag)) tag = fallbackTag;

        var items = combo.Items.OfType<ComboBoxItem>().ToList();
        var match = items.FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                    ?? items.FirstOrDefault(i => string.Equals(i.Tag as string, fallbackTag, StringComparison.OrdinalIgnoreCase));

        if (match is not null) combo.SelectedItem = match;
        else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string? GetComboTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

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

    private void AnchorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GetComboTag(AnchorCombo) is { Length: > 0 } anchor)
        {
            Settings.Anchor = anchor;
            Persist();
            CustomNotificationService.Rearrange();   // banners already on screen move with it
        }
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GetComboTag(ThemeCombo) is { Length: > 0 } theme)
        {
            Settings.Theme = theme;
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

    private void StyleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GetComboTag(StyleCombo) is { Length: > 0 } style)
        {
            Settings.Style = style;
            Persist();
            UpdateStyleAvailability();
        }
    }

    private void AnimationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GetComboTag(AnimationCombo) is { Length: > 0 } animation)
        {
            Settings.Animation = animation;
            Persist();
        }
    }

    private void MarginBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        // Clearing the box hands over NaN; keep the saved value in that case.
        if (double.IsNaN(args.NewValue)) return;

        Settings.MarginPx = (int)Math.Round(args.NewValue);
        if (_loading) return;

        Persist();
        CustomNotificationService.Rearrange();   // banners already on screen move with it
    }

    /// <summary>
    /// Windows draws its own toast, so while that style is selected the banner-only options are
    /// switched off instead of silently doing nothing, and the note explaining why appears.
    /// </summary>
    private void UpdateStyleAvailability()
    {
        bool windowsStyle = string.Equals(Settings.Style, "Windows", StringComparison.OrdinalIgnoreCase);
        bool bannerOptions = !windowsStyle;

        AnchorCombo.IsEnabled = bannerOptions;      // position
        ThemeCombo.IsEnabled = bannerOptions;
        AnimationCombo.IsEnabled = bannerOptions;
        MarginBox.IsEnabled = bannerOptions;
        OpacitySlider.IsEnabled = bannerOptions;

        SetGroupEnabled(LayoutPanel, bannerOptions);

        // WinUI controls grey their own text, but these captions sit outside them.
        double captionOpacity = bannerOptions ? 1.0 : 0.4;
        OpacityLabel.Opacity = captionOpacity;
        LayoutLabel.Opacity = captionOpacity;
        OpacityValueText.Opacity = captionOpacity;

        if (StyleHint is not null)
            StyleHint.Visibility = windowsStyle ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A Panel has no IsEnabled of its own, so each control inside it is switched.</summary>
    private static void SetGroupEnabled(Panel panel, bool enabled)
    {
        foreach (var child in panel.Children)
        {
            if (child is Control control) control.IsEnabled = enabled;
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

    /// <summary>Picks the picture the composer's rich preview shows across the top.</summary>
    private void ComposeChooseImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Choose notification image",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            _composeImagePath = dialog.FileName;
            ComposeImagePathText.Text = System.IO.Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomNotification] Compose image pick failed: {ex.Message}");
        }
    }

    private void ComposeClearImage_Click(object sender, RoutedEventArgs e)
    {
        _composeImagePath = string.Empty;
        ComposeImagePathText.Text = "No image chosen";
    }

    /// <summary>
    /// Previews exactly what was typed: title, description, chips, one button per comma separated
    /// label, the chosen icon and, when a picture was picked, the rich layout with the app name.
    /// </summary>
    private void ComposePreview_Click(object sender, RoutedEventArgs e)
    {
        var title = ComposeTitleBox.Text.Trim();
        if (title.Length == 0) title = "Screenshot copied to clipboard";

        var message = ComposeMessageBox.Text.Trim();
        if (message.Length == 0) message = "Automatically saved to screenshots folder.";

        var appName = ComposeAppNameBox.Text.Trim();

        var chips = SplitList(ComposeBadgesBox.Text, max: 4)
            .Select(text => new CustomNotificationBadge(text))
            .ToList();

        var buttons = SplitList(ComposeButtonsBox.Text, max: 3)
            .Select(text => new CustomNotificationAction(text))
            .ToList();

        CustomNotificationService.Show(
            title,
            message,
            SeverityFromTag(GetComboTag(ComposeSeverityCombo)),
            force: true,
            imagePath: _composeImagePath.Length == 0 ? null : _composeImagePath,
            appName: appName.Length == 0 ? null : appName,
            badges: chips.Count == 0 ? null : chips,
            actions: buttons.Count == 0 ? null : buttons);
    }

    private static List<string> SplitList(string? text, int max)
        => (text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 0)
            .Take(max)
            .ToList();

    private static NotificationSeverity SeverityFromTag(string? tag) => tag switch
    {
        "Success" => NotificationSeverity.Success,
        "Warning" => NotificationSeverity.Warning,
        "Error" => NotificationSeverity.Error,
        _ => NotificationSeverity.Informational
    };

    /// <summary>
    /// The rich layout: a picture across the top, the app's name in the header, a headline, a
    /// description and one full-width button — the shape an event or sale announcement takes.
    /// </summary>
    private void PreviewRich_Click(object sender, RoutedEventArgs e)
    {
        CustomNotificationService.Show(
            "Weekend sale: 40% off AppLock Pro",
            "Upgrade this weekend and every protection stays yours for good — one payment, no subscription.",
            NotificationSeverity.Informational,
            force: true,
            imagePath: PromoBannerPath(),
            appName: "AppLock",
            actions: new[] { new CustomNotificationAction("See the offer") });
    }

    /// <summary>The sample picture shipped for the rich preview; null when it is missing.</summary>
    private static string? PromoBannerPath()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "notifications", "hero-banner.jpg");
        return System.IO.File.Exists(path) ? path : null;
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
