using System;
using System.Collections.Generic;
using System.Linq;

namespace AppLock.Camera;

/// <summary>
/// One property of one camera, as reported by the control backend.
/// Values are in the driver's native units (DirectShow proc-amp range).
/// </summary>
public sealed class CameraPropertyCapability
{
    public CameraProperty Property { get; set; }
    public bool Supported { get; set; }
    public bool CanSet { get; set; } = true;
    public double Min { get; set; }
    public double Max { get; set; }
    public double Step { get; set; } = 1;
    public double Default { get; set; }
    public double Current { get; set; }
    public bool SupportsAuto { get; set; }
    public bool IsAuto { get; set; }
    public string? Error { get; set; }

    public bool IsReadOnly => Supported && !CanSet;
}

/// <summary>
/// The capability set discovered for a single camera.
/// </summary>
public sealed class CameraCapabilitySet
{
    public string DeviceId { get; set; } = string.Empty;
    public string? Error { get; set; }
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.Now;
    public string Backend { get; set; } = "DirectShow";

    public Dictionary<CameraProperty, CameraPropertyCapability> Properties { get; } = new();

    public CameraPropertyCapability? Get(CameraProperty property)
        => Properties.TryGetValue(property, out var capability) ? capability : null;

    public bool IsSupported(CameraProperty property) => Get(property)?.Supported == true;

    public void Add(CameraPropertyCapability capability)
        => Properties[capability.Property] = capability;
}

/// <summary>
/// Display order and labels shared by the Camera page and future Island/Sync consumers.
/// </summary>
public static class CapabilityMatrix
{
    /// <summary>Properties shown in the Image section of the Camera page.</summary>
    public static readonly CameraProperty[] ImageProperties =
    {
        CameraProperty.Brightness,
        CameraProperty.Contrast,
        CameraProperty.Saturation,
        CameraProperty.Hue,
        CameraProperty.Sharpness,
        CameraProperty.Gamma,
        CameraProperty.Gain,
        CameraProperty.BacklightCompensation,
        CameraProperty.WhiteBalance
    };

    /// <summary>Properties shown in the Exposure section of the Camera page.</summary>
    public static readonly CameraProperty[] ExposureProperties =
    {
        CameraProperty.Exposure,
        CameraProperty.ExposureCompensation,
        CameraProperty.PowerLineFrequency
    };

    /// <summary>Properties shown in the Focus section of the Camera page.</summary>
    public static readonly CameraProperty[] FocusProperties =
    {
        CameraProperty.Focus,
        CameraProperty.FocusDistance
    };

    /// <summary>Properties shown in the Zoom section of the Camera page.</summary>
    public static readonly CameraProperty[] ZoomProperties =
    {
        CameraProperty.Zoom,
        CameraProperty.Pan,
        CameraProperty.Tilt,
        CameraProperty.Roll
    };

    public static string DisplayName(CameraProperty property) => property switch
    {
        CameraProperty.Brightness => "Brightness",
        CameraProperty.Contrast => "Contrast",
        CameraProperty.Saturation => "Saturation",
        CameraProperty.Hue => "Hue",
        CameraProperty.Sharpness => "Sharpness",
        CameraProperty.Gamma => "Gamma",
        CameraProperty.Gain => "Gain",
        CameraProperty.BacklightCompensation => "Backlight comp",
        CameraProperty.WhiteBalance => "White balance",
        CameraProperty.WhiteBalanceTemperature => "Temperature",
        CameraProperty.PowerLineFrequency => "Anti-flicker",
        CameraProperty.Exposure => "Exposure",
        CameraProperty.ExposureCompensation => "Exposure comp",
        CameraProperty.Focus => "Focus",
        CameraProperty.FocusDistance => "Focus distance",
        CameraProperty.Zoom => "Zoom",
        CameraProperty.Pan => "Pan",
        CameraProperty.Tilt => "Tilt",
        CameraProperty.Roll => "Roll",
        _ => property.ToString()
    };

    public static IReadOnlyList<CameraPropertyCapability> SupportedImageProperties(CameraCapabilitySet set)
        => ImageProperties
            .Select(set.Get)
            .Where(c => c is { Supported: true })
            .Cast<CameraPropertyCapability>()
            .ToList();
}
