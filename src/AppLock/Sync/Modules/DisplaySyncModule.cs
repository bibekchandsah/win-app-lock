using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// The brightness of the primary display and whether the screen blur overlay is on (spec feature 12,
/// plain state). PCs where no display exposes brightness control still report the blur switch, so the
/// dashboard can hide only the row it cannot use.
/// </summary>
public sealed class DisplaySyncModule : ISyncModule
{
    private readonly Func<CancellationToken, Task<int?>> _read;
    private readonly Func<bool?>? _readBlur;

    public DisplaySyncModule(Func<CancellationToken, Task<int?>> read, Func<bool?>? readBlur = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _readBlur = readBlur;
    }

    public string Id => SyncCategories.Display;

    public string Path => "live/display";

    public SyncDataClass DataClass => SyncDataClass.Plain;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => false;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(15);

    public TimeSpan SlowInterval => TimeSpan.FromSeconds(60);

    public async Task<object?> CollectAsync(CancellationToken ct)
    {
        var payload = new Dictionary<string, object>();

        var brightness = await _read(ct).ConfigureAwait(false);
        if (brightness is { } value) payload["brightness"] = Math.Clamp(value, 0, 100);

        if (_readBlur?.Invoke() is { } blur) payload["blur"] = blur;

        return payload.Count == 0 ? null : payload;
    }
}
