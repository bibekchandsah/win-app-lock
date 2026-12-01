using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AppLock.Sync.Engine;

/// <summary>
/// Bytes this add-on has sent to and received from Firebase today, so the settings page can show an
/// honest number instead of a guess. Only counters are stored; no payload ever is. Uploads come from
/// the sync loop and downloads from the REST/SSE client, so both touch this from different threads.
/// </summary>
public sealed class DataUsage
{
    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();

    private string _day = string.Empty;
    private long _up;
    private long _down;

    public DataUsage(string? filePath = null, Func<DateTimeOffset>? now = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public string Day
    {
        get
        {
            lock (_gate)
            {
                RollOverIfNeeded();
                return _day;
            }
        }
    }

    public long BytesUp
    {
        get
        {
            lock (_gate)
            {
                RollOverIfNeeded();
                return _up;
            }
        }
    }

    public long BytesDown
    {
        get
        {
            lock (_gate)
            {
                RollOverIfNeeded();
                return _down;
            }
        }
    }

    public long BytesToday => BytesUp + BytesDown;

    public string FormattedToday => Format(BytesToday);

    public void RecordUp(long bytes)
    {
        if (bytes <= 0) return;

        lock (_gate)
        {
            RollOverIfNeeded();
            _up += bytes;
            SaveCore();
        }
    }

    public void RecordDown(long bytes)
    {
        if (bytes <= 0) return;

        lock (_gate)
        {
            RollOverIfNeeded();
            _down += bytes;
            SaveCore();
        }
    }

    /// <summary>"840 B", "12.4 KB", "3.2 MB" — short enough for a settings row.</summary>
    public static string Format(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024):0.0} MB";
    }

    public void Load()
    {
        lock (_gate)
        {
            if (_filePath is null || !File.Exists(_filePath)) return;

            try
            {
                var persisted = JsonSerializer.Deserialize<PersistedUsage>(File.ReadAllText(_filePath));
                if (persisted is null) return;

                _day = persisted.Day ?? string.Empty;
                _up = Math.Max(0, persisted.Up);
                _down = Math.Max(0, persisted.Down);
                RollOverIfNeeded();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _day = string.Empty;
                _up = 0;
                _down = 0;
            }
        }
    }

    public void Save()
    {
        lock (_gate) SaveCore();
    }

    private void SaveCore()
    {
        if (_filePath is null) return;

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(new PersistedUsage
            {
                Day = _day,
                Up = _up,
                Down = _down,
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The counter is cosmetic; losing it must never break syncing.
        }
    }

    private void RollOverIfNeeded()
    {
        var today = _now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_day == today) return;

        _day = today;
        _up = 0;
        _down = 0;
    }

    private sealed class PersistedUsage
    {
        public string Day { get; set; } = string.Empty;
        public long Up { get; set; }
        public long Down { get; set; }
    }
}
