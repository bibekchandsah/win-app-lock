using System;

namespace AppLock.Models;

/// <summary>
/// Windows sign-in (credential provider) settings. Off by default. Nothing here can be
/// changed from the lock screen or from Sync. Enabling needs the warning acknowledgment.
/// </summary>
public class FaceLockScreenUnlockSettings
{
    /// <summary>Off until the user acknowledges the password-release warning.</summary>
    public bool Enabled { get; set; }

    /// <summary>Must be true before Enabled can be set. Shown as a blocking warning.</summary>
    public bool AcknowledgedPasswordReleaseWarning { get; set; }

    /// <summary>Machine-scope, SYSTEM-readable copy of the embedding. Empty = not provisioned.</summary>
    public string MachineScopedEmbeddingPath { get; set; } = string.Empty;

    /// <summary>Balanced: real tries measured 0.70 to 0.94, so Strict refused good tries.</summary>
    public FaceSensitivity Sensitivity { get; set; } = FaceSensitivity.Balanced;

    /// <summary>Face attempts before the tile is disabled for that lock. Password always stays.</summary>
    public int FailuresBeforeTileDisabled { get; set; } = 10;

    /// <summary>Failed faces before the 15 second wait starts.</summary>
    public int FailuresBeforeCooldown { get; set; } = 5;

    /// <summary>Seconds to wait after that many failures.</summary>
    public int CooldownSeconds { get; set; } = 15;

    /// <summary>When the machine-scoped copy was created.</summary>
    public DateTimeOffset? ProvisionedUtc { get; set; }

    public bool IsProvisioned =>
        !string.IsNullOrEmpty(MachineScopedEmbeddingPath) && System.IO.File.Exists(MachineScopedEmbeddingPath);
}
