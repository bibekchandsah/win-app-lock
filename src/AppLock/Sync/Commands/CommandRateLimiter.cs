using System;
using System.Collections.Generic;

namespace AppLock.Sync.Commands;

/// <summary>
/// The two limits from spec 5.4: at most ten commands per minute per device, and after five failed
/// proofs inside ten minutes every passphrase-protected (T2/T3) command is refused for fifteen
/// minutes. Times come from the server clock, so moving the PC clock cannot lift the block.
/// </summary>
public sealed class CommandRateLimiter
{
    public const int MaxCommandsPerMinute = 10;
    public const int FailedProofLimit = 5;

    public static readonly TimeSpan CommandWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly Queue<DateTimeOffset> _commands = new();
    private readonly Queue<DateTimeOffset> _failures = new();

    private DateTimeOffset _lockedUntil = DateTimeOffset.MinValue;

    public bool IsLockedOut(DateTimeOffset now) => now < _lockedUntil;

    public TimeSpan LockoutRemaining(DateTimeOffset now)
    {
        var remaining = _lockedUntil - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>Records one attempt; false when the device is above ten commands in the last minute.</summary>
    public bool TryConsume(DateTimeOffset now)
    {
        Trim(_commands, now - CommandWindow);

        if (_commands.Count >= MaxCommandsPerMinute) return false;

        _commands.Enqueue(now);
        return true;
    }

    /// <summary>
    /// Records a failed proof. True when this failure crossed the limit and started the lockout, so
    /// the caller can log a security event and show an Island card.
    /// </summary>
    public bool RegisterFailedProof(DateTimeOffset now)
    {
        Trim(_failures, now - FailureWindow);
        _failures.Enqueue(now);

        if (_failures.Count < FailedProofLimit || IsLockedOut(now)) return false;

        _failures.Clear();
        _lockedUntil = now + LockoutDuration;
        return true;
    }

    private static void Trim(Queue<DateTimeOffset> queue, DateTimeOffset cutoff)
    {
        while (queue.Count > 0 && queue.Peek() <= cutoff) queue.Dequeue();
    }
}
