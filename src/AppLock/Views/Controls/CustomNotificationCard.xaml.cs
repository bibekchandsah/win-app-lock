using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AppLock.Models;
using AppLock.Services;

namespace AppLock.Views.Controls;

/// <summary>
/// Quick-settings card for AppLock's custom notification window. Everything it changes is saved
/// immediately, so the next notification uses the new look.
/// </summary>
public sealed partial class CustomNotificationCard : UserControl
{
    private bool _loading;

    public CustomNotificationCard()
    {
        this.InitializeComponent();
        this.Loaded += (_, _) => RefreshUI();
    }

    private static CustomNotificationSettings Settings => ServiceContainer.Settings.CustomNotification;

    private static void Persist() => ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

    private void RefreshUI()
    {
        var settings = Settings;

        _loading = true;
        try
        {
            EnableToggle.IsOn = settings.Enabled;
            SelectRadio(AnchorPanel, settings.Anchor, "BottomRight");
            SelectRadio(ThemePanel, settings.Theme, "FollowSystem");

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

        foreach (var radio in panel.Children)
        {
            if (radio is RadioButton button &&
                string.Equals(button.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                if (button.IsChecked != true) button.IsChecked = true;
                return;
            }
        }

        if (!string.Equals(tag, fallbackTag, StringComparison.OrdinalIgnoreCase))
            SelectRadio(panel, fallbackTag, fallbackTag);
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

    private void OpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        OpacityValueText.Text = $"{(int)OpacitySlider.Value}%";
        if (_loading) return;
        Settings.OpacityPercent = (int)OpacitySlider.Value;
        Persist();
    }

    private void DurationSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        DurationValueText.Text = $"{(int)DurationSlider.Value} s";
        if (_loading) return;
        Settings.DurationSeconds = (int)DurationSlider.Value;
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

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        // An explicit preview is shown even while the feature is off, so the look can be judged.
        CustomNotificationService.Show(
            "AppLock",
            "This is how your custom notification will look.",
            NotificationSeverity.Informational,
            force: true);
    }
}
