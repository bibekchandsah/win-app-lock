using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Services.VolumeMixer;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// Per-app volumes from the volume mixer (spec feature 14). App names are encrypted, and the list is only
/// uploaded while a dashboard is open, because that is the only time it can be seen.
/// </summary>
public sealed class AudioAppsSyncModule : ISyncModule
{
    private const int MaxApps = 24;

    private readonly AudioMixerService _mixer;

    public AudioAppsSyncModule(AudioMixerService mixer)
    {
        _mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
    }

    public string Id => SyncCategories.AudioApps;

    public string Path => "live/audioApps";

    public SyncDataClass DataClass => SyncDataClass.Encrypted;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => true;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(5);

    public TimeSpan SlowInterval => TimeSpan.Zero;

    public async Task<object?> CollectAsync(CancellationToken ct)
    {
        var sessions = await ReadAsync(ct).ConfigureAwait(false);
        if (sessions.Count == 0) return null;

        var apps = sessions
            .OrderByDescending(session => session.State == 1)
            .ThenBy(session => Name(session), StringComparer.OrdinalIgnoreCase)
            .Take(MaxApps)
            .Select(session => (object)new Dictionary<string, object>
            {
                ["id"] = session.SessionIdentifier,
                ["name"] = Name(session),
                ["volume"] = (int)Math.Clamp(Math.Round(session.Volume * 100f), 0, 100),
                ["muted"] = session.IsMuted,
            })
            .ToList();

        return new Dictionary<string, object> { ["apps"] = apps };
    }

    /// <summary>The mixer answers on its own audio thread, so the callback is wrapped into a task.</summary>
    private Task<List<SessionInfo>> ReadAsync(CancellationToken ct)
    {
        var completion = new TaskCompletionSource<List<SessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            _mixer.GetAudioSessionsAsync(sessions => completion.TrySetResult(sessions));
        }
        catch (Exception)
        {
            return Task.FromResult(new List<SessionInfo>());
        }

        return completion.Task.WaitAsync(TimeSpan.FromSeconds(4), ct);
    }

    private static string Name(SessionInfo session)
    {
        string name = session.DisplayName;

        if (string.IsNullOrWhiteSpace(name))
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(session.ProcessId);
                name = process.ProcessName;
            }
            catch
            {
                name = "App";
            }
        }

        return name.Length <= 80 ? name : name[..80];
    }
}
