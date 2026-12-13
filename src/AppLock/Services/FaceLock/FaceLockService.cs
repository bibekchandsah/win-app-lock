using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;

namespace AppLock.Services.FaceLock;

/// <summary>
/// Unlocks AppLock with the same face check that the Windows lock screen uses.
/// The check runs in the Face Lock service (camera burst, face match and
/// turn-and-return), so the face data never leaves this PC.
/// </summary>
public class FaceLockService : IDisposable
{
    private const string PipeName = "AppLockFaceUnlock";

    private readonly List<FaceLockAttemptLogEntry> _attemptLog = new();
    private readonly object _logLock = new();
    private DateTimeOffset _lastCooldownCheck = DateTimeOffset.MinValue;
    private int _recentFailureCount = 0;
    private DateTimeOffset? _cooldownUntil;
    private bool _isDisabledUntilPasswordEntry;

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "FaceLock");
    private static string FacesFile => Path.Combine(DataDir, "faces.json");

    /// <summary>True when at least one face is registered on this PC.</summary>
    public static bool IsAvailable => File.Exists(FacesFile);

    /// <summary>
    /// Attempt to verify the user via Face Lock.
    /// </summary>
    /// <param name="context">What is being unlocked (for logging)</param>
    /// <param name="settings">Face Lock settings (for cooldown/disable logic)</param>
    public async Task<FaceLockVerificationResult> VerifyAsync(string context, FaceLockSettings settings)
    {
        if (!settings.Enabled || settings.Backend == FaceLockBackend.None)
        {
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "Face Lock is not enabled or not configured",
                ShouldFallbackToPassword = true
            };
        }

        if (_isDisabledUntilPasswordEntry)
        {
            LogAttempt(false, FaceLockBackend.ScreenFace, "Disabled until password entry", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Face Lock disabled after {settings.FailuresBeforeDisable} failures. Enter your password to re-enable.",
                ShouldFallbackToPassword = true,
                IsInDisabledState = true
            };
        }

        if (_cooldownUntil.HasValue && DateTimeOffset.UtcNow < _cooldownUntil.Value)
        {
            var remainingSeconds = (int)(_cooldownUntil.Value - DateTimeOffset.UtcNow).TotalSeconds;
            LogAttempt(false, FaceLockBackend.ScreenFace, $"Cooldown active ({remainingSeconds}s remaining)", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = $"Too many failed attempts. Try again in {remainingSeconds} seconds.",
                ShouldFallbackToPassword = true,
                CooldownRemainingSeconds = remainingSeconds
            };
        }

        return await VerifyFaceAsync(context, settings);
    }

    // The service takes the pictures, matches the face and checks the head turn,
    // exactly as it does for the Windows lock screen.
    private async Task<FaceLockVerificationResult> VerifyFaceAsync(string context, FaceLockSettings settings)
    {
        if (!IsAvailable)
        {
            const string notSetUp = "Face Lock is not set up. Add your face in Settings, then try again.";
            LogAttempt(false, FaceLockBackend.ScreenFace, "Not set up", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = notSetUp,
                ShouldFallbackToPassword = true
            };
        }

        try
        {
            string response = await AskServiceAsync();

            if (response.StartsWith("PASS", StringComparison.Ordinal))
            {
                _recentFailureCount = 0;
                _cooldownUntil = null;
                _isDisabledUntilPasswordEntry = false;
                LogAttempt(true, FaceLockBackend.ScreenFace, "Verified", context);
                return new FaceLockVerificationResult
                {
                    Success = true,
                    Reason = "Verified",
                    ShouldFallbackToPassword = false
                };
            }

            string[] lines = response.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string advice = lines.Length >= 2 && lines[1].Trim().Length > 0
                ? lines[1].Trim()
                : "The face did not match. Use your password.";

            // "busy" is not a wrong face, so it does not count toward the limit.
            if (!advice.Contains("already running", StringComparison.OrdinalIgnoreCase))
            {
                HandleFailure(settings);
            }

            LogAttempt(false, FaceLockBackend.ScreenFace, lines.Length > 0 ? lines[0].Trim() : "No answer", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = advice,
                ShouldFallbackToPassword = true
            };
        }
        catch (TimeoutException)
        {
            LogAttempt(false, FaceLockBackend.ScreenFace, "Service timeout", context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "The face check took too long. Use your password.",
                ShouldFallbackToPassword = true
            };
        }
        catch (Exception ex)
        {
            LogAttempt(false, FaceLockBackend.ScreenFace, "Service error: " + ex.Message, context);
            return new FaceLockVerificationResult
            {
                Success = false,
                Reason = "The Face Lock service is not running. Use your password.",
                ShouldFallbackToPassword = true
            };
        }
    }

    // Asks the service for a face check and waits for PASS or DENY with a reason.
    private static async Task<string> AskServiceAsync()
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await pipe.ConnectAsync(3000, cts.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException();
        }

        byte[] request = Encoding.UTF8.GetBytes("verify");
        await pipe.WriteAsync(request, cts.Token);
        await pipe.FlushAsync(cts.Token);

        using var reader = new StreamReader(pipe, Encoding.UTF8);
        return await reader.ReadToEndAsync(cts.Token);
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
