# Face Lock credential provider — spike report (Milestone 1)

Status: **code built, live test NOT run.** The credential provider is untested on any lock screen.
Per the spec it must only run in a VM with a throwaway account. The user will run that test.

Date: 2026-12-11
Spec: `facelock-credential-provider.md` §6.1, `auto-unlock.md` §2 and §13.1, `facelock.md` §8.1

## 1. Environment check (dev PC)

| Item | Result |
| --- | --- |
| Machine | Lenovo 82HS, Windows 11 Pro 10.0.26300 — a **physical laptop**, not a VM |
| Hyper-V host service (`vmms`) | Running, but no VM list without elevation |
| Windows ISO for a new VM | Not found |
| Credential provider SDK headers | Present: `credentialprovider.h`, `ntsecapi.h` (SDK 10.0.26100) |
| `AppLock.UnlockService` / `AppLock.UnlockProvider` (from `auto-unlock.md`) | **Not implemented**; this spike does not reuse an existing pipe |
| Git branch | `main` |

Nothing was registered on this PC: no COM class, no `Credential Providers` key, no service.

## 2. What was built

All under `spike/facelock-credprov/` (test code, not part of the AppLock app):

| Part | File | State |
| --- | --- | --- |
| Native provider | `AppLock.FaceSpikeProvider.dll` (1,069,568 bytes) | Builds; exports `DllGetClassObject` and `DllCanUnloadNow`; **untested** |
| Camera probe | `AppLock.FaceSpikeProbe.exe` (1,102,336 bytes) | Builds; opens the first physical camera with Media Foundation, reads one NV12 frame; **not run here** |
| SYSTEM service | `AppLock.FaceSpikeService.exe` (.NET 8, win-x64) | Builds; SCM host, one-release pipe, runs the probe at start and on `probe.now` |
| Install / uninstall / arm scripts | `spike-install.ps1`, `spike-uninstall.ps1`, `spike-arm.ps1` | Written; **not run here** |

Behaviour that the spike proves or breaks:

- `SetUsageScenario` accepts **unlock only**; every other scenario returns `E_NOTIMPL`, so the boot
  sign-in screen is untouched.
- `GetCredentialCount` returns **zero** credentials unless `C:\ProgramData\AppLock\FaceSpike\armed.flag`
  exists, so the tile is invisible when not armed.
- `GetSerialization` asks the pipe once for `user` and `password`, packs
  `KERB_INTERACTIVE_UNLOCK_LOGON`, and returns "not finished" on any failure. A wrong test password
  fails like a normal wrong password; the password tile is never hidden.
- The service answers only one client, checks the client image name (`LogonUI.exe` unless
  `allowany.flag` exists), deletes `armed.flag` after the single release, and logs every step.

## 3. What is still unproven (the real point of the spike)

1. The tile actually appears on the lock screen and sits next to the password tile.
2. The password/PIN tiles still work with the provider installed.
3. The SYSTEM service can open the camera while the session is locked.
4. LogonUI connects to the pipe and LogonUI is the observed client.
5. A click on the spike tile submits the packed credential without breaking LogonUI.
6. Stopping the service or a bad build fails open.

These need the VM. Build success here says nothing about them.

## 4. VM test (handed to the user)

See `spike/facelock-credprov/README.md` for the exact steps. Short form:

1. Install, arm one attempt, start the service, press Win+L.
2. Check the tile is present and the password tile still signs in.
3. Read `C:\ProgramData\AppLock\FaceSpike\service.log` and `camera.log`.
4. Uninstall, confirm the tile is gone and sign-in is normal.

Pass/fail table is in the README.

## 5. Decisions the test must settle

1. Camera ownership from a SYSTEM service at the lock screen (the go/no-go item).
2. Coexistence with the password/PIN tiles on Windows 11 26300-level builds.
3. Whether an unsigned provider DLL loads in the VM; it will not on this PC (Smart App Control).
4. Whether the `KERB_INTERACTIVE_UNLOCK_LOGON` packing is accepted by LSA at unlock time.
5. Whether "zero credentials when not armed" re-enumerates correctly after arming.

## 6. Rules that carry into milestone 2 and later

- Default OFF. Enabled only from inside the signed-in AppLock app.
- The password/PIN tile always stays and always works.
- No auto-submit without an armed episode.
- Not configurable from the lock screen, not from Sync, not remotely.
- The explicit password-release warning must be acknowledged before `Enabled` can be set.
- Liveness is mandatory; sensitivity default is Strict.
- Disabling deletes the machine-scoped embedding and the released password material.

## 7. Honest limits of this build

- Pipe ACL is the Windows default; only the image-name check restricts clients.
- Provider DLL and service are unsigned.
- `grant.txt` stores the test password in plain text on purpose (throwaway account only).
- No face match, no liveness, no cooldown yet: this milestone only proves plumbing.
- If any of the six points in §3 fails, that is the dead end the spike exists to find, and milestone 2 must not start.
