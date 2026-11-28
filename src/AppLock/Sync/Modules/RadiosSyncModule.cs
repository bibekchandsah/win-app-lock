using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;
using AppLock.WindowIsland.Modules.Controls;

namespace AppLock.Sync.Modules;

/// <summary>
/// Wi-Fi and Bluetooth on/off state (spec feature 4, plain state). Radios that this PC does not have
/// are left out of the payload rather than reported as off.
/// </summary>
public sealed class RadiosSyncModule : ISyncModule
{
    private readonly Func<Task<(bool? Wifi, bool? Bluetooth)>> _read;

    public RadiosSyncModule(Func<Task<(bool? Wifi, bool? Bluetooth)>>? read = null)
    {
        _read = read ?? ReadRadiosAsync;
    }

    public string Id => SyncCategories.Radios;

    public string Path => "live/radios";

    public SyncDataClass DataClass => SyncDataClass.Plain;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => false;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(15);

    public TimeSpan SlowInterval => TimeSpan.FromSeconds(60);

    public async Task<object?> CollectAsync(CancellationToken ct)
    {
        var (wifi, bluetooth) = await _read().ConfigureAwait(false);

        var payload = new Dictionary<string, bool>();
        if (wifi is { } wifiOn) payload["wifi"] = wifiOn;
        if (bluetooth is { } bluetoothOn) payload["bluetooth"] = bluetoothOn;

        return payload.Count == 0 ? null : payload;
    }

    private static async Task<(bool? Wifi, bool? Bluetooth)> ReadRadiosAsync()
    {
        var controls = WindowIslandControlsService.Instance;

        bool? wifi = null;
        bool? bluetooth = null;

        try
        {
            var (available, isOn, _) = await controls.GetWiFiStateAsync().ConfigureAwait(false);
            if (available) wifi = isOn;
        }
        catch
        {
            // No Wi-Fi adapter or no radio permission: leave it out.
        }

        try
        {
            var (available, isOn) = await controls.GetBluetoothStateAsync().ConfigureAwait(false);
            if (available) bluetooth = isOn;
        }
        catch
        {
            // No Bluetooth radio: leave it out.
        }

        return (wifi, bluetooth);
    }
}
