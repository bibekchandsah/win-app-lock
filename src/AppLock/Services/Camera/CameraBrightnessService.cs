using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Microsoft.Win32;

namespace AppLock.Services.Camera;

/// <summary>
/// Service for controlling camera brightness settings.
/// Uses Windows Registry to sync with Windows Settings camera brightness.
/// </summary>
public class CameraBrightnessService : IDisposable
{
    private MediaCapture? _mediaCapture;
    private VideoDeviceController? _videoController;
    private string? _currentDeviceId;
    private bool _isInitialized;
    private bool _disposed;
    private bool _usingExclusiveControl;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _deviceLock = new();

    // Registry path for camera settings
    private const string CameraSettingsRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged";

    public event EventHandler<double>? BrightnessChanged;

    /// <summary>
    /// Gets whether the service is initialized and has a camera available.
    /// </summary>
    public bool IsAvailable => _isInitialized && _videoController != null;

    /// <summary>
    /// Gets whether camera brightness control is available.
    /// </summary>
    public bool SupportsBrightness => _isInitialized;

    /// <summary>
    /// Gets the minimum brightness value (always 0 to match Windows Settings).
    /// </summary>
    public double MinBrightness => 0;

    /// <summary>
    /// Gets the maximum brightness value (always 100 to match Windows Settings).
    /// </summary>
    public double MaxBrightness => 100;

    /// <summary>
    /// Gets the brightness step value (1% increments).
    /// </summary>
    public double BrightnessStep => 1;

    /// <summary>
    /// Gets or sets the current brightness value.
    /// Returns null if brightness control is not supported.
    /// Reads from Windows Registry to match Windows Settings behavior.
    /// </summary>
    public double? CurrentBrightness
    {
        get
        {
            if (!_isInitialized)
                return null;

            // The camera device is the source of truth: the Windows Settings camera slider writes
            // the same VideoProcAmp brightness property, so reading it keeps us in sync.
            var deviceValue = GetDeviceBrightness();
            if (deviceValue.HasValue)
                return deviceValue.Value;

            // Fallback to the last value written through this app
            return GetRegistryBrightness();
        }
    }

    /// <summary>
    /// Reads the camera's own brightness (Bridge/VideoProcAmp property) normalized to 0-100.
    /// This is the value Windows Settings' camera brightness slider shows and writes.
    /// </summary>
    private double? GetDeviceBrightness()
    {
        if (_videoController == null)
            return null;

        try
        {
            var brightness = ReadNormalizedValue(_videoController.Brightness);
            if (brightness.HasValue)
                return brightness;

            // Some drivers only expose exposure
            return ReadNormalizedValue(_videoController.Exposure);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error getting device brightness: {ex.Message}");
            return null;
        }
    }

    /// <summary>Reads a device control value and maps it from its device range into 0-100.</summary>
    private static double? ReadNormalizedValue(MediaDeviceControl? control)
    {
        if (control == null)
            return null;

        var caps = control.Capabilities;
        if (caps == null || !caps.Supported)
            return null;

        if (!control.TryGetValue(out double raw))
            return null;

        if (caps.Max > caps.Min)
        {
            double percent = (raw - caps.Min) / (caps.Max - caps.Min) * 100.0;
            return Math.Clamp(percent, 0, 100);
        }

        return Math.Clamp(raw, 0, 100);
    }

    /// <summary>
    /// Initialize the service by finding and opening the first available camera.
    /// </summary>
    public async Task<bool> InitializeAsync()
    {
        if (_disposed) return false;
        if (_isInitialized && _videoController != null)
            return true;

        await _initLock.WaitAsync();
        try
        {
            if (_disposed) return false;
            if (_isInitialized && _videoController != null)
                return true;

            // Find all video capture devices
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            if (devices.Count == 0)
            {
                Debug.WriteLine("[CameraBrightness] No camera devices found");
                return false;
            }

            // Prefer the first real hardware camera over virtual cameras (e.g. AppLock/OBS/VirtualCam)
            var device = devices.FirstOrDefault(d => !IsVirtualCameraName(d.Name)) ?? devices[0];
            _currentDeviceId = device.Id;

            Debug.WriteLine($"[CameraBrightness] Selected camera: {device.Name} (ID: {device.Id})");

            return await InitializeDeviceCoreAsync(_currentDeviceId);
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"[CameraBrightness] Camera access denied: {ex.Message}");
            Debug.WriteLine("[CameraBrightness] Make sure camera permission is granted in Windows Settings > Privacy > Camera");
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Initialization failed: {ex.Message}");
            return false;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static bool IsVirtualCameraName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("AppLock", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("OBS", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> InitializeDeviceCoreAsync(string deviceId)
    {
        // Try ExclusiveControl first because SharedReadOnly frequently blocks writes to
        // VideoProcAmp brightness/exposure in standard (non-admin) mode.
        // If another app is actively streaming from the camera, fall back to SharedReadOnly.
        foreach (var mode in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
        {
            MediaCapture? candidate = null;
            try
            {
                candidate = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    SharingMode = mode
                };

                await candidate.InitializeAsync(settings);
                var controller = candidate.VideoDeviceController;
                bool hasBrightness = controller?.Brightness?.Capabilities?.Supported == true;
                bool hasExposure = controller?.Exposure?.Capabilities?.Supported == true;

                lock (_deviceLock)
                {
                    _mediaCapture?.Dispose();
                    _mediaCapture = candidate;
                    _videoController = controller;
                    _currentDeviceId = deviceId;
                    _usingExclusiveControl = mode == MediaCaptureSharingMode.ExclusiveControl;
                    _isInitialized = true;
                }

                Debug.WriteLine($"[CameraBrightness] Initialized with SharingMode={mode} (Brightness={hasBrightness}, Exposure={hasExposure})");
                return true;
            }
            catch (Exception ex)
            {
                try { candidate?.Dispose(); } catch { }
                Debug.WriteLine($"[CameraBrightness] Init with SharingMode={mode} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        lock (_deviceLock)
        {
            _isInitialized = false;
            _videoController = null;
        }
        return false;
    }

    private void ResetConnection()
    {
        lock (_deviceLock)
        {
            try { _mediaCapture?.Dispose(); } catch { }
            _mediaCapture = null;
            _videoController = null;
            _isInitialized = false;
            _usingExclusiveControl = false;
        }
    }

    /// <summary>
    /// Sets the camera brightness to the specified value.
    /// Syncs with Windows Settings by writing to registry.
    /// </summary>
    /// <param name="brightness">Brightness value (0-100 to match Windows Settings)</param>
    /// <returns>True if successful, false otherwise</returns>
    public bool SetBrightness(double brightness)
    {
        if (_disposed) return false;

        try
        {
            int brightnessInt = (int)Math.Clamp(brightness, 0, 100);

            if (!_isInitialized || _videoController == null)
            {
                try { InitializeAsync().GetAwaiter().GetResult(); } catch { }
            }

            // Apply to the real camera device first.
            bool appliedToDevice = ApplyBrightnessToDevice(brightnessInt);

            // If writing failed (stale MediaCapture or SharedReadOnly rejecting writes),
            // re-initialize once (preferring ExclusiveControl) and retry.
            if (!appliedToDevice && !_usingExclusiveControl)
            {
                ResetConnection();
                if (InitializeAsync().GetAwaiter().GetResult())
                    appliedToDevice = ApplyBrightnessToDevice(brightnessInt);
            }
            else if (!appliedToDevice)
            {
                ResetConnection();
                if (InitializeAsync().GetAwaiter().GetResult())
                    appliedToDevice = ApplyBrightnessToDevice(brightnessInt);
            }

            // Always persist the cache key for Windows Settings parity.
            bool registryOk = SetRegistryBrightnessCache(brightnessInt);

            if (appliedToDevice || registryOk)
            {
                Debug.WriteLine($"[CameraBrightness] SetBrightness({brightnessInt}%): device={appliedToDevice}, registry={registryOk}, exclusive={_usingExclusiveControl}");
                BrightnessChanged?.Invoke(this, brightnessInt);
                return appliedToDevice;
            }

            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error setting brightness: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Enables or disables automatic brightness/exposure (if supported).
    /// </summary>
    public bool SetAutoBrightness(bool enable)
    {
        if (!SupportsBrightness || _videoController == null)
            return false;

        try
        {
            // Try Exposure first
            if (_videoController.Exposure?.Capabilities?.Supported == true)
            {
                if (_videoController.Exposure.TrySetAuto(enable))
                {
                    Debug.WriteLine($"[CameraBrightness] Auto exposure {(enable ? "enabled" : "disabled")}");
                    return true;
                }
            }
            // Fallback to Brightness
            else if (_videoController.Brightness?.Capabilities?.Supported == true)
            {
                if (_videoController.Brightness.TrySetAuto(enable))
                {
                    Debug.WriteLine($"[CameraBrightness] Auto brightness {(enable ? "enabled" : "disabled")}");
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error setting auto brightness: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Gets a list of all available camera devices.
    /// </summary>
    public async Task<List<DeviceInformation>> GetAvailableCamerasAsync()
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return devices.ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error getting cameras: {ex.Message}");
            return new List<DeviceInformation>();
        }
    }

    /// <summary>
    /// Switches to a different camera device.
    /// </summary>
    public async Task<bool> SwitchCameraAsync(string deviceId)
    {
        if (_currentDeviceId == deviceId && _isInitialized)
            return true;

        // Dispose current camera
        _mediaCapture?.Dispose();
        _mediaCapture = null;
        _videoController = null;
        _isInitialized = false;
        _currentDeviceId = null;

        // Initialize with new device
        try
        {
            _currentDeviceId = deviceId;
            _mediaCapture = new MediaCapture();
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            };

            await _mediaCapture.InitializeAsync(settings);
            _videoController = _mediaCapture.VideoDeviceController;
            _isInitialized = true;

            Debug.WriteLine($"[CameraBrightness] Switched to camera: {deviceId}");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Failed to switch camera: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        _mediaCapture?.Dispose();
        _mediaCapture = null;
        _videoController = null;
        _isInitialized = false;

        Debug.WriteLine("[CameraBrightness] Disposed");
    }

    // ── Registry-based brightness control (matches Windows Settings) ──────────

    /// <summary>
    /// Gets the brightness value from Windows Registry.
    /// This is where Windows Settings stores the camera brightness.
    /// Returns value in range 0-100.
    /// </summary>
    private double? GetRegistryBrightness()
    {
        try
        {
            // Windows 11 stores camera settings in:
            // HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Camera\Brightness
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Camera");
            if (key != null)
            {
                var value = key.GetValue("Brightness");
                if (value != null && int.TryParse(value.ToString(), out int brightness))
                {
                    Debug.WriteLine($"[CameraBrightness] Registry brightness: {brightness}");
                    return brightness;
                }
            }

            // Alternative location for some cameras
            using var key2 = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\MediaFoundation\Platform");
            if (key2 != null)
            {
                var value = key2.GetValue("Brightness");
                if (value != null && int.TryParse(value.ToString(), out int brightness))
                {
                    Debug.WriteLine($"[CameraBrightness] Platform brightness: {brightness}");
                    return brightness;
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error reading registry brightness: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Sets the brightness value in Windows Registry.
    /// This updates the same value that Windows Settings uses.
    /// </summary>
    private bool SetRegistryBrightnessCache(int brightness)
    {
        try
        {
            brightness = Math.Clamp(brightness, 0, 100);
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Camera");
            if (key != null)
            {
                key.SetValue("Brightness", brightness, RegistryValueKind.DWord);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error writing registry brightness: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Applies brightness to the actual camera device.
    /// Maps 0-100 range to device-specific range.
    /// </summary>
    private bool ApplyBrightnessToDevice(double brightnessPercent)
    {
        VideoDeviceController? controller;
        lock (_deviceLock)
            controller = _videoController;

        if (controller == null)
            return false;

        try
        {
            // Windows Settings' brightness slider writes the VideoProcAmp brightness property, so
            // use that control first; exposure is a different property and would not line up with
            // the brightness value shown in Windows Settings.
            if (ApplyNormalizedValue(controller.Brightness, brightnessPercent))
            {
                Debug.WriteLine($"[CameraBrightness] Applied {brightnessPercent:0}% to camera brightness");
                return true;
            }

            if (ApplyNormalizedValue(controller.Exposure, brightnessPercent))
            {
                Debug.WriteLine($"[CameraBrightness] Applied {brightnessPercent:0}% to camera exposure");
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CameraBrightness] Error applying brightness to device: {ex.Message}");
            return false;
        }
    }

    /// <summary>Maps a 0-100 value onto a device control's own range and writes it.</summary>
    private static bool ApplyNormalizedValue(MediaDeviceControl? control, double percent)
    {
        if (control == null)
            return false;

        var caps = control.Capabilities;
        if (caps == null || !caps.Supported)
            return false;

        double deviceValue = caps.Max > caps.Min
            ? caps.Min + (Math.Clamp(percent, 0, 100) / 100.0) * (caps.Max - caps.Min)
            : Math.Clamp(percent, 0, 100);

        try { control.TrySetAuto(false); } catch { /* auto is not supported for this control */ }

        return control.TrySetValue(deviceValue);
    }
}
