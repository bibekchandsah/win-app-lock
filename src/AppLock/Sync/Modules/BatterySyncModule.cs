using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Engine;

namespace AppLock.Sync.Modules;

/// <summary>
/// Battery percentage, charging, plugged-in, the Windows estimate and Energy Saver state (spec
/// feature 7). A desktop without a battery returns null, so the dashboard says "no battery" instead
/// of showing a made-up zero.
/// </summary>
public sealed class BatterySyncModule : ISyncModule
{
    private readonly Func<(byte Percent, bool Charging, bool PluggedIn, int RemainingMinutes)?> _read;

    public BatterySyncModule(Func<(byte Percent, bool Charging, bool PluggedIn, int RemainingMinutes)?>? read = null)
    {
        _read = read ?? ReadPowerStatus;
    }

    public string Id => SyncCategories.Battery;

    public string Path => "live/battery";

    public SyncDataClass DataClass => SyncDataClass.Plain;

    public SyncCadence Cadence => SyncCadence.OnChange;

    public bool RequiresViewer => false;

    public TimeSpan FastInterval => TimeSpan.FromSeconds(10);

    public TimeSpan SlowInterval => TimeSpan.FromSeconds(60);

    public Task<object?> CollectAsync(CancellationToken ct)
    {
        var reading = _read();
        if (reading is not { } power) return Task.FromResult<object?>(null);

        var payload = new Dictionary<string, object>
        {
            ["percent"] = (int)power.Percent,
            ["charging"] = power.Charging,
            ["pluggedIn"] = power.PluggedIn,
            ["saver"] = EnergySaverOn(),
        };

        if (power.RemainingMinutes > 0)
        {
            payload["remainingMinutes"] = power.RemainingMinutes;
        }

        return Task.FromResult<object?>(payload);
    }

    private static bool EnergySaverOn()
    {
        try
        {
            return Windows.System.Power.PowerManager.EnergySaverStatus ==
                   Windows.System.Power.EnergySaverStatus.On;
        }
        catch
        {
            // The WinRT power API is not available in every session; battery itself still works.
            return false;
        }
    }

    private static (byte, bool, bool, int)? ReadPowerStatus()
    {
        if (!GetSystemPowerStatus(out var status)) return null;

        // 128 = no system battery, 255 = unknown percentage: there is nothing honest to report.
        if (status.BatteryFlag == 128 || status.BatteryLifePercent == 255) return null;

        var charging = status.BatteryFlag != 255 && (status.BatteryFlag & 8) != 0;
        var remaining = status.BatteryLifeTime > 0 ? status.BatteryLifeTime / 60 : 0;

        return (status.BatteryLifePercent, charging, status.ACLineStatus == 1, remaining);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
