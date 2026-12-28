using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Commands;
using AppLock.Sync.Crypto;
using AppLock.Sync.Rtdb;

namespace AppLock.Tests.Sync;

/// <summary>
/// Milestone 5: the local command pipeline. Expiry, replay, tiers, proofs, step-up, rate limits,
/// class policy, the master switch, Pause, results, audit and the Island notification feed all run
/// against fakes, so none of this needs a network or a real lock.
/// </summary>
public sealed class SyncCommandTests
{
    private const string Device = "0123456789abcdef0123456789abcdef";
    private static readonly byte[] s_key = Enumerable.Repeat((byte)7, 32).ToArray();

    // ---------------------------------------------------------------- catalogue and envelope

    [Fact]
    public void Catalog_policy_can_raise_a_tier_but_never_lower_it()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);

        Assert.True(SyncCommandCatalog.TryGet("power.lock", out var definition));
        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, definition!));

        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 3;
        Assert.Equal(3, SyncCommandCatalog.EffectiveTier(settings, definition!));

        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 0;
        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, definition!));

        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 9;
        Assert.Equal(3, SyncCommandCatalog.EffectiveTier(settings, definition!));
    }

    [Fact]
    public void Remote_unlock_ships_at_the_step_up_tier_and_takes_no_payload()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);

        Assert.True(SyncCommandCatalog.TryGet("power.unlock", out var definition));
        Assert.Equal(3, SyncCommandCatalog.EffectiveTier(settings, definition!));
        Assert.Null(definition!.ValidatePayload(Parse("{}")));
        Assert.NotNull(definition.ValidatePayload(Parse("{\"force\":true}")));
    }

    [Fact]
    public void Ring_and_remote_capture_are_protected_and_take_no_payload()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);

        Assert.True(SyncCommandCatalog.TryGet("audio.ring", out var ring));
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(settings, ring!));
        Assert.Null(ring!.ValidatePayload(Parse("{}")));
        Assert.NotNull(ring.ValidatePayload(Parse("{\"seconds\":3}")));

        Assert.True(SyncCommandCatalog.TryGet("camera.capture", out var capture));
        Assert.Equal(3, SyncCommandCatalog.EffectiveTier(settings, capture!));
        Assert.Null(capture!.ValidatePayload(Parse("{}")));
        Assert.NotNull(capture.ValidatePayload(Parse("{\"camera\":1}")));
    }

    [Fact]
    public void Catalog_rejects_payloads_outside_the_schema()
    {
        Assert.True(SyncCommandCatalog.TryGet("display.brightness.set", out var brightness));

        Assert.Null(brightness!.ValidatePayload(Parse("{\"value\":40}")));
        Assert.NotNull(brightness.ValidatePayload(Parse("{\"value\":101}")));
        Assert.NotNull(brightness.ValidatePayload(Parse("{\"value\":40,\"extra\":1}")));
        Assert.NotNull(brightness.ValidatePayload(Parse("{\"value\":40.5}")));
        Assert.NotNull(brightness.ValidatePayload(Parse("[]")));

        Assert.True(SyncCommandCatalog.TryGet("power.lock", out var lockCommand));
        Assert.Null(lockCommand!.ValidatePayload(Parse("{}")));
        Assert.NotNull(lockCommand.ValidatePayload(Parse("{\"force\":true}")));
    }

    [Theory]
    [InlineData("{\"type\":\"power.lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"short\",\"tier\":1,\"session\":\"s\",\"status\":\"pending\"}")]
    [InlineData("{\"type\":\"power.lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":4,\"session\":\"s\",\"status\":\"pending\"}")]
    [InlineData("{\"type\":\"power.lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":1,\"session\":\"s\",\"status\":\"done\"}")]
    [InlineData("{\"type\":\"Power.Lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":1,\"session\":\"s\",\"status\":\"pending\"}")]
    [InlineData("{\"type\":\"power.lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":1,\"session\":\"s\",\"status\":\"pending\",\"payload\":\"[]\"}")]
    [InlineData("{\"type\":\"power.lock\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":1,\"session\":\"s\",\"status\":\"pending\",\"payload\":\"not json\"}")]
    public void Envelope_refuses_malformed_commands(string json)
    {
        Assert.False(SyncCommandEnvelope.TryParse("cmd_0001-abcdef", Parse(json), out var command, out _));
        Assert.Null(command);
    }

    [Theory]
    [InlineData("power.batterySaver.set")]
    [InlineData("audio.render.setVolume")]
    [InlineData("audio.capture.setVolume")]
    [InlineData("audio.app.setVolume")]
    public void Envelope_accepts_camel_case_type_segments(string type)
    {
        string json = $"{{\"type\":\"{type}\",\"createdAt\":1,\"expiresAt\":2,\"nonce\":\"BBBBBBBBBBBBBBBB\",\"tier\":1,\"session\":\"s\",\"status\":\"pending\"}}";

        Assert.True(SyncCommandEnvelope.TryParse("cmd_0001-abcdef", Parse(json), out var command, out var error), error);
        Assert.Equal(type, command!.Type);
    }

    // ---------------------------------------------------------------- pipeline

    [Fact]
    public async Task A_signed_in_command_runs_and_writes_a_result_and_audit()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);
        var completed = new List<SyncCommandCompleted>();
        processor.CommandCompleted += (_, e) => completed.Add(e);

        var id = "cmd_0001-abcdef";
        await processor.ProcessCommandAsync(id, Node(id, "power.lock"));

        Assert.Equal(1, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{id}", StringComparison.Ordinal) &&
                                          put.Json.Contains("\"ok\"", StringComparison.Ordinal));
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/audit/{id}", StringComparison.Ordinal));
        Assert.Contains(rtdb.Deletes, path => path.EndsWith($"/commands/{id}", StringComparison.Ordinal));

        var entry = Assert.Single(processor.Audit.Snapshot());
        Assert.Equal(SyncCommandStatus.Ok, entry.Status);
        Assert.Equal("power", entry.ClassId);

        var notice = Assert.Single(completed);
        Assert.Equal("Lock", notice.Label);
        Assert.False(notice.SecurityEvent);

        processor.Stop();
    }

    [Fact]
    public async Task A_replayed_command_is_dropped_without_running_again()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);

        var id = "cmd_replay-0001";
        await processor.ProcessCommandAsync(id, Node(id, "power.lock"));
        await processor.ProcessCommandAsync(id, Node(id, "power.lock"));

        Assert.Equal(1, executor.Calls);
        Assert.Single(processor.Audit.Snapshot());
        processor.Stop();
    }

    [Fact]
    public async Task A_command_delivered_twice_at_once_runs_once_and_keeps_one_result()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);

        var id = "cmd_duplicate-01";
        var node = Node(id, "power.lock");

        await Task.WhenAll(
            processor.ProcessCommandAsync(id, node),
            processor.ProcessCommandAsync(id, node));

        Assert.Equal(1, executor.Calls);
        Assert.Single(rtdb.Puts.Where(put => put.Path.EndsWith($"/results/{id}", StringComparison.Ordinal)));
        Assert.Single(processor.Audit.Snapshot());
        processor.Stop();
    }

    [Fact]
    public async Task A_small_forward_clock_skew_is_tolerated_but_a_large_one_is_refused()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);
        var now = DateTimeOffset.UtcNow;

        // Two minutes of tolerance: a command dated 30 s in the future still runs.
        var small = "cmd_skew-000001";
        await processor.ProcessCommandAsync(
            small,
            Node(small, "power.lock", createdAt: now.AddSeconds(30).ToUnixTimeMilliseconds(),
                expiresAt: now.AddMinutes(2).ToUnixTimeMilliseconds()));

        Assert.Equal(1, executor.Calls);

        // Beyond the limit, the PC clock cannot be trusted and the command must not run.
        var large = "cmd_skew-000002";
        await processor.ProcessCommandAsync(
            large,
            Node(large, "power.lock", createdAt: now.AddMinutes(5).ToUnixTimeMilliseconds(),
                expiresAt: now.AddMinutes(9).ToUnixTimeMilliseconds()));

        Assert.Equal(1, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{large}", StringComparison.Ordinal) &&
                                          put.Json.Contains("future", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task An_expired_command_is_reported_and_not_run()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);

        var now = DateTimeOffset.UtcNow;
        var id = "cmd_expired-0001";
        await processor.ProcessCommandAsync(
            id,
            Node(id, "power.lock", expiresAt: now.AddMinutes(-1).ToUnixTimeMilliseconds()));

        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{id}", StringComparison.Ordinal) &&
                                          put.Json.Contains("expired", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task A_command_from_the_future_or_with_a_long_lifetime_is_refused()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);
        var now = DateTimeOffset.UtcNow;

        var future = "cmd_future-0001";
        await processor.ProcessCommandAsync(
            future,
            Node(future, "power.lock", createdAt: now.AddMinutes(10).ToUnixTimeMilliseconds(),
                expiresAt: now.AddMinutes(11).ToUnixTimeMilliseconds()));

        var longLived = "cmd_longlived-01";
        await processor.ProcessCommandAsync(
            longLived,
            Node(longLived, "power.lock", createdAt: now.ToUnixTimeMilliseconds(),
                expiresAt: now.AddMinutes(30).ToUnixTimeMilliseconds()));

        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{future}", StringComparison.Ordinal) &&
                                          put.Json.Contains("future", StringComparison.Ordinal));
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{longLived}", StringComparison.Ordinal) &&
                                          put.Json.Contains("ten minutes", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task The_master_switch_and_pause_refuse_commands_without_running_them()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var settings = EnabledSettings();
        settings.RemoteControlEnabled = false;
        var processor = CreateProcessor(rtdb, executor, settings);

        await processor.ProcessCommandAsync("cmd_off-000001", Node("cmd_off-000001", "power.lock"));
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("Remote control is off", StringComparison.Ordinal));

        settings.RemoteControlEnabled = true;
        settings.RemotePaused = true;

        await processor.ProcessCommandAsync("cmd_paused-0001", Node("cmd_paused-0001", "power.lock"));

        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("paused", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task Unknown_types_and_disabled_classes_are_rejected()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var settings = EnabledSettings();
        var processor = CreateProcessor(rtdb, executor, settings);

        await processor.ProcessCommandAsync("cmd_unknown-001", Node("cmd_unknown-001", "power.reboot"));

        settings.Classes[SyncCommandCatalog.DisplayClass].Enabled = false;
        await processor.ProcessCommandAsync(
            "cmd_disabled-01",
            Node("cmd_disabled-01", "display.brightness.set", payload: "{\"value\":50}"));

        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("does not support", StringComparison.Ordinal));
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("turned off", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task A_raised_tier_requires_a_valid_proof()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var settings = EnabledSettings();
        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 2;
        var processor = CreateProcessor(rtdb, executor, settings);

        var missing = "cmd_noproof-001";
        await processor.ProcessCommandAsync(missing, Node(missing, "power.lock", tier: 2));
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("did not match", StringComparison.Ordinal));

        var signed = "cmd_signed-0001";
        var node = Node(signed, "power.lock", tier: 2);
        await processor.ProcessCommandAsync(signed, WithProof(node, signed, "power.lock", tier: 2));

        Assert.Equal(1, executor.Calls);
        processor.Stop();
    }

    [Fact]
    public async Task Five_failed_proofs_block_proof_commands_for_fifteen_minutes()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var settings = EnabledSettings();
        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 2;
        var processor = CreateProcessor(rtdb, executor, settings);

        for (var i = 0; i < 5; i++)
        {
            var id = $"cmd_fail-00000{i}";
            await processor.ProcessCommandAsync(id, Node(id, "power.lock", tier: 2, proof: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="));
        }

        Assert.Equal(0, executor.Calls);
        Assert.Contains(processor.Audit.Snapshot(), entry => entry.SecurityEvent);

        var valid = "cmd_valid-0001";
        var node = WithProof(Node(valid, "power.lock", tier: 2), valid, "power.lock", tier: 2);
        await processor.ProcessCommandAsync(valid, node);

        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{valid}", StringComparison.Ordinal) &&
                                          put.Json.Contains("blocked", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task A_step_up_command_needs_a_fresh_passphrase_entry()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var settings = EnabledSettings();
        settings.Classes[SyncCommandCatalog.PowerClass].MinTier = 3;
        var processor = CreateProcessor(rtdb, executor, settings);

        var now = DateTimeOffset.UtcNow;
        var stale = "cmd_stepup-0001";
        var staleNode = WithProof(
            Node(stale, "power.lock", tier: 3, stepUpAt: now.AddMinutes(-8).ToUnixTimeMilliseconds(),
                createdAt: now.ToUnixTimeMilliseconds()),
            stale, "power.lock", tier: 3, stepUpAt: now.AddMinutes(-8).ToUnixTimeMilliseconds(),
            createdAt: now.ToUnixTimeMilliseconds());

        await processor.ProcessCommandAsync(stale, staleNode);
        Assert.Equal(0, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Json.Contains("five minutes", StringComparison.Ordinal));

        var fresh = "cmd_stepup-0002";
        var freshNode = WithProof(
            Node(fresh, "power.lock", tier: 3, stepUpAt: now.AddMinutes(-1).ToUnixTimeMilliseconds()),
            fresh, "power.lock", tier: 3, stepUpAt: now.AddMinutes(-1).ToUnixTimeMilliseconds());

        await processor.ProcessCommandAsync(fresh, freshNode);
        Assert.Equal(1, executor.Calls);
        processor.Stop();
    }

    [Fact]
    public async Task Eleven_commands_in_one_minute_are_cut_off()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor();
        var processor = CreateProcessor(rtdb, executor);

        for (var i = 0; i < 10; i++)
        {
            var id = $"cmd_rate-0000{i}";
            await processor.ProcessCommandAsync(id, Node(id, "power.lock"));
        }

        var blocked = "cmd_rate-00010";
        await processor.ProcessCommandAsync(blocked, Node(blocked, "power.lock"));

        Assert.Equal(10, executor.Calls);
        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{blocked}", StringComparison.Ordinal) &&
                                          put.Json.Contains("Too many commands", StringComparison.Ordinal));
        processor.Stop();
    }

    [Fact]
    public async Task A_command_handed_back_by_an_executor_keeps_its_status()
    {
        var rtdb = new FakeRtdb();
        var executor = new FakeExecutor { Outcome = SyncCommandOutcome.Failed("No display on this PC accepted the change.") };
        var processor = CreateProcessor(rtdb, executor);

        var id = "cmd_failed-0001";
        await processor.ProcessCommandAsync(id, Node(id, "power.lock"));

        Assert.Contains(rtdb.Puts, put => put.Path.EndsWith($"/results/{id}", StringComparison.Ordinal) &&
                                          put.Json.Contains("\"failed\"", StringComparison.Ordinal));
        Assert.Equal(SyncCommandStatus.Failed, processor.Audit.Last!.Status);
        processor.Stop();
    }

    [Fact]
    public void Audit_keeps_two_hundred_entries_and_exports_csv()
    {
        var log = new CommandAuditLog();
        for (var i = 0; i < 205; i++)
        {
            log.Add(new SyncCommandAuditEntry(
                $"cmd_{i:0000}-aaaa", DateTimeOffset.UtcNow, "power.lock", "power", 1, "ok", "s", "Locked, \"fine\"", false));
        }

        var entries = log.Snapshot();
        Assert.Equal(CommandAuditLog.Capacity, entries.Count);
        Assert.Equal("cmd_0204-aaaa", entries[0].Id);

        var csv = log.ToCsv();
        Assert.StartsWith("time,type,tier,status,session,security,message", csv);
        Assert.Contains("\"Locked, \"\"fine\"\"\"", csv);
    }

    [Fact]
    public void Rate_limiter_forgets_old_failures()
    {
        var limiter = new CommandRateLimiter();
        var now = DateTimeOffset.UtcNow;

        for (var i = 0; i < 4; i++) Assert.False(limiter.RegisterFailedProof(now));
        Assert.True(limiter.RegisterFailedProof(now));
        Assert.True(limiter.IsLockedOut(now));
        Assert.False(limiter.IsLockedOut(now.AddMinutes(16)));
    }

    // ---------------------------------------------------------------- helpers

    private static SyncSettings EnabledSettings()
    {
        var settings = new SyncSettings { RemoteControlEnabled = true };
        SyncCommandCatalog.EnsureDefaults(settings);
        return settings;
    }

    private static CommandProcessor CreateProcessor(
        FakeRtdb rtdb,
        ICommandExecutor executor,
        SyncSettings? settings = null)
    {
        settings ??= EnabledSettings();

        var processors = new Dictionary<string, ICommandExecutor>(StringComparer.Ordinal)
        {
            [SyncCommandCatalog.PowerClass] = executor,
            [SyncCommandCatalog.DisplayClass] = executor,
            [SyncCommandCatalog.AudioClass] = executor,
        };

        var processor = new CommandProcessor(
            rtdb,
            () => settings,
            () => { },
            () => s_key,
            new ServerClock(),
            processors);

        processor.Start("uid", Device);
        return processor;
    }

    private static JsonElement Node(
        string cmdId,
        string type,
        string payload = "{}",
        int tier = 1,
        string? proof = null,
        long? stepUpAt = null,
        long? createdAt = null,
        long? expiresAt = null)
    {
        var now = DateTimeOffset.UtcNow;
        var values = new Dictionary<string, object?>
        {
            ["type"] = type,
            ["payload"] = payload,
            ["createdAt"] = createdAt ?? now.ToUnixTimeMilliseconds(),
            ["expiresAt"] = expiresAt ?? now.AddSeconds(60).ToUnixTimeMilliseconds(),
            ["nonce"] = "BBBBBBBBBBBBBBBB",
            ["tier"] = tier,
            ["session"] = "web-session-1",
            ["status"] = "pending",
        };

        if (proof is not null) values["proof"] = proof;
        if (stepUpAt is not null) values["stepUpAt"] = stepUpAt.Value;

        return Parse(JsonSerializer.Serialize(values));
    }

    /// <summary>Adds a proof computed over the parsed command, exactly like the web dashboard does.</summary>
    private static JsonElement WithProof(
        JsonElement node,
        string cmdId,
        string type,
        int tier = 1,
        long? stepUpAt = null,
        long? createdAt = null)
    {
        Assert.True(SyncCommandEnvelope.TryParse(cmdId, node, out var command, out var error), error);

        var input = new SyncCommandProofInput(
            Device,
            cmdId,
            type,
            command!.Payload,
            command.ExpiresAt,
            command.Nonce,
            command.Tier,
            command.StepUpAt);

        var proof = SyncCommandProof.Compute(s_key, input);

        var values = new Dictionary<string, object?>
        {
            ["type"] = command.Type,
            ["payload"] = payloadText(command.Payload),
            ["createdAt"] = command.CreatedAt,
            ["expiresAt"] = command.ExpiresAt,
            ["nonce"] = command.Nonce,
            ["tier"] = command.Tier,
            ["session"] = command.Session,
            ["status"] = "pending",
            ["proof"] = proof,
        };

        if (command.StepUpAt is not null) values["stepUpAt"] = command.StepUpAt.Value;

        _ = tier;
        _ = stepUpAt;
        _ = createdAt;
        return Parse(JsonSerializer.Serialize(values));
    }

    private static string payloadText(JsonElement payload)
        => CanonicalJson.Serialize(payload) is { Length: > 0 } text ? text : "{}";

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class FakeExecutor : ICommandExecutor
    {
        public int Calls { get; private set; }

        public SyncCommandOutcome Outcome { get; init; } = SyncCommandOutcome.Ok("Done.");

        public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FakeRtdb : IRtdbClient
    {
        public List<(string Path, string Json)> Puts { get; } = new();

        public List<string> Deletes { get; } = new();

        public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default)
            => Task.FromResult<JsonElement?>(null);

        public Task PutAsync(string path, object? value, CancellationToken ct = default)
        {
            Puts.Add((path, JsonSerializer.Serialize(value)));
            return Task.CompletedTask;
        }

        public Task PatchAsync(string path, object value, CancellationToken ct = default)
        {
            Puts.Add((path, JsonSerializer.Serialize(value)));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken ct = default)
        {
            Deletes.Add(path);
            return Task.CompletedTask;
        }

        public Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default)
            => Task.Delay(Timeout.Infinite, ct);
    }
}
