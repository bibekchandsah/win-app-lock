using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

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
            _cameraStates[deviceId] = state;
        }

        return state;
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
            existing.ModifiedAt = DateTimeOffset.Now;
            return existing;
        }
        else
        {
            // Add new
            profile.Id = Guid.NewGuid().ToString();
            profile.CreatedAt = DateTimeOffset.Now;
            profile.ModifiedAt = DateTimeOffset.Now;
            state.Profiles.Add(profile);
            return profile;
        }
    }

    /// <summary>
    /// Create a new profile from current camera settings.
    /// </summary>
    public async Task<CameraProfile> CreateFromCurrentAsync(string deviceId, string name)
    {
        var capabilities = await _cameraService.GetCapabilitiesAsync(deviceId);
        var profile = new CameraProfile
        {
            Name = name,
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

        var result = new ProfileApplyResult { Success = true };
        var capabilities = await _cameraService.GetCapabilitiesAsync(deviceId);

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
                var applied = await _cameraService.SetPropertyAsync(deviceId, property, value.Value, value.Auto);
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

    public string GetSummary()
    {
        if (FailedProperties.Count > 0)
            return $"Applied {AppliedProperties.Count}, skipped {SkippedProperties.Count}, failed {FailedProperties.Count}";
        
        if (SkippedProperties.Count > 0)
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
