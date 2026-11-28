using System.Collections.Generic;

namespace AppLock.Models;

/// <summary>Per command-class policy. The shipped minimum tier can be raised locally, never lowered.</summary>
public sealed class CommandClassPolicy
{
    public bool Enabled { get; set; } = true;
    public int MinTier { get; set; }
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
    public bool WifiPasswordRequests { get; set; }
    public bool StartElevated { get; set; }

    /// <summary>
    /// Command ids seen in the last 24 h (value = server milliseconds when it was handled), so a
    /// replayed command is dropped instead of running twice.
    /// </summary>
    public Dictionary<string, long> ProcessedCommandIds { get; set; } = new();
}
