using System;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;

namespace AppLock.Sync.Power;

/// <summary>
/// Turning a radio off from the web (spec feature 4). Wi-Fi is the dangerous one — a PC with no Ethernet
/// and no Wi-Fi cannot be reached again — so every remote Wi-Fi off carries a restore time that is stored
/// here and honoured even after AppLock or Windows restarts.
/// </summary>
public sealed class RadioPowerService : IDisposable
{
    public const int DefaultRestoreMinutes = 10;

    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(15);

    private readonly Func<SyncSettings> _settings;
    private readonly Action _persist;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<bool, Task<bool>> _setWifi;
    private readonly Func<bool, Task<bool>> _setBluetooth;
    private readonly Action<string>? _log;

    private Timer? _timer;
    private int _checking;

    public RadioPowerService(
        Func<SyncSettings> settings,
        Action persist,
        Func<DateTimeOffset> now,
        Func<bool, Task<bool>> setWifi,
        Func<bool, Task<bool>> setBluetooth,
        Action<string>? log = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
        _now = now ?? throw new ArgumentNullException(nameof(now));
        _setWifi = setWifi ?? throw new ArgumentNullException(nameof(setWifi));
        _setBluetooth = setBluetooth ?? throw new ArgumentNullException(nameof(setBluetooth));
        _log = log;
    }

    /// <summary>Raised after a scheduled Wi-Fi restore actually turned the radio back on.</summary>
    public event EventHandler? Restored;

    public void Start()
    {
        _timer ??= new Timer(_ => _ = CheckRestoreAsync(), null, s_interval, s_interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public async Task<SyncPowerOutcome> SetWifiAsync(bool on, int? restoreMinutes)
    {
        if (!await _setWifi(on).ConfigureAwait(false))
        {
            return new SyncPowerOutcome(false, "This PC has no Wi-Fi radio AppLock can switch.");
        }

        var settings = _settings();

        if (on)
        {
            settings.WifiRestoreAtUnixMs = 0;
            Save();
            return new SyncPowerOutcome(true, "Wi-Fi is on.");
        }

        var minutes = Math.Clamp(restoreMinutes ?? settings.WifiOffAutoRestoreMinutes, 1, 720);
        settings.WifiRestoreAtUnixMs = (_now() + TimeSpan.FromMinutes(minutes)).ToUnixTimeMilliseconds();
        Save();

        return new SyncPowerOutcome(
            true,
            $"Wi-Fi is off and comes back on in {minutes} minute(s), even if this PC cannot be reached meanwhile.");
    }

    public async Task<SyncPowerOutcome> SetBluetoothAsync(bool on)
    {
        if (!await _setBluetooth(on).ConfigureAwait(false))
        {
            return new SyncPowerOutcome(false, "This PC has no Bluetooth radio AppLock can switch.");
        }

        return new SyncPowerOutcome(true, on ? "Bluetooth is on." : "Bluetooth is off.");
    }

    private async Task CheckRestoreAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;

        try
        {
            var settings = _settings();
            var due = settings.WifiRestoreAtUnixMs;

            if (due <= 0 || _now().ToUnixTimeMilliseconds() < due) return;

            if (!await _setWifi(true).ConfigureAwait(false))
            {
                _log?.Invoke("radio: Wi-Fi restore failed; trying again in 15 s");
                return;
            }

            settings.WifiRestoreAtUnixMs = 0;
            Save();
            _log?.Invoke("radio: Wi-Fi restored after the remote time limit");
            Restored?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"radio: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private void Save()
    {
        try
        {
            _persist();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"radio: could not save: {ex.Message}");
        }
    }

    public void Dispose() => Stop();
}

/// <summary>A small result a power or radio service hands back to its command executor.</summary>
public sealed record SyncPowerOutcome(bool Ok, string Message);
