namespace AppLock.Models;

/// <summary>
/// Defines the authentication context - what is being unlocked.
/// </summary>
public enum AuthContext
{
    /// <summary>General authentication (default)</summary>
    General,

    /// <summary>Unlocking AppLock's own lock screen</summary>
    AppLockScreen,

    /// <summary>Unlocking a blocked application</summary>
    AppBlock,

    /// <summary>Unlocking the Vault</summary>
    Vault,

    /// <summary>BitLocker operations</summary>
    BitLocker,

    /// <summary>Disabling or weakening protection</summary>
    ProtectionChange,

    /// <summary>Scheduled auto-unlock</summary>
    ScheduledUnlock,

    /// <summary>Sync remote actions</summary>
    SyncRemote
}
