using System;
using System.Collections.Generic;
using AppLock.Models;
using AppLock.Views;

namespace AppLock.Services.Firewall;

/// <summary>
/// Shows Port Watch alerts. While AppLock's custom notification (Others → Custom Notification) is
/// on, every alert goes through it, so the banner's position, theme, opacity, margin, animation,
/// layout and sound apply here too; otherwise the feature's own toast window is used, so alerts
/// keep working while the custom banner is switched off.
/// </summary>
public static class PortAlertToast
{
    private const string SeverityBadgeGlyph = "\uE7BA";
    private const string BlockGlyph = "\uE711";
    private const string AllowGlyph = "\uE73E";
    private const string DetailsGlyph = "\uE946";

    /// <summary>Anchor tag meaning "keep whatever position the custom notification page has set".</summary>
    public const string FollowCustomAnchor = "Custom";

    /// <summary>True when alerts are drawn by the custom notification rather than Port Watch's own toast.</summary>
    public static bool UsesCustomNotification => CustomNotificationService.Settings.Enabled;

    public static void Show(
        string title,
        string subtitle,
        Action? onBlock = null,
        Action? onAllow = null,
        Action? onDetails = null,
        bool isSummary = false)
    {
        if (!UsesCustomNotification)
        {
            try
            {
                new PortWatchToastWindow(title, subtitle, onBlock, onAllow, onDetails, isSummary)
                    .ShowWithoutActivating();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PortWatch] Toast error: {ex.Message}");
            }

            return;
        }

        var actions = new List<CustomNotificationAction>();
        if (onBlock is not null)
            actions.Add(new CustomNotificationAction("Block", onBlock, BlockGlyph));
        if (onAllow is not null)
            actions.Add(new CustomNotificationAction(isSummary ? "Allow all" : "Allow", onAllow, AllowGlyph));
        if (onDetails is not null)
            actions.Add(new CustomNotificationAction(isSummary ? "Review" : "Details", onDetails, DetailsGlyph));

        // The port flyout's own position, theme and sound win for port alerts; the rest of the look
        // (opacity, margin, animation, layout, icon, duration, Do Not Disturb) stays global.
        // "Custom" means "use the position set in Others → Custom Notification".
        var appearance = CustomNotificationService.Settings.Clone();
        var ports = ServiceContainer.Settings.ListeningPorts;

        if (!string.IsNullOrWhiteSpace(ports.ToastAnchor) &&
            !string.Equals(ports.ToastAnchor, FollowCustomAnchor, StringComparison.OrdinalIgnoreCase))
        {
            appearance.Anchor = ports.ToastAnchor;
        }
        if (!string.IsNullOrWhiteSpace(ports.ToastTheme)) appearance.Theme = ports.ToastTheme;
        appearance.SoundEnabled = ports.ToastSound;

        CustomNotificationService.Show(
            title,
            subtitle,
            NotificationSeverity.Warning,
            iconBadgeGlyph: SeverityBadgeGlyph,
            actions: actions.Count > 0 ? actions : null,
            appearance: appearance,
            onClick: onDetails);
    }
}
