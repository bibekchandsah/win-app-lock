using System.Collections.Generic;

namespace AppLock.Camera.Profiles;

/// <summary>
/// Built-in camera profile presets.
/// </summary>
public static class Presets
{
    public static List<CameraProfile> GetBuiltInPresets()
    {
        return new List<CameraProfile>
        {
            CreateNaturalPreset(),
            CreateBrightRoomPreset(),
            CreateLowLightPreset(),
            CreateMeetingPreset(),
            CreateMirrorPreset()
        };
    }

    private static CameraProfile CreateNaturalPreset()
    {
        return new CameraProfile
        {
            Id = "preset-natural",
            Name = "Natural (defaults)",
            IsPreset = true,
            PreviewMirror = true,
            Values = new Dictionary<CameraProperty, PropertyValue>
            {
                // Uses camera defaults, so values are set to common default ranges
                [CameraProperty.Brightness] = new PropertyValue { Value = 0, Auto = false },
                [CameraProperty.Contrast] = new PropertyValue { Value = 0, Auto = false },
                [CameraProperty.Saturation] = new PropertyValue { Value = 0, Auto = false },
                [CameraProperty.WhiteBalance] = new PropertyValue { Auto = true },
                [CameraProperty.Exposure] = new PropertyValue { Auto = true },
                [CameraProperty.Focus] = new PropertyValue { Auto = true }
            }
        };
    }

    private static CameraProfile CreateBrightRoomPreset()
    {
        return new CameraProfile
        {
            Id = "preset-bright-room",
            Name = "Bright room",
            IsPreset = true,
            Values = new Dictionary<CameraProperty, PropertyValue>
            {
                [CameraProperty.Brightness] = new PropertyValue { Value = -20, Auto = false },
                [CameraProperty.Contrast] = new PropertyValue { Value = 10, Auto = false },
                [CameraProperty.Saturation] = new PropertyValue { Value = 5, Auto = false },
                [CameraProperty.Exposure] = new PropertyValue { Value = -1, Auto = false },
                [CameraProperty.WhiteBalance] = new PropertyValue { Auto = true }
            }
        };
    }

    private static CameraProfile CreateLowLightPreset()
    {
        return new CameraProfile
        {
            Id = "preset-low-light",
            Name = "Low light",
            IsPreset = true,
            Values = new Dictionary<CameraProperty, PropertyValue>
            {
                [CameraProperty.Brightness] = new PropertyValue { Value = 20, Auto = false },
                [CameraProperty.Gain] = new PropertyValue { Value = 50, Auto = false },
                [CameraProperty.Sharpness] = new PropertyValue { Value = 3, Auto = false },
                [CameraProperty.BacklightCompensation] = new PropertyValue { Value = 1, Auto = false },
                [CameraProperty.Exposure] = new PropertyValue { Value = 1, Auto = false }
            }
        };
    }

    private static CameraProfile CreateMeetingPreset()
    {
        return new CameraProfile
        {
            Id = "preset-meeting",
            Name = "Meeting",
            IsPreset = true,
            Values = new Dictionary<CameraProperty, PropertyValue>
            {
                [CameraProperty.Brightness] = new PropertyValue { Value = 5, Auto = false },
                [CameraProperty.Contrast] = new PropertyValue { Value = 5, Auto = false },
                [CameraProperty.Saturation] = new PropertyValue { Value = 10, Auto = false },
                [CameraProperty.Sharpness] = new PropertyValue { Value = 5, Auto = false },
                [CameraProperty.WhiteBalance] = new PropertyValue { Auto = true },
                [CameraProperty.Focus] = new PropertyValue { Auto = true }
            }
        };
    }

    private static CameraProfile CreateMirrorPreset()
    {
        return new CameraProfile
        {
            Id = "preset-mirror",
            Name = "Mirror",
            IsPreset = true,
            PreviewMirror = true,
            Values = new Dictionary<CameraProperty, PropertyValue>
            {
                [CameraProperty.WhiteBalance] = new PropertyValue { Auto = true },
                [CameraProperty.Exposure] = new PropertyValue { Auto = true },
                [CameraProperty.Focus] = new PropertyValue { Auto = true }
            }
        };
    }
}
