using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Services;

namespace AppLock.Camera.Profiles;

/// <summary>
/// Manages camera profiles: save, load, apply, and preset initialization.
/// </summary>
public sealed class ProfileManager
{
    private readonly ICameraService _cameraService;
    private readonly Dictionary<string, CameraState> _cameraStates = new();

    public event EventHandler<ProfileAppliedEventArgs>? ProfileApplied;

    public ProfileManager(ICameraService cameraService)
    {
        _cameraService = cameraService ?? throw new ArgumentNullException(nameof(cameraService));
    }

    /// <summary>
    /// Get or create camera state for the specified device.
    /// </summary>
    public CameraState GetCameraState(string deviceId)
    {
        if (!_cameraStates.TryGetValue(deviceId, out var state))
        {
            state = new CameraState { DeviceId = deviceId };
            InitializeWithPresets(state);
            LoadPersistedCustomProfiles(deviceId, state);
            _cameraStates[deviceId] = state;
        }

        return state;
    }

    private static void LoadPersistedCustomProfiles(string deviceId, CameraState state)
    {
        try
        {
            var cameras = ServiceContainer.Settings.Camera.Cameras;
            if (cameras == null || !cameras.TryGetValue(deviceId, out var persisted))
                return;

            if (persisted.Profiles != null)
            {
                foreach (var saved in persisted.Profiles)
                {
                    if (string.IsNullOrWhiteSpace(saved.Id) || state.Profiles.Any(p => p.Id == saved.Id))
                        continue;

                    var profile = new CameraProfile
                    {
                        Id = saved.Id,
                        Name = saved.Name ?? "",
                        IsPreset = false,
                        PreviewMirror = saved.PreviewMirror,
                        ShowGrid = saved.ShowGrid,
                        Values = new Dictionary<CameraProperty, PropertyValue>()
                    };

                    if (saved.Values != null)
                    {
                        foreach (var kvp in saved.Values)
                        {
                            if (Enum.TryParse<CameraProperty>(kvp.Key, out var prop))
                            {
                                profile.Values[prop] = new PropertyValue
                                {
                                    Value = kvp.Value.Value,
                                    Auto = kvp.Value.Auto
                                };
                            }
                        }
                    }

                    state.Profiles.Add(profile);
                }
            }

            if (!string.IsNullOrWhiteSpace(persisted.DefaultProfileId)
                && state.Profiles.Any(p => p.Id == persisted.DefaultProfileId))
            {
                state.DefaultProfileId = persisted.DefaultProfileId;
            }

            if (!string.IsNullOrWhiteSpace(persisted.ActiveProfileId)
                && state.Profiles.Any(p => p.Id == persisted.ActiveProfileId))
            {
                state.ActiveProfileId = persisted.ActiveProfileId;
            }
        }
        catch { }
    }

    private static void PersistCameraState(string deviceId, CameraState state)
    {
        try
        {
            var settings = ServiceContainer.Settings;
            settings.Camera.Cameras ??= new Dictionary<string, AppLock.Models.CameraState>();

            var persisted = new AppLock.Models.CameraState
            {
                DefaultProfileId = state.DefaultProfileId ?? "",
                ActiveProfileId = state.ActiveProfileId ?? "",
                Profiles = state.Profiles
                    .Where(p => !p.IsPreset)
                    .Select(p =>
                    {
                        var mp = new AppLock.Models.CameraProfile
                        {
                            Id = p.Id,
                            Name = p.Name,
                            PreviewMirror = p.PreviewMirror,
                            ShowGrid = p.ShowGrid,
                            Values = new Dictionary<string, AppLock.Models.PropValue>()
                        };
                        foreach (var kvp in p.Values)
                        {
                            mp.Values[kvp.Key.ToString()] = new AppLock.Models.PropValue
                            {
                                Value = kvp.Value.Value,
                                Auto = kvp.Value.Auto
                            };
                        }
                        return mp;
                    })
                    .ToList()
            };

            settings.Camera.Cameras[deviceId] = persisted;
            ServiceContainer.SettingsStore.Save(settings);
        }
        catch { }
    }

    /// <summary>
    /// Initialize a new camera state with built-in presets.
    /// </summary>
    private void InitializeWithPresets(CameraState state)
    {
        var presets = Presets.GetBuiltInPresets();
        foreach (var preset in presets)
        {
            state.Profiles.Add(preset);
        }

        // Set Natural as default
        var natural = state.Profiles.FirstOrDefault(p => p.Name.Contains("Natural"));
        if (natural != null)
        {
            state.DefaultProfileId = natural.Id;
            state.ActiveProfileId = natural.Id;
        }
    }

    /// <summary>
    /// Get all profiles for a camera.
    /// </summary>
    public List<CameraProfile> GetProfiles(string deviceId)
    {
        var state = GetCameraState(deviceId);
        return state.Profiles;
    }

    /// <summary>
    /// Get a specific profile by ID.
    /// </summary>
    public CameraProfile? GetProfile(string deviceId, string profileId)
    {
        var state = GetCameraState(deviceId);
        return state.Profiles.FirstOrDefault(p => p.Id == profileId);
    }

    /// <summary>
    /// Get the active profile for a camera.
    /// </summary>
    public CameraProfile? GetActiveProfile(string deviceId)
    {
        var state = GetCameraState(deviceId);
        if (state.ActiveProfileId != null)
            return GetProfile(deviceId, state.ActiveProfileId);

        return null;
    }

    /// <summary>
    /// Save a new profile or update an existing one.
    /// </summary>
    public CameraProfile SaveProfile(string deviceId, CameraProfile profile)
    {
        var state = GetCameraState(deviceId);
        var existing = state.Profiles.FirstOrDefault(p => p.Id == profile.Id);

        if (existing != null)
        {
            // Update existing
            existing.Name = profile.Name;
            existing.Values = profile.Values;
            existing.PreviewMirror = profile.PreviewMirror;
            existing.ShowGrid = profile.ShowGrid;
            existing.ModifiedAt = DateTimeOffset.Now;
            PersistCameraState(deviceId, state);
            return existing;
        }
        else
        {
            // Add new
            if (string.IsNullOrWhiteSpace(profile.Id))
                profile.Id = Guid.NewGuid().ToString();
            profile.CreatedAt = DateTimeOffset.Now;
            profile.ModifiedAt = DateTimeOffset.Now;
            state.Profiles.Add(profile);
            PersistCameraState(deviceId, state);
            return profile;
        }
    }

    /// <summary>
    /// Update an existing custom profile in-place from current camera settings.
    /// </summary>
    public async Task<CameraProfile?> UpdateFromCurrentAsync(string deviceId, string profileId, bool previewMirror = false, bool showGrid = false)
    {
        var state = GetCameraState(deviceId);
        var existing = state.Profiles.FirstOrDefault(p => p.Id == profileId && !p.IsPreset);
        if (existing == null)
            return null;

        var capabilities = await _cameraService.GetCapabilitiesAsync(deviceId);
        var newValues = new Dictionary<CameraProperty, PropertyValue>();
        foreach (var property in Enum.GetValues<CameraProperty>())
        {
            var capability = capabilities.Get(property);
            if (capability?.Supported == true)
            {
                newValues[property] = new PropertyValue
                {
                    Value = capability.Current,
                    Auto = capability.IsAuto
                };
            }
        }

        existing.Values = newValues;
        existing.PreviewMirror = previewMirror;
        existing.ShowGrid = showGrid;
        existing.ModifiedAt = DateTimeOffset.Now;
        PersistCameraState(deviceId, state);
        return existing;
    }

    /// <summary>
    /// Create a new profile from current camera settings.
    /// </summary>
    public async Task<CameraProfile> CreateFromCurrentAsync(string deviceId, string name, bool previewMirror = false, bool showGrid = false)
    {
        var capabilities = await _cameraService.GetCapabilitiesAsync(deviceId);
        var profile = new CameraProfile
        {
            Id = Guid.NewGuid().ToString(),
            Name = name,
            PreviewMirror = previewMirror,
            ShowGrid = showGrid,
            Values = new Dictionary<CameraProperty, PropertyValue>()
        };

        foreach (var property in Enum.GetValues<CameraProperty>())
        {
            var capability = capabilities.Get(property);
            if (capability?.Supported == true)
            {
                profile.Values[property] = new PropertyValue
                {
                    Value = capability.Current,
                    Auto = capability.IsAuto
                };
            }
        }

        return SaveProfile(deviceId, profile);
    }

    /// <summary>
    /// Delete a profile (cannot delete presets).
    /// </summary>
    public bool DeleteProfile(string deviceId, string profileId)
    {
        var state = GetCameraState(deviceId);
        var profile = state.Profiles.FirstOrDefault(p => p.Id == profileId);

        if (profile == null || profile.IsPreset)
            return false;

        state.Profiles.Remove(profile);

        // If this was the active or default profile, switch to Natural
        if (state.ActiveProfileId == profileId || state.DefaultProfileId == profileId)
        {
            var natural = state.Profiles.FirstOrDefault(p => p.Name.Contains("Natural"));
            if (natural != null)
            {
                state.ActiveProfileId = natural.Id;
                if (state.DefaultProfileId == profileId)
                    state.DefaultProfileId = natural.Id;
            }
        }

        PersistCameraState(deviceId, state);
        return true;
    }

    /// <summary>
    /// Rename a profile (cannot rename presets).
    /// </summary>
    public bool RenameProfile(string deviceId, string profileId, string newName)
    {
        var profile = GetProfile(deviceId, profileId);
        if (profile == null || profile.IsPreset)
            return false;

        profile.Name = newName;
        profile.ModifiedAt = DateTimeOffset.Now;
        PersistCameraState(deviceId, GetCameraState(deviceId));
        return true;
    }

    /// <summary>
    /// Apply a profile to the camera.
    /// </summary>
    public async Task<ProfileApplyResult> ApplyProfileAsync(string deviceId, string profileId)
    {
        var profile = GetProfile(deviceId, profileId);
        if (profile == null)
            return new ProfileApplyResult { Success = false, Message = "Profile not found" };

        var result = new ProfileApplyResult { Success = true, IsPreset = profile.IsPreset };
        var capabilities = await _cameraService.GetCapabilitiesAsync(deviceId);
        bool useHardwareDefaults = profile.IsPreset && profile.Name.StartsWith("Natural", StringComparison.OrdinalIgnoreCase);

        foreach (var kvp in profile.Values)
        {
            var property = kvp.Key;
            var value = kvp.Value;

            var capability = capabilities.Get(property);
            if (capability == null || !capability.Supported)
            {
                result.SkippedProperties.Add(property);
                continue;
            }

            try
            {
                double targetValue = useHardwareDefaults ? capability.Default : Math.Clamp(value.Value, capability.Min, capability.Max);
                bool targetAuto = useHardwareDefaults ? capability.SupportsAuto : (value.Auto && capability.SupportsAuto);
                var applied = await _cameraService.SetPropertyAsync(deviceId, property, targetValue, targetAuto);
                if (applied)
                {
                    result.AppliedProperties.Add(property);
                }
                else
                {
                    result.FailedProperties.Add(property);
                }
            }
            catch (Exception ex)
            {
                result.FailedProperties.Add(property);
                result.Message = $"Some properties failed: {ex.Message}";
            }
        }

        // Update active profile
        var state = GetCameraState(deviceId);
        state.ActiveProfileId = profileId;
        PersistCameraState(deviceId, state);

        ProfileApplied?.Invoke(this, new ProfileAppliedEventArgs
        {
            DeviceId = deviceId,
            ProfileId = profileId,
            ProfileName = profile.Name
        });

        return result;
    }

    /// <summary>
    /// Set the default profile for a camera.
    /// </summary>
    public void SetDefaultProfile(string deviceId, string profileId)
    {
        var state = GetCameraState(deviceId);
        state.DefaultProfileId = profileId;
        PersistCameraState(deviceId, state);
    }

    /// <summary>
    /// Load camera states from settings.
    /// </summary>
    public void LoadStates(Dictionary<string, CameraState> states)
    {
        _cameraStates.Clear();
        foreach (var kvp in states)
        {
            _cameraStates[kvp.Key] = kvp.Value;
        }
    }

    /// <summary>
    /// Get all camera states for saving.
    /// </summary>
    public Dictionary<string, CameraState> GetAllStates()
    {
        return new Dictionary<string, CameraState>(_cameraStates);
    }
}

public sealed class ProfileApplyResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<CameraProperty> AppliedProperties { get; } = new();
    public List<CameraProperty> SkippedProperties { get; } = new();
    public List<CameraProperty> FailedProperties { get; } = new();

    public bool IsPreset { get; set; }

    public string GetSummary()
    {
        if (FailedProperties.Count > 0)
            return $"Applied {AppliedProperties.Count}, skipped {SkippedProperties.Count}, failed {FailedProperties.Count}";
        
        if (SkippedProperties.Count > 0 && !IsPreset)
            return $"Applied {AppliedProperties.Count}, skipped {SkippedProperties.Count} unsupported properties";

        return $"Applied {AppliedProperties.Count} properties";
    }
}

public sealed class ProfileAppliedEventArgs : EventArgs
{
    public string DeviceId { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileName { get; set; } = string.Empty;
}
