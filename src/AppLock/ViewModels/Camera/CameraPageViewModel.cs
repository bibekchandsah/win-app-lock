using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Camera;
using AppLock.Camera.Profiles;
using AppLock.Camera.Usage;
using AppLock.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace AppLock.ViewModels.Camera;

/// <summary>
/// Camera page state: camera list, live capability discovery and the Image property rows.
/// </summary>
public partial class CameraPageViewModel : ObservableObject, IDisposable
{
    private readonly ICameraService _service;
    private readonly Dictionary<CameraProperty, CancellationTokenSource> _debounces = new();
    private readonly CameraUsageMonitor _usageMonitor;
    private readonly ProfileManager _profileManager;
    private bool _suppressAccessToggle;
    private bool _suppressSelectionChange;

    public CameraPageViewModel()
        : this(ServiceContainer.CameraService)
    {
    }

    public CameraPageViewModel(ICameraService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _usageMonitor = new CameraUsageMonitor();
        _usageMonitor.CameraStarted += OnCameraStarted;
        _usageMonitor.CameraStopped += OnCameraStopped;
        _profileManager = new ProfileManager(_service);
    }

    [ObservableProperty]
    private ObservableCollection<CameraInfo> _cameras = new();

    [ObservableProperty]
    private CameraInfo? _selectedCamera;

    [ObservableProperty]
    private string _statusText = "No camera selected";

    [ObservableProperty]
    private bool _cameraAccessEnabled = true;

    [ObservableProperty]
    private bool _cameraAccessToggleEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessReasonVisibility))]
    [NotifyPropertyChangedFor(nameof(HasAccessReason))]
    private string? _accessReason;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackendText))]
    private string _backendText = string.Empty;

    public ObservableCollection<CameraPropertyViewModel> ImageProperties { get; } = new();
    public ObservableCollection<CameraPropertyViewModel> ExposureProperties { get; } = new();
    public ObservableCollection<CameraPropertyViewModel> FocusProperties { get; } = new();
    public ObservableCollection<CameraPropertyViewModel> ZoomProperties { get; } = new();

    public bool HasNoCamera => Cameras.Count == 0;

    public bool HasCamera => SelectedCamera != null;

    public bool HasImageProperties => ImageProperties.Count > 0;
    public bool HasExposureProperties => ExposureProperties.Count > 0;
    public bool HasFocusProperties => FocusProperties.Count > 0;
    public bool HasZoomProperties => ZoomProperties.Count > 0;

    public Visibility EmptyImageVisibility => HasImageProperties ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyExposureVisibility => HasExposureProperties ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyFocusVisibility => HasFocusProperties ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyZoomVisibility => HasZoomProperties ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    private bool _fillLightEnabled;

    // Profile properties
    [ObservableProperty]
    private ObservableCollection<CameraProfile> _profiles = new();

    [ObservableProperty]
    private CameraProfile? _selectedProfile;

    [ObservableProperty]
    private bool _profileModified;

    [ObservableProperty]
    private string _profileStatusText = string.Empty;

    public bool IsNotBusy => !IsBusy;

    public bool HasAccessReason => !string.IsNullOrWhiteSpace(AccessReason);

    public bool HasBackendText => !string.IsNullOrWhiteSpace(BackendText);

    public Visibility AccessReasonVisibility =>
        HasAccessReason ? Visibility.Visible : Visibility.Collapsed;

    // Preview properties
    [ObservableProperty]
    private bool _previewRunning;

    [ObservableProperty]
    private bool _previewMirror;

    [ObservableProperty]
    private bool _showGrid;

    [ObservableProperty]
    private string _previewStatus = "";

    [ObservableProperty]
    private ObservableCollection<AppLock.Camera.Preview.VideoFormatInfo> _availableFormats = new();

    [ObservableProperty]
    private AppLock.Camera.Preview.VideoFormatInfo? _selectedFormat;

    public Visibility PreviewStoppedVisibility => PreviewRunning ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PreviewRunningVisibility => PreviewRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GridVisibility => ShowGrid ? Visibility.Visible : Visibility.Collapsed;

    partial void OnPreviewRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(PreviewStoppedVisibility));
        OnPropertyChanged(nameof(PreviewRunningVisibility));
    }

    partial void OnShowGridChanged(bool value)
    {
        OnPropertyChanged(nameof(GridVisibility));
    }

    public Visibility LoadingVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        OnPropertyChanged(nameof(HasCamera));
        OnPropertyChanged(nameof(HasNoCamera));

        if (_suppressSelectionChange || value == null)
            return;

        _ = LoadCapabilitiesAsync(value);
        LoadProfiles(value.Id);
    }

    partial void OnCameraAccessEnabledChanged(bool value)
    {
        if (_suppressAccessToggle)
            return;

        _ = ApplyAccessAsync(value);
    }

    public async Task LoadAsync(bool forceRefresh = false)
    {
        await LoadCamerasAsync(forceRefresh);
        await LoadAccessAsync();
    }

    public async Task LoadCamerasAsync(bool forceRefresh = false)
    {
        try
        {
            IsBusy = true;

            if (forceRefresh)
                await _service.RefreshAsync();

            var cameras = await _service.GetCamerasAsync();
            var previousId = SelectedCamera?.Id;
            var previousInstancePath = SelectedCamera?.DeviceInstancePath;

            _suppressSelectionChange = true;
            try
            {
                Cameras.Clear();
                foreach (var camera in cameras)
                    Cameras.Add(camera);

                SelectedCamera = cameras.FirstOrDefault(c => c.Id == previousId)
                                 ?? (!string.IsNullOrWhiteSpace(previousInstancePath)
                                     ? cameras.FirstOrDefault(c => string.Equals(c.DeviceInstancePath, previousInstancePath, StringComparison.OrdinalIgnoreCase))
                                     : null)
                                 ?? cameras.FirstOrDefault();
            }
            finally
            {
                _suppressSelectionChange = false;
            }

            OnPropertyChanged(nameof(HasNoCamera));
            OnPropertyChanged(nameof(HasCamera));

            if (SelectedCamera == null)
            {
                ImageProperties.Clear();
                OnPropertyChanged(nameof(HasImageProperties));
                OnPropertyChanged(nameof(EmptyImageVisibility));
                StatusText = "No camera found";
                return;
            }

            LoadProfiles(SelectedCamera.Id);
            await LoadCapabilitiesAsync(SelectedCamera);
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadCapabilitiesAsync(CameraInfo camera)
    {
        var requestedId = camera.Id;
        try
        {
            IsBusy = true;
            StatusText = "Loading...";

            var capabilities = await _service.GetCapabilitiesAsync(requestedId);

            // The user may have switched cameras while the backend was busy.
            if (SelectedCamera?.Id != requestedId)
                return;

            RebuildImageProperties(capabilities);
            BackendText = $"{capabilities.Backend}  •  discovered {capabilities.CapturedAt:HH:mm:ss}";

            StatusText = string.IsNullOrWhiteSpace(capabilities.Error)
                ? "Available"
                : capabilities.Error;
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RebuildImageProperties(CameraCapabilitySet capabilities)
    {
        ImageProperties.Clear();

        foreach (var property in CapabilityMatrix.ImageProperties)
        {
            var row = new CameraPropertyViewModel(property, ApplyDebounced);
            row.Load(capabilities.Get(property));
            ImageProperties.Add(row);
        }

        OnPropertyChanged(nameof(HasImageProperties));
        OnPropertyChanged(nameof(EmptyImageVisibility));

        RebuildExposureProperties(capabilities);
        RebuildFocusProperties(capabilities);
        RebuildZoomProperties(capabilities);
    }

    private void RebuildExposureProperties(CameraCapabilitySet capabilities)
    {
        ExposureProperties.Clear();

        foreach (var property in CapabilityMatrix.ExposureProperties)
        {
            var row = new CameraPropertyViewModel(property, ApplyDebounced);
            row.Load(capabilities.Get(property));
            ExposureProperties.Add(row);
        }

        OnPropertyChanged(nameof(HasExposureProperties));
        OnPropertyChanged(nameof(EmptyExposureVisibility));
    }

    private void RebuildFocusProperties(CameraCapabilitySet capabilities)
    {
        FocusProperties.Clear();

        foreach (var property in CapabilityMatrix.FocusProperties)
        {
            var row = new CameraPropertyViewModel(property, ApplyDebounced);
            row.Load(capabilities.Get(property));
            FocusProperties.Add(row);
        }

        OnPropertyChanged(nameof(HasFocusProperties));
        OnPropertyChanged(nameof(EmptyFocusVisibility));
    }

    private void RebuildZoomProperties(CameraCapabilitySet capabilities)
    {
        ZoomProperties.Clear();

        foreach (var property in CapabilityMatrix.ZoomProperties)
        {
            var row = new CameraPropertyViewModel(property, ApplyDebounced);
            row.Load(capabilities.Get(property));
            ZoomProperties.Add(row);
        }

        OnPropertyChanged(nameof(HasZoomProperties));
        OnPropertyChanged(nameof(EmptyZoomVisibility));
    }

    private void ApplyDebounced(CameraPropertyViewModel row)
    {
        var camera = SelectedCamera;
        if (camera == null || !row.IsUsable)
            return;

        if (_debounces.TryGetValue(row.Property, out var previous))
            previous.Cancel();

        var source = new CancellationTokenSource();
        _debounces[row.Property] = source;
        _ = ApplyAfterDelayAsync(camera, row, source.Token);
    }

    private async Task ApplyAfterDelayAsync(
        CameraInfo camera,
        CameraPropertyViewModel row,
        CancellationToken cancellationToken)
    {
        try
        {
            // Sliders fire continuously; 30 ms matches the spec and the other control pages.
            await Task.Delay(30, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested || SelectedCamera?.Id != camera.Id)
            return;

        try
        {
            var applied = await _service.SetPropertyAsync(
                camera.Id, row.Property, row.Value, row.IsAuto);

            if (cancellationToken.IsCancellationRequested)
                return;

            if (applied)
                row.MarkApplied();
            else
                row.MarkFailed("This camera did not accept the value");
        }
        catch (Exception ex)
        {
            row.MarkFailed(ex.Message);
        }
    }

    public void ResetImageSection()
    {
        foreach (var row in ImageProperties)
            row.ResetToDefault();
    }

    public void ResetExposureSection()
    {
        foreach (var row in ExposureProperties)
            row.ResetToDefault();
    }

    public void ResetFocusSection()
    {
        foreach (var row in FocusProperties)
            row.ResetToDefault();
    }

    public void ResetZoomSection()
    {
        foreach (var row in ZoomProperties)
            row.ResetToDefault();
    }

    public async Task LoadAccessAsync()
    {
        try
        {
            var state = await _service.GetAccessStateAsync();
            bool deviceEnabled = SelectedCamera != null && !string.IsNullOrWhiteSpace(SelectedCamera.DeviceInstancePath)
                ? await _service.IsDeviceEnabledAsync(SelectedCamera.DeviceInstancePath)
                : true;

            bool effectiveEnabled = state.Enabled && deviceEnabled;
            bool wasDisabled = !CameraAccessEnabled;

            _suppressAccessToggle = true;
            try
            {
                CameraAccessEnabled = effectiveEnabled;
                CameraAccessToggleEnabled = !state.ManagedByPolicy;
                if (!deviceEnabled)
                {
                    AccessReason = "Camera device is disabled in Windows (Bluetooth & devices > Cameras)";
                    StatusText = "Disabled";
                }
                else
                {
                    AccessReason = state.Reason;
                    if (wasDisabled && effectiveEnabled && SelectedCamera != null && !SelectedCamera.IsEnabled)
                    {
                        _ = LoadCamerasAsync(forceRefresh: true);
                    }
                }
            }
            finally
            {
                _suppressAccessToggle = false;
            }
        }
        catch (Exception ex)
        {
            AccessReason = ex.Message;
        }
    }

    public async Task RestartCameraAsync()
    {
        if (SelectedCamera == null || string.IsNullOrWhiteSpace(SelectedCamera.DeviceInstancePath))
            return;

        try
        {
            IsBusy = true;
            StatusText = "Restarting camera...";

            bool ok = await _service.RestartDeviceAsync(SelectedCamera.DeviceInstancePath);
            if (!ok)
            {
                AccessReason = "Administrator approval is required to restart the camera device";
                return;
            }

            await LoadCamerasAsync(forceRefresh: true);
            await LoadAccessAsync();
        }
        catch (Exception ex)
        {
            AccessReason = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ApplyAccessAsync(bool enabled)
    {
        try
        {
            bool applied;
            if (SelectedCamera != null && !string.IsNullOrWhiteSpace(SelectedCamera.DeviceInstancePath)
                && SelectedCamera.DeviceInstancePath.Contains('\\'))
            {
                applied = await _service.SetDeviceEnabledAsync(SelectedCamera.DeviceInstancePath, enabled);
                if (applied && enabled)
                {
                    await _service.SetCameraAccessAsync(true);
                }
            }
            else
            {
                applied = await _service.SetCameraAccessAsync(enabled);
            }

            if (!applied)
            {
                _suppressAccessToggle = true;
                try
                {
                    CameraAccessEnabled = !enabled;
                }
                finally
                {
                    _suppressAccessToggle = false;
                }

                AccessReason = "Administrator approval is required to enable or disable the camera device";
                return;
            }

            if (enabled)
            {
                await LoadCamerasAsync(forceRefresh: true);
            }
            await LoadAccessAsync();
        }
        catch (Exception ex)
        {
            AccessReason = ex.Message;
        }
    }

    private void OnCameraStarted(object? sender, CameraUsageEvent e)
    {
        UpdateCameraStatus(e.AppName, true);
    }

    private void OnCameraStopped(object? sender, CameraUsageEvent e)
    {
        UpdateCameraStatus(null, false);
    }

    private void UpdateCameraStatus(string? appName, bool inUse)
    {
        if (inUse && !string.IsNullOrWhiteSpace(appName))
        {
            StatusText = $"In use by {appName}";
        }
        else if (SelectedCamera != null)
        {
            StatusText = "Available";
        }
        else
        {
            StatusText = "No camera selected";
        }
    }

    private void LoadProfiles(string deviceId)
    {
        var profiles = _profileManager.GetProfiles(deviceId);
        Profiles.Clear();
        foreach (var profile in profiles)
        {
            Profiles.Add(profile);
        }

        var activeProfile = _profileManager.GetActiveProfile(deviceId);
        SelectedProfile = activeProfile ?? Profiles.FirstOrDefault();
        if (SelectedProfile != null)
        {
            PreviewMirror = SelectedProfile.PreviewMirror;
            ShowGrid = SelectedProfile.ShowGrid;
        }
        ProfileModified = false;
    }

    public async Task ApplyProfileAsync(CameraProfile profile)
    {
        if (SelectedCamera == null)
            return;

        try
        {
            IsBusy = true;
            ProfileStatusText = "Applying...";

            var result = await _profileManager.ApplyProfileAsync(SelectedCamera.Id, profile.Id);
            PreviewMirror = profile.PreviewMirror;
            ShowGrid = profile.ShowGrid;
            if (profile.WatermarkLayers != null)
                AppLock.Camera.Virtual.VirtualCameraHostService.Instance.ApplyProfileLayers(profile.WatermarkLayers);
            ProfileStatusText = result.GetSummary();
            ProfileModified = false;

            // Reload properties to reflect applied values
            LoadProfiles(SelectedCamera.Id);
            await LoadCapabilitiesAsync(SelectedCamera);
        }
        catch (Exception ex)
        {
            ProfileStatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveCurrentProfileAsync()
    {
        if (SelectedCamera == null || SelectedProfile == null)
            return;

        if (SelectedProfile.IsPreset)
        {
            ProfileStatusText = "Built-in presets are read-only — use Save as…";
            return;
        }

        try
        {
            var updated = await _profileManager.UpdateFromCurrentAsync(
                SelectedCamera.Id, SelectedProfile.Id, PreviewMirror, ShowGrid);
            if (updated != null)
            {
                updated.WatermarkLayers = AppLock.Camera.Virtual.VirtualCameraHostService.Instance.State.Layers
                    .Select(l => l.Clone()).ToList();
                ProfileModified = false;
                ProfileStatusText = $"Profile '{updated.Name}' updated";
            }
        }
        catch (Exception ex)
        {
            ProfileStatusText = $"Error: {ex.Message}";
        }
    }

    public async Task SaveProfileAsAsync(string newName)
    {
        if (SelectedCamera == null)
            return;

        try
        {
            var profile = await _profileManager.CreateFromCurrentAsync(
                SelectedCamera.Id, newName, PreviewMirror, ShowGrid);
            profile.WatermarkLayers = AppLock.Camera.Virtual.VirtualCameraHostService.Instance.State.Layers
                .Select(l => l.Clone()).ToList();
            Profiles.Add(profile);
            SelectedProfile = profile;
            ProfileModified = false;
            ProfileStatusText = $"Profile '{newName}' created";
        }
        catch (Exception ex)
        {
            ProfileStatusText = $"Error: {ex.Message}";
        }
    }

    public void DeleteProfile(CameraProfile profile)
    {
        if (SelectedCamera == null || profile.IsPreset)
            return;

        var deleted = _profileManager.DeleteProfile(SelectedCamera.Id, profile.Id);
        if (deleted)
        {
            Profiles.Remove(profile);
            SelectedProfile = Profiles.FirstOrDefault();
            ProfileStatusText = "Profile deleted";
        }
    }

    public void RenameProfile(CameraProfile profile, string newName)
    {
        if (SelectedCamera == null || profile.IsPreset)
            return;

        var renamed = _profileManager.RenameProfile(SelectedCamera.Id, profile.Id, newName);
        if (renamed)
        {
            profile.Name = newName;
            ProfileStatusText = "Profile renamed";
        }
    }

    public void SetDefaultProfile(CameraProfile profile)
    {
        if (SelectedCamera == null)
            return;

        _profileManager.SetDefaultProfile(SelectedCamera.Id, profile.Id);
        ProfileStatusText = $"'{profile.Name}' set as default";
    }

    public void Dispose()
    {
        _usageMonitor?.Dispose();
    }
}
