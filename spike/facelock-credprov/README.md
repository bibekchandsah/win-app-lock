# Face Lock credential provider spike

Test-only code for `facelock-credential-provider.md` milestone 1. **Never install this on a real PC.**
It adds a sign-in tile and a SYSTEM service on purpose, so it belongs in a VM with a throwaway
local account and a snapshot.

## Build (on the dev PC)

```powershell
$msb = "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
& $msb spike\facelock-credprov\AppLock.FaceSpikeProvider\AppLock.FaceSpikeProvider.vcxproj -p:Configuration=Release -p:Platform=x64
& $msb spike\facelock-credprov\AppLock.FaceSpikeProbe\AppLock.FaceSpikeProbe.vcxproj       -p:Configuration=Release -p:Platform=x64
dotnet build spike\facelock-credprov\AppLock.FaceSpikeService\AppLock.FaceSpikeService.csproj -c Release
```

Outputs:

- `AppLock.FaceSpikeProvider\x64\Release\AppLock.FaceSpikeProvider.dll`
- `AppLock.FaceSpikeProbe\x64\Release\AppLock.FaceSpikeProbe.exe`
- `AppLock.FaceSpikeService\bin\x64\Release\net8.0-windows\win-x64\AppLock.FaceSpikeService.exe` (plus its .json files)

## Test in the VM

1. Copy the whole `spike\facelock-credprov` folder into the VM (for example with a shared folder).
2. In the VM, open PowerShell **as administrator** in that folder.
3. `.\spike-install.ps1`
4. `.\spike-arm.ps1 -User <throwaway user>` and type the throwaway password.
5. `sc.exe start AppLockFaceSpike`
6. Press **Win+L**.
   - The **"Face Lock spike"** tile must appear. The password tile must still be there and still work.
   - Click the spike tile, then **Sign in**: it asks the service once over the pipe and submits the
     stored credential. A wrong test password is expected to fail normally. The password tile still works.
7. `Get-Content C:\ProgramData\AppLock\FaceSpike\service.log` and `camera.log`:
   - `camera.log` shows if the SYSTEM service could open the physical camera while the session was locked.
   - `service.log` shows the pipe client path (must be `LogonUI.exe`) and the single grant release.
8. `.\spike-uninstall.ps1` when finished. Confirm the tile is gone and the password still works.

## What "pass" means

| Check | Pass condition |
| --- | --- |
| Tile appears | One extra tile, no auto sign-in |
| Password still works | Normal sign-in is untouched, with the provider installed |
| One grant | Second click in the same lock gives "service has no credential for this try" |
| Camera at lock screen | `camera.log` shows `RESULT camera owned and frame read` while no user is signed in |
| Fail open | Stop the service while locked: the tile reports the error, password works immediately |

## Known gaps in this spike

- The pipe has the default Windows ACL in this build; client identity is checked by image name only.
  The shipping design requires a SYSTEM-only ACL plus a signed-hash check.
- The provider DLL is unsigned. Smart App Control blocks unsigned providers on a real PC.
- The credential is stored in plain text in `C:\ProgramData\AppLock\FaceSpike\grant.txt` by design,
  so a wrong password is safe to test. The real design uses SYSTEM-scope DPAPI.
- No liveness, no face match, no cooldown: this milestone only proves the tile, the pipe, and camera ownership.
