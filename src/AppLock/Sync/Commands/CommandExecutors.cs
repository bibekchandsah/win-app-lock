using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Crypto;
using AppLock.Sync.Media;
using AppLock.Sync.Power;

namespace AppLock.Sync.Commands;

/// <summary>What one executed command produced; the status is one the database rules accept.</summary>
public sealed record SyncCommandOutcome(string Status, string Message, SyncEnvelope? Secret = null)
{
    public static SyncCommandOutcome Ok(string message) => new(SyncCommandStatus.Ok, message);

    /// <summary>A result that carries data for the dashboard, sealed under the data key.</summary>
    public static SyncCommandOutcome OkWithSecret(string message, SyncEnvelope secret) =>
        new(SyncCommandStatus.Ok, message, secret);

    public static SyncCommandOutcome Failed(string message) => new(SyncCommandStatus.Failed, message);

    public static SyncCommandOutcome NeedsElevation(string message) => new(SyncCommandStatus.NeedsElevation, message);

    public static SyncCommandOutcome Rejected(string message) => new(SyncCommandStatus.Rejected, message);
}

/// <summary>
/// The bridge between a validated command and an existing AppLock feature. Every implementation runs
/// on services that are already tested locally; no cloud string is ever turned into a process call.
/// </summary>
public interface ICommandExecutor
{
    Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default);
}

/// <summary>Lock, sleep, the delayed restart/shutdown cancel window, and battery saver (spec features 1–3 and 8).</summary>
public sealed class PowerCommandExecutor : ICommandExecutor
{
    private readonly Func<Task> _lock;
    private readonly Func<Task> _sleep;
    private readonly Func<PowerActionKind, TimeSpan, DateTimeOffset>? _schedule;
    private readonly Func<bool>? _cancel;
    private readonly Func<bool, Task<bool>>? _setBatterySaver;
    private readonly Func<TimeSpan> _delay;
    private readonly Func<CancellationToken, Task<SyncCommandOutcome>>? _unlock;

    public PowerCommandExecutor(
        Func<Task> lockSession,
        Func<Task> sleep,
        Func<PowerActionKind, TimeSpan, DateTimeOffset>? schedule = null,
        Func<bool>? cancel = null,
        Func<bool, Task<bool>>? setBatterySaver = null,
        Func<TimeSpan>? delay = null,
        Func<CancellationToken, Task<SyncCommandOutcome>>? unlockSession = null)
    {
        _lock = lockSession ?? throw new ArgumentNullException(nameof(lockSession));
        _sleep = sleep ?? throw new ArgumentNullException(nameof(sleep));
        _schedule = schedule;
        _cancel = cancel;
        _setBatterySaver = setBatterySaver;
        _delay = delay ?? (() => TimeSpan.FromSeconds(30));
        _unlock = unlockSession;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "power.lock":
                await _lock().ConfigureAwait(false);
                return SyncCommandOutcome.Ok("This PC is locked.");

            case "power.unlock":
                if (_unlock is null)
                {
                    return SyncCommandOutcome.Rejected("This PC cannot unlock remotely.");
                }
                return await _unlock(ct).ConfigureAwait(false);

            case "power.sleep":
                await _sleep().ConfigureAwait(false);
                return SyncCommandOutcome.Ok("This PC is going to sleep and will show as offline.");

            case "power.restart":
                return Schedule(PowerActionKind.Restart);

            case "power.shutdown":
                return Schedule(PowerActionKind.Shutdown);

            case "power.cancel":
                if (_cancel is null) return SyncCommandOutcome.Rejected("This PC cannot cancel a power action.");
                return _cancel()
                    ? SyncCommandOutcome.Ok("The pending restart or shutdown was cancelled.")
                    : SyncCommandOutcome.Failed("There is no restart or shutdown waiting to run.");

            case "power.batterySaver.set":
                return await SetBatterySaverAsync(command, ct).ConfigureAwait(false);

            default:
                return SyncCommandOutcome.Rejected("This PC has no handler for that power command.");
        }
    }

    private SyncCommandOutcome Schedule(PowerActionKind kind)
    {
        if (_schedule is null)
        {
            return SyncCommandOutcome.Rejected("This PC cannot schedule a restart or shutdown.");
        }

        var dueAt = _schedule(kind, _delay());
        var seconds = Math.Max(1, (int)Math.Round((dueAt - DateTimeOffset.Now).TotalSeconds));
        var verb = PendingPowerAction.Describe(kind);

        return SyncCommandOutcome.Ok(
            $"This PC will {verb} in {seconds} second(s). Cancel it on the PC, or send Cancel from here.");
    }

    private async Task<SyncCommandOutcome> SetBatterySaverAsync(SyncCommand command, CancellationToken ct)
    {
        if (_setBatterySaver is null) return SyncCommandOutcome.Rejected("This PC cannot switch battery saver.");

        if (!command.Payload.TryGetProperty("on", out var value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return SyncCommandOutcome.Rejected("The battery saver value is missing.");
        }

        var wanted = value.GetBoolean() == true;

        return await _setBatterySaver(wanted).ConfigureAwait(false)
            ? SyncCommandOutcome.Ok(wanted ? "Battery saver is on." : "Battery saver is off.")
            : SyncCommandOutcome.Failed(
                "Windows did not accept the battery saver change. It can need administrator rights on some builds.");
    }
}

/// <summary>Brightness of the monitor the owner selected, through the existing brightness service.</summary>
public sealed class DisplayCommandExecutor : ICommandExecutor
{
    private readonly Func<int, CancellationToken, Task<bool>> _setBrightness;
    private readonly Func<bool, Task<bool>>? _setBlur;

    public DisplayCommandExecutor(
        Func<int, CancellationToken, Task<bool>> setBrightness,
        Func<bool, Task<bool>>? setBlur = null)
    {
        _setBrightness = setBrightness ?? throw new ArgumentNullException(nameof(setBrightness));
        _setBlur = setBlur;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type == "display.blur.set")
        {
            if (!command.Payload.TryGetProperty("on", out var on) ||
                on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return SyncCommandOutcome.Rejected("The blur switch value is missing.");
            }

            if (_setBlur is null)
            {
                return SyncCommandOutcome.Rejected("This PC cannot change the blur overlay.");
            }

            var wanted = on.GetBoolean();
            var changed = await _setBlur(wanted).ConfigureAwait(false);

            return changed
                ? SyncCommandOutcome.Ok(wanted ? "The blur overlay is on." : "The blur overlay is off.")
                : SyncCommandOutcome.Failed("This PC could not change the blur overlay.");
        }

        if (command.Type != "display.brightness.set")
        {
            return SyncCommandOutcome.Rejected("This PC has no handler for that display command.");
        }

        if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
        {
            return SyncCommandOutcome.Rejected("The brightness value is missing.");
        }

        var changedBrightness = await _setBrightness(Math.Clamp(percent, 0, 100), ct).ConfigureAwait(false);
        return changedBrightness
            ? SyncCommandOutcome.Ok($"Brightness set to {Math.Clamp(percent, 0, 100)}%.")
            : SyncCommandOutcome.Failed("No display on this PC accepted the change.");
    }
}

/// <summary>Volume and mute of the default speakers, and which speakers Windows uses (features 10 and 16).</summary>
public sealed class AudioCommandExecutor : ICommandExecutor
{
    private readonly Func<int, CancellationToken, Task<bool>> _setVolume;
    private readonly Func<string, CancellationToken, Task<SyncPowerOutcome>>? _setDefault;
    private readonly Func<bool, Task<bool>>? _setMute;
    private readonly Func<CancellationToken, Task<SyncCommandOutcome>>? _ring;

    public AudioCommandExecutor(
        Func<int, CancellationToken, Task<bool>> setVolume,
        Func<string, CancellationToken, Task<SyncPowerOutcome>>? setDefault = null,
        Func<bool, Task<bool>>? setMute = null,
        Func<CancellationToken, Task<SyncCommandOutcome>>? ring = null)
    {
        _setVolume = setVolume ?? throw new ArgumentNullException(nameof(setVolume));
        _setDefault = setDefault;
        _setMute = setMute;
        _ring = ring;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "audio.render.setVolume":
                break;

            case "audio.render.mute":
            {
                if (_setMute is null) break;

                if (!command.Payload.TryGetProperty("muted", out var muted) ||
                    muted.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return SyncCommandOutcome.Rejected("The speaker mute value is missing.");
                }

                return await _setMute(muted.GetBoolean()).ConfigureAwait(false)
                    ? SyncCommandOutcome.Ok(muted.GetBoolean() ? "The speakers are muted." : "The speakers are unmuted.")
                    : SyncCommandOutcome.Failed("This PC has no default speakers to mute.");
            }

            case "audio.render.setDefault":
                if (_setDefault is null)
                {
                    return SyncCommandOutcome.Rejected("This PC cannot choose the default speakers.");
                }

                if (!command.Payload.TryGetProperty("deviceId", out var id) ||
                    id.ValueKind != JsonValueKind.String)
                {
                    return SyncCommandOutcome.Rejected("The speaker id is missing.");
                }

                var outcome = await _setDefault(id.GetString() ?? string.Empty, ct).ConfigureAwait(false);
                return outcome.Ok
                    ? SyncCommandOutcome.Ok(outcome.Message)
                    : SyncCommandOutcome.Failed(outcome.Message);

            case "audio.ring":
                if (_ring is null) return SyncCommandOutcome.Rejected("This PC cannot ring.");
                return await _ring(ct).ConfigureAwait(false);

            default:
                return SyncCommandOutcome.Rejected("This PC has no handler for that audio command.");
        }

        if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
        {
            return SyncCommandOutcome.Rejected("The volume value is missing.");
        }

        var changed = await _setVolume(Math.Clamp(percent, 0, 100), ct).ConfigureAwait(false);
        return changed
            ? SyncCommandOutcome.Ok($"Volume set to {Math.Clamp(percent, 0, 100)}%.")
            : SyncCommandOutcome.Failed("This PC has no default speakers to change.");
    }
}

/// <summary>Wi-Fi and Bluetooth with the auto-restore rule, and the offline Wi-Fi schedule (features 4 and 5).</summary>
public sealed class RadioCommandExecutor : ICommandExecutor
{
    private readonly Func<bool, int?, Task<SyncPowerOutcome>>? _setWifi;
    private readonly Func<bool, Task<SyncPowerOutcome>>? _setBluetooth;
    private readonly Func<JsonElement, Task<SyncPowerOutcome>>? _setSchedule;

    public RadioCommandExecutor(
        Func<bool, int?, Task<SyncPowerOutcome>>? setWifi,
        Func<bool, Task<SyncPowerOutcome>>? setBluetooth,
        Func<JsonElement, Task<SyncPowerOutcome>>? setSchedule = null)
    {
        _setWifi = setWifi;
        _setBluetooth = setBluetooth;
        _setSchedule = setSchedule;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "radio.wifi.set":
            {
                if (_setWifi is null) break;

                if (!command.Payload.TryGetProperty("on", out var on) ||
                    on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return SyncCommandOutcome.Rejected("The Wi-Fi value is missing.");
                }

                int? minutes = null;
                if (command.Payload.TryGetProperty("restoreMinutes", out var restore) &&
                    restore.ValueKind == JsonValueKind.Number && restore.TryGetInt32(out var parsed))
                {
                    minutes = parsed;
                }

                return ToOutcome(await _setWifi(on.GetBoolean(), minutes).ConfigureAwait(false));
            }

            case "radio.bluetooth.set":
            {
                if (_setBluetooth is null) break;

                if (!command.Payload.TryGetProperty("on", out var on) ||
                    on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return SyncCommandOutcome.Rejected("The Bluetooth value is missing.");
                }

                return ToOutcome(await _setBluetooth(on.GetBoolean()).ConfigureAwait(false));
            }

            case "schedule.wifi.set":
            {
                if (_setSchedule is null) break;

                return ToOutcome(await _setSchedule(command.Payload).ConfigureAwait(false));
            }

            default:
                return SyncCommandOutcome.Rejected("This PC has no handler for that radio command.");
        }

        return SyncCommandOutcome.Rejected("This PC has no handler for that radio command.");
    }

    private static SyncCommandOutcome ToOutcome(SyncPowerOutcome outcome)
        => outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
}

/// <summary>Keyboard off/on with the recovery chord and the optional auto re-enable (feature 18).</summary>
public sealed class KeyboardCommandExecutor : ICommandExecutor
{
    private readonly Func<bool, int, Task<SyncPowerOutcome>>? _setEnabled;

    public KeyboardCommandExecutor(Func<bool, int, Task<SyncPowerOutcome>>? setEnabled)
    {
        _setEnabled = setEnabled;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type != "input.keyboard.set") return SyncCommandOutcome.Rejected("That is not a keyboard command.");
        if (_setEnabled is null) return SyncCommandOutcome.Rejected("This PC cannot switch the keyboard.");

        if (!command.Payload.TryGetProperty("enabled", out var enabled) ||
            enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return SyncCommandOutcome.Rejected("The keyboard value is missing.");
        }

        var minutes = 0;
        if (command.Payload.TryGetProperty("autoEnableMinutes", out var auto) &&
            auto.ValueKind == JsonValueKind.Number && auto.TryGetInt32(out var parsed))
        {
            minutes = parsed;
        }

        var outcome = await _setEnabled(enabled.GetBoolean(), minutes).ConfigureAwait(false);
        return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
    }
}

/// <summary>Microphone mute, lock and default device (spec features 10 and 11).</summary>
public sealed class MicrophoneCommandExecutor : ICommandExecutor
{
    private readonly Func<bool, Task<SyncPowerOutcome>>? _setMuted;
    private readonly Func<bool, Task<SyncPowerOutcome>>? _setLocked;
    private readonly Func<string, Task<SyncPowerOutcome>>? _setDefault;
    private readonly Func<int, Task<SyncPowerOutcome>>? _setVolume;

    public MicrophoneCommandExecutor(
        Func<bool, Task<SyncPowerOutcome>>? setMuted,
        Func<bool, Task<SyncPowerOutcome>>? setLocked,
        Func<string, Task<SyncPowerOutcome>>? setDefault,
        Func<int, Task<SyncPowerOutcome>>? setVolume = null)
    {
        _setMuted = setMuted;
        _setLocked = setLocked;
        _setDefault = setDefault;
        _setVolume = setVolume;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "audio.capture.mute":
            case "audio.capture.lock":
            {
                var field = command.Type == "audio.capture.mute" ? "muted" : "locked";
                var setter = command.Type == "audio.capture.mute" ? _setMuted : _setLocked;

                if (setter is null) break;

                if (!command.Payload.TryGetProperty(field, out var value) ||
                    value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return SyncCommandOutcome.Rejected($"The {field} value is missing.");
                }

                var outcome = await setter(value.GetBoolean()).ConfigureAwait(false);
                return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
            }

            case "audio.capture.setVolume":
            {
                if (_setVolume is null) break;

                if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
                {
                    return SyncCommandOutcome.Rejected("The microphone volume is missing.");
                }

                var outcome = await _setVolume(Math.Clamp(percent, 0, 100)).ConfigureAwait(false);
                return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
            }

            case "audio.capture.setDefault":
            {
                if (_setDefault is null) break;

                if (!command.Payload.TryGetProperty("deviceId", out var id) ||
                    id.ValueKind != JsonValueKind.String)
                {
                    return SyncCommandOutcome.Rejected("The microphone id is missing.");
                }

                var outcome = await _setDefault(id.GetString() ?? string.Empty).ConfigureAwait(false);
                return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
            }

            default:
                return SyncCommandOutcome.Rejected("This PC has no handler for that microphone command.");
        }

        return SyncCommandOutcome.Rejected("This PC has no handler for that microphone command.");
    }
}

/// <summary>Camera image brightness (feature 15) and one remote photo capture.</summary>
public sealed class CameraCommandExecutor : ICommandExecutor
{
    private readonly Func<int, Task<SyncPowerOutcome>>? _setBrightness;
    private readonly Func<CancellationToken, Task<SyncCommandOutcome>>? _capture;

    public CameraCommandExecutor(
        Func<int, Task<SyncPowerOutcome>>? setBrightness,
        Func<CancellationToken, Task<SyncCommandOutcome>>? capture = null)
    {
        _setBrightness = setBrightness;
        _capture = capture;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type == "camera.capture")
        {
            if (_capture is null) return SyncCommandOutcome.Rejected("This PC cannot capture a camera photo.");
            return await _capture(ct).ConfigureAwait(false);
        }

        if (command.Type != "camera.brightness.set")
        {
            return SyncCommandOutcome.Rejected("That is not a camera command.");
        }

        if (_setBrightness is null) return SyncCommandOutcome.Rejected("This PC cannot change camera brightness.");

        if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
        {
            return SyncCommandOutcome.Rejected("The brightness value is missing.");
        }

        var outcome = await _setBrightness(Math.Clamp(percent, 0, 100)).ConfigureAwait(false);
        return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
    }
}

/// <summary>One app's volume or mute in the volume mixer (feature 14).</summary>
public sealed class MixerCommandExecutor : ICommandExecutor
{
    private readonly Func<string, int, SyncPowerOutcome>? _setVolume;
    private readonly Func<string, bool, SyncPowerOutcome>? _setMute;

    public MixerCommandExecutor(
        Func<string, int, SyncPowerOutcome>? setVolume,
        Func<string, bool, SyncPowerOutcome>? setMute)
    {
        _setVolume = setVolume;
        _setMute = setMute;
    }

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (!command.Payload.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("The app session id is missing."));
        }

        var id = idElement.GetString() ?? string.Empty;

        switch (command.Type)
        {
            case "audio.app.setVolume":
            {
                if (_setVolume is null) break;

                if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
                {
                    return Task.FromResult(SyncCommandOutcome.Rejected("The app volume is missing."));
                }

                return Task.FromResult(ToOutcome(_setVolume(id, Math.Clamp(percent, 0, 100))));
            }

            case "audio.app.mute":
            {
                if (_setMute is null) break;

                if (!command.Payload.TryGetProperty("muted", out var muted) ||
                    muted.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Task.FromResult(SyncCommandOutcome.Rejected("The app mute value is missing."));
                }

                return Task.FromResult(ToOutcome(_setMute(id, muted.GetBoolean())));
            }
        }

        return Task.FromResult(SyncCommandOutcome.Rejected("This PC has no handler for that mixer command."));
    }

    private static SyncCommandOutcome ToOutcome(SyncPowerOutcome outcome)
        => outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
}

/// <summary>Protects another app, locks one again, or removes protection (spec feature 23).</summary>
public sealed class ProtectedCommandExecutor : ICommandExecutor
{
    private readonly Func<string, SyncPowerOutcome>? _lock;
    private readonly Func<string, string?, SyncPowerOutcome>? _add;
    private readonly Func<string, SyncPowerOutcome>? _remove;

    public ProtectedCommandExecutor(
        Func<string, SyncPowerOutcome>? lockApp,
        Func<string, string?, SyncPowerOutcome>? addApp,
        Func<string, SyncPowerOutcome>? removeApp)
    {
        _lock = lockApp;
        _add = addApp;
        _remove = removeApp;
    }

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "protected.lock":
                if (_lock is not null && ReadId(command) is { } id)
                {
                    return Task.FromResult(ToOutcome(_lock(id)));
                }
                break;

            case "protected.add":
            {
                if (_add is null) break;

                if (!command.Payload.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
                {
                    return Task.FromResult(SyncCommandOutcome.Rejected("The app name is missing."));
                }

                var process = command.Payload.TryGetProperty("process", out var processValue) &&
                              processValue.ValueKind == JsonValueKind.String
                    ? processValue.GetString()
                    : null;

                return Task.FromResult(ToOutcome(_add(name.GetString() ?? string.Empty, process)));
            }

            case "protected.remove":
                if (_remove is not null && ReadId(command) is { } removeId)
                {
                    return Task.FromResult(ToOutcome(_remove(removeId)));
                }
                break;
        }

        return Task.FromResult(SyncCommandOutcome.Rejected("This PC has no handler for that protection command."));
    }

    private static string? ReadId(SyncCommand command) =>
        command.Payload.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;

    private static SyncCommandOutcome ToOutcome(SyncPowerOutcome outcome)
        => outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
}

/// <summary>Which website list one edit touches (spec feature 29).</summary>
public enum WebListEdit
{
    BlockAdd,
    BlockRemove,
    AllowAdd,
    AllowRemove,
}

/// <summary>Edits the website allow and block lists (spec feature 29).</summary>
public sealed class WebFilterCommandExecutor : ICommandExecutor
{
    private readonly Func<WebListEdit, string, SyncPowerOutcome>? _edit;
    private readonly Func<string, bool, SyncPowerOutcome>? _setCategory;

    public WebFilterCommandExecutor(
        Func<WebListEdit, string, SyncPowerOutcome>? edit,
        Func<string, bool, SyncPowerOutcome>? setCategory)
    {
        _edit = edit;
        _setCategory = setCategory;
    }

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type == "web.category.set")
        {
            if (_setCategory is null)
            {
                return Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot change its website categories."));
            }

            if (!command.Payload.TryGetProperty("id", out var categoryId) ||
                categoryId.ValueKind != JsonValueKind.String)
            {
                return Task.FromResult(SyncCommandOutcome.Rejected("The category id is missing."));
            }

            var on = command.Payload.TryGetProperty("on", out var onValue) && onValue.ValueKind == JsonValueKind.True;

            return Task.FromResult(ToOutcome(_setCategory(categoryId.GetString() ?? string.Empty, on)));
        }

        if (_edit is null) return Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot edit its website lists."));

        var edit = command.Type switch
        {
            "web.block.add" => WebListEdit.BlockAdd,
            "web.block.remove" => WebListEdit.BlockRemove,
            "web.allow.add" => WebListEdit.AllowAdd,
            "web.allow.remove" => WebListEdit.AllowRemove,
            _ => (WebListEdit?)null,
        };

        if (edit is null) return Task.FromResult(SyncCommandOutcome.Rejected("That is not a website list command."));

        if (!command.Payload.TryGetProperty("domain", out var domain) || domain.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("The domain is missing."));
        }

        return Task.FromResult(ToOutcome(_edit(edit.Value, domain.GetString() ?? string.Empty)));
    }

    private static SyncCommandOutcome ToOutcome(SyncPowerOutcome outcome)
        => outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
}

/// <summary>Locks and unlocks BitLocker drives (spec feature 25).</summary>
public sealed class BitLockerCommandExecutor : ICommandExecutor
{
    private readonly Func<string, Task<SyncCommandOutcome>>? _lock;
    private readonly Func<string, SyncEnvelope, Task<SyncCommandOutcome>>? _unlock;

    public BitLockerCommandExecutor(
        Func<string, Task<SyncCommandOutcome>>? lockDrive,
        Func<string, SyncEnvelope, Task<SyncCommandOutcome>>? unlockDrive)
    {
        _lock = lockDrive;
        _unlock = unlockDrive;
    }

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        var letter = command.Payload.TryGetProperty("letter", out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

        if (command.Type == "bitlocker.lock")
        {
            return _lock is null
                ? Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot lock BitLocker drives."))
                : _lock(letter);
        }

        if (command.Type == "bitlocker.unlock")
        {
            if (_unlock is null)
            {
                return Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot unlock BitLocker drives."));
            }

            var envelope = ReadEnvelope(command.Payload);

            return envelope is null
                ? Task.FromResult(SyncCommandOutcome.Rejected("The drive password was not sealed for this PC."))
                : _unlock(letter, envelope);
        }

        return Task.FromResult(SyncCommandOutcome.Rejected("That is not a BitLocker command."));
    }

    internal static SyncEnvelope? ReadEnvelope(JsonElement payload)
    {
        if (!payload.TryGetProperty("passwordEnc", out var node) || node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!node.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var v) ||
            !node.TryGetProperty("n", out var nonce) || nonce.ValueKind != JsonValueKind.String ||
            !node.TryGetProperty("c", out var cipher) || cipher.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var n = nonce.GetString() ?? string.Empty;
        var c = cipher.GetString() ?? string.Empty;

        return n.Length == 16 && c.Length is > 0 and <= 8192 ? new SyncEnvelope(v, n, c) : null;
    }
}

/// <summary>Returns one saved Wi-Fi password on request (spec feature 30, off by default).</summary>
public sealed class WifiPasswordCommandExecutor : ICommandExecutor
{
    private readonly Func<string, Task<SyncCommandOutcome>>? _getPassword;

    public WifiPasswordCommandExecutor(Func<string, Task<SyncCommandOutcome>>? getPassword)
    {
        _getPassword = getPassword;
    }

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (_getPassword is null)
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot read saved Wi-Fi passwords."));
        }

        var ssid = command.Payload.TryGetProperty("ssid", out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

        return ssid.Length == 0
            ? Task.FromResult(SyncCommandOutcome.Rejected("The network name is missing."))
            : _getPassword(ssid);
    }
}

/// <summary>Silences or allows Window Island cards for remote commands.</summary>
public sealed class RemoteDndCommandExecutor : ICommandExecutor
{
    private readonly Func<bool, SyncPowerOutcome>? _setDnd;

    public RemoteDndCommandExecutor(Func<bool, SyncPowerOutcome>? setDnd) => _setDnd = setDnd;

    public Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct)
    {
        if (command.Type != "remote.dnd.set")
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("That is not a remote DND command."));
        }

        if (_setDnd is null)
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("This PC cannot change remote DND."));
        }

        if (!command.Payload.TryGetProperty("enabled", out var enabled) ||
            enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return Task.FromResult(SyncCommandOutcome.Rejected("The DND value is missing."));
        }

        var outcome = _setDnd(enabled.GetBoolean());
        return Task.FromResult(outcome.Ok
            ? SyncCommandOutcome.Ok(outcome.Message)
            : SyncCommandOutcome.Failed(outcome.Message));
    }
}

/// <summary>Puts text from the dashboard on this PC's clipboard (feature 21, tier 2).</summary>
public sealed class ClipboardCommandExecutor : ICommandExecutor
{
    private readonly Func<string, Task<SyncPowerOutcome>>? _setText;
    private readonly Func<int, SyncPowerOutcome>? _setItems;

    public ClipboardCommandExecutor(
        Func<string, Task<SyncPowerOutcome>>? setText,
        Func<int, SyncPowerOutcome>? setItems = null)
    {
        _setText = setText;
        _setItems = setItems;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type == "clipboard.items.set")
        {
            if (_setItems is null) return SyncCommandOutcome.Rejected("This PC cannot change its clipboard history size.");

            if (!command.Payload.TryGetProperty("count", out var count) || !count.TryGetInt32(out var items))
            {
                return SyncCommandOutcome.Rejected("The clipboard history size is missing.");
            }

            var itemsOutcome = _setItems(Math.Clamp(items, 1, 200));
            return itemsOutcome.Ok
                ? SyncCommandOutcome.Ok(itemsOutcome.Message)
                : SyncCommandOutcome.Failed(itemsOutcome.Message);
        }

        if (command.Type != "clipboard.set")
        {
            return SyncCommandOutcome.Rejected("That is not a clipboard command.");
        }

        if (_setText is null) return SyncCommandOutcome.Rejected("This PC cannot set the clipboard.");

        if (!command.Payload.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
        {
            return SyncCommandOutcome.Rejected("The text to copy is missing.");
        }

        var outcome = await _setText(text.GetString() ?? string.Empty).ConfigureAwait(false);
        return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
    }
}

/// <summary>The window actions a dashboard may ask for; mapped to the UI layer by the caller.</summary>
public enum RemoteWindowAction
{
    Focus,
    Maximize,
    Minimize,
    Close,
}

/// <summary>Focus, maximize, minimize or close one open app window (protection page actions).</summary>
public sealed class WindowCommandExecutor : ICommandExecutor
{
    private readonly Func<string, RemoteWindowAction, Task<SyncPowerOutcome>>? _control;

    public WindowCommandExecutor(Func<string, RemoteWindowAction, Task<SyncPowerOutcome>>? control)
    {
        _control = control;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        var action = command.Type switch
        {
            "window.focus" => RemoteWindowAction.Focus,
            "window.maximize" => RemoteWindowAction.Maximize,
            "window.minimize" => RemoteWindowAction.Minimize,
            "window.close" => RemoteWindowAction.Close,
            _ => (RemoteWindowAction?)null,
        };

        if (action is null) return SyncCommandOutcome.Rejected("That is not a window command.");
        if (_control is null) return SyncCommandOutcome.Rejected("This PC cannot control app windows.");

        if (!command.Payload.TryGetProperty("process", out var node) || node.ValueKind != JsonValueKind.String)
        {
            return SyncCommandOutcome.Rejected("The process name is missing.");
        }

        var process = (node.GetString() ?? string.Empty).Trim();
        if (process.Length is 0 or > 120)
        {
            return SyncCommandOutcome.Rejected("The process name is not valid.");
        }

        var outcome = await _control(process, action.Value).ConfigureAwait(false);
        return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
    }
}

/// <summary>Play, pause, next and previous for one open media session (feature 17).</summary>
public sealed class MediaCommandExecutor : ICommandExecutor
{
    private readonly Func<string, MediaAction, Task<SyncPowerOutcome>>? _control;

    public MediaCommandExecutor(Func<string, MediaAction, Task<SyncPowerOutcome>>? control)
    {
        _control = control;
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (_control is null) return SyncCommandOutcome.Rejected("This PC cannot control media sessions.");

        MediaAction? action = command.Type switch
        {
            "media.play" => MediaAction.Play,
            "media.pause" => MediaAction.Pause,
            "media.next" => MediaAction.Next,
            "media.prev" => MediaAction.Previous,
            _ => null,
        };

        if (action is null) return SyncCommandOutcome.Rejected("That is not a media command.");

        if (!command.Payload.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return SyncCommandOutcome.Rejected("The media session id is missing.");
        }

        var outcome = await _control(id.GetString() ?? string.Empty, action.Value).ConfigureAwait(false);
        return outcome.Ok ? SyncCommandOutcome.Ok(outcome.Message) : SyncCommandOutcome.Failed(outcome.Message);
    }
}
