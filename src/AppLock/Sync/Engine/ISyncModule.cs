using System;
using System.Collections.Generic;

namespace AppLock.Sync.Engine;

/// <summary>How often a category is allowed to upload, per the cadence rules in spec 8.3.</summary>
public enum SyncCadence
{
    /// <summary>Upload only when the snapshot changed (checked at the interval below).</summary>
    OnChange,

    /// <summary>Upload at a fixed interval, even when unchanged (perf while a viewer is open).</summary>
    Interval,

    /// <summary>Only when the user presses Sync now or a command asks for it.</summary>
    OnDemand,
}

/// <summary>Whether a category is plain metadata or an encrypted envelope.</summary>
public enum SyncDataClass
{
    Plain,
    Encrypted,
}

/// <summary>
/// One synced category (spec 8.2). A module only collects a small snapshot; the engine hashes it,
/// coalesces writes and decides when to upload, so modules stay trivial to test.
/// </summary>
public interface ISyncModule
{
    /// <summary>Stable category id, also the settings key (battery, perf, radios, display, audio...).</summary>
    string Id { get; }

    /// <summary>Path below the device node, for example <c>live/battery</c>.</summary>
    string Path { get; }

    SyncDataClass DataClass { get; }

    SyncCadence Cadence { get; }

    /// <summary>Perf is never sent while no dashboard viewer is present.</summary>
    bool RequiresViewer { get; }

    /// <summary>Interval while a dashboard tab is open.</summary>
    TimeSpan FastInterval { get; }

    /// <summary>Interval while nobody is watching; <see cref="TimeSpan.Zero"/> disables it.</summary>
    TimeSpan SlowInterval { get; }

    /// <summary>
    /// Reads the current state. Returning null means "nothing to say" (for example no battery or no
    /// default audio device), which leaves the cloud value alone instead of writing a guess.
    /// </summary>
    System.Threading.Tasks.Task<object?> CollectAsync(System.Threading.CancellationToken ct);
}

/// <summary>The category ids used in settings, the UI and the module list.</summary>
public static class SyncCategories
{
    public const string Battery = "battery";
    public const string Perf = "perf";
    public const string Radios = "radios";
    public const string Display = "display";
    public const string Audio = "audio";

    /// <summary>Encrypted lists, only uploaded while a dashboard is open (milestone 7).</summary>
    public const string AudioDevices = "audioDevices";
    public const string AudioApps = "audioApps";
    public const string Media = "media";

    /// <summary>Account-wide content (milestone 8); synced by ContentSyncService, not by engine modules.</summary>
    public const string Notes = "notes";
    public const string Reminders = "reminders";
    public const string Clipboard = "clipboard";

    /// <summary>Read-only mirrors (milestone 9): running apps, protected apps, LAN, ports, website lists.</summary>
    public const string Apps = "apps";
    public const string Protected = "protected";
    public const string Lan = "lan";
    public const string Ports = "ports";
    public const string WebFilter = "webfilter";
    public const string ScreenTime = "screentime";
    public const string Usage = "usage";
    public const string NetRules = "netrules";
    public const string BitLocker = "bitlocker";
    public const string WifiPasswords = "wifipasswords";
    public const string Controls = "controls";

    /// <summary>Read-only PC Checker summary and per-app bandwidth history.</summary>
    public const string PcInfo = "pcinfo";
    public const string Bandwidth = "bandwidth";
    public const string Notifications = "notifications";

    /// <summary>Every plain category this milestone can sync.</summary>
    public static readonly IReadOnlyList<string> Plain = new[] { Battery, Perf, Radios, Display, Audio };

    /// <summary>Categories that always travel as an envelope, whatever else is on.</summary>
    public static readonly IReadOnlyList<string> Encrypted = new[] { AudioDevices, AudioApps, Media };

    /// <summary>
    /// Defaults from spec 12.2: after Sync is turned on only battery and perf send, everything else
    /// is opt-in. The control-state mirror joins them: it carries two booleans and nothing personal,
    /// and a dashboard button points the wrong way while its state is unknown.
    /// A missing key means the default, so old settings files keep working.
    /// </summary>
    public static bool IsEnabled(Models.SyncSettings settings, string id)
    {
        if (settings.Categories.TryGetValue(id, out var enabled)) return enabled;
        return id is Battery or Perf or Controls;
    }

    public static void SetEnabled(Models.SyncSettings settings, string id, bool enabled)
        => settings.Categories[id] = enabled;
}
