# Camera — Add-on Spec for AppLock (Others page)

This is an add-on to `instructions.md`. Read that file first. Implement on top of the existing C# / .NET 8 / WinUI 3 AppLock project, using the same MVVM structure (CommunityToolkit.Mvvm), the shared services (HotkeyService, elevation helper, shared toast service, Island live-card queue, `ScheduleEvaluator` + `IClock` from Self-Discipline, protected settings JSON, admin password / Windows Hello verification), and the Light/Dark/System theme rules (theme resources only). Build, run, and verify before reporting.

Related specs: `ringlight.md` (screen fill light), `island.md` and `controls-addon.md` (mic/camera dots, Controls tab), `sync.md` (camera brightness command), `brightness.md` (UI style reference).

## 1. What this feature is

A **Camera** card on the **Others** page (registry order **55**, right after Ring Light) that opens a **camera control page** for the PC's webcams:

- turn the camera **on/off** (access control),
- adjust **brightness, contrast, saturation, hue, sharpness, gamma, gain, backlight compensation, white balance, anti-flicker**,
- **exposure, focus mode, focus distance, zoom, pan/tilt/roll** (when the camera supports them),
- **flip / mirror / rotate**,
- **flash / fill light**,
- a **live preview**, **profiles**, **per-app automatic profiles**, **hotkeys**, a **camera usage log with alerts**, and **schedules** that block the camera at set times.

The page must be **honest about hardware**: every webcam exposes a different set of controls. The UI is built **from what the selected camera reports it supports** and hides or disables the rest with a clear reason, instead of showing dead sliders.

## 2. Reality check (read before designing anything)

1. **Controls are driver-dependent.** Most laptop webcams expose only brightness, contrast, saturation, sharpness, white balance, and a few more. Optical zoom, pan/tilt, manual focus, and real **flash/torch** are rare on PC webcams (more common on external/PTZ cameras and some 2-in-1 devices). The page discovers capabilities per camera (min, max, step, default, auto-supported).
2. **Flash:** almost no PC webcam has a flash. Implement it as (a) hardware flash/torch **only if the device reports it**, and otherwise (b) a **screen fill light** (the Ring Light overlay from `ringlight.md`, with a "Camera fill light" preset). The UI says which one is used.
3. **Flip/mirror/rotate and digital zoom** change what **other apps** receive only if the video goes through a **virtual camera**. A few cameras support hardware flip; most do not. So orientation has three levels: hardware flip when supported, **preview-only** mirror (always available), and the **AppLock virtual camera** (Windows 11 only, Part B, section 9).
4. **Settings may reset** when an app closes the camera. The page therefore includes a **"keep applying"** engine (section 8) that re-applies the active profile when an app starts using the camera.
5. **The camera LED cannot be controlled or hidden.** Anything that opens the camera lights it. The preview is therefore **off until the user starts it**.
6. **Windows Hello (IR) cameras must never be exposed** for disabling, preview, or editing; disabling them breaks face sign-in. Detect and hide them.
7. **No capture, recording, streaming, or upload** beyond a user-initiated local snapshot. No network calls. No remote preview, ever (also in `sync.md`).

## 3. Entry point (Others page)

- Add a **"Camera"** card (camera icon, subtitle *"Control your webcam: image, focus, zoom, flip"*), order **55**, with an **on/off ToggleSwitch** that is the **camera access switch** (section 7.1), and a small status text (`Available`, `In use by Zoom`, `Blocked`, `No camera found`). Clicking the card (not the toggle) opens the Camera page.
- If no camera exists: card shows `No camera found` and the page shows an empty state with a **Refresh** button.

## 4. Camera page layout

Same visual style as the other Others settings pages (SettingsCard/SettingsExpander). Top to bottom:

1. **Header row:** camera selector (ComboBox of cameras with an icon for built-in/USB/virtual; IR/Hello cameras are not listed), status chip (`Available` / `In use by <app>` / `Blocked` / `Disabled`), **Refresh**, and the master **Camera access** toggle.
2. **Preview card** (16:9, rounded): a large **Start preview** button when stopped. When running: live video, overlay buttons (**Snapshot**, **Mirror preview**, **Grid** on/off, **Full size**), a label with resolution and fps, and a visible banner *"Preview is using the camera"*. **Stop preview** closes the camera. Preview stops automatically when the page is left, the app minimizes, the PC locks, or after 5 minutes (configurable) of inactivity. If another app is using the camera, show *"The camera is in use by <app>. Preview may be unavailable; controls still work when supported."*
3. **Profile bar:** profile dropdown, **Save**, **Save as…**, **Rename**, **Delete**, **Reset all**, and an indicator `Modified` when the sliders differ from the saved profile.
4. **Control sections** (expanders, each with a **Reset section** button; every control shows its current value, a numeric box, and an **Auto** toggle when the camera supports auto):
   - **Image:** brightness, contrast, saturation, hue, sharpness, gamma, gain, backlight compensation, **white balance** (Auto, or manual temperature slider in Kelvin when supported), **anti-flicker** (50 Hz / 60 Hz / Auto), color/mono if supported.
   - **Exposure:** Auto/Manual, exposure time or exposure compensation, **low-light priority** (variable frame rate) if supported, ISO if supported.
   - **Focus:** mode **Auto / Continuous / Manual / Macro** (only the modes the camera supports), focus distance slider in manual mode, **Focus now** button when supported.
   - **Zoom and framing:** optical zoom, pan, tilt, roll (only when supported), and **Auto framing** when Windows Studio Effects reports it (section 10).
   - **Orientation:** **Flip horizontal**, **Flip vertical**, **Rotate** (0/90/180/270), each with a small badge showing how it is applied: `Camera`, `Preview only`, or `Virtual camera`. A hint under it: *"Other apps only see these changes when they use the AppLock virtual camera"* (hidden on PCs where the virtual camera is available and enabled).
   - **Light:** **Flash/torch** (if the device has it) or **Fill light (screen)** toggle with brightness and color temperature (uses the Ring Light overlay), plus *Turn on automatically when the camera starts* option.
   - **Effects (optional, only if supported):** Windows Studio Effects toggles (background blur, eye contact, auto framing) and, with the virtual camera, simple filters (grayscale, warm, cool, sharpen, denoise).
5. **Privacy and access** (section 7).
6. **App profiles** (section 8.2).
7. **Hotkeys** (section 8.3).
8. **Camera info and diagnostics:** name, vendor, device path (copy button), connection type, driver version, the **capability table** (each property: supported, min, max, step, default, auto-capable, current), supported formats, and **Copy report**.

Rules for the controls: sliders apply **live** with a 30 ms debounce (no Apply button), use the camera's real min/max/step, show the **default** as a tick, double-click a slider to reset it, are fully keyboard accessible, and are disabled with a tooltip (`Not supported by this camera`) rather than silently doing nothing. A control that fails to apply shows a small warning icon with the reason; never show a fake success.

## 5. Capability discovery and backends

Define `ICameraService` (used by the UI, the Island Controls tab, and `sync.md`) over **two control backends** behind `ICameraControlBackend`:

- **DirectShow property backend (default for changing settings while other apps use the camera):** bind the camera's capture filter by device path, then use **`IAMVideoProcAmp`** (brightness, contrast, hue, saturation, sharpness, gamma, color enable, white balance, backlight compensation, gain, **power line frequency**), **`IAMCameraControl`** (pan, tilt, roll, zoom, exposure, iris, focus, with Auto/Manual flags via `GetRange/Get/Set`), and **`IAMVideoControl`** (hardware flip/mirror modes when supported). Wrap in a small, tested COM interop layer (C# with `ComImport` or a thin C++/WinRT helper). All calls on a dedicated STA worker thread, never on the UI thread.
- **MediaCapture backend (WinRT):** `Windows.Media.Capture.MediaCapture` with `VideoDeviceController` (`Brightness`, `Contrast`, `Hue`, `WhiteBalance`, `BacklightCompensation`, `Pan`, `Tilt`, `Zoom`, `Roll`, `Exposure`, `ExposureCompensationControl`, `FocusControl` modes, `FlashControl`, `TorchControl`, `IsoSpeedControl`, regions of interest) and the extended controls for Studio Effects. Needed for the **preview** (use `MediaFrameSourceGroup` / `MediaSource.CreateFromMediaFrameSource` shown in a `MediaPlayerElement`), for focus/flash/torch, and for extended controls. Use **`MediaCaptureSharingMode.SharedReadOnly`** whenever another app is using the camera (controls that need exclusive control are then reported as unavailable, not failed).
- **The spike decides which backend is used for which property** (section 11, milestone 1): test each property on at least two cameras while Windows Camera, a browser, and a meeting app are streaming, and record in `docs/camera-spike.md` what works, what resets, and what is blocked. The UI uses that table (`CapabilityMatrix`) so no claim in the UI is untested.
- **Camera identity:** key every setting by the **device instance path / hardware ID**, not the friendly name (two identical USB cameras, renamed devices). Re-detect on device arrival/removal (`DeviceWatcher` on `DeviceClass.VideoCapture`) and after sleep/resume.
- Enumerate with `DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)`; **exclude** infrared/Hello sensor cameras (`MediaFrameSourceKind.Infrared`, sensor-camera category) and the AppLock virtual camera itself from the editable list (the virtual camera appears only as a status line).

## 6. Preview

- `CameraPreviewService`: starts a `MediaCapture` session, shows it in a `MediaPlayerElement`, applies the **preview-only mirror** with a `ScaleTransform` (compositor-friendly), grid overlay, and snapshot.
- **Snapshot:** saves a PNG of the current preview frame to `Pictures\AppLock Camera\` (configurable), shows a toast, never uploads, and the file name has no personal data. A setting turns the button off.
- Resolution/frame rate for preview: choose a sensible default (e.g. 720p/30), with a ComboBox of supported formats; this does **not** change what other apps get.
- Smoothness: the preview must not add lag to the UI (hardware-accelerated path, no per-frame CPU copies on the UI thread); stop the capture and release the camera immediately when stopped. Dispose of everything on page exit, app exit, session lock, and sleep.
- If preview fails (camera busy, privacy blocked, driver error), show the specific reason and a **Retry** button.

## 7. Privacy and access control

### 7.1 Camera on/off (the card toggle and the page toggle)
Two methods (setting **Method**, default **Privacy switch**):

1. **Privacy switch (no administrator needed):** set Windows' camera permission for the current user (`HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam` `Value` = `Deny` / `Allow`, including the desktop-apps (`NonPackaged`) path used by Windows' own setting). Verify the effect during the spike (apps should lose camera access, desktop apps included). If a **policy** controls it (`HKLM\...\Policies\Microsoft\Windows\AppPrivacy\LetAppsAccessCamera`), show **"Managed by your organization"** and disable the toggle. This is a **software permission**, not a hard lock; say so.
2. **Disable the device (administrator required):** disable/enable the camera's PnP device (SetupAPI `DICS_DISABLE`/`DICS_ENABLE` or `pnputil /disable-device`, arguments validated, never built from raw user text) through the existing elevation helper. Stronger, apps see no camera at all. Detect disabled state (`CM_Get_DevNode_Status` / WMI problem code 22). Never offer this for IR/Hello cameras. Warn that apps currently using the camera will lose it.

The card toggle uses the chosen method. The state shown is always **read back from Windows**, not assumed.

### 7.2 Schedules (camera blocked during chosen times)
- A list of time blocks (start, end, days; same editor and `ScheduleEvaluator` as Self-Discipline, midnight-spanning blocks and DST handled), during which **camera access is blocked automatically** and restored after.
- **Anti-bypass:** same pattern as Self-Discipline: while a block is active, turning the camera on, deleting/shortening the block, or switching method requires **AppLock admin password / Windows Hello**; strengthening settings needs none. Respect the global AppLock master toggle like other schedule features.

### 7.3 Camera usage log and alerts
- Read camera usage from the **CapabilityAccessManager ConsentStore** (`webcam` and `webcam\NonPackaged` entries: `LastUsedTimeStart` / `LastUsedTimeStop`; `Stop == 0` means in use now), using registry change notifications (`RegNotifyChangeKeyValue`) with a slow fallback poll (only while the page or alerts are enabled).
- **In use now:** show the app name (resolve exe path to a friendly name and icon) in the status chip, the Island mic/cam dots (existing), and the Controls tab.
- **Usage log:** list of recent uses (app, start, end, duration), kept 30 days locally (configurable), clear button. Export CSV.
- **Alerts** (all optional): *Notify when an app starts using the camera* (Island live card/toast, throttled), *Notify only for apps not on my allowed list*, and an **allowed apps** list (picker from the log). Honest limit: Windows exposes this per app, not per window, and cannot **block one desktop app** while allowing another; to restrict a specific desktop app use AppLock's normal app lock (locking the app) or the privacy switch. Per-app blocking via the privacy switch works only for **packaged (Store) apps**, using their per-app consent entries.

## 8. Profiles, keep-applying, per-app rules, hotkeys

### 8.1 Profiles
- A profile stores, **per camera**: every property value and its Auto flag, orientation (flip/rotate), fill-light settings, effects, and the preview mirror. Shipped presets (editable copies): **Natural (defaults), Bright room, Low light, Meeting, Document (manual focus and zoom), Mirror (flip horizontal)**. Presets only set properties the camera supports and skip the rest silently.
- **Default profile** per camera: applied when AppLock starts, when the camera is plugged in, and after resume (setting **Apply default profile automatically**, default on).
- Switching profiles applies all values in one batch off the UI thread, with a toast if some values were not supported.

### 8.2 Keep applying and per-app profiles
- **Keep applying** (default on): when the camera becomes active (usage log shows a new start, or the device reports the stream started), re-apply the active profile after about 300 ms and again after 1 s (some drivers reset controls after the stream starts), and re-apply if the values drift. Back off if the camera is closed; never loop.
- **App rules:** map a program (exe picker or from the usage log) to a profile, e.g. `Zoom.exe → Meeting`, `OBS → Natural`. When that app becomes the camera user, switch to its profile; when it stops, return to the default profile (setting). Priority is the app that **most recently** started using the camera.

### 8.3 Hotkeys (global, via `HotkeyService`, conflict-checked)
Toggle camera access, next/previous profile, flip horizontal, reset to default profile, toggle fill light. All optional, none set by default. Feedback through an Island live card or the shared toast.

## 9. Part B — AppLock Virtual Camera (Windows 11 only, optional, after Part A)

Purpose: make **flip, mirror, rotate, digital zoom/pan/crop, digital brightness/contrast, filters, and a privacy cover** visible to **other apps**, by exposing a camera named **"AppLock Camera"** that other apps can pick.

- Windows 11 build 22000+ provides a **Media Foundation virtual camera** (`MFCreateVirtualCamera`, `IMFVirtualCamera`) backed by a **COM media source** that runs in the Windows **Frame Server** service. Implement the source as a **native C++ DLL** (follow Microsoft's official Virtual Camera sample; do not guess the API). It opens the selected physical camera through Media Foundation **only while an app is actually using "AppLock Camera"** (so the LED and privacy consent behave normally), applies GPU-based transforms (flip, rotate, crop/scale, brightness/contrast/saturation LUT, simple filters) in D3D11, and outputs a standard format (NV12/YUY2).
- **Control channel:** the AppLock UI sends settings (flip/rotate/zoom/filters/cover on/off, which physical camera) to the source through a named pipe or shared memory whose ACL allows the Frame Server's account (LocalService) and the interactive user; messages are small, schema-validated, and size-limited.
- **Privacy cover:** a hotkey/toggle that makes the virtual camera show a placeholder (a solid color, blur, or the user's picture) instead of video, instantly, without the app losing the camera.
- Install/uninstall by an elevated installer (copy the signed DLL, register COM, register the virtual camera for the current user), with a **clear removal path** and the same recovery documentation style as `auto-unlock.md` (the feature must never break the physical camera or other apps).
- **Windows 10 is not supported** for this part (the legacy DirectShow virtual-camera route is unsupported and unreliable); the Orientation controls then show `Preview only` / `Camera` badges and the hint about other apps.
- Known limits to show in the UI and the report: apps must **select "AppLock Camera"**; a few apps only accept physical cameras; the extra processing adds some latency and GPU use; the DLL should be **code-signed** and may be flagged by antivirus.
- Decide in the **spike** whether Part B is built, based on whether the sample works on the test PCs. If it does not, ship Part A only and keep the Orientation badges honest.

## 10. Windows Studio Effects (only when the PC supports them)

On Windows 11 PCs with a supported NPU, the system provides camera effects (**background blur, eye contact, auto framing**) through extended camera controls. Detect support through the extended controls (`VideoDeviceController` extended properties / `KSPROPERTYSETID_ExtendedCameraControl`) and, only if supported, show the toggles. If it cannot be controlled reliably, show a single **"Open Windows camera settings"** button (`ms-settings:camera`) instead. Never show Studio Effects controls on PCs that do not report them.

## 11. Integration with other AppLock features

- **Island:** Controls tab gets a **Camera** tile/quick card (toggle camera access, shows `In use by …`), the existing mic/cam dots keep working, and a live card `Camera started by Zoom` when alerts are on. Expose `ICameraService` events for this.
- **Sync (`sync.md`):** `camera.brightness.set` calls `ICameraService`. Remote **blocking** the camera (strengthening) is allowed at T1; remote **enabling** is T2; remote preview/capture is **never** allowed. Add camera to the never-remote list for preview/snapshot.
- **Ring Light:** the Fill light toggle uses the Ring Light overlay service with a dedicated preset (the user's Ring Light settings are not overwritten).
- **Self-Discipline / Screen Time:** the schedule editor and `IClock` are shared; camera usage is **not** added to Screen Time in v1.

## 12. Settings model

```csharp
public class CameraSettings
{
    public bool AccessMethodDeviceDisable { get; set; }      // false = privacy switch (default), true = disable device (admin)
    public bool KeepApplying { get; set; } = true;
    public bool ApplyDefaultProfileOnStart { get; set; } = true;
    public bool PreviewAutoStart { get; set; } = false;
    public int  PreviewIdleStopMinutes { get; set; } = 5;
    public bool SnapshotsEnabled { get; set; } = true;
    public string SnapshotFolder { get; set; } = "";
    public bool NotifyOnUse { get; set; }
    public bool NotifyOnlyUnknownApps { get; set; } = true;
    public List<string> AllowedApps { get; set; } = new();
    public int UsageLogDays { get; set; } = 30;
    public List<TimeBlock> BlockSchedule { get; set; } = new();   // from Self-Discipline
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public Dictionary<string, CameraState> Cameras { get; set; } = new();  // key = device instance path
    public List<CameraAppRule> AppRules { get; set; } = new();    // exe path -> profile id
    public bool VirtualCameraEnabled { get; set; }
}

public class CameraState { public string DefaultProfileId; public string ActiveProfileId; public List<CameraProfile> Profiles = new(); }
public class CameraProfile { public string Id, Name; public Dictionary<string, PropValue> Values = new(); public Orientation Orientation; public FillLight Fill; public bool PreviewMirror; }
public class PropValue { public double Value; public bool Auto; }
```
Persist inside the protected settings JSON; migrate older files without errors. The usage log lives in a small local file (no sensitive content). Never store images.

## 13. Project structure (additions)

```
AppLock/
  Camera/
    ICameraService.cs, CameraService.cs, CameraEnumerator.cs, CapabilityMatrix.cs
    Backends/DirectShowBackend.cs, MediaCaptureBackend.cs, ICameraControlBackend.cs
    Preview/CameraPreviewService.cs, SnapshotService.cs
    Access/CameraAccessController.cs (privacy switch, device disable), CameraScheduler.cs
    Usage/CameraUsageMonitor.cs, UsageLog.cs
    Profiles/ProfileManager.cs, KeepApplyEngine.cs, AppRuleWatcher.cs, Presets.cs
    Effects/StudioEffectsController.cs
  Models/CameraSettings.cs
  ViewModels/Camera/*.cs
  Views/CameraPage.xaml(.cs), Controls/CameraPropertyControl.xaml, CameraPreview.xaml, ProfileBar.xaml, UsageLogView.xaml
AppLock.VirtualCamera/        (native C++ DLL, Part B)
docs/camera-spike.md
tests/AppLock.Camera.Tests/
```

## 14. Edge cases

- No camera, camera removed while the page is open, two identical cameras, camera used by an app in exclusive mode, driver errors, camera asleep after resume.
- A property is supported but read-only; a range with step 0; auto-only properties; values changing under the app; devices where `Get` succeeds but `Set` silently does nothing (verify by reading back; show a warning).
- Group-policy-managed privacy setting; standard user without admin for device disable; camera disabled by the user in Device Manager or by the PC maker's hotkey.
- The privacy switch toggled elsewhere (Windows Settings): the page updates (registry notification).
- Preview started, then the user locks the PC or another app opens the camera exclusively.
- Laptops with a physical privacy shutter or a hardware kill switch (state unknown to Windows): do not claim the camera is working because it is "enabled".
- Virtual camera selected by an app, then the physical camera is unplugged.

## 15. Tests and manual checklist

Unit tests: capability parsing and `CapabilityMatrix`, profile apply/skip logic for unsupported properties, keep-applying back-off, app-rule selection (most recent user wins), schedule evaluation (midnight, DST) with fake `IClock`, consent-store parsing (in use / stopped / FILETIME), settings migration, IR-camera filtering, hotkey conflicts.

Manual (test with the built-in webcam and at least one USB camera):
- [ ] Others page shows a Camera card after Ring Light; toggle and status text work; the page opens
- [ ] Camera selector lists real cameras only (no Hello/IR camera); capability table is accurate
- [ ] Start preview turns on the camera and the banner; Stop releases it; leaving the page, lock, sleep also stop it
- [ ] Brightness, contrast, saturation, sharpness, white balance (auto/manual), gain, backlight, anti-flicker visibly change the preview and persist where supported
- [ ] Focus modes, zoom, pan/tilt (on a camera that supports them); unsupported controls are hidden/disabled with a reason
- [ ] While Windows Camera / a browser / a meeting app is streaming, the supported controls still change the live image (record results in `camera-spike.md`)
- [ ] Settings are re-applied when an app starts the camera (keep applying); per-app profile switches for the app
- [ ] Privacy switch blocks the camera for apps and re-enabling restores it; policy-managed state shows "Managed by your organization"
- [ ] Device-disable method (admin) disables/enables the camera; never offered for the Hello camera
- [ ] Schedule blocks the camera at the set time and cannot be weakened during the block without authentication
- [ ] Usage log shows the right apps and times; alerts fire once per start; allowed apps are skipped
- [ ] Hotkeys work and show feedback; profile save/rename/delete/reset work; presets apply only supported values
- [ ] Flip/rotate: preview mirror works; hardware flip where supported; virtual camera (if built) shows the flip in another app
- [ ] Snapshot saves locally; nothing is sent anywhere
- [ ] Light/Dark/System theme and High Contrast look right; keyboard navigation works; no UI lag while the preview runs
- [ ] Island Controls tile and `sync.md` camera brightness (if present) work through `ICameraService`

## 16. Delivery

Implement in this order, **one milestone at a time**:

1. **Spike:** enumerate cameras, read capabilities through both backends, set every property on two cameras **while another app streams**, record what works/resets/is blocked, test the privacy switch and device disable behavior (in a way that is safe to undo), and try the Media Foundation virtual camera sample on Windows 11. Write the results table in `docs/camera-spike.md`. No UI beyond a debug window.
2. **Foundation:** Camera card (order 55) + page skeleton, `ICameraService`, models and migration, camera selector with live capability discovery, generic `CameraPropertyControl`, the **Image** section.
3. **Preview:** `CameraPreviewService`, preview-only mirror, grid, snapshot, in-use handling, auto-stop rules.
4. **Exposure, Focus, Zoom and framing, Light** sections, Auto toggles, reset buttons, fill light via Ring Light, Studio Effects (if supported).
5. **Access control:** privacy switch, device disable, status read-back, schedule, usage monitor, usage log, alerts, hotkeys, Island/Controls integration.
6. **Profiles and automation:** profiles, presets, default profile, keep-applying engine, per-app rules.
7. **Part B (only if the spike says it is feasible):** orientation via the AppLock virtual camera, privacy cover, installer/uninstaller, recovery docs.
8. **Polish and tests:** diagnostics page, performance, localization, tests, run the manual checklist, report any item that fails and any property that is unreliable.

After each milestone: `dotnet build -c Release` (fix all errors and warnings), **launch the app and open the Camera page**, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue"**. Do not start the next milestone on your own. Never claim a control works without verifying it on a real camera, never capture or send video, and never expose the Windows Hello camera.
