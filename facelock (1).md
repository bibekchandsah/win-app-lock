# Face Lock — add-on spec

> **Note:** this card now also covers voice as a second biometric factor. See `voicelock.md` for the voice-specific design; it extends this file rather than replacing it, and the card is renamed **"Face & Voice Lock"** once that milestone lands.

## 1. What this feature is

A **"Face Lock"** card in the **Others** page (order **65**, between Camera at 55 and Notifications at 60) that lets the user unlock their PC, or pass an AppLock authentication prompt, by looking at the camera — the KeyLemon-style experience, built on top of whatever the hardware actually supports:

- If the PC has a **Windows Hello–capable camera** (IR + Windows Hello already set up in Windows Settings), Face Lock is a **thin, honest wrapper around Windows Hello** itself. AppLock does not re-implement face recognition in this case — it asks Windows to verify the user and trusts Windows' answer. This is the secure, recommended path.
- If the PC only has a **plain RGB webcam** with no Windows Hello support, AppLock can offer an **optional, clearly-labeled "Basic Face Unlock"** built on a face-embedding match plus a liveness check. This path is explained to the user as weaker and is restricted in what it's allowed to unlock (section 7).

Either way, Face Lock is a **convenience factor**, never the only way in: the admin password (or PIN, where already allowed) always keeps working, every face template is **stored locally, encrypted, never synced** (not part of `sync.md`'s command set, not part of Firebase), and a small number of failed/ambiguous attempts falls back to password automatically.

## 2. Reality check (read before designing anything)

1. **Windows Hello face unlock already exists and is already far more secure than anything AppLock can build.** It uses an IR camera, depth/structured-light or purpose-built anti-spoof hardware, and a secure, attestable pipeline (Windows Biometric Framework + TPM). If the PC supports it, AppLock's job is to **invoke it**, not replace it.
2. **A plain RGB webcam cannot reliably tell a real face from a good photo or a video replay.** Liveness checks (blink, head-turn prompt, texture analysis) raise the bar but do **not** make this secure against a motivated attacker with a phone, especially not against someone who already has physical access to try repeatedly. This is stated plainly in the UI, not buried in settings.
3. Because of (2), **"Basic Face Unlock" must never be the sole gate for anything AppLock already treats as high-risk**: it cannot unlock the Vault, cannot authorize weakening protection, disabling AppLock, or unlocking BitLocker, and cannot be the credential used by `auto-unlock.md`'s scheduled real-Windows-unlock. It may unlock AppLock's **own** app-block screen and, optionally, act as one *factor* alongside the Windows sign-in screen the normal way Windows Hello already does.
4. **Face templates are biometric data.** Depending on where the user lives, storing them may trigger specific legal obligations (for example Illinois' BIPA, or GDPR's "special category data" rules) around consent, retention, and deletion — regardless of how AppLock is distributed. The spec requires an explicit enrollment consent screen, a visible "Face data stored on this PC only" statement, and a one-tap **"Delete my face data"** control, and it must be reviewed against the laws of wherever this ships before a public release.
5. **Spoof attempts must fail safely.** No system should ever report "100% match" confidence language to the user; the UI shows pass/fail only, logs attempts, and locks out face auth (password-only) after repeated failures, the same as a PIN lockout.
6. **Camera access overlaps with `camera.md`.** Face Lock uses the **same camera device enumeration** as the Camera add-on, but must never be affected by the Camera add-on's **picture/video virtual-camera source** (section 9 there) — face capture for authentication always reads the **real physical sensor directly**, never through "AppLock Camera." The Windows Hello IR camera stays excluded from the general Camera add-on's controls (per `camera.md` §2), but Face Lock is explicitly allowed to use it, since that's its entire reason for existing.
7. **No cloud, no remote.** Face Lock has nothing to do with Sync. It cannot be triggered, checked, enrolled, or disabled from the web dashboard. This is stated as a "never remote" item alongside Vault and the admin password.

## 3. Entry point (Others page)

- New card, order 65: title **"Face Lock"**, icon a face/scan glyph, subtitle one of:
  - *"Not set up"* (default)
  - *"Using Windows Hello"* (hardware path)
  - *"Basic Face Unlock — on"* (RGB path, enabled)
  - *"Needs a compatible camera"* (no usable camera found)
- Card is disabled (tap shows an info flyout) if AppLock cannot find *any* usable camera, same empty-state pattern as `camera.md` §3.

## 4. Face Lock page layout

1. **Header:** status line above, a **face outline / live preview tile** (shown only during enrollment or a manual test, never idle-streaming), and a toggle: **Use Face Lock for AppLock unlock prompts**.
2. **Hardware detection card:** shows which path is available —
   - *"This PC has Windows Hello. Face Lock will use it — nothing new to train."* with a **Set up / Manage in Windows Settings** button that deep-links to `ms-settings:signinoptions-launchfaceenrollment`.
   - *"No Windows Hello camera found. You can enable Basic Face Unlock, which is less secure — see below."* with a clear **Learn about the difference** link.
3. **Basic Face Unlock section** (RGB path only, collapsed/hidden entirely on Hello-capable hardware unless the user explicitly expands "Use the plain webcam instead"):
   - **Enrollment:** guided capture (look straight, slight left, slight right, blink) producing an on-device embedding; re-enroll and delete buttons.
   - **Liveness check:** toggle (default on, cannot be turned off below "blink or head-turn required") — on by default, with a short explanation of what it catches and what it doesn't.
   - **Sensitivity slider:** Strict / Balanced / Lenient, with a one-line honest caption: *"Strict rejects more impostors but also rejects you more often in low light."*
   - **Fallback after failures:** number of consecutive failures before switching to password-only for a cool-down (default 3 fails → 30 seconds; default 5 fails in 10 minutes → face auth disabled until the admin password is entered once).
   - **Lighting/quality warnings:** live readout during enrollment and test ("too dark", "too close", "face not centered").
4. **What Face Lock can and can't do** (static info card, always visible): unlock list (AppLock's own lock screen, app-block prompts if the user opts in per app) vs. never-unlock list (Vault, BitLocker, disabling/weakening protection, scheduled auto-unlock, Sync remote actions, Windows sign-in security settings themselves).
5. **Activity log:** last N attempts (time, pass/fail, which path), with a **Clear log** button. No images are stored in the log, ever — not even on failure.
6. **Privacy card:** "Face data stored on this PC only, encrypted, never uploaded." + **Delete my face data** (requires current admin password or a successful Windows Hello check) + link to this spec's retention note (section 7.4).

## 5. The two backends

### 5.1 Windows Hello path (preferred, used whenever available)
- Detect availability with `Windows.Security.Credentials.UI.UserConsentVerifier.CheckAvailabilityAsync()`; if `Available`, Face Lock calls `UserConsentVerifier.RequestVerificationAsync(message)` at the moment AppLock needs a face check, and treats only `Verified` as success. Every other result (`DeviceNotPresent`, `NotConfiguredForUser`, `DisabledByPolicy`, `DeviceBusy`, `Canceled`) falls back to password immediately with a plain message — never retried as if it were a face failure.
- AppLock does **not** touch Windows Hello enrollment data, does not read camera frames in this path at all, and cannot see *why* Windows approved or rejected — that opacity is intentional and is a feature of using Hello, not a gap to work around.
- This path alone satisfies "unlock the PC with face lock" for the overwhelming majority of modern laptops (most have an IR webcam already) and should be the one documented to the user first.

### 5.2 Basic Face Unlock path (RGB webcam, optional, explicitly weaker)
- Capture through the same `MediaCapture`/`MediaFrameReader` pipeline already built for `camera.md` (direct physical-sensor path, never through the virtual camera).
- Face detection + landmark alignment with **`Windows.Media.FaceAnalysis.FaceDetector`** (built into Windows, no extra model to ship) for the detection/alignment step.
- Embedding: a small, well-known **on-device** face-embedding model run through **Windows ML / ONNX Runtime**, already a safe, local, offline inference path with no network calls. The spike milestone (section 8) evaluates model size, accuracy, and licensing before committing to one; do not ship a model without checking its license permits this use.
  - **First candidate: SFace**, from **OpenCV's Model Zoo** (`opencv/opencv_zoo`) — Apache 2.0, ships as ONNX directly, and is maintained specifically for embedding in commercial/production software rather than as a research checkpoint. Check this before anything else.
  - **Already ruled out:** InsightFace's pretrained models (MIT code, but the weights themselves are non-commercial-use only) and the common ONNX Model Zoo ArcFace conversion (license listed as Apache 2.0, but the underlying weights trace back to MS-Celeb-1M, a dataset Microsoft withdrew in 2019 over non-consensual data collection — avoid regardless of the stated license, see `docs/facelock-spike.md`).
  - **Whichever model is chosen:** verify the license on the specific `.onnx` weights file itself, not just the repo's root license, and check what dataset it was trained on, not only what license string is attached — a permissive wrapper license does not clear a model built on withdrawn or non-consensual training data.
- Liveness: a simple active-challenge check (ask for a blink or a small head turn between two captures) plus a texture/moire check as a secondary signal — not a claim of defeating printed-photo or deepfake attacks, just raising the floor above "hold up a static photo."
- Matching: cosine-similarity threshold per the sensitivity slider; **store only the embedding vector(s), never raw images**, encrypted at rest with the same DPAPI-protected key approach the rest of AppLock's protected settings use.
- Multi-face handling: if more than one face is in frame, fail closed (treat as no match) rather than guessing which one to check.

## 6. Settings model

```csharp
public class FaceLockSettings
{
    public bool Enabled { get; set; }
    public FaceLockBackend Backend { get; set; } = FaceLockBackend.None; // None | WindowsHello | BasicRgb
    public bool UnlockAppLockScreen { get; set; } = true;
    public List<string> OptedInAppIds { get; set; } = new();  // per-app prompts that may accept face lock
    public bool LivenessRequired { get; set; } = true;
    public FaceSensitivity Sensitivity { get; set; } = FaceSensitivity.Balanced; // Strict | Balanced | Lenient
    public int FailuresBeforeCooldown { get; set; } = 3;
    public int CooldownSeconds { get; set; } = 30;
    public int FailuresBeforeDisable { get; set; } = 5;
    public TimeSpan DisableWindow { get; set; } = TimeSpan.FromMinutes(10);
    public DateTimeOffset? EnrolledUtc { get; set; }
    public string EncryptedEmbeddingPath { get; set; }   // never the raw images
}

public enum FaceLockBackend { None, WindowsHello, BasicRgb }
public enum FaceSensitivity { Strict, Balanced, Lenient }

public class FaceLockAttemptLogEntry
{
    public DateTimeOffset TimeUtc { get; set; }
    public bool Success { get; set; }
    public FaceLockBackend Backend { get; set; }
    public string Reason { get; set; }   // e.g. "liveness failed", "no match", "cooldown active"
}
```

- `EncryptedEmbeddingPath` points into the same protected-settings area as the rest of AppLock (DPAPI + HMAC, per `instructions.md`), scoped to the current Windows user.
- This file is **excluded, by name, from every Sync payload and from any future backup/export feature** — add it to the "never remote" / "never exported" list alongside the Vault key material.

## 7. Limits and safeguards (restated plainly, for the UI and the final report)

1. Basic Face Unlock is meaningfully weaker than Windows Hello and the UI must never claim otherwise.
2. It can be spoofed by a sufficiently determined attacker (high-quality photo/video, or in principle deepfake playback to a webcam); the liveness check raises the bar, it does not close it.
3. It is never the sole gate for the Vault, BitLocker, disabling/weakening protection, or `auto-unlock.md`'s scheduled unlock.
4. **Retention:** face embeddings persist until the user deletes them, re-enrolls, or uninstalls AppLock (uninstall wipes the encrypted file). No image frames are ever written to disk, logged, or kept past the moment they're processed in memory.
5. Works only while the PC is unlocked enough to run AppLock and the camera is free; if another app is using the camera, Face Lock reports "camera busy" and falls back to password rather than queuing or forcing access.
6. Poor lighting, glasses/mask changes, or significant appearance changes can raise false rejections; the fallback to password is therefore never hidden or delayed beyond the cooldown settings above.

## 8. Delivery

1. **Spike:** check `UserConsentVerifier` availability/behavior on a Hello-capable test machine; on a non-Hello machine, prototype `FaceDetector` + a candidate ONNX embedding model through Windows ML, measure accuracy/false-accept/false-reject informally, and confirm the model's license allows shipping it. Report findings in `docs/facelock-spike.md`, including a clear recommendation on whether Basic Face Unlock is worth shipping at all versus Windows-Hello-only.
2. **Foundation:** Face Lock card (order 65) + page skeleton, hardware detection, settings model, Windows Hello path wired into AppLock's existing unlock prompt.
3. **Basic Face Unlock (only if the spike supports it):** enrollment flow, embedding storage (encrypted), matching, sensitivity slider.
4. **Liveness and lockout:** active challenge, cooldown/disable-after-failures logic, activity log (no images), "Delete my face data" flow.
5. **Integration and consent:** per-app opt-in list, the never-unlock list enforced in code (not just UI), enrollment consent screen with the retention statement, exclusion from Sync and any export/backup feature.
6. **Polish and tests:** manual checklist (enroll, unlock, wrong face, photo held up to camera, failed-attempt lockout, camera busy, delete face data, uninstall wipes data), localization, final honesty pass on every UI string making a security claim.

After each milestone: `dotnet build -c Release` (fix all errors and warnings), launch the app and open the Face Lock page, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue"**. Never claim Basic Face Unlock is as secure as Windows Hello, never let it gate the Vault/BitLocker/protection-weakening/auto-unlock, never store raw face images, and never let any face-lock data leave the PC.
