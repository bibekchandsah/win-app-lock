using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AppLock.Models.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Tracks every reparented window in memory and in a crash-safe manifest on disk so
/// "Disable Tab Groups &amp; restore all windows" can immediately undo every reparent.
/// </summary>
public sealed class PanicRestoreService
{
    public static PanicRestoreService Shared { get; } = new();

    private readonly object _lock = new();
    private readonly Dictionary<long, ReparentedWindowSnapshot> _activeSnapshots = new();
    private readonly List<Action> _hostCloseCallbacks = new();
    private readonly WindowReparentingService _reparenting = new();

    private static string ManifestPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppLock",
            "tabgroups-active.json");

    public int TrackedCount
    {
        get
        {
            lock (_lock) return _activeSnapshots.Count;
        }
    }

    public event EventHandler? StateChanged;

    public void RegisterHostCloseCallback(Action closeCallback)
    {
        lock (_lock) _hostCloseCallbacks.Add(closeCallback);
    }

    public void UnregisterHostCloseCallback(Action closeCallback)
    {
        lock (_lock) _hostCloseCallbacks.Remove(closeCallback);
    }

    public void Track(ReparentedWindowSnapshot snapshot)
    {
        lock (_lock)
        {
            _activeSnapshots[snapshot.Handle] = snapshot;
            PersistManifestLocked();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Untrack(long handle)
    {
        bool changed;
        lock (_lock)
        {
            changed = _activeSnapshots.Remove(handle);
            if (changed) PersistManifestLocked();
        }
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Panic action: immediately restores every reparented window to its original parent,
    /// style, and bounds, then closes all active host containers and clears the manifest.
    /// </summary>
    public int RestoreAllWindows()
    {
        List<ReparentedWindowSnapshot> snapshots;
        List<Action> callbacks;
        lock (_lock)
        {
            snapshots = _activeSnapshots.Values.ToList();
            callbacks = _hostCloseCallbacks.ToList();
            _activeSnapshots.Clear();
            _hostCloseCallbacks.Clear();
            DeleteManifestLocked();
        }

        int restored = 0;
        foreach (var snap in snapshots)
        {
            try
            {
                if (_reparenting.RestoreWindow(snap))
                    restored++;
            }
            catch { }
        }

        TaskbarButtonService.Shared.RestoreAllHidden();

        foreach (var close in callbacks)
        {
            try { close(); } catch { }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    /// <summary>
    /// Called on AppLock startup to recover any windows stranded by a prior unclean shutdown.
    /// </summary>
    public int RecoverFromCrashManifestIfPresent()
    {
        if (!File.Exists(ManifestPath)) return 0;

        int restored = 0;
        try
        {
            string json = File.ReadAllText(ManifestPath);
            var manifest = JsonSerializer.Deserialize<ActiveReparentManifest>(json);
            if (manifest?.Windows != null)
            {
                foreach (var snap in manifest.Windows)
                {
                    try
                    {
                        if (_reparenting.RestoreWindow(snap))
                            restored++;
                    }
                    catch { }
                }
            }
        }
        catch { }
        finally
        {
            lock (_lock) DeleteManifestLocked();
        }

        return restored;
    }

    private void PersistManifestLocked()
    {
        try
        {
            if (_activeSnapshots.Count == 0)
            {
                DeleteManifestLocked();
                return;
            }

            string? dir = Path.GetDirectoryName(ManifestPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var manifest = new ActiveReparentManifest
            {
                AppLockProcessId = Environment.ProcessId,
                UpdatedAtUtc = DateTime.UtcNow,
                Windows = _activeSnapshots.Values.ToList()
            };

            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static void DeleteManifestLocked()
    {
        try
        {
            if (File.Exists(ManifestPath))
                File.Delete(ManifestPath);
        }
        catch { }
    }
}
