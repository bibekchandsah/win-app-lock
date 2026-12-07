using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AppLock.Camera.Backends;
using Microsoft.Win32;

namespace AppLock.Camera;

/// <summary>
/// Default <see cref="ICameraService"/> implementation. Enumeration uses WinRT device
/// information; property control uses the DirectShow backend, which works while another app
/// is streaming.
/// </summary>
public sealed class CameraService : ICameraService
{
    private const string ConsentStorePath =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";

    private readonly CameraEnumerator _enumerator = new();
    private readonly ICameraControlBackend _backend;
    private bool _disposed;

    public CameraService()
        : this(new DirectShowBackend())
    {
    }

    public CameraService(ICameraControlBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    // Raised by the camera usage monitor (access-control milestone); declared now so the
    // Island and Sync can subscribe without another interface change.
#pragma warning disable CS0067
    public event EventHandler<CameraStateChangedEventArgs>? CameraStateChanged;
#pragma warning restore CS0067
    public event EventHandler<CameraAccessChangedEventArgs>? AccessChanged;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task<List<CameraInfo>> GetCamerasAsync() => _enumerator.EnumerateAsync();

    public Task<CameraCapabilitySet> GetCapabilitiesAsync(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return Task.FromResult(new CameraCapabilitySet
            {
                DeviceId = deviceId ?? string.Empty,
                Error = "No camera selected."
            });
        }

        return _backend.GetCapabilitiesAsync(deviceId);
    }

    public Task<bool> SetPropertyAsync(string deviceId, CameraProperty property, double value, bool auto = false)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult(false);

        return _backend.SetPropertyAsync(deviceId, property, value, auto);
    }

    public Task<PropertyValue?> GetPropertyAsync(string deviceId, CameraProperty property)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult<PropertyValue?>(null);

        return _backend.GetPropertyAsync(deviceId, property);
    }

    public Task<CameraAccessState> GetAccessStateAsync() => Task.Run(ReadAccessState);

    public Task<bool> SetCameraAccessAsync(bool enabled) => Task.Run(() => SetCameraAccessCore(enabled));

    private bool SetCameraAccessCore(bool enabled)
    {
        var state = ReadAccessState();
        if (state.ManagedByPolicy)
            return false;

        try
        {
            var value = enabled ? "Allow" : "Deny";

            using (var packaged = Registry.CurrentUser.CreateSubKey(ConsentStorePath, writable: true))
                packaged?.SetValue("Value", value, RegistryValueKind.String);

            using (var desktop = Registry.CurrentUser.CreateSubKey(ConsentStorePath + @"\NonPackaged", writable: true))
                desktop?.SetValue("Value", value, RegistryValueKind.String);

            // Read back rather than assuming the write stuck.
            var readBack = ReadAccessState();
            if (readBack.Enabled != enabled)
                return false;

            AccessChanged?.Invoke(this, new CameraAccessChangedEventArgs
            {
                Enabled = readBack.Enabled,
                Reason = enabled ? "Camera access allowed" : "Camera access blocked"
            });

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public Task<bool> IsDeviceEnabledAsync(string deviceInstancePath)
        => Task.Run(() => IsDeviceEnabledCore(deviceInstancePath));

    public async Task<bool> SetDeviceEnabledAsync(string deviceInstancePath, bool enabled)
    {
        bool ok = await Task.Run(() => SetDeviceEnabledCore(deviceInstancePath, enabled));
        if (ok && enabled)
        {
            await WaitForDeviceReenumerationAsync(deviceInstancePath);
        }
        _backend.InvalidateCache();
        return ok;
    }

    public async Task<bool> RestartDeviceAsync(string deviceInstancePath)
    {
        bool ok = await Task.Run(() => RestartDeviceCore(deviceInstancePath));
        if (ok)
        {
            await WaitForDeviceReenumerationAsync(deviceInstancePath);
        }
        _backend.InvalidateCache();
        return ok;
    }

    private async Task WaitForDeviceReenumerationAsync(string deviceInstancePath)
    {
        // Give the UVC/DirectShow driver stack a moment to finish re-registering interfaces
        // so all IAMCameraControl / IAMVideoProcAmp capabilities are discovered cleanly.
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(250);
            var cams = await _enumerator.EnumerateAsync();
            if (cams.Exists(c => c.IsEnabled && string.Equals(c.DeviceInstancePath, deviceInstancePath, StringComparison.OrdinalIgnoreCase)))
                break;
        }
    }

    private static bool RestartDeviceCore(string deviceInstancePath)
    {
        if (!IsValidPnpInstanceId(deviceInstancePath))
            return false;

        try
        {
            bool elevated = IsCurrentProcessElevated();
            var psi = new ProcessStartInfo
            {
                FileName = "pnputil.exe",
                Arguments = $"/restart-device \"{deviceInstancePath}\"",
                UseShellExecute = !elevated,
                CreateNoWindow = elevated,
                WindowStyle = ProcessWindowStyle.Hidden,
                Verb = elevated ? "" : "runas"
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(20000);
            if (proc.ExitCode == 0)
                return IsDeviceEnabledCore(deviceInstancePath);

            // Fallback: explicit disable then enable if /restart-device is unsupported
            if (!SetDeviceEnabledCore(deviceInstancePath, false))
                return false;
            System.Threading.Thread.Sleep(300);
            return SetDeviceEnabledCore(deviceInstancePath, true);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;
    private const uint DN_HAS_PROBLEM = 0x00000400;
    private const uint CM_PROB_DISABLED = 22;

    private static bool IsValidPnpInstanceId(string id)
        => !string.IsNullOrWhiteSpace(id) && !id.Contains('"') && Regex.IsMatch(id, @"^[A-Za-z0-9\\_&.{}-]+$");

    private static bool IsDeviceEnabledCore(string deviceInstancePath)
    {
        if (string.IsNullOrWhiteSpace(deviceInstancePath))
            return true;

        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, deviceInstancePath, CM_LOCATE_DEVNODE_PHANTOM) == 0 &&
                CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == 0)
            {
                bool disabled = (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED;
                return !disabled;
            }
        }
        catch { }

        return true;
    }

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool SetDeviceEnabledCore(string deviceInstancePath, bool enabled)
    {
        if (!IsValidPnpInstanceId(deviceInstancePath))
            return false;

        try
        {
            string action = enabled ? "/enable-device" : "/disable-device";
            bool elevated = IsCurrentProcessElevated();
            var psi = new ProcessStartInfo
            {
                FileName = "pnputil.exe",
                Arguments = $"{action} \"{deviceInstancePath}\"",
                UseShellExecute = !elevated,
                CreateNoWindow = elevated,
                WindowStyle = ProcessWindowStyle.Hidden,
                Verb = elevated ? "" : "runas"
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(15000);
            return IsDeviceEnabledCore(deviceInstancePath) == enabled;
        }
        catch
        {
            return false;
        }
    }

    public string? GetCurrentCameraUser(string deviceId)
    {
        // Per-app in-use tracking (ConsentStore LastUsedTimeStop) arrives in the access-control
        // milestone; the UI must not guess, so report unknown for now.
        return null;
    }

    public Task RefreshAsync()
    {
        _backend.InvalidateCache();
        return Task.CompletedTask;
    }

    private static CameraAccessState ReadAccessState()
    {
        var policy = ReadPolicy();
        if (policy == 0)
        {
            return new CameraAccessState
            {
                Enabled = false,
                ManagedByPolicy = true,
                Reason = "Managed by your organization"
            };
        }

        if (policy == 1)
        {
            return new CameraAccessState
            {
                Enabled = true,
                ManagedByPolicy = true,
                Reason = "Managed by your organization"
            };
        }

        bool packagedAllowed = ReadConsentValue(ConsentStorePath);
        bool desktopAllowed = ReadConsentValue(ConsentStorePath + @"\NonPackaged");

        return new CameraAccessState
        {
            Enabled = packagedAllowed && desktopAllowed,
            ManagedByPolicy = false
        };
    }

    private static bool ReadConsentValue(string path)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            var value = key?.GetValue("Value") as string;
            return !string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            // An unreadable permission key must not claim the camera is blocked.
            return true;
        }
    }

    private static int? ReadPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyPath);
            var value = key?.GetValue("LetAppsAccessCamera");
            return value switch
            {
                int number => number,
                string text when int.TryParse(text, out var parsed) => parsed,
                _ => null
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _backend.Dispose();
    }
}
