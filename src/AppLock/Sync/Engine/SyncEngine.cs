using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Crypto;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Engine;

/// <summary>
/// The plain-state sync loop (spec 8.2 and 8.3). It polls each enabled module on a viewer-aware
/// cadence, hashes the snapshot so an unchanged state is never uploaded, coalesces writes into the
/// persisted queue and flushes one PATCH per category. Everything is best effort: a failed upload
/// stays queued and is retried, and no failure stops command listening (which arrives in milestone 5).
/// </summary>
public sealed class SyncEngine : IAsyncDisposable
{
    /// <summary>A viewer heartbeat older than this no longer justifies the fast cadence.</summary>
    public static readonly TimeSpan ViewerWindow = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);

    private readonly IRtdbClient _rtdb;
    private readonly Func<SyncSettings> _settings;
    private readonly IReadOnlyList<ISyncModule> _modules;
    private readonly UploadQueue _queue;
    private readonly DataUsage _usage;
    private readonly Func<byte[]?>? _dataKey;
    private readonly Action<string>? _log;
    private readonly TimeSpan _tick;

    private readonly Dictionary<string, ModuleState> _states = new(StringComparer.Ordinal);

    // Categories the UI asked for right now. Touched from the UI thread while the loop reads it, hence the gate.
    private readonly HashSet<string> _dueNow = new(StringComparer.Ordinal);
    private readonly object _dueGate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private Task? _viewerWatch;
    private string _uid = string.Empty;
    private string _deviceId = string.Empty;
    private DateTimeOffset _lastViewerSeen = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastUpload;
    private bool _wasViewer;

    public SyncEngine(
        IRtdbClient rtdb,
        Func<SyncSettings> settings,
        IReadOnlyList<ISyncModule> modules,
        UploadQueue queue,
        DataUsage usage,
        Action<string>? log = null,
        TimeSpan? tick = null,
        Func<byte[]?>? dataKey = null)
    {
        _rtdb = rtdb ?? throw new ArgumentNullException(nameof(rtdb));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _usage = usage ?? throw new ArgumentNullException(nameof(usage));
        _dataKey = dataKey;
        _log = log;
        _tick = tick ?? s_tick;
    }

    public event EventHandler? StateChanged;

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>True while a dashboard tab wrote a viewer heartbeat in the last 45 s.</summary>
    public bool HasViewer => DateTimeOffset.UtcNow - _lastViewerSeen < ViewerWindow;

    public string LastError { get; private set; } = string.Empty;

    public DateTimeOffset? LastUpload => _lastUpload;

    public int QueueDepth => _queue.Count;

    public long BytesToday => _usage.BytesToday;

    public string DataUsedToday => DataUsage.Format(_usage.BytesToday);

    public int ModuleCount => _modules.Count;

    public void Start(string uid, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceId)) return;
        if (IsRunning && _uid == uid && _deviceId == deviceId) return;

        Stop();

        _uid = uid;
        _deviceId = deviceId;
        _states.Clear();
        _lastViewerSeen = DateTimeOffset.MinValue;
        LastError = string.Empty;

        _queue.Load();
        _usage.Load();

        var cts = new CancellationTokenSource();
        _cts = cts;

        _viewerWatch = Task.Run(() => WatchViewersAsync(cts.Token));
        _loop = Task.Run(() => RunAsync(cts.Token));

        RaiseStateChanged();
    }

    public void Stop()
    {
        var cts = _cts;
        if (cts is null) return;

        _cts = null;
        _loop = null;
        _viewerWatch = null;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }

        cts.Dispose();
        _queue.Save();
        RaiseStateChanged();
    }

    /// <summary>Sync now: collect every enabled plain category and flush immediately.</summary>
    public async Task SyncNowAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return;

        await CollectAllAsync(force: true, ct).ConfigureAwait(false);
        await FlushAsync(ct).ConfigureAwait(false);
        RaiseStateChanged();
    }

    /// <summary>
    /// Marks one category as due, so the next tick collects and uploads it instead of waiting out its interval.
    /// A switch the user just moved should reach the other screens right away.
    /// </summary>
    public void RequestCollect(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        lock (_dueGate) _dueNow.Add(id);
    }

    public async ValueTask DisposeAsync()
    {
        var loop = _loop;
        var watch = _viewerWatch;
        Stop();

        foreach (var task in new[] { loop, watch })
        {
            if (task is null) continue;

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }
    }

    // ---------------------------------------------------------------- loop

    private async Task RunAsync(CancellationToken ct)
    {
        await CollectAllAsync(force: false, ct).ConfigureAwait(false);

        try
        {
            using var timer = new PeriodicTimer(_tick);

            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await CollectAllAsync(force: false, ct).ConfigureAwait(false);
                await FlushAsync(ct).ConfigureAwait(false);

                var viewer = HasViewer;
                if (viewer != _wasViewer)
                {
                    _wasViewer = viewer;
                    RaiseStateChanged();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task CollectAllAsync(bool force, CancellationToken ct)
    {
        var viewer = HasViewer;
        var now = DateTimeOffset.UtcNow;

        foreach (var module in _modules)
        {
            if (!SyncCategories.IsEnabled(_settings(), module.Id)) continue;
            if (module.RequiresViewer && !viewer) continue;

            var interval = viewer ? module.FastInterval : module.SlowInterval;
            if (!force && interval <= TimeSpan.Zero) continue;

            if (!_states.TryGetValue(module.Id, out var state))
            {
                state = new ModuleState();
                _states[module.Id] = state;
            }

            bool dueNow;
            lock (_dueGate) dueNow = _dueNow.Remove(module.Id);

            if (!force && !dueNow && state.LastCollected != default && now - state.LastCollected < interval) continue;

            state.LastCollected = now;

            try
            {
                var payload = await module.CollectAsync(ct).ConfigureAwait(false);
                if (payload is null) continue;

                var path = FullPath(module.Path);
                var plain = JsonSerializer.Serialize(payload);
                if (plain == state.LastJson) continue;

                var json = plain;

                if (module.DataClass == SyncDataClass.Encrypted)
                {
                    // Without a master key there is nothing to encrypt with, so nothing is uploaded rather
                    // than sending the names and titles in clear.
                    var key = _dataKey?.Invoke();
                    if (key is null || key.Length != 32) continue;

                    try
                    {
                        // A fresh nonce per upload means the envelope always differs; change detection used
                        // the plaintext above, so an unchanged list is still never re-sent.
                        var envelope = SyncEnvelopeCipher.EncryptString(
                            key, plain, path, SyncEnvelope.CurrentVersion);
                        json = JsonSerializer.Serialize(SyncKeyPublisher.EnvelopeNode(envelope));
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                    }
                }

                state.LastJson = plain;
                _queue.Enqueue(path, json, now);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LastError = $"{module.Id}: {ex.Message}";
                _log?.Invoke(LastError);
            }
        }
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        var entries = _queue.Snapshot();
        if (entries.Count == 0)
        {
            _queue.Save();
            return;
        }

        var changed = false;

        foreach (var entry in entries)
        {
            try
            {
                using var document = JsonDocument.Parse(entry.Json);
                await _rtdb.PatchAsync(entry.Path, document.RootElement, ct).ConfigureAwait(false);

                _queue.Remove(entry.Path);
                _usage.RecordUp(entry.Json.Length);
                _lastUpload = DateTimeOffset.UtcNow;
                LastError = string.Empty;
                changed = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
            {
                LastError = ex.Message;
                _log?.Invoke($"upload: {ex.Message}");
                break;
            }
        }

        _queue.Save();
        if (changed) RaiseStateChanged();
    }

    // ---------------------------------------------------------------- viewers

    private async Task WatchViewersAsync(CancellationToken ct)
    {
        var path = $"users/{_uid}/devices/{_deviceId}/viewers";

        try
        {
            await _rtdb.WatchAsync(path, OnViewerEvent, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            LastError = $"viewers: {ex.Message}";
        }
    }

    private void OnViewerEvent(RtdbEvent frame)
    {
        if (frame.Kind is not (RtdbEventKind.Put or RtdbEventKind.Patch)) return;
        if (!HasRecentHeartbeat(frame.Data)) return;

        _lastViewerSeen = DateTimeOffset.UtcNow;
    }

    /// <summary>A viewer node is <c>{ ts, ua, tab? }</c>; an empty removal must not count as a viewer.</summary>
    private static bool HasRecentHeartbeat(JsonElement? data)
    {
        if (data is not { } element) return false;

        if (element.ValueKind != JsonValueKind.Object) return false;

        if (TryGetTimestamp(element, out _)) return true;

        foreach (var child in element.EnumerateObject())
        {
            if (child.Value.ValueKind == JsonValueKind.Object && TryGetTimestamp(child.Value, out _)) return true;
        }

        return false;
    }

    private static bool TryGetTimestamp(JsonElement element, out long ts)
    {
        if (element.TryGetProperty("ts", out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out ts) && ts > 0)
        {
            return true;
        }

        ts = 0;
        return false;
    }

    // ---------------------------------------------------------------- helpers

    private string FullPath(string relative) => $"users/{_uid}/devices/{_deviceId}/{relative.Trim('/')}";

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private sealed class ModuleState
    {
        public DateTimeOffset LastCollected { get; set; }

        public string LastJson { get; set; } = string.Empty;
    }
}
