namespace AppLock.Models;

/// <summary>
/// Face Lock settings. The only face feature is face sign-in at the Windows lock
/// screen, which keeps its own settings in <see cref="ScreenUnlock"/>.
/// The old in-app face check (AppLock screens and app-block prompts) was removed.
/// The new version of that feature gets built again later.
/// </summary>
public class FaceLockSettings
{
    /// <summary>
    /// Face sign-in at the Windows lock screen. Off by default, needs the warning
    /// acknowledgment, and is never the only way to sign in.
    /// </summary>
    public FaceLockScreenUnlockSettings ScreenUnlock { get; set; } = new();
}

/// <summary>
/// Face matching sensitivity for the lock-screen tile.
/// </summary>
public enum FaceSensitivity
{
    /// <summary>High threshold - more secure, more false rejections.</summary>
    Strict,

    /// <summary>Medium threshold - balanced security and usability.</summary>
    Balanced,

    /// <summary>Low threshold - more convenient, less secure.</summary>
    Lenient
}
