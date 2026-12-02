using System.Threading.Tasks;

namespace AppLock.Camera.Backends;

/// <summary>
/// A camera control backend. All members are safe to call from the UI thread; implementations
/// marshal work to their own worker thread where needed.
/// </summary>
public interface ICameraControlBackend : System.IDisposable
{
    /// <summary>Human-readable name for the diagnostics table.</summary>
    string Name { get; }

    /// <summary>
    /// Enumerates the properties and ranges of a camera. <paramref name="deviceId"/> is the
    /// WinRT device id (DeviceInformation.Id); implementations map it to their own identity.
    /// </summary>
    Task<CameraCapabilitySet> GetCapabilitiesAsync(string deviceId);

    /// <summary>Reads the current value of one property, or null when it is not supported.</summary>
    Task<PropertyValue?> GetPropertyAsync(string deviceId, CameraProperty property);

    /// <summary>
    /// Applies a value (and optional auto flag). Returns false when the driver rejected the
    /// value or silently ignored it (verified by reading it back).
    /// </summary>
    Task<bool> SetPropertyAsync(string deviceId, CameraProperty property, double value, bool auto);

    /// <summary>Drops any cached device filter; call after a refresh or on device removal.</summary>
    void InvalidateCache(string? deviceId = null);
}
