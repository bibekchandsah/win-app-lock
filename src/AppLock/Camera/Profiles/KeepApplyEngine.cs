using System;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Camera.Usage;

namespace AppLock.Camera.Profiles;

/// <summary>
/// Re-applies camera profiles when apps start using the camera (keep applying engine).
/// </summary>
public sealed class KeepApplyEngine : IDisposable
{
    private readonly ICameraService _cameraService;
    private readonly ProfileManager _profileManager;
    private readonly CameraUsageMonitor _usageMonitor;
    private bool _enabled = true;
    private bool _disposed;

    public KeepApplyEngine(
        ICameraService cameraService,
        ProfileManager profileManager,
        CameraUsageMonitor usageMonitor)
    {
        _cameraService = cameraService ?? throw new ArgumentNullException(nameof(cameraService));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _usageMonitor = usageMonitor ?? throw new ArgumentNullException(nameof(usageMonitor));

        _usageMonitor.CameraStarted += OnCameraStarted;
    }

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    private async void OnCameraStarted(object? sender, CameraUsageEvent e)
    {
        if (!_enabled || _disposed)
            return;

        try
        {
            // Get the cameras and find which one is being used
            var cameras = await _cameraService.GetCamerasAsync();
            if (cameras.Count == 0)
                return;

            // For now, apply to the first camera (multi-camera support would need device tracking)
            var camera = cameras[0];
            var activeProfile = _profileManager.GetActiveProfile(camera.Id);

            if (activeProfile == null)
                return;

            // Apply after 300ms
            await Task.Delay(300);
            if (_disposed)
                return;

            await _profileManager.ApplyProfileAsync(camera.Id, activeProfile.Id);

            // Apply again after 1s (some drivers reset controls after stream starts)
            await Task.Delay(700);
            if (_disposed)
                return;

            await _profileManager.ApplyProfileAsync(camera.Id, activeProfile.Id);
        }
        catch
        {
            // Silently ignore failures
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _usageMonitor.CameraStarted -= OnCameraStarted;
    }
}
