using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AppLock.Models;
using AppLock.Sync.Crypto;
using AppLock.Sync.Devices;
using AppLock.Sync.Rtdb;

namespace AppLock.Tests.Sync;

/// <summary>
/// The milestone-3 transport: SSE frames, the local tree, the server clock, the REST client's URLs and
/// reconnects, and the device registration/presence writes. No network is used.
/// </summary>
public sealed class SyncRtdbTests
{
    // ---------------------------------------------------------------- SSE parser

    [Fact]
    public void Sse_parser_reads_put_patch_and_keep_alive()
    {
        var parser = new SseParser();

        var events = parser.Feed(
            "event: put\n" +
            "data: {\"path\":\"/users/u/devices/d/presence\",\"data\":{\"online\":true}}\n" +
            "\n" +
            "event: patch\n" +
            "data: {\"path\":\"/users/u\",\"data\":{\"devices\":null}}\n" +
            "\n" +
            "event: keep-alive\n" +
            "data: null\n" +
            "\n");

        Assert.Equal(3, events.Count);
        Assert.Equal(RtdbEventKind.Put, events[0].Kind);
        Assert.Equal("/users/u/devices/d/presence", events[0].Path);
        Assert.True(events[0].Data!.Value.GetProperty("online").GetBoolean());
        Assert.Equal(RtdbEventKind.Patch, events[1].Kind);
        Assert.Equal(RtdbEventKind.KeepAlive, events[2].Kind);
    }

    [Fact]
    public void Sse_parser_handles_frames_split_across_chunks()
    {
        var parser = new SseParser();

        Assert.Empty(parser.Feed("event: pu"));
        Assert.Empty(parser.Feed("t\ndata: {\"path\":\"/a\",\"da"));
        var events = parser.Feed("ta\":{\"b\":1}}\n\n");

        var frame = Assert.Single(events);
        Assert.Equal(RtdbEventKind.Put, frame.Kind);
        Assert.Equal("/a", frame.Path);
        Assert.Equal(1, frame.Data!.Value.GetProperty("b").GetInt32());
    }

    [Fact]
    public void Sse_parser_reads_cancel_and_auth_revoked()
    {
        var parser = new SseParser();

        var events = parser.Feed(
            "event: cancel\ndata: {\"path\":\"/users/u\"}\n\n" +
            "event: auth_revoked\ndata: expired\n\n");

        Assert.Equal(RtdbEventKind.Cancel, events[0].Kind);
        Assert.Equal("/users/u", events[0].Path);
        Assert.Equal(RtdbEventKind.AuthRevoked, events[1].Kind);
    }

    [Fact]
    public void Sse_parser_skips_malformed_frames()
    {
        var parser = new SseParser();

        var events = parser.Feed("event: put\ndata: {not json}\n\nevent: unknown\ndata: {}\n\n");

        Assert.Empty(events);
    }

    // ---------------------------------------------------------------- local tree

    [Fact]
    public void Tree_puts_replace_and_patches_merge()
    {
        var tree = new RtdbTree();

        tree.Apply(Frame(RtdbEventKind.Put, "/devices/d", "{\"online\":true,\"nested\":{\"a\":1,\"b\":2}}"));
        tree.Apply(Frame(RtdbEventKind.Patch, "/devices/d", "{\"nested\":{\"b\":3,\"c\":4}}"));

        using var document = JsonDocument.Parse(tree.ToJsonString());
        var device = document.RootElement.GetProperty("devices").GetProperty("d");

        Assert.True(device.GetProperty("online").GetBoolean());
        Assert.Equal(1, device.GetProperty("nested").GetProperty("a").GetInt32());
        Assert.Equal(3, device.GetProperty("nested").GetProperty("b").GetInt32());
        Assert.Equal(4, device.GetProperty("nested").GetProperty("c").GetInt32());
    }

    [Fact]
    public void Tree_cancel_removes_a_subtree()
    {
        var tree = new RtdbTree();

        tree.Apply(Frame(RtdbEventKind.Put, "/users/u/devices/d/presence", "{\"online\":true}"));
        tree.Apply(Frame(RtdbEventKind.Cancel, "/users/u/devices/d", null));

        Assert.Null(tree.Get("/users/u/devices/d"));
        Assert.NotNull(tree.Get("/users"));
    }

    // ---------------------------------------------------------------- server clock

    [Fact]
    public void Server_clock_uses_the_midpoint_of_the_round_trip()
    {
        var clock = new ServerClock();
        const long send = 1_790_000_000_000;
        const long receive = send + 200;
        const long server = send + 100 + 5_000; // server is 5 s ahead, sampled at the midpoint

        Assert.True(clock.Observe(server, send, receive));
        Assert.True(clock.IsSynchronized);
        Assert.InRange(clock.Offset.TotalMilliseconds, 4_999, 5_001);
        Assert.False(clock.HasLargeSkew);
    }

    [Fact]
    public void Server_clock_prefers_the_fastest_sample()
    {
        var clock = new ServerClock();
        const long send = 1_790_000_000_000;

        clock.Observe(send + 4_900, send, send + 200);   // 200 ms round trip
        clock.Observe(send + 3_950, send, send + 100);   // 100 ms round trip, better
        Assert.InRange(clock.Offset.TotalMilliseconds, 3_899, 3_901);

        clock.Observe(send + 9_000, send, send + 800);   // 800 ms round trip, worse
        Assert.InRange(clock.Offset.TotalMilliseconds, 3_899, 3_901);
    }

    [Fact]
    public void Server_clock_reports_large_skew_and_rejects_bad_samples()
    {
        var clock = new ServerClock();
        const long send = 1_790_000_000_000;

        Assert.False(clock.Observe(0, send, send + 100));
        Assert.False(clock.Observe(send, send + 100, send)); // receive before send
        Assert.False(clock.HasLargeSkew);

        clock.Observe(send + 6 * 60_000, send, send + 100);
        Assert.True(clock.HasLargeSkew);

        clock.Reset();
        Assert.False(clock.IsSynchronized);
        Assert.Equal(TimeSpan.Zero, clock.Offset);
    }

    // ---------------------------------------------------------------- REST client

    [Fact]
    public async Task Rtdb_client_builds_auth_urls_and_writes_json()
    {
        var handler = new RecordingHandler(_ => Json(HttpStatusCode.OK, "{}"));
        using var http = new HttpClient(handler);
        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("id-token"),
            http);

        await client.PutAsync("/users/u/devices/d/presence", new { online = true, lastSeen = new Dictionary<string, object> { [".sv"] = "timestamp" } });
        await client.PatchAsync("users/u/devices/d/meta", new { app = "1.0" });
        await client.DeleteAsync("/users/u/devices/d");
        _ = await client.GetAsync("/users/u/devices/d/presence");

        Assert.Equal(
            "https://demo.firebaseio.com/users/u/devices/d/presence.json?auth=id-token",
            handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal(HttpMethod.Put, handler.Requests[0].Method);
        Assert.Contains("\".sv\":\"timestamp\"", handler.Requests[0].Body);

        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal(
            "https://demo.firebaseio.com/users/u/devices/d/meta.json?auth=id-token",
            handler.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(HttpMethod.Delete, handler.Requests[2].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[3].Method);
    }

    [Fact]
    public void Rtdb_client_keeps_the_emulator_namespace_in_the_query()
    {
        using var http = new HttpClient(new RecordingHandler(_ => Json(HttpStatusCode.OK, "{}")));
        using var client = new RtdbClient(
            new Uri("http://127.0.0.1:9000/?ns=demo-applock"),
            _ => Task.FromResult("tok"),
            http);

        var uri = client.BuildUri("/users/u/devices/d/presence", "tok");

        Assert.Equal("http", uri.Scheme);
        Assert.Equal(9000, uri.Port);
        Assert.Equal("/users/u/devices/d/presence.json", uri.AbsolutePath);
        Assert.Contains("ns=demo-applock", uri.Query);
        Assert.Contains("auth=tok", uri.Query);
    }

    [Fact]
    public async Task Rtdb_client_reconnects_after_the_stream_ends()
    {
        const string frames =
            "event: put\ndata: {\"path\":\"/a\",\"data\":{\"online\":true}}\n\n" +
            "event: keep-alive\ndata: null\n\n";

        var handler = new RecordingHandler(_ => Sse(frames));
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource();
        var received = new List<RtdbEvent>();
        var delays = 0;

        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("tok"),
            http,
            delay: (_, _) =>
            {
                if (++delays >= 2) cts.Cancel();
                return Task.CompletedTask;
            });

        await client.WatchAsync("/users/u/devices/d/commands", received.Add, cts.Token);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(RtdbClient.EventStreamAccept, request.Accept));
        Assert.Equal(4, received.Count);
        Assert.Equal(RtdbEventKind.Put, received[0].Kind);
        Assert.Equal(RtdbEventKind.KeepAlive, received[1].Kind);
    }

    [Fact]
    public async Task Rtdb_client_reports_auth_failures_clearly()
    {
        var handler = new RecordingHandler(_ => Json(HttpStatusCode.Unauthorized, "{\"error\":\"no\"}"));
        using var http = new HttpClient(handler);
        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("tok"),
            http);

        var error = await Assert.ThrowsAsync<RtdbException>(() => client.GetAsync("/users/u/devices/d"));
        Assert.Equal(401, error.StatusCode);
        Assert.Contains("refused", error.Message);
    }

    [Fact]
    public async Task Rtdb_client_refreshes_after_a_rejected_token_and_retries_once()
    {
        var token = "old";
        var refreshed = 0;

        var handler = new RecordingHandler(request =>
            request.RequestUri!.Query.Contains("auth=new", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, "{\"ok\":true}")
                : Json(HttpStatusCode.Unauthorized, "{\"error\":\"expired\"}"));

        using var http = new HttpClient(handler);
        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult(token),
            http,
            refreshToken: _ =>
            {
                refreshed++;
                token = "new";
                return Task.CompletedTask;
            });

        var result = await client.GetAsync("/users/u/devices/d");

        Assert.Equal(1, refreshed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.NotNull(result);
        Assert.True(result!.Value.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Rtdb_client_gives_up_when_the_refreshed_token_is_rejected_too()
    {
        var handler = new RecordingHandler(_ => Json(HttpStatusCode.Unauthorized, "{\"error\":\"no\"}"));
        using var http = new HttpClient(handler);
        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("tok"),
            http,
            refreshToken: _ => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<RtdbException>(
            () => client.PutAsync("/users/u/devices/d/presence", new { online = true }));

        Assert.Equal(401, error.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Rtdb_client_reports_downloaded_bytes_to_the_usage_counter()
    {
        const string body = "{\"percent\":42}";
        var handler = new RecordingHandler(_ => Json(HttpStatusCode.OK, body));
        using var http = new HttpClient(handler);
        var received = 0L;

        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("tok"),
            http,
            bytesReceived: bytes => received += bytes);

        await client.GetAsync("/users/u/devices/d/live/battery");

        Assert.Equal(Encoding.UTF8.GetByteCount(body), received);
    }

    [Fact]
    public async Task Rtdb_client_refreshes_a_revoked_stream_token_before_reconnecting()
    {
        var token = "old";
        var refreshed = 0;
        var received = new List<RtdbEvent>();

        var handler = new RecordingHandler(request =>
            request.RequestUri!.Query.Contains("auth=new", StringComparison.Ordinal)
                ? Sse("event: put\ndata: {\"path\":\"/users/u\",\"data\":{\"n\":1}}\n\n")
                : Sse("event: auth_revoked\ndata: expired\n\n"));

        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource();

        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult(token),
            http,
            delay: (_, _) =>
            {
                // Stop once the refreshed stream has delivered a frame.
                if (received.Count > 0) cts.Cancel();
                return Task.CompletedTask;
            },
            refreshToken: _ =>
            {
                refreshed++;
                token = "new";
                return Task.CompletedTask;
            });

        await client.WatchAsync("/users/u/devices/d", received.Add, cts.Token);

        Assert.Equal(1, refreshed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(received);
    }

    [Fact]
    public async Task Rtdb_client_reports_a_revoked_stream_token()
    {
        var handler = new RecordingHandler(_ => Sse("event: auth_revoked\ndata: expired\n\n"));
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource();
        var refreshed = 0;

        using var client = new RtdbClient(
            new Uri("https://demo.firebaseio.com/"),
            _ => Task.FromResult("tok"),
            http,
            delay: (_, _) =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
            onAuthRevoked: () =>
            {
                refreshed++;
                return Task.CompletedTask;
            });

        await client.WatchAsync("/users/u/devices/d", _ => { }, cts.Token);

        Assert.Equal(1, refreshed);
    }

    // ---------------------------------------------------------------- device service

    [Fact]
    public async Task Device_service_registers_meta_and_presence()
    {
        var rtdb = new FakeRtdb();
        var settings = new SyncSettings();
        var saved = 0;

        await using var service = new SyncDeviceService(
            rtdb,
            settings,
            () => saved++,
            nameCipher: (_, _) => new SyncEnvelope(1, "bm9uY2U=", "Y2lwaGVy"));

        const string uid = "alice-uid";
        await service.RegisterAsync(uid);

        Assert.Equal(32, settings.DeviceId.Length);
        Assert.True(service.IsRegistered);
        Assert.Equal(settings.DeviceId[..8], service.DeviceIdShort);

        var meta = rtdb.Writes.Single(write => write.Path == SyncDeviceService.MetaPath(uid, settings.DeviceId));
        using var metaJson = JsonDocument.Parse(meta.Body!);
        var root = metaJson.RootElement;

        Assert.Equal("windows", root.GetProperty("platform").GetString());
        Assert.Equal("timestamp", root.GetProperty("createdAt").GetProperty(".sv").GetString());
        Assert.Equal("Y2lwaGVy", root.GetProperty("nameEnc").GetProperty("c").GetString());

        var presence = rtdb.Writes.Last(write => write.Path == SyncDeviceService.PresencePath(uid, settings.DeviceId));
        var presenceBody = presence.Body ?? string.Empty;
        Assert.Contains("\"online\":true", presenceBody);
        Assert.Contains("\".sv\":\"timestamp\"", presenceBody);
        Assert.True(saved >= 1);
    }

    [Fact]
    public async Task Device_service_unlink_clears_the_device()
    {
        var rtdb = new FakeRtdb();
        var settings = new SyncSettings();
        await using var service = new SyncDeviceService(rtdb, settings, () => { });

        const string uid = "alice-uid";
        await service.RegisterAsync(uid);
        var deviceId = settings.DeviceId;

        await service.UnlinkAsync(uid);

        Assert.False(service.IsRegistered);
        Assert.Empty(settings.DeviceId);
        Assert.Empty(service.DeviceIdShort);
        Assert.Contains(rtdb.Writes, write => write.Method == "DELETE" && write.Path == SyncDeviceService.DevicePath(uid, deviceId));
        Assert.Contains(rtdb.Writes, write =>
            write.Method == "PUT" &&
            write.Path == SyncDeviceService.PresencePath(uid, deviceId) &&
            (write.Body ?? string.Empty).Contains("\"online\":false", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Device_service_heartbeat_needs_a_registered_device()
    {
        var rtdb = new FakeRtdb();
        var settings = new SyncSettings();
        await using var service = new SyncDeviceService(rtdb, settings, () => { });

        await service.HeartbeatAsync("alice-uid");

        Assert.Empty(rtdb.Writes);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void Device_service_creates_a_stable_random_id()
    {
        var settings = new SyncSettings();
        var service = new SyncDeviceService(new FakeRtdb(), settings, () => { });

        var first = service.EnsureDeviceId();

        Assert.Matches("^[0-9a-f]{32}$", first);
        Assert.Equal(first, service.EnsureDeviceId());
        Assert.False(string.IsNullOrWhiteSpace(settings.DeviceName));
    }

    // ---------------------------------------------------------------- helpers

    private static RtdbEvent Frame(RtdbEventKind kind, string path, string? json)
    {
        if (json is null) return new RtdbEvent(kind, path, null);

        using var document = JsonDocument.Parse(json);
        return new RtdbEvent(kind, path, document.RootElement.Clone());
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Sse(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };

    private sealed record RecordedRequest(HttpMethod Method, Uri Uri, string Body, string? Accept);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                body,
                request.Headers.Accept.ToString()));

            return _respond(request);
        }
    }

    private sealed record RecordedWrite(string Method, string Path, string? Body);

    private sealed class FakeRtdb : IRtdbClient
    {
        public List<RecordedWrite> Writes { get; } = new();

        public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default)
            => Task.FromResult<JsonElement?>(null);

        public Task PutAsync(string path, object? value, CancellationToken ct = default)
        {
            Writes.Add(new RecordedWrite("PUT", path, value is null ? null : JsonSerializer.Serialize(value)));
            return Task.CompletedTask;
        }

        public Task PatchAsync(string path, object value, CancellationToken ct = default)
        {
            Writes.Add(new RecordedWrite("PATCH", path, JsonSerializer.Serialize(value)));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken ct = default)
        {
            Writes.Add(new RecordedWrite("DELETE", path, null));
            return Task.CompletedTask;
        }

        public Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
