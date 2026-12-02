using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AppLock.Camera.Usage;

/// <summary>
/// Camera usage event from Windows ConsentStore.
/// </summary>
public sealed class CameraUsageEvent
{
    public string AppName { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public DateTimeOffset StartTime { get; set; }
    public DateTimeOffset? StopTime { get; set; }
    public TimeSpan Duration => (StopTime ?? DateTimeOffset.Now) - StartTime;
    public bool IsActive => StopTime == null || StopTime == DateTimeOffset.MinValue;
}

/// <summary>
/// Monitors camera usage from Windows CapabilityAccessManager ConsentStore.
/// </summary>
public sealed class CameraUsageMonitor : IDisposable
{
    private const string WebcamConsentStorePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private readonly Timer? _pollTimer;
    private readonly List<CameraUsageEvent> _recentEvents = new();
    private bool _disposed;

    public event EventHandler<CameraUsageEvent>? CameraStarted;
    public event EventHandler<CameraUsageEvent>? CameraStopped;

    public CameraUsageMonitor()
    {
        // Poll every 2 seconds for usage changes
        _pollTimer = new Timer(PollUsage, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    private void PollUsage(object? state)
    {
        if (_disposed)
            return;

        try
        {
            var currentEvents = ReadCurrentUsage();

            // Find new starts
            foreach (var current in currentEvents.Where(e => e.IsActive))
            {
                if (!_recentEvents.Any(r => r.ExePath.Equals(current.ExePath, StringComparison.OrdinalIgnoreCase) && r.IsActive))
                {
                    CameraStarted?.Invoke(this, current);
                }
            }

            // Find stops
            foreach (var recent in _recentEvents.Where(r => r.IsActive))
            {
                if (!currentEvents.Any(c => c.ExePath.Equals(recent.ExePath, StringComparison.OrdinalIgnoreCase) && c.IsActive))
                {
                    recent.StopTime = DateTimeOffset.Now;
                    CameraStopped?.Invoke(this, recent);
                }
            }

            // Update recent events
            _recentEvents.Clear();
            _recentEvents.AddRange(currentEvents);
        }
        catch
        {
            // Silently ignore registry access errors
        }
    }

    /// <summary>
    /// Read current camera usage from ConsentStore.
    /// </summary>
    public List<CameraUsageEvent> ReadCurrentUsage()
    {
        var events = new List<CameraUsageEvent>();

        try
        {
            using var webcamKey = Registry.CurrentUser.OpenSubKey(WebcamConsentStorePath);
            if (webcamKey == null)
                return events;

            foreach (var subKeyName in webcamKey.GetSubKeyNames())
            {
                // Skip NonPackaged for now, we'll handle it separately
                if (subKeyName.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    // Desktop apps
                    using var nonPackagedKey = webcamKey.OpenSubKey(subKeyName);
                    if (nonPackagedKey != null)
                    {
                        foreach (var appKey in nonPackagedKey.GetSubKeyNames())
                        {
                            var evt = ReadUsageEntry(nonPackagedKey, appKey);
                            if (evt != null)
                                events.Add(evt);
                        }
                    }
                }
                else
                {
                    // Packaged apps
                    var evt = ReadUsageEntry(webcamKey, subKeyName);
                    if (evt != null)
                        events.Add(evt);
                }
            }
        }
        catch
        {
            // Silently ignore
        }

        return events;
    }

    private CameraUsageEvent? ReadUsageEntry(RegistryKey parentKey, string keyName)
    {
        try
        {
            using var appKey = parentKey.OpenSubKey(keyName);
            if (appKey == null)
                return null;

            var lastUsedStart = appKey.GetValue("LastUsedTimeStart");
            var lastUsedStop = appKey.GetValue("LastUsedTimeStop");

            if (lastUsedStart is not long startTicks)
                return null;

            var startTime = DateTimeOffset.FromFileTime(startTicks);
            DateTimeOffset? stopTime = null;

            if (lastUsedStop is long stopTicks && stopTicks > 0)
                stopTime = DateTimeOffset.FromFileTime(stopTicks);

            var appName = GetFriendlyAppName(keyName);

            return new CameraUsageEvent
            {
                AppName = appName,
                ExePath = keyName,
                StartTime = startTime,
                StopTime = stopTime
            };
        }
        catch
        {
            return null;
        }
    }

    private string GetFriendlyAppName(string exePathOrPackage)
    {
        try
        {
            // For exe paths, extract filename
            if (exePathOrPackage.Contains('\\') || exePathOrPackage.Contains('/'))
            {
                var fileName = Path.GetFileNameWithoutExtension(exePathOrPackage);
                return fileName;
            }

            // For package names, try to extract friendly name
            if (exePathOrPackage.Contains('_'))
            {
                var parts = exePathOrPackage.Split('_');
                if (parts.Length > 0)
                    return parts[0];
            }

            return exePathOrPackage;
        }
        catch
        {
            return exePathOrPackage;
        }
    }

    /// <summary>
    /// Get the app currently using the camera, if any.
    /// </summary>
    public CameraUsageEvent? GetActiveUser()
    {
        return _recentEvents.FirstOrDefault(e => e.IsActive);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _pollTimer?.Dispose();
    }
}
