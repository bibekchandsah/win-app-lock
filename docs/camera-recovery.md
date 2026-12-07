# AppLock Camera Recovery & Manual Removal

**AppLock Camera** is a Windows 11 virtual camera (`MFCreateVirtualCamera`) backed by `AppLockVirtualCam.dll`.
It **never replaces, modifies, or disables** your physical webcam or its drivers.

## Recommended Uninstall

Run the elevated uninstaller from an Administrator PowerShell or Command Prompt:

```powershell
# Remove the virtual camera registration and DLL (keeps your imported media copies):
AppLock.CameraSetup.exe /uninstall

# Remove everything including normalized media copies in %ProgramData%\AppLock\Camera\store:
AppLock.CameraSetup.exe /uninstall /purge-media
```

You can also click **Uninstall** in **AppLock -> Camera -> Video source (AppLock Camera)**.

## Manual Removal Steps (if needed)

1. Close AppLock and any apps currently using **AppLock Camera** (Zoom, Teams, browsers, OBS).
2. Open an Administrator terminal and remove the COM registration:
   ```powershell
   reg delete "HKLM\SOFTWARE\Classes\CLSID\{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}" /f
   ```
3. Delete the installed DLL directory:
   ```powershell
   Remove-Item "$env:ProgramFiles\AppLock\Camera" -Recurse -Force
   ```
   *(If Windows Frame Server still holds a handle on `AppLockVirtualCam.dll`, restart your PC or restart the `FrameServer` service first, then delete the folder.)*
4. Optionally delete the normalized media store:
   ```powershell
   Remove-Item "$env:ProgramData\AppLock\Camera" -Recurse -Force
   ```
