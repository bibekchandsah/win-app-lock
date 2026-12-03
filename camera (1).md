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
- a **live preview**, **profiles**, **per-app automatic profiles**, **hotkeys**, a **camera usage log with alerts**, and **schedules** that block the camera at set times,
- an **AppLock Camera** (virtual camera, Windows 11) that lets the user **attach a picture or a video** so that other people in a call see that instead of the real camera, plus **multiple custom watermarks** (text, logo, date/time) placed anywhere on the picture (section 9).

The page must be **honest about hardware**: every webcam exposes a different set of controls. The UI is built **from what the selected camera reports it supports** and hides or disables the rest with a clear reason, instead of showing dead sliders.

## 2. Reality check (read before designing anything)

1. **Controls are driver-dependent.** Most laptop webcams expose only brightness, contrast, saturation, sharpness, white balance, and a few more. Optical zoom, pan/tilt, manual focus, and real **flash/torch** are rare on PC webcams (more common on external/PTZ cameras and some 2-in-1 devices). The page discovers capabilities per camera (min, max, step, default, auto-supported).
2. **Flash:** almost no PC webcam has a flash. Implement it as (a) hardware flash/torch **only if the device reports it**, and otherwise (b) a **screen fill light** (the Ring Light overlay from `ringlight.md`, with a "Camera fill light" preset). The UI says which one is used.
3. **Flip/mirror/rotate, digital zoom, picture/video replacement, and watermarks** change what **other apps** receive only if the video goes through a **virtual camera**. A few cameras support hardware flip; most do not. So these have levels: hardware (when supported), **preview-only** (always available), and the **AppLock Camera** virtual camera (**Windows 11 build 22000+ only**, section 9). Other apps must **select "AppLock Camera"** in their camera list; AppLock cannot force them to.
4. **Settings may reset** when an app closes the camera. The page therefore includes a **"keep applying"** engine (section 8) that re-applies the active profile when an app starts using the camera.
5. **The camera LED cannot be controlled or hidden.** Anything that opens the camera lights it. The preview is therefore **off until the user starts it**.
6. **Windows Hello (IR) cameras must never be exposed** for disabling, preview, or editing; disabling them breaks face sign-in. Detect and hide them.
7. **No capture, recording, streaming, or upload** beyond a user-initiated local snapshot. No network calls. No remote preview, ever (also in `sync.md`).
8. **Responsible use.** Showing a picture or video instead of the camera is a common privacy/branding/streaming feature, but some services (exam proctoring, identity or liveness checks, some workplaces) forbid or detect virtual cameras. AppLock does not disguise the virtual camera (it is named **AppLock Camera**), has no face-swap, deepfake, lip-sync, or detection-evasion features, and shows a one-time notice when picture/video mode is first enabled: *"Some apps and services do not allow virtual cameras or substituted video. You are responsible for following their rules."*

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
   - **Video source (AppLock Camera):** segmented **Camera | Picture | Video | Color**, the media library, fit/loop/transition options (section 9.2).
   - **Watermarks:** a layer list and an on-canvas editor (section 9.3).
   - **What others see:** a preview of the AppLock Camera output (section 9.5).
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
- A profile stores, **per camera**: every property value and its Auto flag, orientation (flip/rotate), fill-light settings, effects, the preview mirror, and the **AppLock Camera source (Camera/Picture/Video/Color + media), fit options, and watermark layers**. Shipped presets (editable copies): **Natural (defaults), Bright room, Low light, Meeting, Document (manual focus and zoom), Mirror (flip horizontal)**. Presets only set properties the camera supports and skip the rest silently.
- **Default profile** per camera: applied when AppLock starts, when the camera is plugged in, and after resume (setting **Apply default profile automatically**, default on).
- Switching profiles applies all values in one batch off the UI thread, with a toast if some values were not supported.

### 8.2 Keep applying and per-app profiles
- **Keep applying** (default on): when the camera becomes active (usage log shows a new start, or the device reports the stream started), re-apply the active profile after about 300 ms and again after 1 s (some drivers reset controls after the stream starts), and re-apply if the values drift. Back off if the camera is closed; never loop.
- **App rules:** map a program (exe picker or from the usage log) to a profile, e.g. `Zoom.exe → Meeting`, `OBS → Natural`. When that app becomes the camera user, switch to its profile; when it stops, return to the default profile (setting). Priority is the app that **most recently** started using the camera.

### 8.3 Hotkeys (global, via `HotkeyService`, conflict-checked)
Toggle camera access, next/previous profile, flip horizontal, reset to default profile, toggle fill light. All optional, none set by default. Feedback through an Island live card or the shared toast.

## 9. AppLock Camera (virtual camera): picture/video source and watermarks

**Windows 11 only (build 22000+).** This is now a core part of the feature, not an optional extra. If the PC does not support it, the Video source and Watermarks sections show *"Needs Windows 11"* and the rest of the Camera page works normally.

### 9.1 What it is
A virtual camera named **"AppLock Camera"** that other apps (Zoom, Teams, Meet, browsers, OBS) can select like any webcam. Whatever AppLock chooses as its **source** is what they receive:

| Source | What other apps see | Physical camera / LED |
|---|---|---|
| **Camera** | The real camera, with flip, rotate, digital zoom/pan, brightness/contrast/saturation, filters, and watermarks | On only while an app is using AppLock Camera |
| **Picture** | The user's picture (fit/fill/stretch), plus watermarks | **Not opened, LED off** |
| **Video** | The user's video (loop or play once), plus watermarks | **Not opened, LED off** |
| **Color** | A solid color or a blurred/darkened real camera (privacy cover) | Off for solid color |

- Audio is **not** part of a camera. A video file's sound is not played; say so in the UI.
- The source can be switched **instantly** (hotkey, quick toggle, Island chip) while an app is using the camera, with an optional crossfade (0–500 ms). A **"Show picture now"** panic/away hotkey switches to the chosen picture immediately.
- Implementation: Media Foundation virtual camera (`MFCreateVirtualCamera`, `IMFVirtualCamera`) backed by a **native C++ COM media source DLL** that runs inside the Windows **Frame Server** service (LocalService). Follow Microsoft's official **Virtual Camera sample**; do not guess the API. Decide the virtual camera lifetime (session vs system, access = current user) in the spike. Advertise a small set of media types (for example 640×360, 640×480, 1280×720, 1920×1080 at 15/30 fps, NV12 and YUY2) and scale to what the app requests.

### 9.2 Video source: picture and video
UI (section "Video source"): the segmented control above, a **media library** (thumbnails grid with name, type, duration/size, a ⋯ menu: Rename, Replace file, Delete), **Browse…** (file picker) and **drag-and-drop** of files onto the page, and options:

- **Fit mode:** Fit (letterbox), Fill (crop), Stretch, Center; **background color** for letterbox bars.
- **Video options:** Loop (default on), **When it ends:** hold last frame / switch back to real camera / switch to a picture, **Start from the beginning** when an app starts using the camera (default on), Pause/Resume/Restart buttons, playback speed 1× (0.5×–2×).
- **Transition:** none / crossfade (default 300 ms).
- **Output format:** resolution (640×480, 1280×720 default, 1920×1080) and frame rate (15/24/30; 60 optional) for the virtual camera.
- A **"How to use"** card: lists how to pick *AppLock Camera* in common apps (Zoom, Teams, Google Meet, browsers, OBS) and a **Test** button that opens the output preview (9.5).

**Supported inputs:** pictures JPG, PNG, BMP, GIF (first frame; animated GIF imported as a video), WebP/HEIC when a Windows codec is installed; videos MP4, MOV, MKV, WebM, AVI (whatever Windows decoders can read). Anything unreadable shows a clear error and is not added.

**Import pipeline (important for safety and access):** the Frame Server runs as **LocalService**, which **cannot read files in the user's profile**, and it should **never parse untrusted media**. So files are **imported** by AppLock (user context) and saved as **normalized copies** in a store that LocalService can read:

- Store: `%ProgramData%\AppLock\Camera\store\` with an ACL that allows SYSTEM, Administrators, LocalService (read), and the current user (read/write); removed when the item is deleted or AppLock is uninstalled. Show the used space (library cap default **2 GB**, configurable) and a **Delete all media copies** button. Settings keep the **original path** too (for *Replace file* and re-import); copying is mandatory because of the access rule; explain it in the UI (*"A copy is stored so Windows' camera service can read it."*).
- **Picture:** decode with WIC in AppLock (apply EXIF orientation, color profile), limit to about 50 megapixels, downscale to a maximum of 3840 px on the long edge, flatten transparency over the chosen background, save as PNG.
- **Video:** transcode in AppLock (`MediaTranscoder` / Media Foundation) to **H.264 MP4, no audio, at most 1080p**, frame rate capped at 30 (or the original up to 60 if chosen), with a progress bar and **Cancel**; limits (for example duration ≤ 2 h, file ≤ 4 GB) with a clear message. Hardware encoding when available, otherwise software at low priority.
- The source DLL reads **only these normalized files** and its own small JSON config. Decoding happens with the system's H.264 decoder (hardware when available, D3D11 video decode).
- **Missing/corrupt item** at runtime (deleted store file, decode error): the source falls back to the real camera or a solid color (setting) and AppLock shows a warning.

### 9.3 Watermarks (multiple layers, anywhere)
A **layer list** (drag to reorder, max **10 layers**) and an **on-canvas editor** over a preview of the output (the selected source at the current output resolution). Each layer has: **Visible**, **Lock**, name, and:

| Layer type | Properties |
|---|---|
| **Text** | Text (multi-line), font family (installed **system** fonts), size, bold/italic, color, opacity, **outline** (color, width), **shadow** on/off, **background pill** (color, opacity, padding, corner radius), alignment |
| **Image / logo** | Picture file (PNG with transparency recommended, imported with the same pipeline), scale, opacity, flip |
| **Date/time** | Same text styling, with a format picker (`HH:mm`, `HH:mm:ss`, `dddd, d MMM`, custom) and 12/24 h; updates live (1 Hz) |

Common to all: **position** by 9-point anchor grid + **X/Y offset in percent of the frame** (so it stays in the same place at every resolution), **drag with the mouse** on the canvas with **snapping** to edges, center, thirds, and a safe margin (hold Alt to disable), **scale %** (relative to frame height), **rotation** (−180…180°), **opacity**, z-order (bring forward/send back), **Duplicate**, **Delete**, and **Applies to:** (checkboxes: Camera / Picture / Video / Color). Text tokens: `{time}`, `{date}`, `{computer}` (computer name) in text layers, resolved by the source. Do **not** include tokens that expose location, IP, or account data.

- **Orientation rule:** watermarks are drawn **after** flip/rotate, so text is never mirrored by the video flip (setting **Mirror watermarks with video**, default off).
- Rendering: text layers are drawn by the source with **DirectWrite/Direct2D** (so time updates without the UI), image layers are bitmaps from the store; everything is composited on the GPU on top of the final frame. Only **system-installed fonts** are available to the Frame Server; the font picker lists those and warns if a user-only font is chosen (it falls back to Segoe UI).
- Layers are part of the **profile** (section 8): switching profiles or app rules switches watermarks. Ship a few starter **layer presets** (name tag bottom-left, logo top-right, timestamp, "Be right back" caption); no preset should imitate recording/live indicators.
- Undo/redo (20 steps) in the editor; keyboard nudging with arrow keys.

### 9.4 Control channel and install
- The UI writes a small **`config.json`** (source mode, active media id, fit/loop options, output format, transition, watermark layers, flip/rotate/zoom/filters, cover on/off, which physical camera) **atomically** into the store folder; the source watches the file (and a named event) and applies changes at the next frame boundary. **Validate the schema, sizes, and paths strictly** in the source (media ids must resolve inside the store; no arbitrary paths; reject unknown fields and oversized values).
- **Installer (`AppLock.CameraSetup`, elevated from the UI):** copies the **signed** DLL to `%ProgramFiles%\AppLock\Camera\` (ACL: SYSTEM/Administrators write, Users/LocalService read/execute), registers the COM source, creates the store folder and ACL, and registers the virtual camera. **Uninstaller** removes the virtual camera, COM registration, DLL, and optionally the media copies; the main AppLock uninstaller calls it.
- Recovery document `docs/camera-recovery.md` (also linked in the UI): the feature never replaces or disables the physical camera; to remove AppLock Camera manually, use the uninstall command (`AppLock.CameraSetup.exe /uninstall`) or delete the registration steps listed in the document.
- The DLL must be **code-signed** and may be flagged by antivirus; mention it in the final report. Failures in the source must **never** crash Frame Server or affect other cameras: wrap every entry point, validate everything, and keep the DLL small with no third-party dependencies.

### 9.5 "What others see" preview
- Open **AppLock Camera itself** through `MediaCapture` in the Camera page, so the preview is exactly the virtual camera output (picture/video/watermarks/flip). For Picture/Video/Color sources this **does not turn the physical camera on**; in Camera source mode the existing preview banner applies. A label shows the source, resolution, and fps. A lightweight static canvas (no camera) is used by the watermark editor for placement when the virtual camera is not running.
- A **status line** on the page and a chip on the Island show while any app is using it: `AppLock Camera is showing Picture "away.png" to Zoom`.

### 9.6 Performance and limits
- Target: at 1080p30 the source uses under about 5 ms of GPU time per frame and negligible CPU; **no work happens when no app has AppLock Camera open**. The physical camera is opened only in Camera mode.
- Show honest limits in the UI/report: apps must select *AppLock Camera*; some apps only accept physical cameras; extra processing adds a small latency; not available on Windows 10; antivirus may flag the DLL.

## 10. Windows Studio Effects (only when the PC supports them)

On Windows 11 PCs with a supported NPU, the system provides camera effects (**background blur, eye contact, auto framing**) through extended camera controls. Detect support through the extended controls (`VideoDeviceController` extended properties / `KSPROPERTYSETID_ExtendedCameraControl`) and, only if supported, show the toggles. If it cannot be controlled reliably, show a single **"Open Windows camera settings"** button (`ms-settings:camera`) instead. Never show Studio Effects controls on PCs that do not report them.

## 11. Integration with other AppLock features

- **Island:** Controls tab gets a **Camera** tile/quick card (toggle camera access, shows `In use by …`), the existing mic/cam dots keep working, and a live card `Camera started by Zoom` when alerts are on. Expose `ICameraService` events for this.
- **Island:** also a quick **source switch** (Camera / Picture) and the `AppLock Camera is showing …` chip.
- **Sync (`sync.md`):** `camera.brightness.set` calls `ICameraService`; switching the AppLock Camera source remotely is **not** offered in v1 (the media library is never exposed to the cloud). Remote **blocking** the camera (strengthening) is allowed at T1; remote **enabling** is T2; remote preview/capture is **never** allowed. Add camera to the never-remote list for preview/snapshot.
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
    public VirtualCameraSettings Virtual { get; set; } = new();
}

public class VirtualCameraSettings
{
    public bool Enabled { get; set; }
    public SourceMode Mode { get; set; } = SourceMode.Camera;      // Camera | Picture | Video | Color
    public string ActivePictureId { get; set; }
    public string ActiveVideoId { get; set; }
    public FitMode Fit { get; set; } = FitMode.Fit;                 // Fit | Fill | Stretch | Center
    public string BackgroundColor { get; set; } = "#000000";
    public bool LoopVideo { get; set; } = true;
    public VideoEndAction EndAction { get; set; } = VideoEndAction.HoldLastFrame;
    public bool RestartVideoOnUse { get; set; } = true;
    public double VideoSpeed { get; set; } = 1.0;
    public int TransitionMs { get; set; } = 300;
    public int OutputWidth { get; set; } = 1280, OutputHeight { get; set; } = 720, OutputFps { get; set; } = 30;
    public bool MirrorWatermarks { get; set; }
    public bool NoticeAccepted { get; set; }                        // one-time responsible-use notice
    public int  LibraryCapMb { get; set; } = 2048;
    public List<MediaItem> Library { get; set; } = new();           // Id, Name, Kind, StorePath, OriginalPath, Width, Height, DurationMs, Bytes
    public List<WatermarkLayer> Watermarks { get; set; } = new();   // max 10
}

public class WatermarkLayer
{
    public string Id, Name; public WatermarkType Type;              // Text | Image | DateTime
    public bool Visible = true, Locked; public Anchor Anchor = Anchor.BottomLeft;
    public double OffsetXPercent, OffsetYPercent, ScalePercent = 100, RotationDeg, Opacity = 1;
    public SourceMask AppliesTo = SourceMask.All;
    public string Text, FontFamily = "Segoe UI"; public double FontSize = 5; // % of frame height
    public bool Bold, Italic, Shadow, BackgroundOn; public string Color = "#FFFFFF", OutlineColor, BackgroundColor; public double OutlineWidth, CornerRadius;
    public string ImageMediaId, TimeFormat;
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
AppLock.VirtualCamera/        (native C++ DLL: MF virtual camera source, GPU compositor, watermark renderer)
AppLock.CameraSetup/          (elevated installer/uninstaller)
AppLock/Camera/Virtual/       VirtualCameraService.cs, MediaImporter.cs (WIC + transcode), MediaStore.cs (ACL, quota), ConfigWriter.cs, WatermarkEditorViewModel.cs, SourceSwitcher.cs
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
- Virtual camera selected by an app, then the physical camera is unplugged (Camera source falls back to a solid color or the chosen picture).
- Huge or odd media (very large images, variable-frame-rate or rotated videos, 10-bit/HDR video, videos with no video track, DRM-protected files), disk full during import, import cancelled, media store folder deleted by the user, library quota reached.
- Fonts missing for the Frame Server; clock/time zone changes for date/time layers; watermark off-screen after a resolution change (percent-based positions keep it visible; clamp).
- An app asks for a resolution/frame rate AppLock Camera does not advertise.

## 15. Tests and manual checklist

Unit tests: watermark layout math (anchor + percent offsets, scale, rotation, clamp), config schema validation (rejects bad media ids/paths/oversized values), media import limits, fit-mode math, capability parsing and `CapabilityMatrix`, profile apply/skip logic for unsupported properties, keep-applying back-off, app-rule selection (most recent user wins), schedule evaluation (midnight, DST) with fake `IClock`, consent-store parsing (in use / stopped / FILETIME), settings migration, IR-camera filtering, hotkey conflicts.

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
- [ ] Install AppLock Camera: it appears in Zoom/Teams/Meet/browser/OBS camera lists as **AppLock Camera**
- [ ] Picture source: browsing/dragging a picture adds it to the library; apps using AppLock Camera see the picture; the physical camera LED stays **off**
- [ ] Video source: a video plays in the call, loops, hold/switch-back end actions work, restart on use works, switching sources is instant with the crossfade
- [ ] "Show picture now" hotkey swaps to the picture immediately and back
- [ ] Several watermarks (text, logo, date/time) at different positions: drag, snap, rotate, opacity, reorder, hide/lock, duplicate; positions stay correct at 480p/720p/1080p; text is not mirrored when the video is flipped
- [ ] Profile switch and per-app rule switch change source and watermarks
- [ ] Corrupt/huge/odd files are rejected or normalized without crashing AppLock or Frame Server; deleting a media item removes its copy; "Delete all media copies" works
- [ ] A standard-user-owned file elsewhere (Pictures, Downloads) imports fine and keeps working after the original is deleted
- [ ] Uninstall AppLock Camera removes the virtual camera and registration; the physical camera and other apps keep working
- [ ] One-time responsible-use notice appears before picture/video mode can be enabled
- [ ] "What others see" preview matches what a meeting app shows; status line/Island chip show while an app uses it

## 16. Delivery

Implement in this order, **one milestone at a time**:

1. **Spike:** enumerate cameras, read capabilities through both backends, set every property on two cameras **while another app streams**, record what works/resets/is blocked, test the privacy switch and device disable behavior (in a way that is safe to undo), and build/run the Media Foundation **virtual camera sample on Windows 11**, including proving that the source (running as LocalService) can show a **picture and a decoded H.264 video from `%ProgramData%\AppLock\Camera\store`** with a GPU-composited text watermark, and that Zoom/Teams/a browser/OBS can select it. Write the results table in `docs/camera-spike.md`. No UI beyond a debug window.
2. **Foundation:** Camera card (order 55) + page skeleton, `ICameraService`, models and migration, camera selector with live capability discovery, generic `CameraPropertyControl`, the **Image** section.
3. **Preview:** `CameraPreviewService`, preview-only mirror, grid, snapshot, in-use handling, auto-stop rules.
4. **Exposure, Focus, Zoom and framing, Light** sections, Auto toggles, reset buttons, fill light via Ring Light, Studio Effects (if supported).
5. **Access control:** privacy switch, device disable, status read-back, schedule, usage monitor, usage log, alerts, hotkeys, Island/Controls integration.
6. **Profiles and automation:** profiles, presets, default profile, keep-applying engine, per-app rules.
7. **AppLock Camera, part 1 (only if the spike proves it works):** native source DLL (Camera/Color sources, flip/rotate/zoom, GPU compositor), installer/uninstaller, config channel, `camera-recovery.md`, "What others see" preview, source status line/Island chip.
8. **AppLock Camera, part 2:** media library, import pipeline (WIC + transcode, store ACL, quota), Picture and Video sources, fit/loop/transition options, source hotkeys and the responsible-use notice.
9. **AppLock Camera, part 3:** watermarks (layer list, on-canvas editor with drag/snap, text/image/date-time layers, presets, profile integration).
10. **Polish and tests:** diagnostics page, performance, localization, tests, run the manual checklist, report any item that fails and any property that is unreliable.

After each milestone: `dotnet build -c Release` (fix all errors and warnings), **launch the app and open the Camera page**, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue"**. Do not start the next milestone on your own. Never claim a control works without verifying it on a real camera, never capture or send video, and never expose the Windows Hello camera.
