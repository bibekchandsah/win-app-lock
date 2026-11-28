using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppLock.Sync.Engine;

/// <summary>
/// Uploads that could not be sent yet, kept across restarts (spec 8.2). It is a path-keyed map so a
/// newer snapshot of the same category replaces the older one instead of piling up, and the whole
/// queue is capped at 5 MB with the oldest entries dropped first.
/// </summary>
public sealed class UploadQueue
{
    public const long MaxBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions s_json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string? _filePath;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public UploadQueue(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
    }

    public sealed record Entry(string Path, string Json, DateTimeOffset QueuedAt);

    public int Count => _entries.Count;

    public long Bytes => _entries.Values.Sum(entry => (long)entry.Json.Length);

    public IReadOnlyList<Entry> Snapshot() => _entries.Values
        .OrderBy(entry => entry.QueuedAt)
        .ToList();

    public void Enqueue(string path, string json, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(json)) return;

        _entries[path] = new Entry(path, json, now ?? DateTimeOffset.UtcNow);
        Trim();
    }

    public void Remove(string path) => _entries.Remove(path);

    public void Clear() => _entries.Clear();

    /// <summary>Drops the oldest entries until the queue fits the 5 MB cap.</summary>
    public void Trim()
    {
        while (Bytes > MaxBytes && _entries.Count > 0)
        {
            var oldest = _entries.Values.OrderBy(entry => entry.QueuedAt).First();
            _entries.Remove(oldest.Path);
        }
    }

    public void Save()
    {
        if (_filePath is null) return;

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var payload = new PersistedQueue { Entries = Snapshot().ToList() };
            File.WriteAllText(_filePath, JsonSerializer.Serialize(payload, s_json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A queue that cannot be persisted still works in memory.
        }
    }

    public void Load()
    {
        _entries.Clear();
        if (_filePath is null || !File.Exists(_filePath)) return;

        try
        {
            var payload = JsonSerializer.Deserialize<PersistedQueue>(File.ReadAllText(_filePath), s_json);
            foreach (var entry in payload?.Entries ?? new List<Entry>())
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.Path) || string.IsNullOrWhiteSpace(entry.Json))
                {
                    continue;
                }

                _entries[entry.Path] = entry;
            }

            Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _entries.Clear();
        }
    }

    private sealed class PersistedQueue
    {
        public List<Entry> Entries { get; set; } = new();
    }
}
