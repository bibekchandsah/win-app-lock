using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Services.Audio;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// The speaker and microphone lists with volume, mute and which one is default (spec features 9 and 16).
/// Endpoint names are personal data, so the whole snapshot is an encrypted envelope; the engine encrypts
/// it and this module only decides what belongs in it.
/// </summary>
public sealed class AudioDevicesSyncModule : ISyncModule, IDisposable
{
    /// <summary>Re-enumerating endpoints costs a COM round-trip, so it happens on this interval at most.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    private readonly SpeakerVolumeService _speakers = new();
    private readonly MicrophoneVolumeService _microphones = new();
    private readonly object _gate = new();

    private DateTime _lastRefresh = DateTime.MinValue;
    private object? _snapshot;

    public string Id => SyncCategories.AudioDevices;

    public string Path => "live/audioDevices";

    public SyncDataClass DataClass => SyncDataClass.Encrypted;

    public SyncCadence Cadence => SyncCadence.OnChange;

    /// <summary>Device names are only sent while a dashboard is open.</summary>
    public bool RequiresViewer => true;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(5);

    /// <summary>Zero: nothing is uploaded when nobody is watching.</summary>
    public TimeSpan SlowInterval => TimeSpan.Zero;

    public Task<object?> CollectAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (DateTime.Now - _lastRefresh >= RefreshInterval || _snapshot is null)
            {
                _snapshot = Build();
                _lastRefresh = DateTime.Now;
            }

            return Task.FromResult(_snapshot);
        }
    }

    private object? Build()
    {
        List<object> speakers;
        List<object> microphones;

        try
        {
            _speakers.RefreshDevices();
            speakers = _speakers.GetSpeakers()
                .Select(speaker => (object)new Dictionary<string, object>
                {
                    ["id"] = speaker.DeviceId,
                    ["name"] = Truncate(speaker.FriendlyName, 120),
                    ["volume"] = Clamp(speaker.GetVolume()),
                    ["muted"] = speaker.IsMuted(),
                    ["isDefault"] = speaker.IsDefault,
                })
                .ToList();
        }
        catch
        {
            speakers = new List<object>();
        }

        try
        {
            _microphones.RefreshDevices();
            microphones = _microphones.GetMicrophones()
                .Select(microphone => (object)new Dictionary<string, object>
                {
                    ["id"] = microphone.DeviceId,
                    ["name"] = Truncate(microphone.FriendlyName, 120),
                    ["volume"] = Clamp(microphone.GetVolume()),
                    ["muted"] = microphone.IsMuted(),
                    ["isDefault"] = microphone.IsDefault,
                })
                .ToList();
        }
        catch
        {
            microphones = new List<object>();
        }

        if (speakers.Count == 0 && microphones.Count == 0) return null;

        return new Dictionary<string, object>
        {
            ["speakers"] = speakers,
            ["microphones"] = microphones,
        };
    }

    private static int Clamp(float percent) => (int)Math.Clamp(Math.Round(percent), 0, 100);

    private static string Truncate(string? value, int max)
    {
        var text = value ?? string.Empty;
        return text.Length <= max ? text : text[..max];
    }

    public void Dispose()
    {
        try { _speakers.Dispose(); } catch { }
        try { _microphones.Dispose(); } catch { }
    }
}
