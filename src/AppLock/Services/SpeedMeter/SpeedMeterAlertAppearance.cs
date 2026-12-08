using System;
using AppLock.Models;

namespace AppLock.Services.SpeedMeter;

/// <summary>
/// The speed meter's alert appearance: position, theme, animation, duration and margin. "Custom"
/// means "keep whatever Others → Custom Notification has set", the same idea as Port Watch's
/// follow-custom choice. While AppLock's own banner draws the alerts, the speed meter page's values
/// win unless it says to follow the custom notification; the speed meter's own toast windows resolve
/// position and animation the same way, so both paths agree.
/// </summary>
internal static class SpeedMeterAlertAppearance
{
    /// <summary>Choice meaning "follow Others → Custom Notification".</summary>
    public const string FollowCustom = "Custom";

    private static bool FollowsCustom(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value, FollowCustom, StringComparison.OrdinalIgnoreCase);

    /// <summary>Position for the toast; the speed meter's "MiddleCenter" is the banner's "Center".</summary>
    public static string Anchor(ConnectionAlertSettings? alerts) =>
        alerts is null || FollowsCustom(alerts.Anchor)
            ? CustomNotificationService.Settings.Anchor
            : ToBannerAnchor(alerts.Anchor);

    public static string Animation(ConnectionAlertSettings? alerts) =>
        alerts is null || FollowsCustom(alerts.Animation)
            ? CustomNotificationService.Settings.Animation
            : alerts.Animation;

    /// <summary>
    /// A copy of the global banner settings with the speed meter's own position, theme, animation,
    /// duration and margin applied, so its alerts look the way its page says without changing what
    /// every other notification uses. Position, theme and animation read "Custom" as "keep the
    /// value from Others → Custom Notification".
    /// </summary>
    public static CustomNotificationSettings ForCustomBanner(ConnectionAlertSettings alerts)
    {
        var appearance = CustomNotificationService.Settings.Clone();

        if (!FollowsCustom(alerts.Anchor)) appearance.Anchor = ToBannerAnchor(alerts.Anchor);
        if (!FollowsCustom(alerts.ToastTheme)) appearance.Theme = alerts.ToastTheme;
        if (!FollowsCustom(alerts.Animation)) appearance.Animation = alerts.Animation;

        appearance.DurationSeconds = Math.Clamp(alerts.DurationSeconds, 1, 30);
        appearance.MarginPx = Math.Clamp(alerts.MarginPx, 0, 200);

        return appearance;
    }

    private static string ToBannerAnchor(string anchor) =>
        string.Equals(anchor, "MiddleCenter", StringComparison.OrdinalIgnoreCase) ? "Center" : anchor;
}
