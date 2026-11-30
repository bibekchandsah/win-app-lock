using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AppLock.Services.Audio;
using Microsoft.UI.Dispatching;

namespace AppLock.Sync.Power;

/// <summary>
/// The microphone lock from spec feature 11. While the lock is on, every capture endpoint is muted, and a
/// microphone that is unmuted — by the user, by a driver, or by a headset plugged in later — is muted again
/// within a second. State plainly: this is the Windows mute flag, so a local administrator can still bypass it.
/// </summary>
public sealed class MicLockGuard : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan DeviceRefreshInterval = TimeSpan.FromSeconds(15);

    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly Timer _timer;
    private readonly object _gate = new();

    private MicrophoneVolumeService? _microphones;
    private DateTime _lastDeviceRefresh = DateTime.MinValue;
    private bool _started;
    private int _remutedTotal;

    public MicLockGuard(DispatcherQueue? dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue;
        _timer = new Timer(_ => EvaluateOnUiThread(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Raised once per pass that had to mute something, with how many devices were put back.</summary>
    public event EventHandler<int>? Remuted;

    public int RemutedCount
    {
        get
        {
            lock (_gate) return _remutedTotal;
        }
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _timer.Change(TimeSpan.Zero, PollInterval);
    }

    public void Stop()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _started = false;
    }

    /// <summary>Clears the counters; called when the owner unlocks so the next lock starts clean.</summary>
    public void ResetCounters()
    {
        lock (_gate) _remutedTotal = 0;
    }

    private void EvaluateOnUiThread()
    {
        var queue = _dispatcherQueue;
        if (queue != null && queue.TryEnqueue(Evaluate)) return;

        Evaluate();
    }

    private void Evaluate()
    {
        try
        {
            if (!AppLock.Services.ServiceContainer.Settings.Sync.MicLocked)
            {
                lock (_gate) _remutedTotal = 0;
                return;
            }

            var microphones = CurrentMicrophones();
            if (microphones.Count == 0) return;

            var remuted = 0;

            foreach (var microphone in microphones)
            {
                try
                {
                    if (microphone.IsMuted()) continue;

                    microphone.SetMute(true);
                    remuted++;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[MicLock] mute failed: {ex.Message}");
                }
            }

            if (remuted == 0) return;

            lock (_gate) _remutedTotal += remuted;
            Remuted?.Invoke(this, remuted);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MicLock] evaluate failed: {ex.Message}");
        }
    }

    private IReadOnlyList<MicrophoneDevice> CurrentMicrophones()
    {
        try
        {
            _microphones ??= new MicrophoneVolumeService();

            var due = DateTime.Now - _lastDeviceRefresh >= DeviceRefreshInterval;
            if (due)
            {
                _microphones.RefreshDevices();
                _lastDeviceRefresh = DateTime.Now;
            }

            var list = _microphones.GetMicrophones();
            if (list.Count == 0 && !due)
            {
                _microphones.Initialize();
                _lastDeviceRefresh = DateTime.Now;
                list = _microphones.GetMicrophones();
            }

            return list;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MicLock] enumeration failed: {ex.Message}");
            return Array.Empty<MicrophoneDevice>();
        }
    }

    public void Dispose()
    {
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        _timer.Dispose();
        try { _microphones?.Dispose(); } catch { }
        _microphones = null;
    }
}
