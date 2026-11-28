using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// The brightness of the primary display (spec feature 12, plain state). PCs where no display
/// exposes brightness control send nothing, so the dashboard can hide the row.
/// </summary>
public sealed class DisplaySyncModule : ISyncModule
{
    private readonly Func<CancellationToken, Task<int?>> _read;

    public DisplaySyncModule(Func<CancellationToken, Task<int?>> read)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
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
        var brightness = await _read(ct).ConfigureAwait(false);
        if (brightness is not { } value) return null;

        return new Dictionary<string, object>
        {
            ["brightness"] = Math.Clamp(value, 0, 100),
        };
    }
}
