using System;
using System.Collections.Generic;

namespace AppLock.Models;

/// <summary>
/// Face Lock settings for Windows Hello-based authentication.
/// Note: Basic Face Unlock (RGB webcam path) is NOT implemented due to 
/// licensing restrictions on face embedding models. Windows Hello only.
/// </summary>
public class FaceLockSettings
{
    /// <summary>Master enable/disable for Face Lock feature.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Backend in use. For now, only None or WindowsHello.
    /// BasicRgb is not implemented (license blocker on embedding models).
    /// </summary>
    public FaceLockBackend Backend { get; set; } = FaceLockBackend.None;

    /// <summary>Use Face Lock to unlock AppLock's own lock screen.</summary>
    public bool UnlockAppLockScreen { get; set; } = true;

    /// <summary>
    /// App IDs (executable names) that may accept Face Lock for their app-block prompts.
    /// User opts in per app.
    /// </summary>
    public List<string> OptedInAppIds { get; set; } = new();

    /// <summary>
    /// Number of consecutive Face Lock failures before entering cooldown.
    /// Default: 3 failures → 30 second cooldown (password required).
    /// </summary>
    public int FailuresBeforeCooldown { get; set; } = 3;

    /// <summary>Cooldown duration in seconds after FailuresBeforeCooldown reached.</summary>
    public int CooldownSeconds { get; set; } = 30;

    /// <summary>
    /// Number of failures within DisableWindow before Face Lock is disabled entirely
    /// (requires admin password to re-enable).
    /// </summary>
    public int FailuresBeforeDisable { get; set; } = 5;

    /// <summary>Time window for counting failures toward disable threshold.</summary>
    public TimeSpan DisableWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// When Face Lock was first set up (Windows Hello configured).
    /// Null = not set up.
    /// </summary>
    public DateTimeOffset? SetupCompletedUtc { get; set; }

    /// <summary>Maximum number of log entries to retain.</summary>
    public int MaxLogEntries { get; set; } = 100;

    /// <summary>
    /// Face sign-in at the Windows lock screen. Off by default, needs the warning
    /// acknowledgment, and is never the only way to sign in.
    /// </summary>
    public FaceLockScreenUnlockSettings ScreenUnlock { get; set; } = new();

    // ── BasicRgb Settings (DEFERRED - not implemented) ────────────────────────
    // These settings are reserved for future use if a permissively-licensed 
    // face embedding model is confirmed (e.g., OpenFace, custom trained model).

    /// <summary>
    /// Liveness check required for BasicRgb (blink detection, head turn).
    /// Default: true. Only applies if BasicRgb backend is implemented.
    /// </summary>
    public bool LivenessRequired { get; set; } = true;

    /// <summary>
    /// Matching sensitivity for BasicRgb face embeddings.
    /// Only applies if BasicRgb backend is implemented.
    /// </summary>
    public FaceSensitivity Sensitivity { get; set; } = FaceSensitivity.Balanced;

    /// <summary>
    /// Path to encrypted face embedding data (BasicRgb only).
    /// Never contains raw images - only embedding vectors.
    /// Only used if BasicRgb backend is implemented.
    /// </summary>
    public string EncryptedEmbeddingPath { get; set; } = string.Empty;
}

/// <summary>
/// Face matching sensitivity (BasicRgb only - deferred).
/// Reserved for future use with RGB webcam face embedding.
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

/// <summary>
/// Face Lock backend.
/// BasicRgb is reserved but deferred pending permissively-licensed model confirmation.
/// </summary>
public enum FaceLockBackend
{
    /// <summary>Face Lock not set up or not available.</summary>
    None,

    /// <summary>
    /// Using Windows Hello (IR camera, fingerprint, PIN, etc.).
    /// This is the only currently implemented path.
    /// </summary>
    WindowsHello,

    /// <summary>
    /// RGB webcam with face embedding model (DEFERRED, not implemented).
    /// Reason: InsightFace models have non-commercial license restrictions.
    /// Future: May implement with OpenFace (Apache 2.0) or other permissive model.
    /// Reserved to avoid enum value conflicts if implemented later.
    /// </summary>
    BasicRgb
}

/// <summary>Log entry for a Face Lock authentication attempt.</summary>
public class FaceLockAttemptLogEntry
{
    /// <summary>When the attempt occurred (UTC).</summary>
    public DateTimeOffset TimeUtc { get; set; }

    /// <summary>Did the attempt succeed?</summary>
    public bool Success { get; set; }

    /// <summary>Which backend was used.</summary>
    public FaceLockBackend Backend { get; set; }

    /// <summary>
    /// Human-readable reason for success/failure.
    /// Examples: "Verified", "User canceled", "Device busy", "Cooldown active"
    /// </summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>What was being unlocked (e.g., "AppLock screen", "chrome.exe block prompt").</summary>
    public string Context { get; set; } = string.Empty;
}
