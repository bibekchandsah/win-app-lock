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
    private const string NonPackagedWebcamConsentStorePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged";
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

            // Check user consent store (both main webcam and NonPackaged desktop apps)
            bool mainAllowed = true;
            using (var webcamKey = Registry.CurrentUser.OpenSubKey(WebcamConsentStorePath))
            {
                if (webcamKey?.GetValue("Value") is string strValue)
                {
                    mainAllowed = strValue.Equals("Allow", StringComparison.OrdinalIgnoreCase);
                }
            }

            bool nonPackagedAllowed = true;
            using (var nonPkgKey = Registry.CurrentUser.OpenSubKey(NonPackagedWebcamConsentStorePath))
            {
                if (nonPkgKey?.GetValue("Value") is string npValue)
                {
                    nonPackagedAllowed = npValue.Equals("Allow", StringComparison.OrdinalIgnoreCase);
                }
            }

            state.Enabled = mainAllowed && nonPackagedAllowed;
            if (!state.Enabled)
                state.Reason = "Camera access denied in Windows privacy settings";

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

                // Set consent store value for both packaged/global and NonPackaged desktop apps
                string regValue = enabled ? "Allow" : "Deny";
                bool ok = false;
                using (var webcamKey = Registry.CurrentUser.CreateSubKey(WebcamConsentStorePath, writable: true))
                {
                    if (webcamKey != null)
                    {
                        webcamKey.SetValue("Value", regValue, RegistryValueKind.String);
                        ok = true;
                    }
                }
                using (var nonPkgKey = Registry.CurrentUser.CreateSubKey(NonPackagedWebcamConsentStorePath, writable: true))
                {
                    if (nonPkgKey != null)
                    {
                        nonPkgKey.SetValue("Value", regValue, RegistryValueKind.String);
                        ok = true;
                    }
                }

                return ok;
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
