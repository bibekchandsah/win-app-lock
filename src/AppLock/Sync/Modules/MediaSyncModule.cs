using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;
using AppLock.Sync.Media;

namespace AppLock.Sync.Modules;

/// <summary>
/// Every open media session (spec feature 17). Track titles are personal, so the snapshot is encrypted, and
/// no album art is ever uploaded in this version.
/// </summary>
public sealed class MediaSyncModule : ISyncModule
{
    private readonly MediaSessionService _media;

    public MediaSyncModule(MediaSessionService media)
    {
        _media = media ?? throw new ArgumentNullException(nameof(media));
    }

    public string Id => SyncCategories.Media;

    public string Path => "live/media";

    public SyncDataClass DataClass => SyncDataClass.Encrypted;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => true;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(3);

    public TimeSpan SlowInterval => TimeSpan.Zero;

    public async Task<object?> CollectAsync(CancellationToken ct)
    {
        var sessions = await _media.GetSessionsAsync(ct).ConfigureAwait(false);
        if (sessions.Count == 0) return null;

        var list = sessions
            .Select(session => (object)new Dictionary<string, object>
            {
                ["id"] = session.Id,
                ["app"] = session.App,
                ["title"] = session.Title,
                ["artist"] = session.Artist,
                ["state"] = session.Playing ? "playing" : "paused",
                ["canNext"] = session.CanNext,
                ["canPrev"] = session.CanPrev,
            })
            .ToList();

        return new Dictionary<string, object> { ["sessions"] = list };
    }
}
