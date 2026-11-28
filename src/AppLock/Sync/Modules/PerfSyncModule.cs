using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Services.SpeedMeter;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// CPU, RAM, disk and GPU load (spec feature 31). It is only ever sent while a dashboard viewer is
/// present, at the fast cadence, and it never sends without a reading.
/// </summary>
public sealed class PerfSyncModule : ISyncModule
{
    private readonly SystemStatsProvider _provider;

    public PerfSyncModule(SystemStatsProvider? provider = null)
    {
        _provider = provider ?? new SystemStatsProvider
        {
            TrackCpu = true,
            TrackRam = true,
            TrackDisk = true,
            TrackGpu = true,
        };
    }

    public string Id => SyncCategories.Perf;

    public string Path => "live/perf";

    public SyncDataClass DataClass => SyncDataClass.Plain;

    public SyncCadence Cadence => SyncCadence.Interval;

    public bool RequiresViewer => true;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(2);

    /// <summary>Never sent without a viewer, so there is no slow cadence.</summary>
    public TimeSpan SlowInterval => TimeSpan.Zero;

    public Task<object?> CollectAsync(CancellationToken ct)
    {
        var stats = _provider.Sample();
        var payload = new Dictionary<string, double>();

        Add(payload, "cpu", stats.CpuPercent);
        Add(payload, "ram", stats.RamPercent);
        Add(payload, "disk", stats.DiskPercent);
        Add(payload, "gpu", stats.GpuPercent);

        return Task.FromResult<object?>(payload.Count == 0 ? null : payload);
    }

    private static void Add(Dictionary<string, double> payload, string key, double? value)
    {
        if (value is not { } number || double.IsNaN(number)) return;

        // One decimal is plenty for a chart and keeps each write small.
        payload[key] = Math.Round(Math.Clamp(number, 0, 100), 1);
    }
}
