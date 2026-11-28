using System;

namespace AppLock.Sync.Rtdb;

/// <summary>
/// Estimates the offset between this PC's clock and Firebase's, because command expiry is compared
/// against server time (spec 5.5), not the PC clock. The sample with the smallest round trip wins:
/// a slow reply narrows the midpoint so much that its estimate is barely worth keeping.
/// </summary>
public sealed class ServerClock
{
    private readonly object _gate = new();
    private TimeSpan _offset;
    private TimeSpan _bestRoundTrip = TimeSpan.MaxValue;
    private DateTimeOffset? _lastSyncedUtc;

    public TimeSpan Offset
    {
        get
        {
            lock (_gate) return _offset;
        }
    }

    public bool IsSynchronized
    {
        get
        {
            lock (_gate) return _lastSyncedUtc is not null;
        }
    }

    public DateTimeOffset? LastSyncedUtc
    {
        get
        {
            lock (_gate) return _lastSyncedUtc;
        }
    }

    /// <summary>The best estimate of "now" in Firebase's clock.</summary>
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Offset;

    /// <summary>
    /// Records a sample measured between a local send and receive time. Returns true when the
    /// sample replaced the previous best one.
    /// </summary>
    public bool Observe(long serverTimestampMs, long localSendMs, long localReceiveMs)
    {
        if (localReceiveMs < localSendMs || serverTimestampMs <= 0) return false;

        var roundTripMs = localReceiveMs - localSendMs;
        var midpoint = localSendMs + roundTripMs / 2;
        var offset = TimeSpan.FromMilliseconds(serverTimestampMs - midpoint);

        lock (_gate)
        {
            var roundTrip = TimeSpan.FromMilliseconds(roundTripMs);
            var isBetter = _lastSyncedUtc is null || roundTrip <= _bestRoundTrip;

            if (isBetter)
            {
                _offset = offset;
                _bestRoundTrip = roundTrip;
                _lastSyncedUtc = DateTimeOffset.UtcNow;
            }

            return isBetter;
        }
    }

    /// <summary>Convenience overload that times the request around the call.</summary>
    public bool Observe(long serverTimestampMs, TimeSpan roundTrip)
    {
        if (roundTrip < TimeSpan.Zero) return false;

        var receive = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var send = receive - (long)roundTrip.TotalMilliseconds;
        return Observe(serverTimestampMs, send, receive);
    }

    /// <summary>The skew is larger than this when the PC clock cannot be trusted for command freshness.</summary>
    public bool HasLargeSkew => IsSynchronized && Math.Abs(Offset.TotalMinutes) >= 5;

    public void Reset()
    {
        lock (_gate)
        {
            _offset = TimeSpan.Zero;
            _bestRoundTrip = TimeSpan.MaxValue;
            _lastSyncedUtc = null;
        }
    }
}
