namespace AppLock.Models;

/// <summary>
/// Appearance and behaviour of AppLock's own desktop notification window (Others → Custom
/// Notification). It mirrors the Port Watch toast, but is user configurable and generic.
/// </summary>
public class CustomNotificationSettings
{
    public bool Enabled { get; set; }

    /// <summary>TopLeft|TopCenter|TopRight|MiddleLeft|Center|MiddleRight|BottomLeft|BottomCenter|BottomRight</summary>
    public string Anchor { get; set; } = "BottomRight";

    /// <summary>FollowSystem|Light|Dark</summary>
    public string Theme { get; set; } = "FollowSystem";

    /// <summary>
    /// AppLockToast|Windows — AppLock's own banner, or a native Windows toast. Windows draws the
    /// toast itself, so theme, opacity, position, animation and grouping do not apply to it.
    /// </summary>
    public string Style { get; set; } = "AppLockToast";

    /// <summary>
    /// How a new banner appears: Auto (slide in from the edge it is anchored to), SlideTop,
    /// SlideBottom, SlideLeft, SlideRight, Zoom, Fade or None.
    /// </summary>
    public string Animation { get; set; } = "SlideTop";

    /// <summary>Severity|App|Custom — the icon shown left of the title.</summary>
    public string IconKind { get; set; } = "Severity";

    /// <summary>Image file used when <see cref="IconKind"/> is Custom (png, jpg, bmp, gif or ico).</summary>
    public string CustomIconPath { get; set; } = "";

    public int OpacityPercent { get; set; } = 100;

    public int DurationSeconds { get; set; } = 6;

    /// <summary>
    /// Pile|Stack — how multiple banners are arranged. Pile keeps the newest banner fully visible and
    /// tucks the older ones behind it, each showing only a thin strip, the way Windows groups repeated
    /// notifications. Stack keeps every banner fully visible, newest on top and older ones below.
    /// Up to five are shown.
    /// </summary>
    public string Layout { get; set; } = "Pile";

    /// <summary>Space in pixels between the banner group and the edge of the work area.</summary>
    public int MarginPx { get; set; } = 16;

    public bool SoundEnabled { get; set; } = true;

    /// <summary>Skip notifications while Windows Do Not Disturb (quiet hours) or a fullscreen app is active.</summary>
    public bool RespectDoNotDisturb { get; set; } = true;

    /// <summary>
    /// A copy for one notification. A feature that has its own position or theme (Port Watch, for
    /// instance) hands in a copy with those fields replaced, so its alerts look the way that page
    /// says without changing the global settings.
    /// </summary>
    public CustomNotificationSettings Clone() => (CustomNotificationSettings)MemberwiseClone();
}
