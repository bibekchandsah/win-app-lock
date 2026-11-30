using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace AppLock.WindowIsland.Modules;

public sealed class IslandReminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public DateTime DueTimeUtc { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Persists reminders in reminders.json, monitors due times, handles snooze and completion.
/// </summary>
public sealed class WindowIslandReminderStore : IDisposable
{
    private readonly string _filePath;
    private readonly List<IslandReminder> _reminders = new();
    private readonly HashSet<string> _triggeredIds = new();
    private readonly Timer _checkTimer;
    private readonly object _lock = new();

    public event Action<IslandReminder>? ReminderTriggered;
    public event Action? Changed;

    public WindowIslandReminderStore(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "island");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "reminders.json");
        }
        else
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            _filePath = filePath;
        }

        Load();

        // Check reminders every 1 second (fires both newly due and any uncompleted overdue reminders once subscribers attach)
        _checkTimer = new Timer(CheckDueReminders, null, 1000, 1000);
    }

    public IReadOnlyList<IslandReminder> ActiveReminders
    {
        get
        {
            lock (_lock)
            {
                return _reminders
                    .Where(r => !r.IsCompleted)
                    .OrderBy(r => r.DueTimeUtc)
                    .ToList();
            }
        }
    }

    /// <summary>Every reminder, completed ones included, as copies; the sync service needs the whole set.</summary>
    public IReadOnlyList<IslandReminder> All
    {
        get
        {
            lock (_lock)
            {
                return _reminders.Select(Copy).ToList();
            }
        }
    }

    /// <summary>Creates or updates a reminder that came from another device.</summary>
    public void ApplySynced(string id, string title, DateTime dueTimeUtc, bool completed, DateTime createdAtUtc)
    {
        lock (_lock)
        {
            var item = _reminders.FirstOrDefault(r => r.Id == id);
            if (item is null)
            {
                item = new IslandReminder { Id = id, CreatedAtUtc = createdAtUtc };
                _reminders.Add(item);
            }

            item.Title = string.IsNullOrWhiteSpace(title) ? "Reminder" : title.Trim();
            item.DueTimeUtc = dueTimeUtc;
            item.IsCompleted = completed;

            if (completed) _triggeredIds.Remove(id);
        }

        Save();
        Changed?.Invoke();
    }

    /// <summary>A delete that came from the cloud.</summary>
    public bool RemoveSynced(string id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _reminders.RemoveAll(r => r.Id == id) > 0;
            _triggeredIds.Remove(id);
        }

        if (!removed) return false;

        Save();
        Changed?.Invoke();
        return true;
    }

    private static IslandReminder Copy(IslandReminder item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        DueTimeUtc = item.DueTimeUtc,
        IsCompleted = item.IsCompleted,
        CreatedAtUtc = item.CreatedAtUtc,
    };

    public IslandReminder Add(string title, TimeSpan duration)
    {
        var reminder = new IslandReminder
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Reminder" : title.Trim(),
            DueTimeUtc = DateTime.UtcNow.Add(duration > TimeSpan.Zero ? duration : TimeSpan.FromMinutes(10))
        };
        lock (_lock)
        {
            _reminders.Add(reminder);
        }
        Save();
        Changed?.Invoke();
        return reminder;
    }

    public IslandReminder Add(string title, DateTime dueTimeUtc)
    {
        var reminder = new IslandReminder
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Reminder" : title.Trim(),
            DueTimeUtc = dueTimeUtc > DateTime.UtcNow ? dueTimeUtc : DateTime.UtcNow.AddMinutes(1)
        };
        lock (_lock)
        {
            _reminders.Add(reminder);
        }
        Save();
        Changed?.Invoke();
        return reminder;
    }

    public IslandReminder? AddFromPhrase(string phrase)
    {
        var result = WindowIslandReminderParser.Parse(phrase);
        if (!result.Success) return null;

        var reminder = new IslandReminder
        {
            Title = result.Title,
            DueTimeUtc = result.DueTimeUtc
        };

        lock (_lock)
        {
            _reminders.Add(reminder);
        }

        Save();
        Changed?.Invoke();
        return reminder;
    }

    public void Complete(string id)
    {
        lock (_lock)
        {
            var item = _reminders.FirstOrDefault(r => r.Id == id);
            if (item != null)
            {
                item.IsCompleted = true;
            }
            _triggeredIds.Remove(id);
        }
        Save();
        Changed?.Invoke();
    }

    public void Snooze(string id, int minutes = 10)
    {
        lock (_lock)
        {
            var item = _reminders.FirstOrDefault(r => r.Id == id);
            if (item != null)
            {
                item.IsCompleted = false;
                item.DueTimeUtc = DateTime.UtcNow.AddMinutes(minutes);
            }
            _triggeredIds.Remove(id);
        }
        Save();
        Changed?.Invoke();
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            _reminders.RemoveAll(r => r.Id == id);
            _triggeredIds.Remove(id);
        }
        Save();
        Changed?.Invoke();
    }

    public static string FormatRelativeTime(DateTime dueTimeUtc)
    {
        var diff = dueTimeUtc - DateTime.UtcNow;
        if (diff.TotalMinutes < -1)
        {
            var localDue = dueTimeUtc.ToLocalTime();
            return localDue.Date == DateTime.Now.Date
                ? $"overdue · {localDue:h:mm tt}"
                : $"overdue · {localDue:MMM d h:mm tt}";
        }
        if (diff.TotalSeconds <= 0) return "due now";
        if (diff.TotalSeconds < 60) return $"in {Math.Max(1, (int)Math.Ceiling(diff.TotalSeconds))}s";
        if (diff.TotalMinutes < 60) return $"in {Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes))}m";
        if (diff.TotalHours < 24) return $"in {Math.Max(1, (int)Math.Ceiling(diff.TotalHours))}h";
        var localFuture = dueTimeUtc.ToLocalTime();
        return localFuture.Year == DateTime.Now.Year
            ? localFuture.ToString("MMM d h:mm tt")
            : localFuture.ToString("MMM d, yyyy h:mm tt");
    }

    private void CheckDueReminders(object? state)
    {
        List<IslandReminder> dueItems = new();
        DateTime now = DateTime.UtcNow;

        lock (_lock)
        {
            foreach (var r in _reminders)
            {
                if (!r.IsCompleted && r.DueTimeUtc <= now && _triggeredIds.Add(r.Id))
                {
                    dueItems.Add(r);
                }
            }
        }

        foreach (var due in dueItems)
        {
            ReminderTriggered?.Invoke(due);
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            string json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<IslandReminder>>(json);
            if (loaded != null)
            {
                lock (_lock)
                {
                    _reminders.Clear();
                    _reminders.AddRange(loaded);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WindowIslandReminderStore] Load error: {ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            List<IslandReminder> copy;
            lock (_lock)
            {
                copy = _reminders.ToList();
            }
            File.WriteAllText(_filePath, JsonSerializer.Serialize(copy));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WindowIslandReminderStore] Save error: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _checkTimer.Dispose();
    }
}
