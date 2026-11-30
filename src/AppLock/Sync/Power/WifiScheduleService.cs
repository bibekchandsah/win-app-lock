using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;

namespace AppLock.Sync.Power;

/// <summary>
/// The Wi-Fi windows from spec feature 5. They are stored on this PC and evaluated here, so they keep
/// working with no network and no dashboard open. Only a window that this service turned off is turned
/// back on, so a radio the owner switched off by hand is never touched.
/// </summary>
public sealed class WifiScheduleService : IDisposable
{
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(20);

    private readonly Func<SyncSettings> _settings;
    private readonly Action _persist;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<bool, Task<bool>> _setWifi;
    private readonly Action<string>? _log;

    private Timer? _timer;
    private int _evaluating;

    public WifiScheduleService(
        Func<SyncSettings> settings,
        Action persist,
        Func<DateTimeOffset> now,
        Func<bool, Task<bool>> setWifi,
        Action<string>? log = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
        _now = now ?? throw new ArgumentNullException(nameof(now));
        _setWifi = setWifi ?? throw new ArgumentNullException(nameof(setWifi));
        _log = log;
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ = EvaluateAsync(), null, TimeSpan.Zero, s_interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>
    /// True when <paramref name="now"/> falls inside any window. A window whose on-time is earlier than its
    /// off-time runs past midnight into the next morning, and the day flags belong to the evening it starts.
    /// </summary>
    public static bool IsOffNow(IReadOnlyList<WifiScheduleBlock> blocks, DateTimeOffset now)
    {
        if (blocks is null || blocks.Count == 0) return false;

        var local = now.LocalDateTime;

        foreach (var block in blocks)
        {
            if (block?.Days is not { Length: 7 }) continue;

            if (!TryParseClock(block.OffTime, out var offTime)) continue;
            if (!TryParseClock(block.OnTime, out var onTime)) continue;
            if (offTime == onTime) continue;

            // Yesterday, today and tomorrow: a window that starts yesterday evening can still be running.
            for (var offset = -1; offset <= 1; offset++)
            {
                var day = local.Date.AddDays(offset);
                if (!block.Days[DayIndex(day)]) continue;

                var start = day + offTime;
                var end = offTime < onTime ? day + onTime : day.AddDays(1) + onTime;

                if (start <= local && local < end) return true;
            }
        }

        return false;
    }

    /// <summary>One evaluation pass; public so the settings page can apply a new window immediately.</summary>
    public async Task EvaluateAsync()
    {
        if (Interlocked.Exchange(ref _evaluating, 1) == 1) return;

        try
        {
            var settings = _settings();
            var shouldBeOff = IsOffNow(settings.WifiSchedule, _now());

            if (shouldBeOff && !settings.WifiScheduleOff)
            {
                if (await _setWifi(false).ConfigureAwait(false))
                {
                    settings.WifiScheduleOff = true;
                    Save();
                    _log?.Invoke("schedule: Wi-Fi off");
                }

                return;
            }

            if (!shouldBeOff && settings.WifiScheduleOff)
            {
                if (await _setWifi(true).ConfigureAwait(false))
                {
                    settings.WifiScheduleOff = false;
                    Save();
                    _log?.Invoke("schedule: Wi-Fi back on");
                }
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"schedule: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _evaluating, 0);
        }
    }

    /// <summary>Monday = 0 … Sunday = 6, the order the day flags use everywhere in AppLock.</summary>
    private static int DayIndex(DateTime day) => ((int)day.DayOfWeek + 6) % 7;

    private static bool TryParseClock(string? text, out TimeSpan value)
        => TimeSpan.TryParseExact(text ?? string.Empty, "hh\\:mm", CultureInfo.InvariantCulture, out value);

    private void Save()
    {
        try
        {
            _persist();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"schedule: could not save: {ex.Message}");
        }
    }

    public void Dispose() => Stop();
}
