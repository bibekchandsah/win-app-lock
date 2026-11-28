using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Services.VolumeMixer;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// Speaker volume and mute (spec feature 16, plain numbers). The mixer reads its cache, so the
/// module never blocks; a PC without a default output device sends nothing.
/// </summary>
public sealed class AudioSyncModule : ISyncModule, IDisposable
{
    private readonly AudioMixerService? _mixer;

    public AudioSyncModule(AudioMixerService? mixer)
    {
        _mixer = mixer;

        try
        {
            _mixer?.Start();
        }
        catch
        {
            // No audio service: audio state simply stays out of the payload.
        }
    }

    public string Id => SyncCategories.Audio;

    public string Path => "live/audio";

    public SyncDataClass DataClass => SyncDataClass.Plain;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => false;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(10);

    public TimeSpan SlowInterval => TimeSpan.FromSeconds(60);

    public Task<object?> CollectAsync(CancellationToken ct)
    {
        if (_mixer is null || !_mixer.HasDefaultDevice) return Task.FromResult<object?>(null);

        var volume = _mixer.GetMasterVolume();

        // -1 means the audio thread has not read the endpoint yet.
        if (volume < 0) return Task.FromResult<object?>(null);

        var payload = new Dictionary<string, object>
        {
            ["volume"] = Math.Clamp((int)Math.Round(volume * 100), 0, 100),
            ["muted"] = _mixer.GetMasterMute(),
        };

        return Task.FromResult<object?>(payload);
    }

    public void Dispose()
    {
        try
        {
            _mixer?.Dispose();
        }
        catch
        {
            // Best effort shutdown.
        }
    }
}
