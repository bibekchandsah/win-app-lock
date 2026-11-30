using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppLock.Sync.Content;

/// <summary>
/// What this PC last agreed with the cloud for every content item. It is local bookkeeping only, so it is
/// DPAPI-protected: the hashes say something about a note even though the notes themselves are encrypted.
/// A missing or unreadable file just means the next pass compares real content instead.
/// </summary>
public sealed class ContentLedger
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Dictionary<string, LocalContentState>> _categories = new(StringComparer.Ordinal);

    public ContentLedger(string? path = null)
    {
        _path = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppLock",
            "sync",
            "content-ledger.dat");

        Load();
    }

    public LocalContentState? Get(string category, string id)
    {
        lock (_lock)
        {
            return _categories.TryGetValue(category, out var items) && items.TryGetValue(id, out var state)
                ? state
                : null;
        }
    }

    public IReadOnlyDictionary<string, LocalContentState> For(string category)
    {
        lock (_lock)
        {
            return _categories.TryGetValue(category, out var items)
                ? new Dictionary<string, LocalContentState>(items)
                : new Dictionary<string, LocalContentState>();
        }
    }

    public void Set(string category, LocalContentState state)
    {
        lock (_lock)
        {
            if (!_categories.TryGetValue(category, out var items))
            {
                items = new Dictionary<string, LocalContentState>(StringComparer.Ordinal);
                _categories[category] = items;
            }

            items[state.Id] = state;
        }

        Save();
    }

    public void Remove(string category, string id)
    {
        lock (_lock)
        {
            if (!_categories.TryGetValue(category, out var items) || !items.Remove(id)) return;
        }

        Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;

            var encrypted = File.ReadAllBytes(_path);
            if (encrypted.Length == 0) return;

            var json = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, LocalContentState>>>(json);

            if (loaded is null) return;

            lock (_lock)
            {
                _categories.Clear();
                foreach (var pair in loaded) _categories[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ContentLedger] Load error: {ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            Dictionary<string, Dictionary<string, LocalContentState>> copy;

            lock (_lock)
            {
                copy = new Dictionary<string, Dictionary<string, LocalContentState>>(StringComparer.Ordinal);
                foreach (var pair in _categories)
                {
                    copy[pair.Key] = new Dictionary<string, LocalContentState>(pair.Value, StringComparer.Ordinal);
                }
            }

            var json = JsonSerializer.SerializeToUtf8Bytes(copy);
            var encrypted = ProtectedData.Protect(json, null, DataProtectionScope.CurrentUser);

            var directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            File.WriteAllBytes(_path, encrypted);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ContentLedger] Save error: {ex.Message}");
        }
    }
}
