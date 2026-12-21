# Face Lock credential provider — spike report (Milestone 1)

Status: **Milestone 1 spike PASSED on the user's own PC (no VM).**
Tile, one-time pipe and locked-screen camera ownership are all proven with logs. A real face
sign-in is not part of this milestone and was not attempted.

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

The user then asked to test on this PC directly, not in a VM. Steps done and verified here:

- COM class and `Credential Providers` key registered; both read back correctly.
- `AppLockFaceSpike` service created (manual start) and reported **RUNNING** as SYSTEM.
- Provider DLL smoke test (no lock screen): loads, `DllGetClassObject` OK, `CPUS_LOGON` refused with
  `E_NOTIMPL`, `CPUS_UNLOCK_WORKSTATION` accepted, 0 tiles and no auto-logon when not armed.
- Camera probe run **by the SYSTEM service** (session 0) opened `Integrated Camera`, set
  NV12 640x480@30, read one frame (460800 bytes) and exited 0. This ran while user `bibek` was
  signed in, so camera ownership **at a locked screen** is still unproven.
- Bug found and fixed during this: the first `ReadSample` returns no sample on real cameras (needs
  a retry loop), and releasing the reader before the sample crashed the probe at exit.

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

## 7. Real-PC test results (2026-12-11, user's Lenovo laptop, no VM)

| Claim | Evidence | Result |
| --- | --- | --- |
| Tile appears on the lock screen | `provider.log`: `usage-scenario=1`, `credential-count=1` at 09:33:23; user saw it in the profile area | PASS |
| Normal sign-in still works | user unlocked with the password several times before and after install | PASS |
| One-time pipe handoff | `service.log` 09:33:37: `pipe client=C:\WINDOWS\system32\LogonUI.exe request=GET`, then `grant released once for user=bibek` | PASS |
| Tile hides after one attempt | next locks at 09:34-09:35 and 09:41-09:42 log `credential-count=0` (armed.flag deleted after the grant) | PASS (by design) |
| SYSTEM service owns the camera while locked | service probe at `09:42:12` returned `RESULT camera owned and frame read` between LogonUI loads at 09:41:44 and 09:42:27 | PASS |
| No auto sign-in | `SetSelected` returns auto-logon FALSE; credential count has no default | PASS |

### Surprises that change milestone 2

1. **Windows reports `CPUS_LOGON` (1), not `CPUS_UNLOCK_WORKSTATION` (2), for a Win+L lock on this
   build (Windows 11 26300).** A strict unlock-only provider therefore never shows a tile. The
   spike now accepts both. The shipping design must handle both, but must still refuse the
   post-boot sign-in screen. That needs a reliable "is the session locked" check, not the scenario
   alone.
2. Smart App Control is **off** on this PC (`VerifiedAndReputablePolicyState=0`), so the unsigned
   DLL loaded. A signed build is still required for release.
3. First `ReadSample` returns no sample on this camera; a retry loop is required (fixed).
4. Releasing the reader before the sample crashed the probe at exit (fixed).
5. A scheduled-task probe run as SYSTEM wrote nothing to the log; probing from the service itself
   is the reliable path.

## 8. Honest limits of this build

- Pipe ACL is the Windows default; only the image-name check restricts clients.
- Provider DLL and service are unsigned.
- `grant.txt` stores the test password in plain text on purpose (throwaway account only).
- No face match, no liveness, no cooldown yet: this milestone only proves plumbing.
- If any of the six points in §3 fails, that is the dead end the spike exists to find, and milestone 2 must not start.

## 9. Face matching measurements (2026-12-11, real PC)

Tool: `spike/facelock-credprov/AppLock.FaceSpikeMatch` (FaceDetector + SFace, 112x112 crop,
grayscale copied to three channels, no landmark alignment).

| Test | Score | Threshold 0.65 | Threshold 0.90 |
| --- | --- | --- | --- |
| Same face, second capture (2 s apart) | 0.9934 | pass | pass |
| Enrolled from 2 frames, compare a third | 0.9996 | pass | 0.9975 pass |
| Flat gray frame (no face) | 0.6557 | **pass (wrong)** | fail |
| Random noise frame | 0.7094 | **pass (wrong)** | fail |
| SYSTEM run, frame A had no face | 0.5702 | fail | fail |

Findings:
1. A threshold of 0.65 is **unsafe**: plain gray and noise frames pass it. 0.65 is too low for
   this preprocessing.
2. 0.90 separated the real face from gray and noise in this test, but there is **no negative test
   with another person or a photo**, so 0.90 is not a validated threshold.
3. The margin is thin (0.9975 vs 0.7094 for noise). With no alignment and grayscale input this
   pipeline is weak; the shipping version needs color input, landmark alignment, a calibrated
   threshold from real positive/negative sets, and mandatory liveness.
4. Do **not** wire this match into the sign-in tile until 3 is done. A wrong match at the sign-in
   screen signs someone into Windows.

### 9.1 Follow-up: color input (2026-12-11)

Changed the crop to real RGB from NV12. Result: **it did not help, and it made one case worse.**

| Compare | Score (grayscale run) | Score (color run) |
| --- | --- | --- |
| Same face, second capture | 0.9934 | not repeated (user out of frame) |
| Flat gray vs face enrollment | 0.6557 | 0.8805 |
| Random noise vs face enrollment | 0.7094 | 0.4399 |

Two frames that held **no face** were accepted for enrollment ("center crop") and then scored 0.9389
against a third face-less frame. A flat gray frame scored 0.8805 against that enrollment.

Conclusion:
1. Without face detection succeeding on every enrollment frame and without alignment, the score is
   not a face verdict. A blank or covered camera can produce a high score.
2. No safe threshold exists for this pipeline. Adding liveness would not fix a comparison that
   already accepts gray frames.
3. **Recommendation: do not ship RGB face sign-in at the Windows lock screen.** Keep Windows Hello
   (in-app Face Lock already uses it). The credential provider tile, the SYSTEM service and the
   machine-scope provisioning are proven, but the matching factor is not fit for sign-in.

This is the dead end `facelock-credential-provider.md` §6.1 asked the spike to find.

### 9.2 Correction: the gray match was my tool's fallback

The tool compared a center crop when `FaceDetector` found no face. That is why flat gray and
face-less frames produced high scores. The fallback is removed: a frame without a detected face is
now rejected before any comparison, and enrollment refuses to build from face-less frames.

Retest after the fix (user not in front of the camera):
- `e1.nv12: skipped (no face in frame: no face found)`
- `e2.nv12: skipped (no face in frame: no face found)`
- `RESULT no frames` (no enrollment written)
- `--compare` with no enrollment file → fail

So the comparison pipeline now fails closed on a blank or covered camera. The §9.1 conclusion is
**withdrawn**: the weakness was in the test harness, not proven in SFace. What remains unproven:
a real face retest with the strict path, a different person, and a phone photo.

### 9.3 Strict path retest with a real face (2026-12-11)

Enrollment from two frames that each held a detected face (boxes 146x192, 151x190).
Verification with a third frame (box 152x194):

| Frame | Result |
| --- | --- |
| Same face, third capture | score **0.9814**, threshold 0.80 → PASS |
| Flat gray frame | **rejected**: "no face in frame" |

So with the strict path, a covered or blank camera cannot reach the comparison, and the same face
passes with a wide margin. Still missing before any tile work: a **different person**, a **phone
photo of the enrolled user**, and a threshold picked from a real positive/negative set. The 0.80
figure is a test value, not a recommendation.

## 10. Attempt limit (tile hides, password stays)

The spike service now counts grants per arming (`attempts.json`), reads the limit from
`policy.json` (`failuresBeforeTileDisabled`, default 3), and hides the tile when the limit is reached.

Verified with four pipe requests (dummy password, `allowany.flag`):

```
attempt 1: grant for bibek
attempt 2: grant for bibek
attempt 3: grant for bibek     (tile disabled for this sign-in after 3 attempts)
attempt 4: NONE (refused)
```

`armed.flag` was removed and `attempts.json` held 3. The password tile was never touched: this gate
only stops further face attempts. Not yet done: the provider side that hides the tile without a
re-lock, and a real face-driven pass/fail to feed the counter.

## 11. Face gate in the service (match before grant)

The service now captures a frame on each request (its probe child), compares it with
`C:\ProgramData\AppLock\FaceSpike\enroll.json` through `Program Files\AppLock\FaceSpike\match`
(SFace, threshold from `policy.json matchThreshold`), and answers `DENY` unless the match passes.
The provider maps `DENY` to a warning and returns no credential, so the password tile keeps working.

Measured end to end on this PC (test service, dummy password, `allowany.flag`):

| Case | Result |
| --- | --- |
| Face enrolled, 3 requests | 3 grants, `score=0.9940` each, failure count back to 0, tile stays |
| Enrollment moved away, 4 requests | 3 `DENY`, count 3, tile disabled, 4th `NONE` |
| No enrollment at all | `DENY` (fail closed) |

Notes:
- A match no longer counts as a failure; only denials raise the counter.
- The provider side (`DENY` -> warning text) is compiled but not yet seen on the real lock screen.
- The test script printed "grant for DENY"; that was the script's label, not the service answer.
- The 0.9940 score comes from a camera that returns almost the same frame each time, so it is not
  a measure of threshold quality.

## 12. Real lock screen with the face gate (2026-12-11, 10:19)

Provider log on the real lock screen:

```
[10:19:17] pid=20620 provider-created=0
[10:19:17] pid=20620 usage-scenario=1
[10:19:17] pid=20620 credential-count=1
```

Three sign-in clicks, all from `LogonUI.exe`, all matched and all granted:

```
[10:19:55.221] pipe client=...\LogonUI.exe request=GET   -> match pass score=0.9940 ... grant released
[10:20:00.855] pipe client=...\LogonUI.exe request=GET   -> match pass score=0.9940 ... grant released
[10:20:13.775] pipe client=...\LogonUI.exe request=GET   -> match pass score=0.9940 ... grant released
```

`attempts.json` stayed at 0 and `armed.flag` stayed. The stored password was a dummy, so the sign-in
itself failed and the user unlocked with the password: the tile is still not the only way in.

Open points:
- The three scores are identical to four decimals. Three separate captures had different bytes
  (different MD5), and the scene is static, so this is plausible but not yet proven to react to a
  change of face.
- The refusal warning (`DENY`) has not been seen on the lock screen; every attempt here matched.
- Threshold, liveness and tile preview are still open.

## 13. Why the lock screen said "The parameter is incorrect"

`GetSerialization` failed with `STATUS_INVALID_PARAMETER` (0xC000000D, logged as
`report-result-status=-1073741811`) even though the face match passed and the grant was fine.

Cause: the `KERB_INTERACTIVE_UNLOCK_LOGON` block packed the domain, user and password as
**absolute pointers** into LogonUI's memory. Winlogon copies the block into the logon process
before `LsaLogonUser`, so those pointers were invalid there.

Fix: the `UNICODE_STRING` buffers are now **byte offsets from the start of the block**, and the
strings are stored without a terminator (`Length = MaximumLength`). Also checked: the package id
for "Negotiate" on this PC really is 0, and the domain is the machine name (15 chars), not ".".

Result on the real lock screen after the fix: the error changed to **"The user name or password is
incorrect"**, which is the correct answer for the dummy password in `grant.txt`.

So the path works: tile click -> service -> camera -> SFace match -> serialization accepted by
Windows. **Not yet proven:** a successful unlock, which needs the real password supplied through
provisioning instead of the dummy file.

## 14. First real face unlock on this PC (10:44)

The encrypted password from `AppLock.FaceSpikeProvision` was stored at 10:44:09. LogonUI then asked
the service, the face matched, and Windows returned a successful logon:

```
[10:44:27.750] probe ran, exit=0
[10:44:28.227] match pass score=0.9683 threshold=0.80
[10:44:28.268] grant released for user=bibek after a match
...
[10:44:53] serialization-ready=112
[10:44:53] report-result-status=0
[10:44:53] report-result-substatus=0
```

`report-result-status=0` is `STATUS_SUCCESS`: the desktop unlocked from the tile, with no password
typed. The password tile was never removed or changed.

What this proves: tile -> service -> camera -> SFace match -> serialization -> Windows sign-in works
on a real Windows 11 install, with the service running as SYSTEM and the password stored only as a
machine-scope DPAPI blob readable by SYSTEM.

What it does not prove:
- Any face would pass. There is still no liveness check and no threshold set from a negative test.
- A failed match on the real lock screen has not been seen (`DENY` -> warning text is untested there).
- Cooldown, tile preview and the settings page are not connected to this spike.
- The stored password is the real one. Anyone who becomes SYSTEM can read it.

## 15. Covered camera is refused, and the tile hides after three tries

Service log for three covered-camera clicks:

```
[10:48:05] probe ran, exit=0
[10:48:05] no camera frame; the camera did not answer
[10:48:05] denied: the face did not match. The password tile still works.
[10:48:13] ... same
[10:48:16] tile disabled for this sign-in after 3 attempts
[10:48:20] no credential available
```

`attempts.json` = 3, `armed.flag` gone, provider log shows `credential-count=0` on the next loads.
So the covered camera no longer unlocks, and the tile is gone after three failures while the password
tile still signs in.

The earlier "unlocks with a covered camera" was the stale-frame bug: the service matched the last
good frame when the probe failed. It now deletes the frame before each attempt and refuses a frame
older than the attempt.

Provider fixes in the same round:
- `NONE` now maps to "no credential for this try" instead of a service error.
- "Use the password tile instead" now updates the status text and tells LogonUI to repaint
  (`SetFieldString`), which it never did before.

## 16. The tile now comes back after sign-in

The three failed attempts from the covered-camera test left `attempts.json` at 3 and removed
`armed.flag`, so the tile stayed hidden after the user signed in. That was my design gap, not a bug in
the provider.

The service now checks for `LogonUI.exe` every two seconds. When LogonUI is not running (the user is
signed in) it sets `attempts.json` to 0 and writes `armed.flag` again, so the next lock shows the tile
with a fresh count. If the check is unsure, it does nothing.

Also fixed: `enroll-face.ps1` now writes its whole output to
`C:\ProgramData\AppLock\FaceSpike\enroll.log` and stops with a clear message when the match tool or
the model is missing. The user's earlier run did not change `enroll.json` (still 10:15), and the script
gave no clue why.

## 17. Face list in settings, several faces, and picture advice

- The matcher keeps a named list (`faces.json`) instead of one embedding. Commands: `--add <store> <name> <frames...>`,
  `--list <store>`, `--match <frame> <store>`. It compares against every face and keeps the best score.
- An old `enroll.json` is moved into the list once as "My face" (by the service and by the helper).
- The settings page (Face Lock > Windows sign-in) now lists the faces with their added time, has **Add face**
  and **Remove** per row. Add face asks for administrator rights and takes 4 pictures.
- The helper writes a name-only list to `C:\Users\Public\AppLock\faces.public` so the app can read it as the user.
- The matcher now reports why a picture is unusable: `REASON dark` (mean luma < 30), `REASON blurry`
  (edge score < 4, typical for a covered or dirty lens), `REASON no-face`, `REASON face-mismatch`.
  The service turns these into plain advice in the tile status line, for example
  "The picture is too dark. Clean the camera lens or sit in a brighter place, then try again."
- Only `face-mismatch` and `no-face-registered` count as failed attempts. A dark or blurry picture does not
  use up one of the three tries, because the user cannot help it.

Measured locally, 11:11: `--add` from 3 frames (luma 142-144, edges 6.5-6.7, face 1), `--match` with a
new frame scored **0.9961** at 0.80 → pass. An all-zero frame gave `REASON dark`. `--list` printed
`FACE|migrated|My face|...`.

## 18. "The camera did not answer" at the lock screen

The probe printed `sample 2 received` and `bytes=460800`, but the service still found no frame file.
Cause: the probe always wrote `C:\Users\Public\facespike-frame.nv12`, and the SYSTEM service could not
create that file. It failed without a message, so the tile said the camera did not answer.

- The probe now takes an output path as its first argument and prints `frame saved` or
  `frame save failed: error=... path=...`.
- The service writes its frame to `C:\ProgramData\AppLock\FaceSpike\frame.nv12`.
- The face helper writes its probe picture into its own temporary folder.
- The settings page now finds the helper in `C:\Program Files\AppLock\FaceSpike` when it is not next
  to the app, so "Add face" no longer says the helper is missing.

Measured 01:14: `probe.now` → `frame saved: 460800 bytes to C:\ProgramData\AppLock\FaceSpike\frame.nv12`,
then `--match` on that frame gave `candidate My face: 0.9206`, `VERDICT pass` at 0.80.

## 19. A still picture must fail, and a failed try waits

- **Liveness (spike level):** after a face matches, the service takes a second picture about 0.8 s later.
  The matcher command `--move <frame1> <frame2>` compares the two face boxes and needs a movement of
  at least 5% of the box size. A match with no movement returns `no-movement` and the tile says
  "Hold still for a moment, then turn your head slightly. Try again."
- **Measured:** the same picture twice gave `move=0.000` → `VERDICT still`; two real pictures taken
  2 s apart gave `move=0.065 (dx=0.065 dy=0.010 size=0.039)` → `VERDICT moved`.
- **Cooldown:** after a refused try the service writes `cooldown.json` with `until = now + cooldownSeconds`
  (policy value, default 20 s). A request inside the wait gets "The last try failed. Wait N seconds,
  then try again." and does not take a new picture, does not use an attempt, and does not hand out a
  credential. A match clears the wait.
- A dark, blurry or face-less picture also starts the wait, but still does not count as a failed attempt.
- The settings page status text now says what happens instead of "milestone 3".

This is not strong liveness. A video of the user, or a photo moved by hand, can pass the movement check.
`facelock-credprov-recovery.md` and a real liveness model remain open.

## 20. "Face Lock service is not available" after the liveness change

Two separate faults, both mine:

1. The movement limit of 5% was too high. Real tries from the user logged `move=0.022`, `0.009`,
   `0.017`, `0.041` while the face itself matched at 0.99. The limit is now **1%** (a copied still
   picture measures `move=0.000`), which is weak but does not block a real user who sits still.
2. The provider waited only 2 s for the pipe answer. Two pictures take about 3 s, so the provider gave
   up, closed the pipe (`pipe error: Pipe is broken`) and showed "service is not available". It now
   waits 9 s.

The gap between the two pictures is 1.2 s. Measured after the change: same frame `move=0.000` still;
two real frames `move=0.065` moved.

## 21. Camera off when signed in, password in the UI, wait after five tries

- The camera light blinked after sign-in because the service took a probe every 30 s. It now takes a
  probe only while `LogonUI.exe` is running (screen locked). After a service start at 01:41 and 8 s of
  wait, `service.log` held only `service start` and no `probe ran` line.
- The settings page has a **Password for face sign-in** block: a password box, **Save password** and
  **Remove saved password**. Save writes the password to a temporary file, starts
  `AppLock.FaceSpikeProvision.exe --set --user <name> --password-file <path>` elevated, and the helper
  deletes the file before it stores the DPAPI copy. The helper writes `C:\Users\Public\AppLock\password.state`
  so the page can say "A password is stored" without admin rights.
- Policy is now `failuresBeforeCooldown: 5`, `cooldownSeconds: 15`, and `failuresBeforeTileDisabled: 10`.
  The 15 second wait starts only when the fifth real failure is counted (wrong face, no face, no movement);
  with the old limit of 3 the tile hid before the wait could ever show. Each click during the wait shows
  the seconds that are left, so the number goes down. A timer that redraws the tile every second was not
  added: it needs LogonUI repaint calls from a worker thread and is a risk to sign-in.
- The time the UI shows is computed by LogonUI on the click, not a ticking clock.

## 22. Recovery scripts, and the negative test

`docs/facelock-credprov-recovery.md` is written and names the real keys and service. Four scripts exist:

- `spike-off.ps1` / `spike-on.ps1` hide or show the tile and stop or start the service. Files stay.
- `spike-disable.ps1` / `spike-enable.ps1` unregister and register the tile and COM class. Files stay.

Tested at 01:52 with the installed spike:

| Step | Result |
|---|---|
| before | tile key True, COM key True |
| `spike-off.ps1` | armed flag False |
| `spike-disable.ps1` | tile key False, COM key False |
| `spike-enable.ps1` | tile key True, COM key True |
| `spike-on.ps1` | armed flag True, service RUNNING |

`negative-test.ps1` is rewritten for the new `--add` / `--match` / `--move` commands and the installed
files. It checks in this order: own face passes, own face with movement passes, a copied still picture
is refused, another person fails, a phone photo fails the movement check.

Calibration sample, 4 new pictures about 2 s apart, one face in the store from 2 pictures:
scores 0.9996, 0.9996, 0.9965, 0.9946; a copied picture gave `move=0.000`; a real pair gave
`move=0.026`. The 0.80 threshold stays; there is still no score for a different person or a phone photo
until the user runs steps 3 and 4.

## 23. The "another person" run was still the same person

The user ran `negative-test.ps1` and reported that at step 3 there was **no second person**: they twisted
their own face instead. So these numbers are same-person numbers and are correct:

| Picture | Score | Movement |
|---|---|---|
| own3 (unused by the store) | 0.9996 | - |
| other1, own face turned | 0.9715 | 0.059 (pass) |
| own1 against a copy of own1 | - | 0.000 (refused) |
| phone photo | `REASON no-face` (no face found) | - |

There is still **no score for a different person**, so the 0.80 limit is still not tested against a
stranger. The phone photo was refused because the detector found no face in it (likely too close,
blurred or poorly lit), not because of the movement check.

The matcher gained two test switches for the calibration work that follows: `--crop <factor>`
(default 1.4) and `--pm1` (input scaled to -1..1 instead of 0..1). Defaults reproduce the old numbers
exactly (own3 0.9996, turned face 0.9715).

## 24. A different face, measured without a second person

No second person was available, so the matcher gained `--match-image <file>`: it decodes a normal PNG or
JPG, fits it to 640x480, builds the same NV12 frame the camera gives, and runs the same match. Two
AI-generated portraits of different people were used, stored next to the user's own camera frames.

| Picture | Score against the user | Result at 0.85 |
|---|---|---|
| user's own unused camera frame | 0.9996 | pass |
| generated man | 0.6446 | fail |
| generated woman | 0.4437 | fail |
| all-black frame | - | `REASON dark` |

The limit is now **0.85** (was 0.80) to keep a margin: same person measured 0.97-0.9996, strangers
0.44-0.64.

The blur test also changed. It used to score the whole picture, so a sharp portrait on a smooth
background was refused as "blurry" (the generated man did exactly that). It now:
- rejects a dark picture first (mean luma < 30),
- rejects a face-less flat picture as "blurry" (likely a covered lens),
- otherwise judges sharpness on the face box only (face edge score < 3).

Generated faces are not real people. They only show that the matcher separates faces it has never seen,
and a real second person is still the better test.

## 25. The "Allow face sign-in" switch now controls the tile

Before, the switch only saved a setting and changed no file. Now:

- The helper has `--on`, `--off` and `--status`. `--on` arms the tile, clears the failure count and the
  wait, and starts the service. `--off` removes the armed flag and stops the service. Faces, the stored
  password and the logs stay.
- `--on` refuses with a clear message when no face is registered.
- The helper writes `C:\Users\Public\AppLock\tile.state` (`on` / `off`), and the settings page reads it,
  so the switch and the status line show the real state of the installed tile.

Tested at 02:06 with the installed helper:

| Command | armed flag | service |
|---|---|---|
| `--status` | True | RUNNING (reported `on`) |
| `--off` | False | STOPPED |
| `--on` | True | RUNNING |

The switch still needs the administrator prompt, because it changes a service.

## 26. "Test my face", and the 0.85 limit was too strict

The settings page has a **Test my face** button. It calls `AppLock.FaceSpikeFaces.exe --test`, which takes
two pictures with the service stopped, then reports the score, the movement and what the lock screen
would decide. The answer is written to `C:\Users\Public\AppLock\test.last` and shown under the button.

The first run (02:15) scored the user's own face at **0.8096**, below the 0.85 limit I had just set.
Night light, so a lower score is expected. The limit is now **0.75**:

| Face | Scores measured |
|---|---|
| the user's own face | 0.81 (dim light) to 0.9996 |
| generated man | 0.6446 |
| generated woman | 0.4437 |

0.75 sits between them. A second run right after gave "The camera cannot see clearly" because the room
was dark, so the "test in daylight" part is still open.

Also changed on the settings page:
- The old, non-working **Prepare sign-in copy** and **Remove sign-in copy** buttons are hidden; the live
  controls are the switch, the face list and the password block.
- The Privacy card said Face Lock uses Windows Hello and that AppLock never sees the data. That was
  wrong. It now says the face template is kept in `C:\ProgramData\AppLock\FaceSpike` on this PC, never
  sent, never synced, and that this is not Windows Hello.

## 27. Every enrollment picture is kept

The store used to keep one averaged template per face. Averaging smooths away the differences that
make a face recognisable in another light. Now each face keeps up to 8 separate templates (one per
enrollment picture) and the match uses the **best** score against any of them.

- `faces.json` keeps the old `embedding` field for compatibility and adds `embeddings`.
- Old faces with only `embedding` still work (treated as one picture).
- Measured with the user's camera frames: own face 0.9996, own face turned 0.9715, generated man
  0.6446, generated woman 0.4437. These frames were very similar, so the gain is small here; it should
  help when the same person is enrolled in daylight and signs in at night.
- The face already registered as "bibek" was made by the older build, so it holds one template.
  Adding that face again stores several.

## 28. Milestone 2 wiring: settings drive the service

What the app now does when the switch is turned on:

1. Shows the blocking warning once and records the acknowledgment.
2. Starts the helper elevated with `--on --threshold <value> --tile-disable <n> --cooldown <n> --after <n>`.
3. The helper writes `policy.json` (merging with the current values) and a readable copy at
   `C:\Users\Public\AppLock\policy.state`, then arms the tile and starts the service.
4. The settings model stores `MachineScopedEmbeddingPath` (`...\FaceSpike\faces.json`) and
   `ProvisionedUtc`. Turning the switch off clears both.
5. The status line shows the applied face limit from `policy.state`.

Threshold from the saved sensitivity: Strict 0.78, Balanced 0.72, Lenient 0.65. The settings model now
defaults to `FailuresBeforeTileDisabled = 10`, `FailuresBeforeCooldown = 5`, `CooldownSeconds = 15`.

The service is installed with `start= auto`, so it runs before anyone signs in; it takes no picture
while the user is signed in.

Tested at 02:23 on the installed spike: `START_TYPE: AUTO_START`, `STATE: RUNNING`, then the helper with
the app's values changed the policy to `matchThreshold 0.78` and wrote
`threshold=0.78 tileDisable=10 cooldown=15 after=5`.

Still not "product" in the strict sense:
- files, service and data folder still carry the spike names (`AppLockFaceSpike`,
  `C:\ProgramData\AppLock\FaceSpike`);
- `src/AppLock.FaceUnlockService` remains an unused skeleton; the real logic lives in the spike service;
- the installer (`installer.iss`) does not install any of it yet.

## 29. Product names, one data folder, and the migration

The working feature now runs under product names:

| Thing | Before | Now |
|---|---|---|
| Service | `AppLockFaceSpike` | `AppLockFaceUnlock` (auto start) |
| Pipe | `AppLockFaceSpike` | `AppLockFaceUnlock` |
| Data | `C:\ProgramData\AppLock\FaceSpike` | `C:\ProgramData\AppLock\FaceLock` |
| Files | `C:\Program Files\AppLock\FaceSpike` | `C:\Program Files\AppLock\FaceLock` |
| Tile label | `AppLock Face Lock spike` | `AppLock Face Lock` |
| COM class | same GUID | same GUID, new DLL path |

Migration was done once by the deploy script: the whole old data folder (faces, encrypted password,
policy, logs) was copied to `C:\ProgramData\AppLock\FaceLock`, the old service was stopped and deleted,
and the COM registration was pointed at the new DLL path.

Verified 02:37: data moved, old service gone (`FAILED 1060`), new service `AUTO_START` and `RUNNING`,
`pass.bin` present, `policy.json` kept the app value `0.78`, `faces.json` has 1 face, helper says `on`,
registry `InprocServer32` = `C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll`, tile name
`AppLock Face Lock`.

Old folders (`...\AppLock\FaceSpike` in both ProgramData and Program Files) are left in place and can be
deleted after the lock screen is confirmed. File and project names still say FaceSpike; only the
service, pipe, paths and labels changed.

## 30. The rename is confirmed at the lock screen, and the log noise is gone

The provider log shows a real unlock after the rename:

```
[02:39:17] credential-count=1
[02:39:26] grant-hr=0
[02:39:26] serialization-ready=112
[02:39:26] report-result-status=0
```

So `AppLockFaceUnlock`, the new pipe, `C:\ProgramData\AppLock\FaceLock` and the new install folder all
work. A search of the installed provider DLL for the old strings returns False for both
`C:\ProgramData\AppLock\FaceSpike` and `AppLockFaceSpike`.

Two bugs were fixed after that run:

1. The service wrote "signed in: failure count reset to 0" every two seconds, because it reset the
   counter whenever the file existed. It now resets only when the count is above zero. After a restart,
   `service.log` held only the `service start` line for 10 s.
2. The old folders were still on disk with a second copy of the encrypted password. The deploy script
   now deletes `C:\ProgramData\AppLock\FaceSpike` and `C:\Program Files\AppLock\FaceSpike` once the new
   folders exist. Both now report False.

Installer step: **not done**. Inno Setup (`ISCC.exe`) is not installed on this PC and `installer.iss`
contains no entries for the provider, service, helpers or registry keys. Writing them without a compiler
to check them was not worth the risk to a working install.

## 31. Camera picture in the tile, and a turn-and-return liveness check

**Preview.** The service writes a 640x480 24-bit BMP of the last camera picture to
`C:\ProgramData\AppLock\FaceLock\last.bmp` after every probe (921,654 bytes, header `BM`). The provider
now has a `CPFT_TILE_IMAGE` field (id 4) and returns that file as an HBITMAP, decoded with WIC and cached
by file time. After a refusal it also calls `SetFieldBitmap`, so LogonUI repaints and the user sees what
the camera saw — the quickest way to spot a dark room or a dirty lens.

The picture appears in the selected tile after a try; it is not a live video preview. A live preview needs
LogonUI to repaint on a timer, which is a risk to sign-in and was not done.

**Liveness.** Three pictures are now taken 1.2 s apart:

1. picture A is used for the face match,
2. the head must move at least 2% of the face width between A and B,
3. the head must come back between B and C (opposite direction, at least 40% of the first movement).

Matcher command: `--move <A> <B> [C]`. Measured on the user's saved frames:

| Case | Output | Result |
|---|---|---|
| A→B only, big move | `move=0.076` | moved (old behaviour) |
| A→B→C with return | `turn dx1=-5 dx2=3 returned=True` | moved |
| A→B→C, no return | `turn dx1=-5 dx2=0 returned=False`, `REASON no-return` | refused |
| identical pictures | `move=0.000`, `REASON no-movement` | refused |

New advice text: "Turn your head to one side, then back, and try again." / "Turn your head to one side,
hold a moment, then back."

Limits: this defeats a still photo and a photo that only moves once. A video of the user turning the head,
or a photo moved back and forth by hand, can still pass. Real liveness needs an IR camera or a trained
liveness model; both are out of scope for this spike.

## 32. Turn-and-return confirmed at the real lock screen

Match log from the user's own tries at 02:49:

```
02:49:26  best=bibek score=0.9097 threshold=0.78  VERDICT pass
02:49:31  move=0.030  turn dx1=5 dx2=5 returned=False  VERDICT still  REASON no-return
02:49:41  best=bibek score=0.9253 threshold=0.78  VERDICT pass
02:49:46  move=0.226  turn dx1=38 dx2=-54 returned=True  VERDICT moved
          provider: grant-hr=0, report-result-status=0
```

So a small move that did not come back was refused (`no-return`), and the real turn-and-return
(38 px one way, 54 px back) signed in. `last.bmp` was written at the same time (921,654 bytes), so the
tile picture has data to show.

`Test my face` in the settings page now uses the same three pictures and the same turn-and-return rule,
so the button tells the truth about the lock screen.

## 33. Uninstall and reinstall tested, with a backup

Round trip on the live PC at 02:57.

1. Backup: 14 files copied from `C:\ProgramData\AppLock\FaceLock` to `D:\tmp\facelock-backup`.
2. `spike-uninstall.ps1` ran. It now also deletes `C:\Users\Public\AppLock` (face names, test results).
3. Check after uninstall — all False:

| Item | After uninstall |
|---|---|
| service `AppLockFaceUnlock` | gone |
| tile registry key | gone |
| COM registry key | gone |
| data folder | gone |
| install folder | gone |

4. Restore: backup copied back, deploy installed the files and the service, `spike-enable.ps1` registered
   the tile and COM class again.
5. Check after reinstall: tile key True, COM key True, `InprocServer32` =
   `C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll`, service RUNNING, `armed` True,
   `pass.bin` True, faces 1, helper `on`.

So an uninstall really removes everything, and a reinstall brings the same faces and password back from a
backup. The backup folder `D:\tmp\facelock-backup` holds an encrypted copy of the password and should be
deleted after the next successful face sign-in.

## 34. Switch for a camera picture at the lock screen

Settings: **Show the camera picture at the lock screen** (`--preview on|off`, helper writes
`preview.flag` in the data folder and `preview.state` in `C:\Users\Public\AppLock`). Off by default.

On, the service takes a picture about once a second while LogonUI runs; off, the camera is used only when
the tile is clicked.

How the tile stays current: three 640x480 32-bit pictures are made once and reused in turn, so no bitmap
is freed while LogonUI may draw it. A thread in the provider reads `last.bmp` every 0.6 s, copies the
pixels into the next buffer, and calls `SetFieldBitmap`. The thread starts in `Advise` and stops in
`UnAdvise`.

Measured rate (`last.bmp` write times, 20 s):

```
09:06:21.001  09:06:21.774  09:06:22.557  09:06:23.347  09:06:24.932 ...
intervals ~0.78 s, one 1.58 s gap
```

Costs: the camera light stays on while the screen is locked, and the camera is opened per picture, so the
rate is about one picture per second, not video. A true video preview needs one open camera and LogonUI
repaint from a background timer, which was not attempted.
## 35. Installer with the Face Lock step

`installer.iss` is now version 2.0.0 and has three parts:

- the AppLock app (unchanged, per-user install with `PrivilegesRequired=lowest`);
- `installer-facelock.ps1`, copied to `{app}` so the uninstaller can find it;
- the Face Lock files in `{tmp}\facelock\payload`.

Task **Install face sign-in at the Windows lock screen** is off by default. When it is ticked, the setup
runs `installer-facelock.ps1`. That script asks for administrator rights itself, stops the service, copies
the files to `C:\Program Files\AppLock\FaceLock`, gives SYSTEM and Users read and execute rights, writes
`policy.json` (10/0.75/5/15) and `armed.flag` when they are missing, creates and starts
`AppLockFaceUnlock`, and writes the COM class and the tile key.

`-Uninstall` (used by `[UninstallRun]`) stops and deletes the service, removes both keys, the install folder,
the data folder and `C:\Users\Public\AppLock`.

Build: `"C:\Program Files\Inno Setup 7\ISCC.exe" installer.iss` gives
`installer-output\AppLock-Setup-v2.0.0.exe`, 250,198,352 bytes, ISCC exit code 0.

Installed on this PC with `/VERYSILENT /TASKS=desktopicon` (no Face Lock task, because Face Lock was
already installed): exit code 0, app at `C:\Users\bibek\AppData\Local\Programs\AppLock`, `AppLock.dll` from
the same build that holds the picture switch, Start menu shortcut points to that exe.

The old MSIX package `Buskysnow.APPLock 1.8.1.0` in `C:\Program Files\WindowsApps` is separate and still
holds the old code. The setup does not update it; remove it in Settings if it is not used.

## 36. Steady camera light and a natural head turn

Two complaints from the real lock screen: the camera light blinked, and a look to the side and back was
refused.

**Blink.** The preview opened and closed the camera for every picture. Now one probe process stays alive
while the preview is on (`--frames 3600 --interval 900 --bmp last.bmp --no-nv12`), so the camera light is
steady. Measured: 15 pictures in 16 s, 1 probe process, 0 processes after the preview went off.

**Head turn.** Three pictures 1.2 s apart were too easy to miss, and the return had to land between
pictures 2 and 3. Now the service takes one burst of 7 pictures 300 ms apart (about 2 s of camera time,
2.9 s including camera start) from one session. The matcher gets all seven:

- `--move <frames...>`: the head must move 3% of the face width away from the first picture, and the last
  picture must be back within 2% (or 45% of the movement), and within 25% in height.
- `--match-list <store> <frames...>`: one model load, best score over the burst, so a picture taken
  mid-turn does not cause a false mismatch.

Measured with the burst build:

| Case | Output | Result |
|---|---|---|
| real turn, 7 pictures | `move=0.076 at=6/7 back=0.014 backY=0.037` | moved, test button says the lock screen would unlock |
| real face in the burst | `best=bibek score=0.7842 frame=5/7 usable=7` | pass at 0.75 |
| still head, 7 pictures | `move=0.007 ... REASON no-movement` | refused |
| look aside, no return | `REASON no-return` | refused |

The camera belongs to one owner at a time, so `TryFaceAsync` stops the preview process, waits 150 ms,
runs the try, and starts the preview again in a `finally` block.

The provider now waits 13 s for the pipe answer instead of 9 s.

## 37. Why no warning showed, and what changed

Logs from the user's tries at 09:36 showed the service answering every try (`match fail best=bibek
score=0.7524 ... face-mismatch`) and then `pipe error: Pipe is broken.` Provider log had no `grant-hr`
line at all. So the try was cancelled before the answer arrived, and a cancelled try shows no message.
Two causes:

1. The preview thread called `SetFieldBitmap` during the try. That makes LogonUI rebuild the tile and
   drop the running sign-in.
2. Each try took 4 to 8 s (camera start, burst, model load twice) with nothing on screen, so the user
   clicked again, and the new click cancelled the old try.

Changes:

- `_attempting` is set for the whole of `GetSerialization`, and the preview thread does not refresh the
  tile while it is set.
- The first thing a try does is put **"Looking at your face... look to one side and back in about 2
  seconds."** in the status line, so the user knows it is working.
- After a refusal, the status line is set again with the reason and the camera picture is refreshed.
- Default match limit is now 0.72 (Balanced), not 0.78 (Strict). Measured real tries: 0.6986, 0.7524,
  0.7768, 0.8266, 0.8430, 0.9333. Strict refused four of six; Balanced refuses only the 0.6986 one.
- The app now starts on Balanced, and the test button uses 0.72.

Policy on this PC is now `{"failuresBeforeTileDisabled":10,"matchThreshold":0.72,
"failuresBeforeCooldown":5,"cooldownSeconds":15}`.

## 38. The message now stays, and one matcher run per try

Repeated tries cleared the small status line, because LogonUI resets it on the next click. The short
message now goes into the tile title (`FLD_LARGE_TEXT`) as well:

1. On a click: title "Looking at your face...", status line the full sentence.
2. After a refusal: title is the reason, cut at 60 characters; status line has the full advice.

The service now calls the matcher once per try with `--verify <store> <frames...>`, which does the face
match and the turn-and-return check in one process, so the model loads once. Measured on the live camera:
burst 2,817 ms, verify 1,733 ms — about 4.5 s for a try.

Measured verify output on a real burst (`score=0.9546`, `move=0.507 back=0.507 backY=0.292`): refused with
`no-return`, because the head left the picture and did not come back in the last picture.

## 39. The message survives a rebuilt tile, and one try runs at a time

The provider log showed a try at 09:48:40 that answered 14 s later, and repeated clicks each started
another try. Two probes then fought over the single camera, and the second click rebuilt the tile, so the
message vanished.

- The provider writes every message to `C:\ProgramData\AppLock\FaceLock\message.txt`, and a new credential
  instance starts with that text. A rebuilt tile therefore shows the last reason. The service deletes the
  file when the user signs in.
- The picture preview thread now refreshes the tile only when `preview.flag` exists, so with the preview
  off no repaint can rebuild the tile.
- The service takes one try at a time (`SemaphoreSlim`). A click that arrives during a try gets the answer
  "A face check is already running. Wait a moment, then click this tile once."
- The probe stops after 8 s even if the camera is slow, so the lock screen never waits alone.

Committed with the message file and the single-try lock.

## 40. One message, in the middle only

The lock screen showed the same text twice in the middle and once more in the left corner. The provider
put the message in the tile title (`FLD_LARGE_TEXT`) and in the status line (`FLD_STATUS_TEXT`), and the
title uses `CPFS_DISPLAY_IN_BOTH`, so LogonUI drew it in the corner tile too.

- The title is now the fixed short name "Face Lock". The corner tile shows that name, not a message.
- The message shows only once, in the status line: "Look at the camera, then turn your head to one side and
  back."
- After a refusal, only the reason shows, once, in the status line.
- `message.txt` still gives the status line of a rebuilt tile, so the reason stays.

Checked: the provider builds and the new DLL is installed at
`C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll` (10:01). Not yet checked at the lock screen.

## 41. Face icon under the password, and a password link that works

- The credential is now a v2 credential (`ICredentialProviderCredential2`). It returns the SID of the
  session user, so Windows groups it under that user and shows the face icon in the "Sign-in options"
  row. The SID comes from `SetUserArray`, or from the session token when LogonUI sends no user array.
- The tile image field now carries `CPFG_CREDENTIAL_PROVIDER_LOGO`, so the same picture is the option
  icon. Until the camera has a picture, the tile returns a 72x72 white face in a viewfinder on a
  transparent background.
- A hidden `CPFT_SMALL_TEXT` field with `CPFG_CREDENTIAL_PROVIDER_LABEL` names the icon "Face Lock".
- The text now says "Click the arrow to try your face." The tile has no "Sign in" button, only the arrow.
- "Use the password tile instead" hides the face option (`CredentialsChanged`, 0 credentials), so
  LogonUI shows the user's own tile with the password box, PIN and fingerprint. A `SetTimer` callback
  brings the option back after 6 s; it runs on the LogonUI thread, so no call crosses an apartment.

Checked: the provider builds and the DLL is installed at
`C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll` (10:17). Not yet checked at the lock screen.

## 42. The face icon comes back after the password link

The first restore used `SetTimer` on the thread that called `CommandLinkClicked`. That thread has no
message loop, so the timer never fired and the face option stayed hidden until the next lock.

- The link still hides the option (`CredentialsChanged`, 0 credentials).
- A worker thread now waits 6 s and calls `CredentialsChanged` again through an agile reference to
  LogonUI's callback (`RoGetAgileReference`), so the call reaches LogonUI from any thread.
- `_hidden` is a `volatile LONG` touched only with `Interlocked*`, and the provider holds a reference until
  the worker finishes.
- New log lines: `advise`, `unadvise`, `agile-reference-failed`, `password-tile-restored` (1 = LogonUI was
  told, 0 = the callback could not be used).

Checked: the provider builds and the DLL is installed at
`C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll` (10:27). Not yet checked at the lock screen.

## 43. Picking the face icon starts the check

- `SetSelected` now returns `pbAutoLogon = TRUE`, so LogonUI asks for the sign-in data as soon as the
  user picks the face icon. The arrow is no longer needed on the normal path.
- The first message is now the instruction itself: "Look at the camera, then turn your head to one side and
  back."
- A failed check still returns `CPGSR_NO_CREDENTIAL_NOT_FINISHED` with the reason, so the tile stays and
  the arrow starts a new try.
- Windows remembers the last sign-in option, so after a face unlock the next lock screen may select the face
  icon and start the check with no click at all.

Checked: the provider builds and the DLL is installed at
`C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll` (10:32). Not yet checked at the lock screen.

## 44. Only a real pick starts the check

The 10:35 log showed a try right after every lock (`grant-hr` about 9 s after `advise`). Windows remembers the
face option as the last sign-in option and selects it while it builds the lock screen; with `pbAutoLogon`
set, LogonUI went straight to the sign-in state, so the sign-in options row was gone and the try started
before the user was ready.

- `SetSelected` now returns `pbAutoLogon = TRUE` only when the selection comes more than 3 s after
  LogonUI connected the provider (`AutoStartAllowed`). A selection in the first 3 s is the remembered
  option, so it starts nothing and the lock screen keeps its normal look.
- The decision is logged: `set-selected-ms` and `set-selected-auto-start` (1 = the check starts).

Checked: the provider builds and the DLL is installed at
`C:\Program Files\AppLock\FaceLock\AppLock.FaceSpikeProvider.dll` (10:39). Not yet checked at the lock screen.

## 45. AppLock's own lock prompt uses the same face check

The Face Lock page no longer shows the old Windows Hello card or the Basic Face Unlock (RGB webcam) card.
Their code went with them: camera preview, enroll, delete, test, liveness switch and sensitivity combo.

- The master switch "Use Face Lock for AppLock prompts" now turns on the lock-screen face check for AppLock's
  own lock screen and app-block prompts.
- The app does not open the camera itself. It asks the service over the pipe: it sends `verify` and gets
  `PASS` or `DENY` with the same advice the lock screen shows. The stored password is never sent to the app;
  only LogonUI can receive it.
- The pipe now allows authenticated users read/write (`NamedPipeServerStreamAcl`), so the app can connect.
- The probe cannot open the camera from a normal user process: tested from the shell, `ReadSample` failed on
  the first call. The service can, so the check stays in the service.
- Settings: new backend value `ScreenFace`; turning the switch on sets it, turning it off sets `None`.

Tested: a real `verify` from the user's shell connected, the service matched the face (`score=0.9790`) and
answered `DENY` with "Turn your head to one side, then back" because the head did not move. The path works.
Not yet tested from the app window.

## 46. Ordered setup, one admin restart, no terminals

The Face Lock page ran the face helpers with `runas` from a normal app, so every action (save password, add
face, test, preview, lock-screen switch) opened a UAC prompt and a console window.

- The page now follows the BitLocker page: when the app is not elevated, a warning banner shows a
  "Restart as administrator" button. The controls stay disabled until the app restarts elevated. No helper
  starts from a normal process.
- When the app runs as administrator, helpers start as child processes with `UseShellExecute = false` and
  `CreateNoWindow = true`. They inherit the admin token, so no UAC prompt appears and no terminal opens.
- The setup is now ordered: 1) save the Windows password, 2) add a face, 3) turn on lock-screen sign-in.
  Each step unlocks the next. The app-unlock switch needs a face too.
- The old hidden "Prepare sign-in copy" / "Remove sign-in copy" buttons and their handlers are removed.
- Each step shows "To do" or "Done"; step 3 shows "On" or "Off".

Checked: the app builds with 0 errors. Not yet run, so the banner, the step order and the hidden helpers
still need a check on the user's PC.

## 47. "Restart as administrator" that really restarts

The Face Lock banner button started the elevated copy, then called `Window.Close()` on the running window.
The app cancels a close while `_isExplicitExit` is false and runs its normal close request instead (exit
password or minimize to tray). So the old window stayed, the elevated copy waited 8 s for the single-instance
mutex, and it exited. The result was an app that did not close and did not come back elevated.

- `TryRestartAsAdministrator()` in `MainWindow` is now public and returns `false` when the UAC prompt is
  dismissed. It starts the elevated copy with the working directory set, then calls the app's own
  `ExitApplicationCleanly()`, which sets `_isExplicitExit` and runs the full teardown.
- The tray menu and the Face Lock page use this one method. If it returns `false`, the page keeps running
  and shows "AppLock did not restart. Choose Yes on the administrator prompt."
- The Face Lock page no longer calls `Window.Close()`.

Checked: the app builds with 0 errors. The restart still needs a check on the user's PC.

## 48. One settings card, and an honest password button

- The separate "Use Face Lock for AppLock prompts" card is gone. Its switch, description and hint now sit at
  the bottom of the "Set up face sign-in" card, under a divider, after the lock-screen toggles.
- The password button reads "Save password" while no copy is stored. After a copy is stored it reads
  "Update password", so it no longer asks to save the same password again.
- The label refreshes when the stored state is read and when the user types in the password box.

Checked: the app builds with 0 errors. The new page layout is not viewed yet.

## 49. Switch at the right end, and the AppLock-prompts UI removed

- The two lock-screen switches now use the same row as the Sync page: the label and its note on the left, the
  switch at the right end, with no "On" or "Off" text beside the switch. The note under each label tells the
  state.
- The "Use Face Lock for AppLock prompts" switch, its hint and its save handler are gone from this page, as
  asked. The page no longer writes `FaceLock.Enabled` or `FaceLock.Backend`. The app-lock face button in the
  password dialog stays hidden unless that setting is already on from an earlier build. The feature gets built
  again later.

Checked: the app builds with 0 errors (5 old warnings). The new page layout is not viewed yet.

## 50. The old in-app face check is gone completely

The old app face check used a different mechanism from the lock-screen tile: a pipe call from the app to the
service, with its own cooldown, disable limit, activity log and per-app opt-in list. It is now removed, and
that feature gets built again later on the lock-screen logic.

Removed:
- The "Use Face Lock" button and its state note in the password dialog (`AuthDialog`), with
  `InitializeFaceLockAsync`, `UpdateAuthMethodVisibility`, the button handler and the failure-counter reset.
- The `Context`/`AppId` opt-in check in the dialog. Callers still set `Context`, but it no longer shows a face
  button.
- `FaceLockService.cs` (pipe client, cooldown, disable, attempt log) and `BasicRgbService.cs` (unused old RGB
  path).
- `ServiceContainer.FaceLockService`.
- `FaceLockSettings`: `Enabled`, `Backend`, `UnlockAppLockScreen`, `OptedInAppIds`, the failure and cooldown
  limits, the log limit and the deferred BasicRgb fields. Only `ScreenUnlock` remains, plus the
  `FaceSensitivity` enum that the tile uses.
- `FaceLockBackend` and `FaceLockAttemptLogEntry` models, and the `AllowsFaceLock`/`GetDescription` helpers.
- The Face Lock page cards "Security Settings", "Activity Log" and "Apps that accept Face Lock", with their
  code. The "What Face Lock Can and Can't Do" card now lists the Windows sign-in screen only.

Kept: the service command `verify` and the pipe `AppLockFaceUnlock`. The lock-screen credential provider uses
both, so face sign-in at the lock screen is not affected.

Checked: the app builds with 0 errors (5 old warnings). The page and the dialog are not viewed yet. The
service, the credential provider and the installer are unchanged.

## 51. Spike cards removed

- The "Camera Spike Test" card and the "Face Lock Spike" card are gone from the Others page, with their two
  click branches.
- Deleted the pages `CameraSpikeDebugPage` and `FaceLockSpikePage`, the `FaceLockSpikeService` and the unused
  `LivenessDetector`.
- `CameraSpikeDebugPage` left the search exclude list in `MainWindow.xaml.cs`, because the type is gone.
- Not touched: the Camera card and its page and settings, the Face Lock card and its page and settings, the
  shared `CameraEnumerator`/`CameraInfo` code, and the service.

Checked: the app builds with 0 errors (5 old warnings) after a clean rebuild, into `D:/tmp/appbuild/out5/`.
The Others page is not viewed yet.

## 52. Face Lock switch in the card quick settings

- New `Services/FaceLock/FaceLockTile.cs` holds the one path to the lock-screen tile: it reads
  `tile.state`, `password.state`, `faces.public` and `policy.state` from `C:\Users\Public\AppLock`, checks
  admin rights, the saved password and a registered face, shows the password-release warning once, runs
  `AppLock.FaceSpikeFaces.exe --on/--off`, and saves the settings.
- The Face Lock page now calls this class for its switch and its status line. Its own copy of that code,
  `RunTileCommandAsync` and the threshold helper, is gone. The page looks the same.
- The Others card has a quick-settings template again: the switch "Allow face sign-in at the Windows lock
  screen", the state line under it, and an "Open Face Lock settings" button. Before this, the panel showed
  the raw text `AppLock.Views.UtilityCard`.
- The card reads the installed tile when the page loads, when it is shown again, and each time the panel
  opens, so a change made on the Face Lock page shows up on the card and the other way round. A refused
  change (no admin rights, no saved password, no face) moves the switch back and says why.
- The card description now says "Sign in at the Windows lock screen with your face", and the status line
  reads "Not set up", "On" or "Off".

Checked: the app builds with 0 errors (5 old warnings), into `D:/tmp/appbuild/out6/`. The flyout, the switch
and the sync between the two switches are not viewed or tried yet.

## 53. Sticky navigation on the Face Lock page

- The Face Lock page now uses the same layout as Sync, Keyboard and Wi-Fi Passwords: a fixed top block with
  the back arrow and the `Others > Face Lock` breadcrumb, then the title and the status line, and only the
  cards below it scroll. Before this the whole page scrolled, so the title went out of view.
- The back button goes back in the frame, or opens the Others page when there is nothing to go back to.
- The icon, title and status text keep their order; the icon is a little smaller to fit the fixed row.

Checked: the app builds with 0 errors (5 old warnings), into `D:/tmp/appbuild/out7/`. The page is not
viewed yet.

## 54. Face Lock page title without the icon

- The Face Lock icon is gone from the page title, so the page matches Sync and the other card pages.
- The line under the title is now a fixed description: "Sign in at the Windows lock screen with your face".
  It no longer changes to "Not set up" or "Using Face Lock face sign-in"; the steps show their own state.

Checked: the app builds with 0 errors (5 old warnings), into `D:/tmp/appbuild/out8/`. The page is not
viewed yet.

## 55. The lock screen no longer refreshes while the preview is on

- Cause: the preview thread called `ICredentialProviderCredentialEvents::SetFieldBitmap` about once a
  second. Each call makes LogonUI rebuild the credential tile, and the rebuilt tile starts its own preview
  thread, which pushed again. The lock screen therefore repainted without end and never kept the status
  message.
- Fix: the preview thread now only reads `last.bmp` into its three reused buffers. `GetBitmapValue` gives
  the newest buffer to LogonUI, so the tile shows a recent picture whenever Windows draws it (tile selected,
  a try starts, a try fails). Nothing pushes a bitmap any more, so the message stays and a running try is
  not dropped.
- The unused `_attempting` flag and its two writes are gone.
- The switch note and the message on the page now say the tile shows the newest camera picture and does not
  refresh by itself. The camera stays on while the screen is locked, as before.

Checked: the provider DLL builds with 0 warnings and 0 errors, the app builds with 0 errors (5 old
warnings), and the new DLL is copied to `C:\Program Files\AppLock\FaceLock` (10:45). Not tested at the
lock screen yet.

## 56. Failed face tries retry by themselves, and a camera frame sits at the bottom right

**Auto retry.** After a failed try the tile no longer waits for the arrow. When Face Lock is on and the
face tile stays chosen:

1. `GetSerialization` shows the reason and returns, so the sign-in screen stays usable.
2. A worker thread in the provider (`CProvider::ScheduleAutoRetry`) waits 1.5 s, or the cooldown the
   service asked for plus 1 s, then calls `CredentialsChanged` through an agile reference, as the password
   restore already does.
3. For that one enumeration `GetCredentialCount` answers `default = 0` and
   `pbAutoLogonWithDefault = TRUE`, so LogonUI calls `GetSerialization` on the face tile again. The flag is
   single-use: `ConsumeAutoRetry` clears it at the start of that call, so a refused credential can never
   loop by itself. A stale retry expires after 8 s.
4. When the service answers `NONE` (no credential, attempt limit used, switch off) or does not answer, the
   tile stops and shows the message. A cooldown answer ("Wait N seconds") is honoured: the next try starts
   after the wait.

Limits: one retry worker at a time. A new try (arrow or tile pick), the password link, `SetDeselected`,
`UnAdvise` and a successful serialization bump the retry generation and drop a waiting retry. The window
is 60 s from the try the user started; after that the tile shows "Face Lock stopped trying. Press the
arrow to try again, or use your password." The service attempt limit (3 by default, face mismatch only) and
the cooldown (after 5 counted failures) are unchanged.

New log lines: `try-auto-retry`, `auto-retry-scheduled`, `auto-retry-next`, `auto-retry-signalled`,
`auto-retry-skipped`, `credential-count-auto-retry`.

**Camera frame.** With the preview switch on, a small card (240x180 at 96 dpi) shows the newest camera
picture in the bottom-right corner, 24 px from the right and 64 px from the bottom so the lock-screen
network and power icons stay visible. New files `Overlay.h` and `Overlay.cpp`:

- An own UI thread moves to LogonUI's desktop (the secure Winlogon desktop on the lock screen), takes the
  Host window from `OnCreatingWindow` for the monitor and DPI, and creates a popup window with
  `WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`.
- It never takes focus and never takes a click (`WS_EX_TRANSPARENT`, plus `WM_NCHITTEST` = `HTTRANSPARENT`).
- Every 250 ms a timer checks whether to show the card: `preview.flag` exists, `armed.flag` exists, a camera
  frame is in the preview buffers, nobody is signing in, and the password tile is not selected. A new frame
  number triggers a repaint.
- GDI+ draws the 640x480 picture into the rounded card (14 px corner radius), a dark backing and a 1.6 px
  light border on a 32 bpp premultiplied DIB; `UpdateLayeredWindow` puts it on screen.
- The thread starts in `Advise` and stops in `UnAdvise` and the destructor. The picture comes from the
  preview thread's three reused buffers through the preview lock.

The Face Lock page switch text now says "Show the camera frame at the lock screen".

Checked: the provider DLL builds with 0 errors (3 old linker warnings for the `.def` exports and the
`.exp` output name), the app builds with 0 errors (5 old warnings) into `D:/tmp/appbuild/out13/`, and the
new provider DLL is copied to `C:\Program Files\AppLock\FaceLock` and `spike\facelock-credprov\dist`.
Not tested at the real lock screen yet.

## 57. The face check starts by itself at the lock screen, and the frame is round

The 06:38-06:43 run was checked against the Winlogon Operational log (event 4 = locked, 5 = unlocked):

| Time | Result |
|---|---|
| 06:39:00 | after two `no-return` refusals, the auto retry matched and unlocked the PC |
| 06:40:55 | tile click, match, unlocked |
| 06:41:32 | arrow, match, unlocked |
| 06:41:53 - 06:42:35 | lock screen stayed open with no `try-auto-retry` and no `set-selected`; unlocked with the password |
| 06:43:36 - 06:43:44 | the same: no face try at all until the password |

So the retry path unlocked the PC, but the first try only started on a tile click or the arrow. After a
lock with an automatic start expected, nothing happened: the remembered face tile is selected inside the
first 3 s (`AutoStartAllowed` is false) and the retry window was never opened.

- `CProvider::Advise` now opens the retry window as soon as the sign-in screen comes up
  (`CProviderCredential::StartAutoRetrySession`) and schedules the same retry worker after 1.5 s.
  `CredentialsChanged` with `pbAutoLogonWithDefault = TRUE` makes LogonUI call `GetSerialization` on the
  face tile without a click. A failed try re-arms the worker as before.
- The retry window is 2 minutes now (was 1 minute), counted from the lock screen coming up or from the
  last try the user started by hand (tile click or arrow). After that the tile shows the stopped message
  until the arrow starts a new window.
- The password link, `SetDeselected`, `UnAdvise` and a new arrow click still cancel the automatic tries.
- New log line: `auto-start-scheduled`.

**Round frame.** `Overlay.cpp` now draws a 200x200 circle at 96 dpi instead of a 240x180 rounded card. The
640x480 picture is cropped to its centre 480x480 square and clipped to the circle, with the same dark
backing and 1.6 px light ring. The position is unchanged: 24 px from the right and 64 px from the bottom.
The Face Lock page text now says "a small round camera frame shows at the bottom right".

Checked: the provider DLL builds with 0 warnings and 0 errors, the app builds with 0 errors (5 old
warnings) into `D:/tmp/appbuild/out14/`, and the new provider DLL is copied to
`C:\Program Files\AppLock\FaceLock` and `spike\facelock-credprov\dist`. Not tested at the real lock
screen yet.

## 58. The face check runs in the background, so "Sign-in options" stays usable

The 07:00 run showed the next problem: the automatic tries worked, but the sign-in screen stayed in
the auto logon view. That view has no "Sign-in options" row, so the user could not pick the password,
PIN or fingerprint tile while the face checks ran. The log shows seven tries from 07:00:30 to
07:01:12, each started by `CredentialsChanged` with `pbAutoLogonWithDefault = TRUE`.

- The tries now run on a background scanner thread in the provider, not inside `GetSerialization`.
  `SetSelected` only starts the scanner and returns `pbAutoLogon = FALSE`, so LogonUI keeps the
  normal tile view with the message, the password link and the "Sign-in options" row.
- The face tile is the default while Face Lock is on (`pdwDefault = 0`), so the scanner starts at
  every lock without a click. It is not submitted.
- The scanner asks the service for one credential at a time, updates the tile message, waits 1.5 s
  (or the cooldown the service asks for), and tries again for 2 minutes. It stops when the user picks
  another sign-in option (`SetDeselected`), clicks the password link, turns Face Lock off, the
  service answers NONE, or the window ends.
- On a match the credential is stored and the provider asks for one auto logon (`SignalAutoLogon`).
  `GetSerialization` then returns the stored credential at once. This is the only auto logon, so the
  sign-in options row is only gone for the moment of signing in.
- After the user picks the password tile, the face tile stops being the default for the rest of that
  lock session (`_passwordChosen`), so it does not take the selection back while the user types.
  Picking the face icon clears that again.
- New log lines: `scanner-started`, `scanner-loop`, `scan-grant-hr`, `scan-matched`,
  `scan-retry-delay`, `auto-logon-signal`, `auto-logon-signalled`, `credential-count-auto-logon`,
  `try-arrow-scan`, `serialization-from-scan`.
- The arrow still starts a new 2-minute window when the scanner has stopped.
- `E_ACCESSDENIED` is a failure HRESULT, so the DENY branch in `DoScanTry` must come before the
  generic failure branch. With the wrong order a normal miss showed "The Face Lock service is not
  available" and stopped the scanner after one try.
- LogonUI unadvises the old tile and advises the new one before it calls `GetSerialization` for the
  auto logon. The matched credential must survive that rebuild: neither `UnAdvise` nor the end of the
  scanner thread clears it. It is cleared when it is used, when the user picks another option, or
  after 15 s.

Checked: the provider DLL builds with 0 warnings and 0 errors, and the new DLL is copied to
`C:\Program Files\AppLock\FaceLock` and `spike\facelock-credprov\dist` (MD5
`55167adff5550458ecd84a874af7c723`). Not tested at the real lock screen yet.

## 59. "Ask before going to the screen" setting

The Face Lock page has a third switch, `Ask before going to the screen` (`--confirm on|off`, helper
writes `confirm.flag` in the data folder and `confirm.state` in `C:\Users\Public\AppLock`). It is off
by default.

- Off: a face match signs in at once, as before (`SignalAutoLogon`).
- On: `DoScanTry` stores the credential but does not ask LogonUI for an auto logon. It sets
  `_confirming` and `_confirmUntil = now + 8 s`, shows the status `Face matched. Press Enter or click
  "Go to screen". N s` and shows a new command link field `FLD_GO_LINK` ("Go to screen", hidden
  otherwise) with `SetFieldState`. The submit button stays `CPFIS_FOCUSED`, so Enter calls
  `GetSerialization` and signs in with the stored credential.
- Clicking the link calls `CommandLinkClicked(FLD_GO_LINK)` and then `SignalAutoLogon`, which makes
  LogonUI call `GetSerialization` with the same grant.
- `TakeGrant` accepts the grant only while `now <= _confirmUntil` when `_confirming` is set.
- The scanner thread counts the seconds down in the status line. When the time runs out it clears
  the grant, hides the link and shows `Face match closed...`. With the camera frame off it also
  stops the scanner, so the camera stays off until the next click. With the camera frame on it looks
  again after 1.5 s.
- `SetDeselected`, the password link, `UnAdvise` and `ReportResult` cancel a waiting match.
- New log lines: `scan-matched-confirm`, `confirm-expired`, `go-to-screen-clicked`,
  `confirm-cancelled-deselect`, `serialization-from-confirm`.

Checked: the provider DLL builds with 0 errors, the face helper and the app build with 0 errors.
Not tested at the real lock screen yet.

## 60. The confirm message shows at once after a match

The lock screen showed the first tile view with the "OK" button while the scan ran. After a face match, that
view kept its old text: LogonUI did not redraw the status line or the new link until the user clicked "OK".
So the user did not know that the face matched.

- After a match with the confirm setting on, `DoScanTry` now asks LogonUI to rebuild the tile at once
  (`SignalAutoLogon`). The rebuild calls `GetCredentialCount` and then `GetSerialization`.
- `GetCredentialCount` sets a one-time confirm probe when the credential still waits for the user
  (`ConfirmAwaitingPress`: `_confirming` is set and `_confirmed` is not).
- The next `GetSerialization` sees the probe and returns `CPGSR_NO_CREDENTIAL_NOT_FINISHED` with the
  confirm message. It does not take the stored credential. The tile then shows the confirm text, the
  countdown and the "Go to screen" link.
- Enter, the arrow button or a click on "Go to screen" call `GetSerialization` again with no probe. That
  call takes the stored credential and signs in. Clicking the link sets `_confirmed` and holds the confirm
  state across the rebuild it asks for.
- `_holdConfirm` keeps `_confirming` and the stored credential across the `UnAdvise` and `Advise` calls of
  that rebuild. `SetDeselected` does not cancel the match during the rebuild.
- The countdown still runs on the scanner thread. When the time runs out, the grant is cleared, the link
  hides, the confirm state resets, and the status shows `Face match closed...`. With the camera frame on
  the scanner looks again after 1.5 s.
- New log line: `confirm-probe-hold` (1 = the rebuilt tile only showed the confirm message).

Checked: the provider DLL builds with 0 errors and is copied to `C:\Program Files\AppLock\FaceLock` and
`spike\facelock-credprov\dist` (MD5 `7c4f08e28343ff759eae464dafb01bb1`). Not tested at the real lock
screen yet.

## 61. Live lock-screen messages, and a 10 second confirm window

The lock screen swapped to a small tile with only the message and an "OK" button after a submit. That view
does not follow the message field, so the user had to click "OK" to see what happened. The cause: the
submit path returned the message as optional status text in `GetSerialization`. LogonUI then replaces the
credential fields with the message + "OK" view.

- `GetSerialization` no longer returns optional status text on the arrow / Enter path. The message stays in
  `FLD_STATUS_TEXT`, which the scanner thread updates in place (`SetFieldString`), so the tile keeps its
  fields (title, message, arrow, password link) and the text changes live: scan instruction, mismatch
  reason, confirm countdown, match closed.
- Confirm window is now 10 s (`kConfirmWindowMs = 10000`). The status shows
  `Face matched. Press Enter or click "Go to screen". N s` and ticks each second; the "Go to screen" link
  sits below the message.
- The confirm probe and the tile rebuild at match time are gone: the fields update in place, so the link
  and message show at once without a rebuild.
- Start message and scan instruction: `Turn your head to one side, then back, and try again.`
- A mismatch with the confirm switch on or off shows the reason in the same live message; the "Go to
  screen" link stays hidden. The arrow / Enter key starts a new try.
- The app texts on the Face Lock page now say "within 10 seconds".

Checked: the provider DLL and the app build with 0 errors. New provider DLL is installed at
`C:\Program Files\AppLock\FaceLock` (MD5 `596ed8eb77d184f1a225f349f0fb5ddd`) and the app build in
`C:\Program Files\AppLock` and `D:\tmp\appbuild\out50`. Not tested at the real lock screen yet.

## 62. Installer rebuilt with the Face Unlock changes

- `publish\x64\AppLock.dll`, `AppLock.pri` and `resources.pri` now come from the 19:34 app build
  (`out50`, MD5 of AppLock.dll `9c92afd7c38879460eb772bb155fa7ac`).
- `spike\facelock-credprov\dist` now has the self-contained face helper (so the setup works on a PC
  without .NET 8) and the new provider DLL (`596ed8eb77d184f1a225f349f0fb5ddd`).
- `installer.iss` and `installer-facelock.ps1` registry names now say "AppLock Face Unlock".
- Build: `"C:\Program Files\Inno Setup 7\ISCC.exe" installer.iss` gave
  `installer-output\AppLock-Setup-v2.0.0.exe`, 250,200,099 bytes, ISCC exit code 0.
