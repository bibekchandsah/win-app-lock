using System;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// One read-only mirror (spec features 22, 23, 27, 28 and 29). The collector is supplied by the caller so
/// every list keeps its own data source, and the engine still encrypts, deduplicates and cadences it.
/// </summary>
public sealed class MirrorSyncModule : ISyncModule
{
    private readonly string _id;
    private readonly string _path;
    private readonly Func<CancellationToken, Task<object?>> _collect;
    private readonly TimeSpan _fast;
    private readonly TimeSpan _slow;

    public MirrorSyncModule(
        string id,
        string path,
        Func<CancellationToken, Task<object?>> collect,
        TimeSpan? fast = null,
        TimeSpan? slow = null)
    {
        _id = id ?? throw new ArgumentNullException(nameof(id));
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _collect = collect ?? throw new ArgumentNullException(nameof(collect));
        _fast = fast ?? TimeSpan.FromSeconds(15);
        _slow = slow ?? TimeSpan.FromSeconds(300);
    }

    public string Id => _id;

    public string Path => _path;

    public SyncDataClass DataClass => SyncDataClass.Encrypted;

    public SyncCadence Cadence => SyncCadence.OnChange;

    /// <summary>These lists are personal, so they only upload while a dashboard is open.</summary>
    public bool RequiresViewer => true;

    public TimeSpan FastInterval => _fast;

    public TimeSpan SlowInterval => _slow;

    public Task<object?> CollectAsync(CancellationToken ct) => _collect(ct);
}
