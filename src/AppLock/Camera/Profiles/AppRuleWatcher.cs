using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Camera.Usage;

namespace AppLock.Camera.Profiles;

/// <summary>
/// Watches for camera usage and applies per-app profile rules.
/// </summary>
public sealed class AppRuleWatcher : IDisposable
{
    private readonly ICameraService _cameraService;
    private readonly ProfileManager _profileManager;
    private readonly CameraUsageMonitor _usageMonitor;
    private readonly List<CameraAppRule> _rules = new();
    private string? _lastAppliedRule;
    private bool _enabled = true;
    private bool _disposed;

    public AppRuleWatcher(
        ICameraService cameraService,
        ProfileManager profileManager,
        CameraUsageMonitor usageMonitor)
    {
        _cameraService = cameraService ?? throw new ArgumentNullException(nameof(cameraService));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _usageMonitor = usageMonitor ?? throw new ArgumentNullException(nameof(usageMonitor));

        _usageMonitor.CameraStarted += OnCameraStarted;
        _usageMonitor.CameraStopped += OnCameraStopped;
    }

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public void LoadRules(List<CameraAppRule> rules)
    {
        _rules.Clear();
        _rules.AddRange(rules);
    }

    public List<CameraAppRule> GetRules() => new List<CameraAppRule>(_rules);

    private async void OnCameraStarted(object? sender, CameraUsageEvent e)
    {
        if (!_enabled || _disposed)
            return;

        try
        {
            // Find matching rule for this app
            var rule = _rules.FirstOrDefault(r =>
                e.ExePath.Contains(r.ExePath, StringComparison.OrdinalIgnoreCase) ||
                r.ExePath.Contains(e.ExePath, StringComparison.OrdinalIgnoreCase));

            if (rule == null)
                return;

            // Get cameras
            var cameras = await _cameraService.GetCamerasAsync();
            if (cameras.Count == 0)
                return;

            // Apply the rule's profile to the first camera
            var camera = cameras[0];
            var profile = _profileManager.GetProfile(camera.Id, rule.ProfileId);

            if (profile == null)
                return;

            // Wait a bit for the app to fully start the camera
            await Task.Delay(500);
            if (_disposed)
                return;

            await _profileManager.ApplyProfileAsync(camera.Id, profile.Id);
            _lastAppliedRule = rule.ExePath;
        }
        catch
        {
            // Silently ignore
        }
    }

    private async void OnCameraStopped(object? sender, CameraUsageEvent e)
    {
        if (!_enabled || _disposed)
            return;

        try
        {
            // If the app that just stopped was using a rule, restore default profile
            if (_lastAppliedRule != null &&
                (e.ExePath.Contains(_lastAppliedRule, StringComparison.OrdinalIgnoreCase) ||
                 _lastAppliedRule.Contains(e.ExePath, StringComparison.OrdinalIgnoreCase)))
            {
                var cameras = await _cameraService.GetCamerasAsync();
                if (cameras.Count == 0)
                    return;

                var camera = cameras[0];
                var state = _profileManager.GetCameraState(camera.Id);

                if (state.DefaultProfileId != null)
                {
                    await Task.Delay(300);
                    if (_disposed)
                        return;

                    await _profileManager.ApplyProfileAsync(camera.Id, state.DefaultProfileId);
                }

                _lastAppliedRule = null;
            }
        }
        catch
        {
            // Silently ignore
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _usageMonitor.CameraStarted -= OnCameraStarted;
        _usageMonitor.CameraStopped -= OnCameraStopped;
    }
}
