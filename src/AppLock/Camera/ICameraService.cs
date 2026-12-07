using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AppLock.Camera;

/// <summary>
/// Camera control service exposed to the UI, the Island, and Sync.
/// </summary>
public interface ICameraService : IDisposable
{
    event EventHandler<CameraStateChangedEventArgs>? CameraStateChanged;
    event EventHandler<CameraAccessChangedEventArgs>? AccessChanged;

    Task InitializeAsync();

    /// <summary>Enumerates usable webcams. IR / Windows Hello sensors are filtered out.</summary>
    Task<List<CameraInfo>> GetCamerasAsync();

    /// <summary>Discovers the properties the camera reports through the active backend.</summary>
    Task<CameraCapabilitySet> GetCapabilitiesAsync(string deviceId);

    Task<bool> SetPropertyAsync(string deviceId, CameraProperty property, double value, bool auto = false);

    Task<PropertyValue?> GetPropertyAsync(string deviceId, CameraProperty property);

    /// <summary>Reads the current camera permission back from Windows.</summary>
    Task<CameraAccessState> GetAccessStateAsync();

    /// <summary>
    /// Turns camera access on or off using the configured method (privacy switch in this milestone).
    /// </summary>
    Task<bool> SetCameraAccessAsync(bool enabled);

    /// <summary>Checks via PnP whether the specified camera device instance is currently enabled.</summary>
    Task<bool> IsDeviceEnabledAsync(string deviceInstancePath);

    /// <summary>Globally enables or disables the physical camera device via PnP (matches Windows Cameras settings).</summary>
    Task<bool> SetDeviceEnabledAsync(string deviceInstancePath, bool enabled);

    /// <summary>Disables and re-enables the physical camera device in one step.</summary>
    Task<bool> RestartDeviceAsync(string deviceInstancePath);

    /// <summary>Returns the app that is using the camera right now, when Windows exposes it.</summary>
    string? GetCurrentCameraUser(string deviceId);

    /// <summary>Drops cached device handles and re-reads capabilities on the next request.</summary>
    Task RefreshAsync();
}

public sealed class CameraAccessState
{
    public bool Enabled { get; set; } = true;
    public bool ManagedByPolicy { get; set; }
    public string? Reason { get; set; }
}

public sealed class CameraStateChangedEventArgs : EventArgs
{
    public string DeviceId { get; set; } = string.Empty;
    public string? CurrentUser { get; set; }
    public bool IsInUse { get; set; }
}

public sealed class CameraAccessChangedEventArgs : EventArgs
{
    public bool Enabled { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public enum CameraProperty
{
    Brightness,
    Contrast,
    Saturation,
    Hue,
    Sharpness,
    Gamma,
    Gain,
    BacklightCompensation,
    WhiteBalance,
    WhiteBalanceTemperature,
    PowerLineFrequency,
    Exposure,
    ExposureCompensation,
    Focus,
    FocusDistance,
    Zoom,
    Pan,
    Tilt,
    Roll
}

public class PropertyValue
{
    public double Value { get; set; }
    public bool Auto { get; set; }
}
