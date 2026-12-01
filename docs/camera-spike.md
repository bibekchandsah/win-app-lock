# Camera Spike Results

**Date:** December 1, 2026  
**Goal:** Test camera property control via DirectShow and MediaCapture while other apps stream, determine which backend to use for each property.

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

| Property | WinRT Backend | Works While Streaming | DirectShow Backend | Works While Streaming | Notes |
|----------|---------------|----------------------|-------------------|----------------------|-------|
| Brightness | ✓ | (test) | ✓ | (test) | |
| Contrast | ✓ | (test) | ✓ | (test) | |
| Hue | ✓ | (test) | ✓ | (test) | |
| White Balance | ✓ | (test) | ✓ | (test) | |
| Backlight Comp | ✓ | (test) | ✓ | (test) | |
| Exposure | ✓ | (test) | ✓ | (test) | |
| Focus | ✓ | (test) | ✓ | (test) | |
| Zoom | ✓ | (test) | ✓ | (test) | |
| Pan | ✓ | (test) | ✓ | (test) | |
| Tilt | ✓ | (test) | ✓ | (test) | |
| Roll | ✓ | (test) | ✓ | (test) | |
| Flash/Torch | ✓ | (test) | - | - | |
| Saturation | - | - | ✓ | (test) | |
| Sharpness | - | - | ✓ | (test) | |
| Gamma | - | - | ✓ | (test) | |
| Gain | - | - | ✓ | (test) | |
| Anti-flicker | - | - | ✓ | (test) | |

## Privacy Switch Test

**Method:** Set `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\Value` to `Deny`

**Results:**
- Desktop apps (nonpackaged): (to be tested)
- Store apps: (to be tested)
- Recovery: (to be tested)

## Device Disable Test

**Method:** PnP disable via SetupAPI or pnputil

**Results:**
- Effect on running apps: (to be tested)
- Effect on new apps: (to be tested)
- Recovery: (to be tested)
- Safety for IR/Hello camera: (to be tested - must NEVER disable)

## Virtual Camera Test (Windows 11)

**Media Foundation Virtual Camera API:**
- Sample compilation: (to be tested)
- Registration: (to be tested)
- Visibility to apps: (to be tested)
- Performance: (to be tested)
- Decision: (Build Part B: YES/NO - to be decided after testing)

## Recommendations

(To be filled after testing)

## Test Code Location

Spike test code: `src/AppLock/Views/CameraSpikeDebugPage.xaml`
