namespace AppLock.Models;

/// <summary>
/// Preferences for the local activity log (log.md). Everything starts off, so nothing is
/// collected until the user turns it on. Logs and screenshots stay on this PC.
/// </summary>
public sealed class ActivityLogSettings
{
    public bool ActivityLoggingEnabled { get; set; }
    public bool ActiveWindowLoggingEnabled { get; set; }
    public bool SpecialKeyLoggingEnabled { get; set; }

    /// <summary>Opt-in typed-text logging: saves typed characters per app window, like a key log. Off by default.</summary>
    public bool TypedTextLoggingEnabled { get; set; }

    public bool AutomaticScreenshotsEnabled { get; set; }

    /// <summary>Start a logging session on its own each time AppLock starts, including tray starts.</summary>
    public bool AutoStartLoggingEnabled { get; set; }

    /// <summary>Seconds between automatic screenshots. Default 3 minutes (log.md section 12); clamped to 5..86400.</summary>
    public int ScreenshotIntervalSeconds { get; set; } = 180;

    /// <summary>Days to keep logs. 0 means never delete automatically.</summary>
    public int RetentionDays { get; set; } = 10;

    public bool AutomaticCleanupEnabled { get; set; } = true;

    /// <summary>Optional custom root folder for new logs and screenshots. Empty means the default folder.</summary>
    public string CustomStoragePath { get; set; } = string.Empty;

    public void Clamp()
    {
        if (ScreenshotIntervalSeconds < 5) ScreenshotIntervalSeconds = 5;
        if (ScreenshotIntervalSeconds > 86400) ScreenshotIntervalSeconds = 86400;
        if (RetentionDays < 0) RetentionDays = 0;
        if (RetentionDays > 3650) RetentionDays = 3650;
    }
}
