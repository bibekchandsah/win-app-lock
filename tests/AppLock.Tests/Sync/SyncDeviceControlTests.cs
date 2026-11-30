using System;
using System.Collections.Generic;
using System.Text.Json;
using AppLock.Models;
using AppLock.Sync.Commands;
using AppLock.Sync.Power;

namespace AppLock.Tests.Sync;

/// <summary>
/// Milestone 6: the device-control catalogue, the two payload-dependent tiers, the offline Wi-Fi schedule
/// and the restart/shutdown cancel window. Everything here is pure logic, so nothing is switched off.
/// </summary>
public sealed class SyncDeviceControlTests
{
    // ---------------------------------------------------------------- catalogue

    [Fact]
    public void Every_device_class_has_a_shipped_policy()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);

        foreach (var item in SyncCommandCatalog.Classes)
        {
            Assert.True(settings.Classes.ContainsKey(item.Id), item.Id);
            Assert.Equal((int)item.ShippedTier, settings.Classes[item.Id].MinTier);
        }
    }

    [Fact]
    public void Risky_commands_ship_at_the_tier_the_spec_requires()
    {
        Assert.True(SyncCommandCatalog.TryGet("power.restart", out var restart));
        Assert.Equal(SyncCommandTier.StepUp, restart!.ShippedTier);

        Assert.True(SyncCommandCatalog.TryGet("power.shutdown", out var shutdown));
        Assert.Equal(SyncCommandTier.StepUp, shutdown!.ShippedTier);

        Assert.True(SyncCommandCatalog.TryGet("radio.wifi.set", out var wifi));
        Assert.Equal(SyncCommandTier.Proof, wifi!.ShippedTier);

        Assert.True(SyncCommandCatalog.TryGet("input.keyboard.set", out var keyboard));
        Assert.Equal(SyncCommandTier.Proof, keyboard!.ShippedTier);
    }

    [Fact]
    public void Unmuting_and_unlocking_cost_more_than_muting_and_locking()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);

        Assert.True(SyncCommandCatalog.TryGet("audio.capture.mute", out var mute));
        Assert.True(SyncCommandCatalog.TryGet("audio.capture.lock", out var micLock));

        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, mute!, Parse("{\"muted\":true}")));
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(settings, mute!, Parse("{\"muted\":false}")));
        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, micLock!, Parse("{\"locked\":true}")));
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(settings, micLock!, Parse("{\"locked\":false}")));
    }

    [Fact]
    public void The_owner_can_raise_but_never_lower_a_payload_tier()
    {
        var settings = new SyncSettings();
        SyncCommandCatalog.EnsureDefaults(settings);
        SyncCommandCatalog.TryGet("audio.capture.mute", out var mute);

        settings.Classes[SyncCommandCatalog.MicrophoneClass].MinTier = 3;
        Assert.Equal(3, SyncCommandCatalog.EffectiveTier(settings, mute!, Parse("{\"muted\":true}")));

        settings.Classes[SyncCommandCatalog.MicrophoneClass].MinTier = 0;
        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, mute!, Parse("{\"muted\":true}")));
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(settings, mute!, Parse("{\"muted\":false}")));
    }

    [Fact]
    public void Radio_and_keyboard_payloads_are_bounded()
    {
        Assert.True(SyncCommandCatalog.TryGet("radio.wifi.set", out var wifi));
        Assert.Null(wifi!.ValidatePayload(Parse("{\"on\":false}")));
        Assert.Null(wifi.ValidatePayload(Parse("{\"on\":true,\"restoreMinutes\":30}")));
        Assert.NotNull(wifi.ValidatePayload(Parse("{\"on\":false,\"restoreMinutes\":0}")));
        Assert.NotNull(wifi.ValidatePayload(Parse("{\"on\":false,\"restoreMinutes\":721}")));
        Assert.NotNull(wifi.ValidatePayload(Parse("{\"on\":\"false\"}")));
        Assert.NotNull(wifi.ValidatePayload(Parse("{\"on\":true,\"extra\":1}")));
        Assert.NotNull(wifi.ValidatePayload(Parse("{}")));

        Assert.True(SyncCommandCatalog.TryGet("input.keyboard.set", out var keyboard));
        Assert.Null(keyboard!.ValidatePayload(Parse("{\"enabled\":false}")));
        Assert.Null(keyboard.ValidatePayload(Parse("{\"enabled\":false,\"autoEnableMinutes\":15}")));
        Assert.NotNull(keyboard.ValidatePayload(Parse("{\"enabled\":false,\"autoEnableMinutes\":0}")));
        Assert.NotNull(keyboard.ValidatePayload(Parse("{\"enabled\":false,\"autoEnableMinutes\":1441}")));
    }

    [Fact]
    public void A_wifi_schedule_payload_needs_seven_flags_and_real_times()
    {
        Assert.True(SyncCommandCatalog.TryGet("schedule.wifi.set", out var schedule));

        Assert.Null(schedule!.ValidatePayload(Parse(
            "{\"blocks\":[{\"days\":[true,true,true,true,true,false,false],\"offTime\":\"23:00\",\"onTime\":\"07:00\"}]}")));

        Assert.Null(schedule.ValidatePayload(Parse("{\"blocks\":[]}")));

        Assert.NotNull(schedule.ValidatePayload(Parse(
            "{\"blocks\":[{\"days\":[true,true,true],\"offTime\":\"23:00\",\"onTime\":\"07:00\"}]}")));

        Assert.NotNull(schedule.ValidatePayload(Parse(
            "{\"blocks\":[{\"days\":[true,true,true,true,true,false,false],\"offTime\":\"24:00\",\"onTime\":\"07:00\"}]}")));

        Assert.NotNull(schedule.ValidatePayload(Parse(
            "{\"blocks\":[{\"days\":[true,true,true,true,true,false,false],\"offTime\":\"23:00\",\"onTime\":\"7:00\"}]}")));

        Assert.NotNull(schedule.ValidatePayload(Parse("{\"blocks\":\"none\"}")));
    }

    [Fact]
    public void A_device_id_payload_rejects_empty_and_oversized_ids()
    {
        Assert.True(SyncCommandCatalog.TryGet("audio.capture.setDefault", out var setDefault));

        Assert.Null(setDefault!.ValidatePayload(Parse("{\"deviceId\":\"{0.0.1.00000000}.{abc}\"}")));
        Assert.NotNull(setDefault.ValidatePayload(Parse("{\"deviceId\":\"\"}")));
        Assert.NotNull(setDefault.ValidatePayload(Parse("{\"deviceId\":42}")));
        Assert.NotNull(setDefault.ValidatePayload(Parse("{}")));
    }

    [Fact]
    public void Mixer_commands_require_a_session_id_and_a_bounded_value()
    {
        Assert.True(SyncCommandCatalog.TryGet("audio.app.setVolume", out var setVolume));
        Assert.True(SyncCommandCatalog.TryGet("audio.app.mute", out var mute));

        Assert.Null(setVolume!.ValidatePayload(Parse("{\"id\":\"chrome.exe|0|1234\",\"value\":40}")));
        Assert.Null(setVolume.ValidatePayload(Parse("{\"id\":\"chrome.exe|0|1234\",\"value\":0}")));
        Assert.NotNull(setVolume.ValidatePayload(Parse("{\"id\":\"chrome.exe|0|1234\",\"value\":101}")));
        Assert.NotNull(setVolume.ValidatePayload(Parse("{\"id\":\"\",\"value\":40}")));
        Assert.NotNull(setVolume.ValidatePayload(Parse("{\"value\":40}")));

        Assert.Null(mute!.ValidatePayload(Parse("{\"id\":\"chrome.exe|0|1234\",\"muted\":true}")));
        Assert.NotNull(mute.ValidatePayload(Parse("{\"id\":\"chrome.exe|0|1234\",\"muted\":\"yes\"}")));
    }

    [Fact]
    public void Bitlocker_and_wifi_commands_check_their_payloads()
    {
        Assert.True(SyncCommandCatalog.TryGet("bitlocker.lock", out var lockDrive));
        Assert.True(SyncCommandCatalog.TryGet("bitlocker.unlock", out var unlockDrive));
        Assert.True(SyncCommandCatalog.TryGet("wifi.password.get", out var wifiPassword));

        Assert.Equal(2, (int)lockDrive!.ShippedTier);
        Assert.Equal(3, (int)unlockDrive!.ShippedTier);
        Assert.Equal(3, (int)wifiPassword!.ShippedTier);

        string Payload(object value) => JsonSerializer.Serialize(value);

        Assert.Null(lockDrive.ValidatePayload(Parse(Payload(new { letter = "d:" }))));
        Assert.NotNull(lockDrive.ValidatePayload(Parse(Payload(new { letter = "DD" }))));
        Assert.NotNull(lockDrive.ValidatePayload(Parse("{}")));

        var sealedPassword = Payload(new
        {
            letter = "D",
            passwordEnc = new { v = 1, n = new string('n', 16), c = new string('c', 32) },
        });

        Assert.Null(unlockDrive.ValidatePayload(Parse(sealedPassword)));
        Assert.NotNull(unlockDrive.ValidatePayload(Parse(Payload(new { letter = "D" }))));
        Assert.NotNull(unlockDrive.ValidatePayload(Parse(Payload(new
        {
            letter = "D",
            passwordEnc = new { v = 2, n = new string('n', 16), c = "cc" },
        }))));

        Assert.Null(wifiPassword.ValidatePayload(Parse(Payload(new { ssid = "Home Wi-Fi" }))));
        Assert.NotNull(wifiPassword.ValidatePayload(Parse(Payload(new { ssid = "" }))));
        Assert.NotNull(wifiPassword.ValidatePayload(Parse(Payload(new { ssid = new string('x', 33) }))));
    }

    [Fact]
    public void Protection_and_website_commands_charge_the_weakening_tier()
    {
        Assert.True(SyncCommandCatalog.TryGet("protected.lock", out var lockApp));
        Assert.True(SyncCommandCatalog.TryGet("protected.add", out var addApp));
        Assert.True(SyncCommandCatalog.TryGet("protected.remove", out var removeApp));
        Assert.True(SyncCommandCatalog.TryGet("web.block.add", out var blockAdd));
        Assert.True(SyncCommandCatalog.TryGet("web.block.remove", out var blockRemove));
        Assert.True(SyncCommandCatalog.TryGet("web.allow.add", out var allowAdd));
        Assert.True(SyncCommandCatalog.TryGet("web.category.set", out var setCategory));

        // Strengthening costs a proof; weakening costs a step-up proof.
        Assert.Equal(2, (int)lockApp!.ShippedTier);
        Assert.Equal(2, (int)addApp!.ShippedTier);
        Assert.Equal(3, (int)removeApp!.ShippedTier);
        Assert.Equal(2, (int)blockAdd!.ShippedTier);
        Assert.Equal(3, (int)blockRemove!.ShippedTier);
        Assert.Equal(3, (int)allowAdd!.ShippedTier);
        Assert.Equal(3, (int)setCategory!.ShippedTier);

        Assert.Null(setCategory.ValidatePayload(Parse("{\"id\":\"gambling\",\"on\":false}")));
        Assert.NotNull(setCategory.ValidatePayload(Parse("{\"id\":\"gambling\"}")));
        Assert.NotNull(setCategory.ValidatePayload(Parse("{\"id\":\"../x\",\"on\":true}")));

        var id = Guid.NewGuid().ToString("N");

        Assert.Null(lockApp.ValidatePayload(Parse($"{{\"id\":\"{id}\"}}")));
        Assert.NotNull(lockApp.ValidatePayload(Parse("{\"id\":\"not-an-id\"}")));
        Assert.NotNull(lockApp.ValidatePayload(Parse("{}")));

        Assert.Null(addApp.ValidatePayload(Parse("{\"name\":\"Steam\",\"process\":\"steam.exe\"}")));
        Assert.Null(addApp.ValidatePayload(Parse("{\"name\":\"Steam\"}")));
        Assert.NotNull(addApp.ValidatePayload(Parse("{\"name\":\"   \"}")));
        Assert.NotNull(addApp.ValidatePayload(Parse("{\"name\":42}")));

        Assert.Null(blockAdd.ValidatePayload(Parse("{\"domain\":\"ads.example.com\"}")));
        Assert.NotNull(blockAdd.ValidatePayload(Parse("{\"domain\":\"nope\"}")));
        Assert.NotNull(blockAdd.ValidatePayload(Parse("{\"domain\":\"https://example.com\"}")));
        Assert.NotNull(blockAdd.ValidatePayload(Parse("{}")));
    }

    [Fact]
    public void Clipboard_set_needs_a_proof_and_bounds_the_text()
    {
        Assert.True(SyncCommandCatalog.TryGet("clipboard.set", out var set));

        Assert.Equal(SyncCommandCatalog.ClipboardClass, set!.ClassId);
        Assert.Equal(2, (int)set.ShippedTier);
        Assert.Null(set.ValidatePayload(Parse("{\"text\":\"hello\"}")));
        Assert.NotNull(set.ValidatePayload(Parse("{\"text\":\"   \"}")));
        Assert.NotNull(set.ValidatePayload(Parse("{\"text\":42}")));
        Assert.NotNull(set.ValidatePayload(Parse("{}")));
        Assert.NotNull(set.ValidatePayload(Parse("{\"text\":\"" + new string('x', 70_000) + "\"}")));
    }

    [Fact]
    public void Media_commands_require_a_session_id()
    {
        foreach (var type in new[] { "media.play", "media.pause", "media.next", "media.prev" })
        {
            Assert.True(SyncCommandCatalog.TryGet(type, out var definition), type);
            Assert.Equal(SyncCommandCatalog.MediaClass, definition!.ClassId);

            Assert.Null(definition.ValidatePayload(Parse("{\"sessionId\":\"a1b2c3d4e5f6\"}")));
            Assert.NotNull(definition.ValidatePayload(Parse("{\"sessionId\":\"\"}")));
            Assert.NotNull(definition.ValidatePayload(Parse("{}")));
        }
    }

    [Fact]
    public void Unmuting_or_unlocking_costs_the_same_proof_as_the_protected_setting()
    {
        Assert.True(SyncCommandCatalog.TryGet("audio.capture.mute", out var micMute));
        Assert.True(SyncCommandCatalog.TryGet("audio.app.mute", out var appMute));

        var settings = new SyncSettings();

        Assert.Equal(1, (int)micMute!.ShippedTier);
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(settings, micMute, Parse("{\"muted\":false}")));
        Assert.Equal(1, SyncCommandCatalog.EffectiveTier(settings, micMute, Parse("{\"muted\":true}")));

        Assert.Equal(1, (int)appMute!.ShippedTier);
        Assert.Equal(2, SyncCommandCatalog.EffectiveTier(
            settings, appMute, Parse("{\"id\":\"chrome.exe|0|1234\",\"muted\":false}")));
    }

    // ---------------------------------------------------------------- Wi-Fi schedule

    [Fact]
    public void The_schedule_is_off_inside_the_window_and_on_outside_it()
    {
        var blocks = new List<WifiScheduleBlock>
        {
            new()
            {
                Days = new[] { true, false, false, false, false, false, false },
                OffTime = "23:00",
                OnTime = "07:00",
            },
        };

        Assert.True(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 2, 23, 30)));
        Assert.True(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 3, 2, 0)));
        Assert.False(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 3, 7, 0)));
        Assert.False(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 2, 12, 0)));
    }

    [Fact]
    public void A_window_that_does_not_span_midnight_works_too()
    {
        var blocks = new List<WifiScheduleBlock>
        {
            new()
            {
                Days = new[] { false, false, false, false, false, true, false },
                OffTime = "09:00",
                OnTime = "17:00",
            },
        };

        Assert.True(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 7, 9, 0)));
        Assert.True(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 7, 16, 59)));
        Assert.False(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 7, 17, 0)));
        Assert.False(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 7, 8, 59)));
    }

    [Fact]
    public void Days_a_block_does_not_cover_and_broken_entries_are_ignored()
    {
        var blocks = new List<WifiScheduleBlock>
        {
            new()
            {
                Days = new[] { false, true, false, false, false, false, false },
                OffTime = "23:00",
                OnTime = "07:00",
            },
            new() { Days = new bool[7], OffTime = "not a time", OnTime = "07:00" },
        };

        // Monday is not selected, so Monday evening is on.
        Assert.False(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 2, 23, 30)));
        Assert.True(WifiScheduleService.IsOffNow(blocks, Local(2026, 3, 3, 23, 30)));
        Assert.False(WifiScheduleService.IsOffNow(new List<WifiScheduleBlock>(), Local(2026, 3, 3, 23, 30)));
    }

    // ---------------------------------------------------------------- cancel window

    [Fact]
    public void The_power_cancel_window_clamps_the_delay_and_cancels_cleanly()
    {
        var now = new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero);
        var fired = new List<PowerActionKind>();

        using var action = new PendingPowerAction(kind => fired.Add(kind));

        Assert.False(action.Cancel());

        var due = action.Schedule(PowerActionKind.Shutdown, TimeSpan.FromSeconds(1), now);
        Assert.True(action.IsPending);
        Assert.Equal(PowerActionKind.Shutdown, action.Kind);
        Assert.Equal(now + PendingPowerAction.MinimumDelay, due);

        var far = action.Schedule(PowerActionKind.Restart, TimeSpan.FromDays(1), now);
        Assert.Equal(now + PendingPowerAction.MaximumDelay, far);

        Assert.True(action.Cancel());
        Assert.False(action.IsPending);
        Assert.Equal(PowerActionKind.None, action.Kind);

        // Nothing was handed to Windows: the whole point of the cancel window.
        Assert.Empty(fired);
    }

    // ---------------------------------------------------------------- helpers

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
        => new(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local));
}
