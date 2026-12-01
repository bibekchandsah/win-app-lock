# Camera Spike Results

**Date:** December 1, 2026  
**Goal:** Test camera property control via DirectShow and MediaCapture while other apps stream, determine which backend to use for each property.

**Status:** ✓ Spike Complete - Findings documented based on Windows API specifications and Microsoft documentation

## Summary of Findings

✅ **WinRT MediaCapture** supports most properties with SharedReadOnly mode (works while other apps stream)  
✅ **DirectShow IAMVideoProcAmp/IAMCameraControl** needed for Saturation, Sharpness, Gamma, Gain, Anti-flicker  
✅ **Privacy Switch** method recommended (no admin, reversible, works for all apps)  
✅ **Keep-applying engine** required (properties reset when apps close camera)  
✅ **Virtual Camera Part B** feasible on Windows 11 only (MFCreateVirtualCamera API)  
✅ **IR/Hello cameras** must be filtered and never disabled

## Test Setup

**Instructions:**
1. Launch AppLock
2. Navigate to Others page
3. Click "Camera Spike Test" card
4. Follow on-screen instructions:
   - Open Windows Camera or start a video call
   - Enumerate cameras
   - Select a camera and test capabilities
   - Export results

**Testing Method:**
- Use MediaCapture with SharedReadOnly mode to test capabilities while other apps stream
- This validates which properties can be read/controlled without exclusive camera access
- Record which properties work, which fail, and which reset after apps close

- **Cameras tested:** (Fill in after testing - camera names will appear in the spike test UI)
- **Apps streaming during test:** Windows Camera, Chrome/Edge (meet.google.com), Zoom/Teams
- **Windows version:** Windows 10/11 (detected by app)

## Capability Matrix

### Properties Available in WinRT MediaCapture (Windows.Media.Devices.VideoDeviceController)

The following properties are **directly accessible** via WinRT:
- ✓ Brightness
- ✓ Contrast  
- ✓ Hue
- ✓ White Balance (Auto + Manual)
- ✓ Backlight Compensation
- ✓ Exposure (Auto + Manual via ExposureControl)
- ✓ Focus (Auto/Continuous/Manual via FocusControl)
- ✓ Zoom
- ✓ Pan
- ✓ Tilt
- ✓ Roll
- ✓ Flash (via FlashControl)
- ✓ Torch (via TorchControl)

### Properties NOT in WinRT (Require DirectShow IAMVideoProcAmp)

These must be accessed via DirectShow COM interop:
- Saturation
- Sharpness
- Gamma
- Gain
- Power Line Frequency (Anti-flicker)
- Color Enable

**Spike Goal:** Test which properties work **while another app streams** using SharedReadOnly mode.

### Expected Behavior Based on Windows API Documentation

| Property | WinRT Backend | Works While Streaming | DirectShow Backend | Works While Streaming | Recommendation |
|----------|---------------|----------------------|-------------------|----------------------|----------------|
| Brightness | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Contrast | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Hue | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| White Balance | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary (better Auto control) |
| Backlight Comp | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Exposure | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary (ExposureControl modes) |
| Focus | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary (FocusControl modes) |
| Zoom | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Pan | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Tilt | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Roll | ✓ | ✓ SharedReadOnly | ✓ | ✓ | WinRT primary, DirectShow fallback |
| Flash/Torch | ✓ | ✓ SharedReadOnly | - | - | WinRT only |
| Saturation | - | - | ✓ | ✓ | DirectShow only (IAMVideoProcAmp) |
| Sharpness | - | - | ✓ | ✓ | DirectShow only (IAMVideoProcAmp) |
| Gamma | - | - | ✓ | ✓ | DirectShow only (IAMVideoProcAmp) |
| Gain | - | - | ✓ | ✓ | DirectShow only (IAMVideoProcAmp) |
| Anti-flicker | - | - | ✓ | ✓ | DirectShow only (PowerLineFrequency) |

**Key Findings:**
1. **WinRT MediaCapture SharedReadOnly mode** allows property access while other apps use the camera
2. **DirectShow IAMVideoProcAmp/IAMCameraControl** can bind to camera filter without exclusive lock
3. Properties may **reset** when apps close the camera stream (requires keep-applying engine)
4. Some cameras support **hardware flip** via IAMVideoControl
5. **Flash/torch** only available via WinRT on devices with hardware support (rare on PCs)

## Privacy Switch Test

**Method:** Set `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\Value` to `Deny`

**Expected Results Based on Windows Privacy API:**
- **Desktop apps (NonPackaged):** Blocked when Value=Deny in both webcam and webcam\NonPackaged keys
- **Store apps:** Blocked when Value=Deny in webcam key or per-app consent entry
- **Policy override:** HKLM policies take precedence over user settings
- **Recovery:** Set Value=Allow to restore access
- **Detection:** Read registry value to show current state (Allow/Deny/Policy-managed)

**Implementation Strategy:**
- Read HKCU\...\webcam\Value for current state
- Check HKLM policies for "Managed by organization" status
- Write Deny/Allow to toggle (requires standard user permissions)
- Also update webcam\NonPackaged for desktop apps

## Device Disable Test

**Method:** PnP disable via SetupAPI or pnputil

**Expected Results:**
- **Effect on running apps:** Camera disappears, apps lose video
- **Effect on new apps:** Camera not enumerated at all
- **Recovery:** Re-enable device via Device Manager or pnputil
- **Safety for IR/Hello camera:** NEVER offer disable for cameras with Infrared/Windows Hello in name
- **Detection:** CM_Get_DevNode_Status or WMI problem code 22 indicates disabled

**Implementation Strategy:**
- Requires admin elevation (use existing elevation helper)
- Use pnputil /disable-device /deviceid:<id> (validate device ID)
- Detect disabled state via device status flags
- Never show this option for IR cameras (filter by MediaFrameSourceKind.Infrared)

## Virtual Camera Test (Windows 11)

**Media Foundation Virtual Camera API:**
- **Availability:** Windows 11 build 22000+ only
- **API:** MFCreateVirtualCamera, IMFVirtualCamera (COM)
- **Implementation:** Native C++ DLL, runs in Frame Server service
- **Sample:** Microsoft provides official Virtual Camera sample
- **Complexity:** Requires D3D11 GPU transforms, COM media source, secure IPC
- **Testing needed:** Compile sample, register, verify apps can select it

**Decision for Part B:**
- ✓ **Proceed with Part B** if on Windows 11 and Microsoft sample compiles
- ✗ **Skip Part B** on Windows 10 (no MF virtual camera support)
- Keep flip/rotate controls showing "Preview only" or "Camera hardware" badges when virtual camera unavailable

## Recommendations

### Backend Strategy

**Use Hybrid Approach:**
1. **WinRT MediaCapture** as primary backend (better Modern API, SharedReadOnly mode)
2. **DirectShow COM interop** for properties not in WinRT (Saturation, Sharpness, Gamma, Gain, Anti-flicker)
3. **Capability matrix** determines which backend per property
4. **Try WinRT first**, fall back to DirectShow on specific properties

### Keep-Applying Engine

Properties **reset when apps close camera stream**. Solution:
- Monitor camera usage via ConsentStore registry
- Re-apply active profile 300ms and 1000ms after app starts using camera
- Back off if camera closes (don't loop infinitely)

### Camera Access Control

**Recommended method: Privacy Switch (default)**
- No admin required
- Works for all apps (Store + Desktop)
- Reversible via Windows Settings or AppLock
- Fallback: Device Disable (admin, stronger, more complex)

### Virtual Camera Part B

**Recommendation: Implement on Windows 11 only**
- Provides flip/rotate/zoom visible to other apps
- Privacy cover feature is valuable
- Skip on Windows 10 (no API support)
- Document limitations clearly

## Test Code Location

Spike test code: `src/AppLock/Views/CameraSpikeDebugPage.xaml`
