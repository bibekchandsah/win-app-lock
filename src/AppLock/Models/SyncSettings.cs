using System;
using System.Collections.Generic;

namespace AppLock.Models;

/// <summary>Per command-class policy. The shipped minimum tier can be raised locally, never lowered.</summary>
public sealed class CommandClassPolicy
{
    public bool Enabled { get; set; } = true;
    public int MinTier { get; set; }
}

/// <summary>
/// One Wi-Fi off/on window (spec feature 5). Days are Monday first, matching the rest of AppLock's
/// schedules; a window whose on-time is earlier than its off-time spans midnight.
/// </summary>
public sealed class WifiScheduleBlock
{
    public bool[] Days { get; set; } = new bool[7];

    /// <summary>Local wall-clock time the radio goes off, "HH:mm".</summary>
    public string OffTime { get; set; } = "23:00";

    /// <summary>Local wall-clock time the radio comes back, "HH:mm".</summary>
    public string OnTime { get; set; } = "07:00";
}

/// <summary>
/// Everything the Sync add-on remembers about the account and the local policy. Secrets
/// (the refresh token and later the wrapped Sync Master Key) never live here; they are kept in
/// the DPAPI-protected secret store (see Sync/Auth/SyncTokenStore.cs).
/// </summary>
public sealed class SyncSettings
{
    public bool SignedIn { get; set; }

    /// <summary>Display only, so the Others card can show a name before the network answers.</summary>
    public string AccountEmail { get; set; } = string.Empty;
    public string AccountUid { get; set; } = string.Empty;

    /// <summary>Random 128-bit identifier, lowercase hex; created when the PC is first linked.</summary>
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;

    public bool RemoteControlEnabled { get; set; }
    public bool RemotePaused { get; set; }

    /// <summary>Remote unlock with the saved Face Unlock sign-in; the owner turns it on in the Sync page.</summary>
    public bool RemoteUnlockEnabled { get; set; }

    /// <summary>Lets the web dashboard take one camera photo; the owner turns it on in the Sync page.</summary>
    public bool RemoteCameraCaptureEnabled { get; set; }

    public Dictionary<string, CommandClassPolicy> Classes { get; set; } = new();

    /// <summary>One switch per section-10 category; everything starts off until the user opts in.</summary>
    public Dictionary<string, bool> Categories { get; set; } = new();

    public int ShutdownDelaySeconds { get; set; } = 30;
    public int WifiOffAutoRestoreMinutes { get; set; } = 10;
    public bool AskBeforeShutdown { get; set; }
    public bool ShowRemoteCards { get; set; } = true;
    public bool AllowMetered { get; set; }
    public int ClipboardItems { get; set; } = 50;
    public int ClipboardTtlDays { get; set; } = 7;
    public bool ClipboardImages { get; set; }

    /// <summary>
    /// One-tap pause for clipboard sync (spec feature 21): history stops uploading immediately while the
    /// clipboard itself and remote commands keep working.
    /// </summary>
    public bool ClipboardSyncPaused { get; set; }
    public bool WifiPasswordRequests { get; set; }
    public bool StartElevated { get; set; }

    /// <summary>Wi-Fi windows from milestone 6; evaluated on this PC, so they work offline.</summary>
    public List<WifiScheduleBlock> WifiSchedule { get; set; } = new();

    /// <summary>True while the schedule is the reason Wi-Fi is off, so leaving a window turns it back on.</summary>
    public bool WifiScheduleOff { get; set; }

    /// <summary>Unix milliseconds when a remote Wi-Fi off must be undone; 0 means nothing is pending.</summary>
    public long WifiRestoreAtUnixMs { get; set; }

    /// <summary>
    /// The old mute-on-unmute microphone lock. Startup folds it into
    /// <see cref="VolumeMixerSettings.LockMicrophoneVolume"/>, so every screen shows the one switch that holds
    /// the microphone level.
    /// </summary>
    public bool MicLocked { get; set; }


    /// <summary>
    /// Command ids seen in the last 24 h (value = server milliseconds when it was handled), so a
    /// replayed command is dropped instead of running twice.
    /// </summary>
    public Dictionary<string, long> ProcessedCommandIds { get; set; } = new();
}
