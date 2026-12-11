# Face Lock sign-in spike - recovery

The spike adds one sign-in tile and one service to this PC. The password and PIN tiles are never
changed. This document explains how to remove the spike when sign-in is broken or when you want it gone.

Test values used by the spike:

| Item | Value |
|---|---|
| Tile name | `AppLock Face Lock spike` |
| COM class | `{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}` |
| Provider key | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}` |
| COM key | `HKLM\SOFTWARE\Classes\CLSID\{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}` |
| Service | `AppLockFaceSpike` |
| Files | `C:\Program Files\AppLock\FaceSpike` |
| Data (password, faces, logs) | `C:\ProgramData\AppLock\FaceSpike` |

## 1. Normal off switch, while signed in

```powershell
# from the repo folder, as administrator
.\spike\facelock-credprov\spike-off.ps1
```

This stops the service and hides the tile by deleting `armed.flag`. It keeps the files and the
registered COM class, so `spike-on.ps1` brings it back.

## 2. Remove the tile while still signed in

```powershell
# as administrator, from the repo folder
.\spike\facelock-credprov\spike-disable.ps1
```

This unregisters the tile and the COM class but keeps the files, the stored password and the faces.
Run `spike-enable.ps1` to register the tile again.

## 3. Sign-in is broken (locked out)

1. Restart the PC. On the sign-in screen hold **Shift** and choose **Restart**.
2. Choose **Troubleshoot > Advanced options > Startup Settings > Restart**, then press **4** for
   Safe Mode.
3. Sign in with your normal password. Safe Mode does not load the credential provider, so the normal
   password always works there.
4. In Safe Mode run `spike-uninstall.ps1` from `spike\facelock-credprov` (right-click PowerShell >
   Run as administrator). It stops and deletes the service, removes both registry keys, and deletes
   the files and data, including the encrypted password.
5. Restart normally.

If Safe Mode cannot start, use the Windows Recovery Environment command prompt instead:

```cmd
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}" /f
reg delete "HKLM\SOFTWARE\Classes\CLSID\{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}" /f
sc stop AppLockFaceSpike
sc delete AppLockFaceSpike
rd /s /q "C:\Program Files\AppLock\FaceSpike"
rd /s /q "C:\ProgramData\AppLock\FaceSpike"
```

The registry keys may belong to another loaded hive in the Recovery Environment. In that case load
`C:\Windows\System32\config\SOFTWARE` with `reg load HKLM\OFFLINE SOFTWARE`, repeat the two `reg delete`
commands under `HKLM\OFFLINE\...`, then run `reg unload HKLM\OFFLINE`.

## 4. What the data folder holds

| File | Meaning |
|---|---|
| `pass.bin` | Windows password, encrypted with the machine key (DPAPI LocalMachine). SYSTEM and local administrators can recover it. |
| `faces.json` | Face embeddings for every registered face |
| `attempts.json`, `cooldown.json` | Failure count and the 15 second wait |
| `armed.flag` | Present = the tile shows at the next lock |
| `service.log`, `camera.log`, `match.log`, `provider.log` | Test logs |

Deleting the whole data folder turns off every secret and every face, and the tile then says no face
is registered.

## 5. Check after recovery

1. Lock the PC (Win+L): the tile is gone.
2. The password and PIN tiles sign in.
3. `sc query AppLockFaceSpike` says the service does not exist (after uninstall).
