using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace AppLock.Camera;

/// <summary>
/// Enumerates available cameras, filtering out IR/Hello cameras
/// </summary>
public class CameraEnumerator
{
    public async Task<List<CameraInfo>> EnumerateAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        var cameras = new List<CameraInfo>();

        foreach (var device in devices)
        {
            // Skip if this is likely an IR/Hello camera
            if (IsInfraredCamera(device))
                continue;

            var info = new CameraInfo
            {
                Id = device.Id,
                Name = device.Name,
                IsEnabled = device.IsEnabled,
                DeviceInstancePath = GetDeviceInstancePath(device)
            };

            cameras.Add(info);
        }

        // Also include disabled physical cameras (ConfigManagerErrorCode == 22) so the user
        // can still see and re-enable them when disabled via AppLock or Windows Settings.
        await Task.Run(() => AppendDisabledPnpCameras(cameras));

        return cameras;
    }

    private void AppendDisabledPnpCameras(List<CameraInfo> cameras)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE (PNPClass = 'Camera' OR PNPClass = 'Image') AND ConfigManagerErrorCode = 22");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? string.Empty;
                var instanceId = obj["DeviceID"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(instanceId))
                    continue;

                var lower = name.ToLowerInvariant();
                if (lower.Contains("infrared") || lower.Contains("ir camera") || lower.Contains("windows hello") || lower.Contains("applock camera"))
                    continue;

                if (cameras.Any(c => string.Equals(c.DeviceInstancePath, instanceId, StringComparison.OrdinalIgnoreCase)))
                    continue;

                cameras.Add(new CameraInfo
                {
                    Id = instanceId,
                    Name = name,
                    IsEnabled = false,
                    DeviceInstancePath = instanceId
                });
            }
        }
        catch { }
    }

    private bool IsInfraredCamera(DeviceInformation device)
    {
        // Check for common IR camera indicators
        var name = device.Name.ToLowerInvariant();
        return name.Contains("infrared") ||
               name.Contains("ir camera") ||
               name.Contains("windows hello") ||
               name.Contains("applock camera");
    }

    private string GetDeviceInstancePath(DeviceInformation device)
    {
        // Try to get the device instance path for unique identification
        if (device.Properties.TryGetValue("System.Devices.DeviceInstanceId", out var path))
        {
            return path?.ToString() ?? device.Id;
        }
        return device.Id;
    }

    public async Task<CameraCapabilities> GetCapabilitiesAsync(string deviceId)
    {
        var capabilities = new CameraCapabilities
        {
            DeviceId = deviceId
        };

        try
        {
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                StreamingCaptureMode = StreamingCaptureMode.Video
            };

            using var capture = new MediaCapture();
            await capture.InitializeAsync(settings);

            var controller = capture.VideoDeviceController;

            // Test all properties that exist in VideoDeviceController
            capabilities.Brightness = GetControlCapability(controller.Brightness);
            capabilities.Contrast = GetControlCapability(controller.Contrast);
            capabilities.Hue = GetControlCapability(controller.Hue);
            capabilities.WhiteBalance = GetControlCapability(controller.WhiteBalance);
            capabilities.BacklightCompensation = GetControlCapability(controller.BacklightCompensation);
            capabilities.Pan = GetControlCapability(controller.Pan);
            capabilities.Tilt = GetControlCapability(controller.Tilt);
            capabilities.Roll = GetControlCapability(controller.Roll);
            capabilities.Zoom = GetControlCapability(controller.Zoom);
            capabilities.Exposure = GetControlCapability(controller.Exposure);
            
            // Note: Saturation, Sharpness, Gamma, Gain are not in WinRT VideoDeviceController
            // They must be accessed via DirectShow IAMVideoProcAmp (Milestone 2)

            // Focus control
            if (controller.FocusControl.Supported)
            {
                capabilities.Focus = new ControlCapability
                {
                    Supported = true,
                    SupportsAuto = controller.FocusControl.SupportedFocusModes.Contains(Windows.Media.Devices.FocusMode.Auto),
                    SupportedModes = controller.FocusControl.SupportedFocusModes.Select(m => m.ToString()).ToList()
                };
            }

            // Exposure compensation
            if (controller.ExposureCompensationControl.Supported)
            {
                var expComp = controller.ExposureCompensationControl;
                capabilities.ExposureCompensation = new ControlCapability
                {
                    Supported = true,
                    Min = expComp.Min,
                    Max = expComp.Max,
                    Step = expComp.Step,
                    Default = 0
                };
            }

            // Flash and torch
            if (controller.FlashControl.Supported)
            {
                capabilities.Flash = new ControlCapability
                {
                    Supported = true,
                    SupportsAuto = controller.FlashControl.Auto
                };
            }

            if (controller.TorchControl.Supported)
            {
                capabilities.Torch = new ControlCapability { Supported = true };
            }

            // Available formats
            var frameSource = capture.FrameSources.Values.FirstOrDefault(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview || 
                                                                               s.Info.MediaStreamType == MediaStreamType.VideoRecord);
            if (frameSource != null)
            {
                capabilities.SupportedFormats = frameSource.SupportedFormats
                    .Select(f => $"{f.VideoFormat.Width}x{f.VideoFormat.Height} @ {f.FrameRate.Numerator / (double)f.FrameRate.Denominator:F0}fps {f.Subtype}")
                    .Take(10) // Limit to first 10 for display
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            capabilities.Error = ex.Message;
        }

        return capabilities;
    }

    private ControlCapability GetControlCapability(Windows.Media.Devices.MediaDeviceControl control)
    {
        if (control == null || !control.Capabilities.Supported)
            return new ControlCapability { Supported = false };

        var cap = control.Capabilities;
        return new ControlCapability
        {
            Supported = true,
            Min = cap.Min,
            Max = cap.Max,
            Step = cap.Step,
            Default = cap.Default,
            SupportsAuto = cap.AutoModeSupported
        };
    }
}

public class CameraInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsEnabled { get; set; }
    public string DeviceInstancePath { get; set; } = "";
}

public class CameraCapabilities
{
    public string DeviceId { get; set; } = "";
    public string? Error { get; set; }

    public ControlCapability Brightness { get; set; } = new();
    public ControlCapability Contrast { get; set; } = new();
    public ControlCapability Saturation { get; set; } = new();
    public ControlCapability Hue { get; set; } = new();
    public ControlCapability Sharpness { get; set; } = new();
    public ControlCapability Gamma { get; set; } = new();
    public ControlCapability WhiteBalance { get; set; } = new();
    public ControlCapability BacklightCompensation { get; set; } = new();
    public ControlCapability Gain { get; set; } = new();
    public ControlCapability Pan { get; set; } = new();
    public ControlCapability Tilt { get; set; } = new();
    public ControlCapability Roll { get; set; } = new();
    public ControlCapability Zoom { get; set; } = new();
    public ControlCapability Exposure { get; set; } = new();
    public ControlCapability ExposureCompensation { get; set; } = new();
    public ControlCapability Focus { get; set; } = new();
    public ControlCapability Flash { get; set; } = new();
    public ControlCapability Torch { get; set; } = new();

    public List<string> SupportedFormats { get; set; } = new();
}

public class ControlCapability
{
    public bool Supported { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public double Step { get; set; }
    public double Default { get; set; }
    public bool SupportsAuto { get; set; }
    public List<string> SupportedModes { get; set; } = new();
}
