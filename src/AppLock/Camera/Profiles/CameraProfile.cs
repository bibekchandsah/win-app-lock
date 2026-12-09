using System;
using System.Collections.Generic;
using System.Linq;
using AppLock.Camera.Virtual;

namespace AppLock.Camera.Profiles;

/// <summary>
/// A saved camera configuration profile.
/// </summary>
public sealed class CameraProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "Untitled Profile";
    public Dictionary<CameraProperty, PropertyValue> Values { get; set; } = new();
    public bool PreviewMirror { get; set; } = true;
    public bool ShowGrid { get; set; }
    public List<WatermarkLayer> WatermarkLayers { get; set; } = new();
    public bool IsPreset { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.Now;

    public CameraProfile Clone()
    {
        var clone = new CameraProfile
        {
            Id = Guid.NewGuid().ToString(),
            Name = Name,
            PreviewMirror = PreviewMirror,
            ShowGrid = ShowGrid,
            WatermarkLayers = WatermarkLayers.Select(l => l.Clone(newId: true)).ToList(),
            IsPreset = false,
            CreatedAt = DateTimeOffset.Now,
            ModifiedAt = DateTimeOffset.Now
        };

        foreach (var kvp in Values)
        {
            clone.Values[kvp.Key] = new PropertyValue
            {
                Value = kvp.Value.Value,
                Auto = kvp.Value.Auto
            };
        }

        return clone;
    }
}

/// <summary>
/// Camera-specific state including profiles and active profile.
/// </summary>
public sealed class CameraState
{
    public string DeviceId { get; set; } = string.Empty;
    public string? DefaultProfileId { get; set; }
    public string? ActiveProfileId { get; set; }
    public List<CameraProfile> Profiles { get; set; } = new();
}

/// <summary>
/// Maps an application to a camera profile.
/// </summary>
public sealed class CameraAppRule
{
    public string ExePath { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileName { get; set; } = string.Empty;
}
