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

    public int OpacityPercent { get; set; } = 100;

    public int DurationSeconds { get; set; } = 6;

    public int MarginPx { get; set; } = 16;

    public bool SoundEnabled { get; set; } = true;

    /// <summary>Skip notifications while Windows Do Not Disturb (quiet hours) or a fullscreen app is active.</summary>
    public bool RespectDoNotDisturb { get; set; } = true;
}
