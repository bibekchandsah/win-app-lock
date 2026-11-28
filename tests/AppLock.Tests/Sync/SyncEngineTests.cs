using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Engine;
using AppLock.Sync.Rtdb;

namespace AppLock.Tests.Sync;

/// <summary>
/// The milestone-4 engine: change-only uploads, viewer-aware cadence, the persisted 5 MB queue and the
/// daily byte counter. Everything runs against fakes with a 40 ms tick.
/// </summary>
public sealed class SyncEngineTests
{
    // ---------------------------------------------------------------- upload queue

    [Fact]
    public void Queue_replaces_a_category_instead_of_piling_up()
    {
        var queue = new UploadQueue();

        queue.Enqueue("/live/battery", "{\"percent\":10}", DateTimeOffset.UtcNow);
        queue.Enqueue("/live/battery", "{\"percent\":20}", DateTimeOffset.UtcNow);
        queue.Enqueue("/live/perf", "{\"cpu\":5}", DateTimeOffset.UtcNow);

        Assert.Equal(2, queue.Count);
        Assert.Equal(
            "{\"percent\":20}",
            queue.Snapshot().Single(entry => entry.Path == "/live/battery").Json);
    }

    [Fact]
    public void Queue_drops_the_oldest_entries_above_five_megabytes()
    {
        var queue = new UploadQueue();
        var now = DateTimeOffset.UtcNow;
        var big = new string('a', 1_000_000);

        for (var i = 0; i < 7; i++)
        {
            queue.Enqueue($"/live/{i}", big, now.AddSeconds(i));
        }

        Assert.True(queue.Bytes <= UploadQueue.MaxBytes);
        Assert.Equal(5, queue.Count);
        Assert.DoesNotContain(queue.Snapshot(), entry => entry.Path == "/live/0");
        Assert.Contains(queue.Snapshot(), entry => entry.Path == "/live/6");
    }

    [Fact]
    public void Queue_survives_a_save_and_load_round_trip()
    {
        var file = TempFile();
        try
        {
            var queue = new UploadQueue(file);
            queue.Enqueue("/live/audio", "{\"volume\":42}", DateTimeOffset.UtcNow);
            queue.Save();

            var restored = new UploadQueue(file);
            restored.Load();

            Assert.Equal(1, restored.Count);
            Assert.Equal("{\"volume\":42}", restored.Snapshot()[0].Json);
        }
        finally
        {
            Delete(file);
        }
    }

    // ---------------------------------------------------------------- data usage

    [Fact]
    public void Usage_counts_both_directions_and_resets_at_midnight()
    {
        var day = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var usage = new DataUsage(null, () => day);

        usage.RecordUp(1_500);
        usage.RecordDown(500);

        Assert.Equal(2_000, usage.BytesToday);
        Assert.Equal("2.0 KB", usage.FormattedToday);

        day = day.AddDays(1);
        Assert.Equal(0, usage.BytesToday);
        Assert.Equal("0 B", usage.FormattedToday);
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(999, "999 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1_572_864, "1.5 MB")]
    public void Usage_formats_readable_sizes(long bytes, string expected)
        => Assert.Equal(expected, DataUsage.Format(bytes));

    // ---------------------------------------------------------------- engine

    [Fact]
    public async Task Engine_uploads_only_what_changed()
    {
        var rtdb = new FakeRtdb();
        var module = new FakeModule { Id = SyncCategories.Battery, Path = "live/battery" };
        var engine = CreateEngine(rtdb, module);

        engine.Start("uid", "dev");
        await WaitUntilAsync(() => rtdb.Writes.Count >= 1);

        var writes = rtdb.Writes.Count;
        await Task.Delay(200);

        Assert.Equal(writes, rtdb.Writes.Count);
        Assert.All(rtdb.Writes, write => Assert.Equal("users/uid/devices/dev/live/battery", write.Path));

        engine.Stop();
    }

    [Fact]
    public async Task Engine_sends_a_new_value_after_the_state_changes()
    {
        var rtdb = new FakeRtdb();
        var module = new FakeModule { Id = SyncCategories.Battery, Path = "live/battery" };
        var engine = CreateEngine(rtdb, module);

        engine.Start("uid", "dev");
        await WaitUntilAsync(() => rtdb.Writes.Count >= 1);

        module.Payload = () => new { percent = 64 };
        await WaitUntilAsync(() => rtdb.Writes.Count >= 2);

        Assert.Contains("64", rtdb.Writes[^1].Json);
        engine.Stop();
    }

    [Fact]
    public async Task Engine_never_sends_perf_without_a_viewer()
    {
        var rtdb = new FakeRtdb();
        var perf = new FakeModule
        {
            Id = SyncCategories.Perf,
            Path = "live/perf",
            RequiresViewer = true,
            SlowInterval = TimeSpan.Zero,
        };
        var engine = CreateEngine(rtdb, perf);

        engine.Start("uid", "dev");
        await Task.Delay(250);

        Assert.Empty(rtdb.Writes);
        Assert.False(engine.HasViewer);

        rtdb.EmitViewer();
        await WaitUntilAsync(() => rtdb.Writes.Count >= 1);

        Assert.True(engine.HasViewer);
        engine.Stop();
    }

    [Fact]
    public async Task Engine_skips_a_category_that_is_switched_off()
    {
        var rtdb = new FakeRtdb();
        var module = new FakeModule { Id = SyncCategories.Radios, Path = "live/radios" };
        var settings = new SyncSettings();
        SyncCategories.SetEnabled(settings, SyncCategories.Radios, false);

        var engine = CreateEngine(rtdb, module, settings);
        engine.Start("uid", "dev");
        await Task.Delay(250);

        Assert.Empty(rtdb.Writes);
        engine.Stop();
    }

    [Fact]
    public async Task Engine_keeps_an_offline_upload_queued_and_flushes_it_later()
    {
        var rtdb = new FakeRtdb { Online = false };
        var file = TempFile();
        try
        {
            var module = new FakeModule { Id = SyncCategories.Battery, Path = "live/battery" };
            var engine = CreateEngine(rtdb, module, queue: new UploadQueue(file));

            engine.Start("uid", "dev");
            await WaitUntilAsync(() => engine.QueueDepth >= 1 && engine.LastError.Length > 0 && File.Exists(file));

            Assert.True(engine.QueueDepth >= 1);
            Assert.NotEmpty(engine.LastError);
            Assert.True(File.Exists(file));

            rtdb.Online = true;
            await WaitUntilAsync(() => rtdb.Writes.Count >= 1 && engine.QueueDepth == 0);

            Assert.True(engine.BytesToday > 0);
            engine.Stop();
        }
        finally
        {
            Delete(file);
        }
    }

    [Fact]
    public async Task Engine_sync_now_collects_without_waiting_for_a_viewer()
    {
        var rtdb = new FakeRtdb();
        var module = new FakeModule { Id = SyncCategories.Display, Path = "live/display" };
        var engine = CreateEngine(rtdb, module);

        engine.Start("uid", "dev");
        await WaitUntilAsync(() => rtdb.Writes.Count >= 1);
        var before = rtdb.Writes.Count;

        module.Payload = () => new { brightness = 55 };
        await engine.SyncNowAsync();

        Assert.True(rtdb.Writes.Count > before);
        Assert.Contains("55", rtdb.Writes[^1].Json);
        engine.Stop();
    }

    // ---------------------------------------------------------------- helpers

    private static SyncEngine CreateEngine(
        FakeRtdb rtdb,
        ISyncModule module,
        SyncSettings? settings = null,
        UploadQueue? queue = null)
    {
        settings ??= new SyncSettings();
        if (!settings.Categories.ContainsKey(module.Id))
        {
            SyncCategories.SetEnabled(settings, module.Id, true);
        }

        return new SyncEngine(
            rtdb,
            () => settings,
            new[] { module },
            queue ?? new UploadQueue(),
            new DataUsage(),
            tick: TimeSpan.FromMilliseconds(40));
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 4_000)
    {
        var started = Environment.TickCount64;

        while (Environment.TickCount64 - started < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }

        return condition();
    }

    private static string TempFile()
        => Path.Combine(Path.GetTempPath(), "applock-sync-tests", $"{Guid.NewGuid():N}.json");

    private static void Delete(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (IOException)
        {
            // A leftover temp file never fails a test result.
        }
    }

    private sealed class FakeModule : ISyncModule
    {
        public string Id { get; init; } = SyncCategories.Battery;

        public string Path { get; init; } = "live/battery";

        public SyncDataClass DataClass => SyncDataClass.Plain;

        public SyncCadence Cadence => SyncCadence.OnChange;

        public bool RequiresViewer { get; init; }

        public TimeSpan FastInterval { get; init; } = TimeSpan.FromMilliseconds(20);

        public TimeSpan SlowInterval { get; init; } = TimeSpan.FromMilliseconds(20);

        public Func<object?> Payload { get; set; } = () => new { percent = 42 };

        public Task<object?> CollectAsync(CancellationToken ct) => Task.FromResult(Payload());
    }

    private sealed class FakeRtdb : IRtdbClient
    {
        private Action<RtdbEvent>? _onViewer;

        public bool Online { get; set; } = true;

        public List<(string Path, string Json)> Writes { get; } = new();

        public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default)
            => Task.FromResult<JsonElement?>(null);

        public Task PutAsync(string path, object? value, CancellationToken ct = default)
            => PatchAsync(path, value!, ct);

        public Task PatchAsync(string path, object value, CancellationToken ct = default)
        {
            if (!Online) throw new RtdbException("offline");

            Writes.Add((path, JsonSerializer.Serialize(value)));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default)
        {
            _onViewer = onEvent;
            return Task.Delay(Timeout.Infinite, ct);
        }

        public void EmitViewer()
        {
            using var document = JsonDocument.Parse("{\"ts\":1790000000000,\"ua\":\"test\"}");
            _onViewer?.Invoke(new RtdbEvent(RtdbEventKind.Put, "/viewers/s1", document.RootElement.Clone()));
        }
    }
}
