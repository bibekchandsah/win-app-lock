using System;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AppLock.Camera.Access;

/// <summary>
/// Camera access state reported by Windows.
/// </summary>
public sealed class CameraAccessState
{
    public bool Enabled { get; set; }
    public bool ManagedByPolicy { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// Controls camera access via privacy switch (registry) or device disable (PnP).
/// </summary>
public sealed class CameraAccessController : IDisposable
{
    private const string WebcamConsentStorePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string PolicyPath = @"Software\Policies\Microsoft\Windows\AppPrivacy";

    public CameraAccessController()
    {
    }

    /// <summary>
    /// Get current camera access state from Windows registry.
    /// </summary>
    public async Task<CameraAccessState> GetAccessStateAsync()
    {
        return await Task.Run(() =>
        {
            var state = new CameraAccessState { Enabled = true };

            // Check for group policy
            using (var policyKey = Registry.LocalMachine.OpenSubKey(PolicyPath))
            {
                if (policyKey != null)
                {
                    var value = policyKey.GetValue("LetAppsAccessCamera");
                    if (value is int intValue)
                    {
                        state.ManagedByPolicy = true;
                        state.Enabled = intValue != 2; // 2 = Force Deny
                        state.Reason = "Managed by your organization";
                        return state;
                    }
                }
            }

            // Check user consent store
            using (var webcamKey = Registry.CurrentUser.OpenSubKey(WebcamConsentStorePath))
            {
                if (webcamKey != null)
                {
                    var value = webcamKey.GetValue("Value");
                    if (value is string strValue)
                    {
                        state.Enabled = strValue.Equals("Allow", StringComparison.OrdinalIgnoreCase);
                        if (!state.Enabled)
                            state.Reason = "Camera access denied in Windows privacy settings";
                    }
                }
            }

            return state;
        });
    }

    /// <summary>
    /// Set camera access via privacy switch (HKCU registry).
    /// Returns false if the change was rejected or managed by policy.
    /// </summary>
    public async Task<bool> SetCameraAccessAsync(bool enabled)
    {
        return await Task.Run(() =>
        {
            try
            {
                // Check if managed by policy first
                using (var policyKey = Registry.LocalMachine.OpenSubKey(PolicyPath))
                {
                    if (policyKey?.GetValue("LetAppsAccessCamera") is int)
                    {
                        return false; // Policy-managed, cannot change
                    }
                }

                // Set consent store value
                using (var webcamKey = Registry.CurrentUser.CreateSubKey(WebcamConsentStorePath, writable: true))
                {
                    if (webcamKey != null)
                    {
                        webcamKey.SetValue("Value", enabled ? "Allow" : "Deny", RegistryValueKind.String);
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        });
    }

    public void Dispose()
    {
    }
}
