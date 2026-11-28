using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Auth;
using AppLock.Sync.Crypto;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Devices;

/// <summary>
/// Registers this PC as a device on the account and keeps its presence heartbeat fresh (spec 4.3 and
/// 8.1). It is deliberately storage-free: settings and the DPAPI master key come from the caller, and
/// the only network it uses is <see cref="IRtdbClient"/>.
/// </summary>
public sealed class SyncDeviceService : IAsyncDisposable
{
    public const string PlatformName = "windows";
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(60);

    private static readonly Dictionary<string, object> s_serverTimestamp = new() { [".sv"] = "timestamp" };

    private readonly IRtdbClient _rtdb;
    private readonly SyncSettings _settings;
    private readonly Action _persist;
    private readonly Func<string, string, SyncEnvelope>? _nameCipher;
    private readonly TimeSpan _heartbeatInterval;
    private readonly ServerClock _clock = new();

    private CancellationTokenSource? _presenceCts;
    private Task? _presenceLoop;
    private string _uid = string.Empty;

    public SyncDeviceService(
        IRtdbClient rtdb,
        SyncSettings settings,
        Action persist,
        Func<string, string, SyncEnvelope>? nameCipher = null,
        TimeSpan? heartbeatInterval = null)
    {
        _rtdb = rtdb ?? throw new ArgumentNullException(nameof(rtdb));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
        _nameCipher = nameCipher;
        _heartbeatInterval = heartbeatInterval ?? DefaultHeartbeat;
    }

    /// <summary>Server time estimates; command freshness in later milestones is judged with this.</summary>
    public ServerClock Clock => _clock;

    public bool IsRunning => _presenceLoop is { IsCompleted: false };

    public bool IsRegistered => _settings.DeviceId.Length == 32;

    public string DeviceId => _settings.DeviceId;

    /// <summary>The first eight hex characters, which is all the settings page shows.</summary>
    public string DeviceIdShort => _settings.DeviceId.Length >= 8 ? _settings.DeviceId[..8] : _settings.DeviceId;

    public string DeviceName => string.IsNullOrWhiteSpace(_settings.DeviceName)
        ? Environment.MachineName
        : _settings.DeviceName;

    public string LastError { get; private set; } = string.Empty;

    public event EventHandler? StateChanged;

    public static string DevicePath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}";

    public static string MetaPath(string uid, string deviceId) => $"{DevicePath(uid, deviceId)}/meta";

    public static string PresencePath(string uid, string deviceId) => $"{DevicePath(uid, deviceId)}/presence";

    /// <summary>Creates the local device id once; the same id survives restarts and unlink only clears it.</summary>
    public string EnsureDeviceId()
    {
        if (IsRegistered) return _settings.DeviceId;

        _settings.DeviceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(_settings.DeviceName)) _settings.DeviceName = Environment.MachineName;

        _persist();
        RaiseStateChanged();
        return _settings.DeviceId;
    }

    public void SetDeviceName(string name)
    {
        var cleaned = (name ?? string.Empty).Trim();
        if (cleaned.Length > 64) cleaned = cleaned[..64];
        if (cleaned.Length == 0) cleaned = Environment.MachineName;

        _settings.DeviceName = cleaned;
        _persist();
        RaiseStateChanged();
    }

    /// <summary>Writes the device metadata (encrypted name included) and the first heartbeat.</summary>
    public async Task RegisterAsync(string uid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uid)) throw new InvalidOperationException("Sign in before linking this PC.");

        var deviceId = EnsureDeviceId();
        _uid = uid;

        var meta = new Dictionary<string, object>
        {
            ["app"] = AppVersion(),
            ["os"] = DescribeOs(),
            ["platform"] = PlatformName,
            ["createdAt"] = s_serverTimestamp,
        };

        if (_nameCipher is not null)
        {
            var path = $"{MetaPath(uid, deviceId)}/nameEnc";
            var envelope = _nameCipher(path, DeviceName);

            meta["nameEnc"] = new Dictionary<string, object>
            {
                ["v"] = envelope.V,
                ["n"] = envelope.N,
                ["c"] = envelope.C,
            };
        }

        await _rtdb.PutAsync(MetaPath(uid, deviceId), meta, ct).ConfigureAwait(false);
        await HeartbeatAsync(uid, ct).ConfigureAwait(false);

        LastError = string.Empty;
        RaiseStateChanged();
    }

    /// <summary>One presence write; the web treats the device as offline 150 s after the last one.</summary>
    public async Task HeartbeatAsync(string uid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uid) || !IsRegistered) return;

        try
        {
            await _rtdb.PutAsync(
                PresencePath(uid, _settings.DeviceId),
                new Dictionary<string, object>
                {
                    ["online"] = true,
                    ["lastSeen"] = s_serverTimestamp,
                },
                ct).ConfigureAwait(false);

            LastError = string.Empty;
        }
        catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
        {
            LastError = ex.Message;
            throw;
        }
    }

    /// <summary>Marks the device offline and removes its cloud subtree; the local id is forgotten too.</summary>
    public async Task UnlinkAsync(string uid, CancellationToken ct = default)
    {
        var deviceId = _settings.DeviceId;
        StopPresence();

        if (IsRegistered && !string.IsNullOrWhiteSpace(uid))
        {
            try
            {
                await _rtdb.PutAsync(
                    PresencePath(uid, deviceId),
                    new Dictionary<string, object> { ["online"] = false, ["lastSeen"] = s_serverTimestamp },
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
            {
                // Removing the node is the part that matters; a failed goodbye must not block it.
                LastError = ex.Message;
            }

            await _rtdb.DeleteAsync(DevicePath(uid, deviceId), ct).ConfigureAwait(false);
        }

        _settings.DeviceId = string.Empty;
        _persist();
        RaiseStateChanged();
    }

    /// <summary>Starts the 60 s heartbeat (idempotent) and keeps the server clock fresh.</summary>
    public void StartPresence(string uid)
    {
        if (string.IsNullOrWhiteSpace(uid) || !IsRegistered || IsRunning) return;

        _uid = uid;
        var cts = new CancellationTokenSource();
        _presenceCts = cts;
        _presenceLoop = Task.Run(() => PresenceLoopAsync(cts.Token));

        RaiseStateChanged();
    }

    public void StopPresence()
    {
        var cts = _presenceCts;
        if (cts is null) return;

        _presenceCts = null;
        _presenceLoop = null;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }

        cts.Dispose();
        RaiseStateChanged();
    }

    public void SetPresenceFor(SyncAuthService auth)
    {
        if (auth is { CanSync: true, Account: { } account } && IsRegistered)
        {
            StartPresence(account.Uid);
        }
        else
        {
            StopPresence();
        }
    }

    /// <summary>Refresh the offset from Firebase's HTTP clock without blocking the caller for long.</summary>
    public async Task RefreshClockAsync(string uid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uid) || !IsRegistered) return;

        if (_rtdb is RtdbClient client)
        {
            await client.SynchronizeClockAsync(PresencePath(uid, _settings.DeviceId), _clock, ct)
                .ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        var loop = _presenceLoop;
        StopPresence();

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }
    }

    private async Task PresenceLoopAsync(CancellationToken ct)
    {
        try
        {
            await RefreshClockAsync(_uid, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
        {
            // A wrong clock is reported by the command pipeline later; presence does not need it.
        }

        try
        {
            using var timer = new PeriodicTimer(_heartbeatInterval);

            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await HeartbeatAsync(_uid, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
                {
                    LastError = ex.Message;
                    RaiseStateChanged();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static string AppVersion()
    {
        var version = typeof(SyncDeviceService).Assembly.GetName().Version;
        return version is null ? "1.0" : $"{version.Major}.{version.Minor}";
    }

    private static string DescribeOs()
    {
        if (!OperatingSystem.IsWindows()) return "Unknown";

        return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Windows 11" : "Windows 10";
    }
}
