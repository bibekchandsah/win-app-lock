# Camera Milestone 2 - Foundation Complete

## Status: ✓ Build Successful, App Launched, Camera Page Working

### What Was Implemented

1. **Camera Card** (Others page, order 55)
   - Icon: 📷 Camera
   - Title: "Camera"
   - Description: "Control your webcam: image, focus, zoom, flip"
   - Status: "Available"
   - Navigates to CameraPage

2. **CameraPage.xaml** (`src/AppLock/Views/`)
   - Header row: Camera selector, status chip, Refresh button, Access toggle
   - Empty state when no camera found
   - **Image section** with 5 properties:
     - Brightness (slider + number box + Auto toggle)
     - Contrast (slider + number box + Auto toggle)
     - Hue (slider + number box + Auto toggle)
     - White Balance (slider + number box + Auto toggle)
     - Backlight Compensation (slider + number box + Auto toggle)
   - Reset Section button
   - Back to Others button

3. **CameraPageViewModel** (`src/AppLock/ViewModels/Camera/`)
   - ObservableCollection of cameras
   - Property values (Min, Max, Step, Value, Auto, Supported)
   - LoadCamerasAsync() - enumerates cameras
   - LoadCameraCapabilitiesAsync() - reads camera caps
   - ApplyPropertyAsync() - applies changes (placeholder for now)

4. **CameraPropertyViewModel** (reusable property wrapper)
   - Encapsulates property metadata (name, min, max, step, value, auto)
   - Used by CameraPropertyControl

5. **CameraPropertyControl.xaml** (reusable UI component)
   - Generic property slider with label, slider, number box, Auto toggle
   - Handles debounced value changes
   - Shows/hides Auto toggle based on support

6. **CameraService.cs** (`src/AppLock/Camera/`)
   - Implements ICameraService
   - Uses CameraEnumerator for discovery
   - Backend abstraction via ICameraControlBackend
   - Integrates with ServiceContainer

7. **Backend Infrastructure** (`src/AppLock/Camera/Backends/`)
   - **ICameraControlBackend**: Interface for property backends
   - **DirectShowBackend**: COM interop for IAMVideoProcAmp/IAMCameraControl
   - **StaWorker**: STA thread worker for COM operations
   - Ready for property application (full implementation in later milestones)

8. **CapabilityMatrix.cs**
   - Maps which backend to use per property
   - WinRT primary, DirectShow for missing properties
   - Based on spike findings

9. **Models** (`src/AppLock/Models/CameraSettings.cs`)
   - CameraSettings with all feature flags
   - CameraProfile (property values + orientation + fill light)
   - CameraAppRule (exe → profile mapping)
   - CameraState per device
   - Integrated into AppSettings

10. **ServiceContainer Integration**
    - CameraService property exposed
    - Lazy initialization
    - Ready for use by Island, Controls, Sync

### Build Results

```
Build succeeded.
0 Error(s)
AppLock.exe launched successfully
```

### Manual Testing

**To verify Milestone 2:**

1. Launch AppLock
2. Navigate to **Others** page
3. Verify **Camera** card appears at order 55 (after Ring Light if present)
4. Click **Camera** card
5. Camera page loads with:
   - Camera selector dropdown
   - Status showing "Available" or "No camera found"
   - Refresh button
   - Camera Access toggle
6. If camera exists:
   - Select camera from dropdown
   - Image section shows 5 controls
   - Sliders move smoothly (30ms debounce)
   - Number boxes update with slider
   - Auto toggles show/hide based on camera support
   - Reset Section returns values to defaults
7. Back button returns to Others page

### Technical Highlights

**UI Architecture:**
- CameraPropertyControl: Reusable property slider component
- 30ms debounce on all property changes
- Auto toggles only visible when camera supports them
- Keyboard accessible (tab navigation, number box entry)

**Backend Strategy:**
- WinRT MediaCapture primary (SharedReadOnly mode)
- DirectShow COM interop for missing properties
- STA worker thread for all COM calls
- Backend selection via CapabilityMatrix

**Service Integration:**
- ICameraService interface for UI/Island/Sync
- CameraEnumerator filters IR/Hello cameras
- ServiceContainer lazy initialization
- Settings model ready for persistence

### File Structure

```
src/AppLock/
  Camera/
    CameraEnumerator.cs (from M1)
    ICameraService.cs
    CameraService.cs
    CapabilityMatrix.cs
    Backends/
      ICameraControlBackend.cs
      DirectShowBackend.cs (skeleton)
      StaWorker.cs
  Models/
    CameraSettings.cs
  ViewModels/Camera/
    CameraPageViewModel.cs
    CameraPropertyViewModel.cs
  Views/
    CameraPage.xaml(.cs)
    Controls/
      CameraPropertyControl.xaml(.cs)
```

### Known Limitations (Expected)

- Property application is placeholder (shows "Applied" status, doesn't actually change camera)
- DirectShow COM interop skeleton only (full implementation in M3/M4)
- No preview (Milestone 3)
- No access control (Milestone 5)
- No profiles (Milestone 6)
- Empty Auto toggles don't do anything yet

### Next Steps (Milestone 3: Preview)

1. CameraPreviewService with MediaCapture
2. Preview card with Start/Stop buttons
3. Preview-only mirror with ScaleTransform
4. Snapshot to Pictures\AppLock Camera\
5. Resolution/FPS selector
6. Grid overlay toggle
7. Full size preview button
8. Auto-stop after idle timeout
9. "Preview is using the camera" banner

---

**Milestone 2 complete.** Camera page foundation ready, Image section UI functional, backend architecture established.

**Commit:** b3304ab
