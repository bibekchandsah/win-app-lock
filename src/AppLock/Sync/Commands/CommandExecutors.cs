using System;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Sync.Commands;

/// <summary>What one executed command produced; the status is one the database rules accept.</summary>
public sealed record SyncCommandOutcome(string Status, string Message)
{
    public static SyncCommandOutcome Ok(string message) => new(SyncCommandStatus.Ok, message);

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

/// <summary>Lock and sleep, the two harmless power actions from spec feature 1 and 2.</summary>
public sealed class PowerCommandExecutor : ICommandExecutor
{
    private readonly Func<Task> _lock;
    private readonly Func<Task> _sleep;

    public PowerCommandExecutor(Func<Task> lockSession, Func<Task> sleep)
    {
        _lock = lockSession ?? throw new ArgumentNullException(nameof(lockSession));
        _sleep = sleep ?? throw new ArgumentNullException(nameof(sleep));
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        switch (command.Type)
        {
            case "power.lock":
                await _lock().ConfigureAwait(false);
                return SyncCommandOutcome.Ok("This PC is locked.");

            case "power.sleep":
                await _sleep().ConfigureAwait(false);
                return SyncCommandOutcome.Ok("This PC is going to sleep and will show as offline.");

            default:
                return SyncCommandOutcome.Rejected("This PC has no handler for that power command.");
        }
    }
}

/// <summary>Brightness of the monitor the owner selected, through the existing brightness service.</summary>
public sealed class DisplayCommandExecutor : ICommandExecutor
{
    private readonly Func<int, CancellationToken, Task<bool>> _setBrightness;

    public DisplayCommandExecutor(Func<int, CancellationToken, Task<bool>> setBrightness)
    {
        _setBrightness = setBrightness ?? throw new ArgumentNullException(nameof(setBrightness));
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type != "display.brightness.set")
        {
            return SyncCommandOutcome.Rejected("This PC has no handler for that display command.");
        }

        if (!command.Payload.TryGetProperty("value", out var value) || !value.TryGetInt32(out var percent))
        {
            return SyncCommandOutcome.Rejected("The brightness value is missing.");
        }

        var changed = await _setBrightness(Math.Clamp(percent, 0, 100), ct).ConfigureAwait(false);
        return changed
            ? SyncCommandOutcome.Ok($"Brightness set to {Math.Clamp(percent, 0, 100)}%.")
            : SyncCommandOutcome.Failed("No display on this PC accepted the change.");
    }
}

/// <summary>Volume of the default speakers, through the same mixer the sync engine reads.</summary>
public sealed class AudioCommandExecutor : ICommandExecutor
{
    private readonly Func<int, CancellationToken, Task<bool>> _setVolume;

    public AudioCommandExecutor(Func<int, CancellationToken, Task<bool>> setVolume)
    {
        _setVolume = setVolume ?? throw new ArgumentNullException(nameof(setVolume));
    }

    public async Task<SyncCommandOutcome> ExecuteAsync(SyncCommand command, CancellationToken ct = default)
    {
        if (command.Type != "audio.render.setVolume")
        {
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
