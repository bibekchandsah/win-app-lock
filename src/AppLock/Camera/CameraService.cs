using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AppLock.Camera.Backends;
using Microsoft.Win32;

namespace AppLock.Camera;

/// <summary>
/// Default <see cref="ICameraService"/> implementation. Enumeration uses WinRT device
/// information; property control uses the DirectShow backend, which works while another app
/// is streaming.
/// </summary>
public sealed class CameraService : ICameraService
{
    private const string ConsentStorePath =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";

    private readonly CameraEnumerator _enumerator = new();
    private readonly ICameraControlBackend _backend;
    private bool _disposed;

    public CameraService()
        : this(new DirectShowBackend())
    {
    }

    public CameraService(ICameraControlBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    // Raised by the camera usage monitor (access-control milestone); declared now so the
    // Island and Sync can subscribe without another interface change.
#pragma warning disable CS0067
    public event EventHandler<CameraStateChangedEventArgs>? CameraStateChanged;
#pragma warning restore CS0067
    public event EventHandler<CameraAccessChangedEventArgs>? AccessChanged;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task<List<CameraInfo>> GetCamerasAsync() => _enumerator.EnumerateAsync();

    public Task<CameraCapabilitySet> GetCapabilitiesAsync(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return Task.FromResult(new CameraCapabilitySet
            {
                DeviceId = deviceId ?? string.Empty,
                Error = "No camera selected."
            });
        }

        return _backend.GetCapabilitiesAsync(deviceId);
    }

    public Task<bool> SetPropertyAsync(string deviceId, CameraProperty property, double value, bool auto = false)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult(false);

        return _backend.SetPropertyAsync(deviceId, property, value, auto);
    }

    public Task<PropertyValue?> GetPropertyAsync(string deviceId, CameraProperty property)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult<PropertyValue?>(null);

        return _backend.GetPropertyAsync(deviceId, property);
    }

    public Task<CameraAccessState> GetAccessStateAsync() => Task.Run(ReadAccessState);

    public Task<bool> SetCameraAccessAsync(bool enabled) => Task.Run(() => SetCameraAccessCore(enabled));

    private bool SetCameraAccessCore(bool enabled)
    {
        var state = ReadAccessState();
        if (state.ManagedByPolicy)
            return false;

        try
        {
            var value = enabled ? "Allow" : "Deny";

            using (var packaged = Registry.CurrentUser.CreateSubKey(ConsentStorePath, writable: true))
                packaged?.SetValue("Value", value, RegistryValueKind.String);

            using (var desktop = Registry.CurrentUser.CreateSubKey(ConsentStorePath + @"\NonPackaged", writable: true))
                desktop?.SetValue("Value", value, RegistryValueKind.String);

            // Read back rather than assuming the write stuck.
            var readBack = ReadAccessState();
            if (readBack.Enabled != enabled)
                return false;

            AccessChanged?.Invoke(this, new CameraAccessChangedEventArgs
            {
                Enabled = readBack.Enabled,
                Reason = enabled ? "Camera access allowed" : "Camera access blocked"
            });

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public string? GetCurrentCameraUser(string deviceId)
    {
        // Per-app in-use tracking (ConsentStore LastUsedTimeStop) arrives in the access-control
        // milestone; the UI must not guess, so report unknown for now.
        return null;
    }

    public Task RefreshAsync()
    {
        _backend.InvalidateCache();
        return Task.CompletedTask;
    }

    private static CameraAccessState ReadAccessState()
    {
        var policy = ReadPolicy();
        if (policy == 0)
        {
            return new CameraAccessState
            {
                Enabled = false,
                ManagedByPolicy = true,
                Reason = "Managed by your organization"
            };
        }

        if (policy == 1)
        {
            return new CameraAccessState
            {
                Enabled = true,
                ManagedByPolicy = true,
                Reason = "Managed by your organization"
            };
        }

        bool packagedAllowed = ReadConsentValue(ConsentStorePath);
        bool desktopAllowed = ReadConsentValue(ConsentStorePath + @"\NonPackaged");

        return new CameraAccessState
        {
            Enabled = packagedAllowed && desktopAllowed,
            ManagedByPolicy = false
        };
    }

    private static bool ReadConsentValue(string path)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            var value = key?.GetValue("Value") as string;
            return !string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            // An unreadable permission key must not claim the camera is blocked.
            return true;
        }
    }

    private static int? ReadPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyPath);
            var value = key?.GetValue("LetAppsAccessCamera");
            return value switch
            {
                int number => number,
                string text when int.TryParse(text, out var parsed) => parsed,
                _ => null
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _backend.Dispose();
    }
}
