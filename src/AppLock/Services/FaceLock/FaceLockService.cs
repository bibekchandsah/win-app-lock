using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Security.Credentials.UI;
using AppLock.Models;

namespace AppLock.Services.FaceLock;

/// <summary>
/// Face Lock service for Windows Hello-based authentication.
/// Note: Only Windows Hello path is implemented. Basic Face Unlock (RGB webcam)
/// is NOT implemented due to licensing restrictions on face embedding models.
/// </summary>
public class FaceLockService : IDisposable
{
    private readonly List<FaceLockAttemptLogEntry> _attemptLog = new();
    private readonly object _logLock = new();
    private DateTimeOffset _lastCooldownCheck = DateTimeOffset.MinValue;
    private int _recentFailureCount = 0;
    private DateTimeOffset? _cooldownUntil;
    private bool _isDisabledUntilPasswordEntry;

    /// <summary>
    /// Check if Windows Hello is available on this PC.
    /// </summary>
    public async Task<WindowsHelloStatus> CheckWindowsHelloStatusAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            
            return new WindowsHelloStatus
            {
                IsAvailable = availability == UserConsentVerifierAvailability.Available,
                Availability = availability,
                StatusMessage = availability switch
                {
                    UserConsentVerifierAvailability.Available => "Windows Hello is available and configured",
                    UserConsentVerifierAvailability.DeviceNotPresent => "No Windows Hello device found on this PC",
                    UserConsentVerifierAvailability.NotConfiguredForUser => "Windows Hello is not set up for your account",
                    UserConsentVerifierAvailability.DisabledByPolicy => "Windows Hello is disabled by your organization",
                    UserConsentVerifierAvailability.DeviceBusy => "Windows Hello device is currently busy",
                    _ => $"Windows Hello status: {availability}"
                },
                CanSetupNow = availability == UserConsentVerifierAvailability.NotConfiguredForUser
            };
        }
        catch (Exception ex)
        {
            return new WindowsHelloStatus
            {
                IsAvailable = false,
                Availability = UserConsentVerifierAvailability.DeviceNotPresent,
                StatusMessage = $"Unable to check Windows Hello: {ex.Message}",
                CanSetupNow = false
            };
        }
    }

    /// <summary>
    /// Attempt to verify the user via Face Lock (Windows Hello or BasicRGB).
    /// </summary>
    /// <param name="context">What is being unlocked (for logging)</param>
    /// <param name="settings">Face Lock settings (for cooldown/disable logic)</param>
    public async Task<FaceLockVerificationResult> VerifyAsync(string context, FaceLockSettings settings)
    {
        // Check if Face Lock is enabled
        if (!settings.Enabled || settings.Backend == FaceLockBackend.None)
        {
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "Face Lock is not enabled or not configured",
                ShouldFallbackToPassword = true
            };
        }

        // Route to appropriate backend
        if (settings.Backend == FaceLockBackend.WindowsHello)
        {
            return await VerifyWindowsHelloAsync(context, settings);
        }
        else if (settings.Backend == FaceLockBackend.BasicRgb)
        {
            return await VerifyBasicRgbAsync(context, settings);
        }

        return new FaceLockVerificationResult
        {
            Success = false,
            Reason = "Unknown Face Lock backend",
            ShouldFallbackToPassword = true
        };
    }

    /// <summary>
    /// Verify using Windows Hello (fingerprint, face, PIN).
    /// </summary>
    private async Task<FaceLockVerificationResult> VerifyWindowsHelloAsync(string context, FaceLockSettings settings)
    {

        // Check if disabled due to too many failures
        if (_isDisabledUntilPasswordEntry)
        {
            LogAttempt(false, FaceLockBackend.WindowsHello, "Disabled until password entry", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Face Lock disabled after {settings.FailuresBeforeDisable} failures. Enter your password to re-enable.",
                ShouldFallbackToPassword = true,
                IsInDisabledState = true
            };
        }

        // Check cooldown
        if (_cooldownUntil.HasValue && DateTimeOffset.UtcNow < _cooldownUntil.Value)
        {
            var remainingSeconds = (int)(_cooldownUntil.Value - DateTimeOffset.UtcNow).TotalSeconds;
            LogAttempt(false, FaceLockBackend.WindowsHello, $"Cooldown active ({remainingSeconds}s remaining)", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Too many failed attempts. Try again in {remainingSeconds} seconds.",
                ShouldFallbackToPassword = true,
                CooldownRemainingSeconds = remainingSeconds
            };
        }

        // Attempt Windows Hello verification
        try
        {
            var result = await UserConsentVerifier.RequestVerificationAsync($"AppLock: {context}");

            if (result == UserConsentVerificationResult.Verified)
            {
                // Success - reset failure counters
                _recentFailureCount = 0;
                _cooldownUntil = null;
                _isDisabledUntilPasswordEntry = false;
                LogAttempt(true, FaceLockBackend.WindowsHello, "Verified", context);

                return new FaceLockVerificationResult
                {
                    Success = true,
                    Reason = "Verified",
                    ShouldFallbackToPassword = false
                };
            }
            else
            {
                // Failed or canceled
                var reason = result switch
                {
                    UserConsentVerificationResult.DeviceNotPresent => "Windows Hello device not found",
                    UserConsentVerificationResult.NotConfiguredForUser => "Windows Hello not configured",
                    UserConsentVerificationResult.DisabledByPolicy => "Disabled by policy",
                    UserConsentVerificationResult.DeviceBusy => "Device busy",
                    UserConsentVerificationResult.RetriesExhausted => "Too many attempts",
                    UserConsentVerificationResult.Canceled => "Canceled by user",
                    _ => $"Verification failed: {result}"
                };

                // Only count actual failures (not cancelations) toward cooldown/disable
                if (result != UserConsentVerificationResult.Canceled)
                {
                    HandleFailure(settings);
                }

                LogAttempt(false, FaceLockBackend.WindowsHello, reason, context);

                return new FaceLockVerificationResult
                {
                    Success = false,
                    Reason = reason,
                    ShouldFallbackToPassword = true
                };
            }
        }
        catch (Exception ex)
        {
            LogAttempt(false, FaceLockBackend.WindowsHello, $"Exception: {ex.Message}", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Face Lock error: {ex.Message}",
                ShouldFallbackToPassword = true
            };
        }
    }

    /// <summary>
    /// Handle a verification failure (update cooldown/disable state).
    /// </summary>
    private void HandleFailure(FaceLockSettings settings)
    {
        var now = DateTimeOffset.UtcNow;

        // Reset counter if outside the disable window
        if (now - _lastCooldownCheck > settings.DisableWindow)
        {
            _recentFailureCount = 0;
        }

        _recentFailureCount++;
        _lastCooldownCheck = now;

        // Check if we should enter cooldown
        if (_recentFailureCount >= settings.FailuresBeforeCooldown && _cooldownUntil == null)
        {
            _cooldownUntil = now.AddSeconds(settings.CooldownSeconds);
        }

        // Check if we should disable Face Lock entirely
        if (_recentFailureCount >= settings.FailuresBeforeDisable)
        {
            _isDisabledUntilPasswordEntry = true;
            _cooldownUntil = null; // Clear cooldown, now fully disabled
        }
    }

    /// <summary>
    /// Reset failure counters (call this when user successfully enters password).
    /// </summary>
    public void ResetFailureCounters()
    {
        _recentFailureCount = 0;
        _cooldownUntil = null;
        _isDisabledUntilPasswordEntry = false;
    }

    /// <summary>
    /// Log an authentication attempt.
    /// </summary>
    private void LogAttempt(bool success, FaceLockBackend backend, string reason, string context)
    {
        lock (_logLock)
        {
            _attemptLog.Add(new FaceLockAttemptLogEntry
            {
                TimeUtc = DateTimeOffset.UtcNow,
                Success = success,
                Backend = backend,
                Reason = reason,
                Context = context
            });

            // Trim log if too large (keep last N entries)
            var maxEntries = ServiceContainer.Settings.FaceLock.MaxLogEntries;
            if (_attemptLog.Count > maxEntries)
            {
                _attemptLog.RemoveRange(0, _attemptLog.Count - maxEntries);
            }
        }
    }

    /// <summary>
    /// Get recent authentication attempts (most recent first).
    /// </summary>
    public List<FaceLockAttemptLogEntry> GetRecentAttempts(int count = 50)
    {
        lock (_logLock)
        {
            return _attemptLog
                .OrderByDescending(e => e.TimeUtc)
                .Take(count)
                .ToList();
        }
    }

    /// <summary>
    /// Clear the authentication log.
    /// </summary>
    public void ClearLog()
    {
        lock (_logLock)
        {
            _attemptLog.Clear();
        }
    }

    /// <summary>
    /// Get current cooldown/disable state.
    /// </summary>
    public FaceLockState GetCurrentState()
    {
        var now = DateTimeOffset.UtcNow;
        var cooldownRemaining = _cooldownUntil.HasValue && now < _cooldownUntil.Value
            ? (int)(_cooldownUntil.Value - now).TotalSeconds
            : 0;

        return new FaceLockState
        {
            IsDisabledUntilPassword = _isDisabledUntilPasswordEntry,
            CooldownRemainingSeconds = cooldownRemaining,
            RecentFailureCount = _recentFailureCount
        };
    }

    public void Dispose()
    {
        // Nothing to dispose currently
    }

    /// <summary>
    /// Verify using Basic Face Unlock (RGB webcam + SFace model).
    /// </summary>
    private async Task<FaceLockVerificationResult> VerifyBasicRgbAsync(string context, FaceLockSettings settings)
    {
        // Check if disabled due to too many failures
        if (_isDisabledUntilPasswordEntry)
        {
            LogAttempt(false, FaceLockBackend.BasicRgb, "Disabled until password entry", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Face Lock disabled after {settings.FailuresBeforeDisable} failures. Enter your password to re-enable.",
                ShouldFallbackToPassword = true,
                IsInDisabledState = true
            };
        }

        // Check cooldown
        if (_cooldownUntil.HasValue && DateTimeOffset.UtcNow < _cooldownUntil.Value)
        {
            var remainingSeconds = (int)(_cooldownUntil.Value - DateTimeOffset.UtcNow).TotalSeconds;
            LogAttempt(false, FaceLockBackend.BasicRgb, $"Cooldown active ({remainingSeconds}s remaining)", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Too many failed attempts. Try again in {remainingSeconds} seconds.",
                ShouldFallbackToPassword = true,
                CooldownRemainingSeconds = remainingSeconds
            };
        }

        // Check if enrolled
        if (string.IsNullOrEmpty(settings.EncryptedEmbeddingPath) || !System.IO.File.Exists(settings.EncryptedEmbeddingPath))
        {
            LogAttempt(false, FaceLockBackend.BasicRgb, "Not enrolled", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "Face not enrolled. Go to Settings → Others → Face Lock to enroll your face.",
                ShouldFallbackToPassword = true
            };
        }

        try
        {
            // For now, return not implemented - actual camera capture would go here
            // This would require camera access from the AuthDialog context
            LogAttempt(false, FaceLockBackend.BasicRgb, "BasicRGB verification from auth dialog not yet implemented", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "Basic Face Unlock from authentication prompt is not yet implemented. Use password for now.",
                ShouldFallbackToPassword = true
            };
        }
        catch (Exception ex)
        {
            HandleFailure(settings);
            LogAttempt(false, FaceLockBackend.BasicRgb, $"Exception: {ex.Message}", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Face Lock error: {ex.Message}",
                ShouldFallbackToPassword = true
            };
        }
    }
}

/// <summary>Windows Hello availability status.</summary>
public class WindowsHelloStatus
{
    public bool IsAvailable { get; set; }
    public UserConsentVerifierAvailability Availability { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public bool CanSetupNow { get; set; }
}

/// <summary>Result of a Face Lock verification attempt.</summary>
public class FaceLockVerificationResult
{
    public bool Success { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool ShouldFallbackToPassword { get; set; }
    public bool IsInDisabledState { get; set; }
    public int CooldownRemainingSeconds { get; set; }
}

/// <summary>Current Face Lock state (cooldown, disabled, etc.).</summary>
public class FaceLockState
{
    public bool IsDisabledUntilPassword { get; set; }
    public int CooldownRemainingSeconds { get; set; }
    public int RecentFailureCount { get; set; }
}
