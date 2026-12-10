namespace AppLock.Models;

/// <summary>
/// Defines the authentication context - what is being unlocked.
/// Used to determine which authentication methods are allowed.
/// </summary>
public enum AuthContext
{
    /// <summary>General authentication (default)</summary>
    General,

    /// <summary>Unlocking AppLock's own lock screen</summary>
    AppLockScreen,

    /// <summary>Unlocking a blocked application</summary>
    AppBlock,

    /// <summary>Unlocking the Vault - Face Lock NOT allowed</summary>
    Vault,

    /// <summary>BitLocker operations - Face Lock NOT allowed</summary>
    BitLocker,

    /// <summary>Disabling or weakening protection - Face Lock NOT allowed</summary>
    ProtectionChange,

    /// <summary>Scheduled auto-unlock - Face Lock NOT allowed</summary>
    ScheduledUnlock,

    /// <summary>Sync remote actions - Face Lock NOT allowed</summary>
    SyncRemote
}

public static class AuthContextExtensions
{
    /// <summary>
    /// Determines if Face Lock is allowed for this authentication context.
    /// </summary>
    public static bool AllowsFaceLock(this AuthContext context)
    {
        return context switch
        {
            AuthContext.AppLockScreen => true,
            AuthContext.AppBlock => true,
            _ => false
        };
    }

    /// <summary>
    /// Gets a user-friendly description of the authentication context.
    /// </summary>
    public static string GetDescription(this AuthContext context)
    {
        return context switch
        {
            AuthContext.General => "verify your identity",
            AuthContext.AppLockScreen => "unlock AppLock",
            AuthContext.AppBlock => "unlock this app",
            AuthContext.Vault => "access the Vault",
            AuthContext.BitLocker => "manage BitLocker",
            AuthContext.ProtectionChange => "change protection settings",
            AuthContext.ScheduledUnlock => "configure scheduled unlock",
            AuthContext.SyncRemote => "perform remote sync action",
            _ => "continue"
        };
    }
}
