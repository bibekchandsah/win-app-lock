# Face Lock at the Windows sign-in screen (Credential Provider addendum)

This is the **"real KeyLemon" version**: face recognition at the actual Windows lock/sign-in screen, for PCs **without** Windows Hello hardware. It is a separate, optional, much higher-stakes build on top of `facelock.md` (the in-app AppLock face/voice gate) and reuses the native-service architecture already designed in `auto-unlock.md`. **Read both of those first — this file assumes you have.**

## 1. What this is, and the one fact that shapes everything else

There is **no supported, public Microsoft API that lets a third-party RGB camera register as a Windows Hello face gesture.** Windows Hello Face is restricted to certified IR-camera hardware and its matching pipeline is Microsoft's own, backed by the TPM. A custom Windows **Credential Provider** can add a *tile* to the sign-in screen, but whatever that tile does, it can only actually sign the user into Windows one way: by **handing Windows a real, valid credential** (the account password, or a provisioned PIN/NGC key) through the normal authentication path.

So "unlock Windows with your face" here really means: **a SYSTEM-privileged service runs the face match, and on success, releases a securely-stored copy of the user's real password to the credential provider, which then logs the user in with it** — functionally the same trigger-then-release design `auto-unlock.md` already built for scheduled unlock, except the trigger is a face match instead of a clock. Be upfront with the user about this distinction: it is **not** Windows-Hello-grade security, it is **password-gated-by-face-match**, and every weakness of storing a password locally (as already accepted and documented in `auto-unlock.md`) applies here too, on top of every weakness of RGB face matching already documented in `facelock.md` §2.

## 2. Reality check (on top of everything `facelock.md` §2 and `auto-unlock.md` already say)

1. **Blast radius is the whole PC, not just AppLock.** A bug in a credential provider can break sign-in for *every* account on the machine, not just degrade a feature. Development happens **only in a VM with a throwaway account**, exactly like `auto-unlock.md` requires, and a broken build must never be tested on a primary machine.
2. **The password tile must always still be there and always work.** This add-on can never be the only way to sign in. If the service crashes, the camera is unavailable, or the match fails repeatedly, the normal Windows password/PIN tile must be fully usable with zero extra steps.
3. **The stored password is a SYSTEM-scoped secret**, DPAPI-protected at machine scope (no logged-in user yet to tie it to), same as `auto-unlock.md` §(DPAPI SYSTEM scope). That means: **a local admin, or anything running as SYSTEM, can extract it** — restate this limitation from `auto-unlock.md` explicitly here too, because it's easy to forget it still applies once a different trigger (face) is layered on top.
4. **The face match now happens before any user is logged in**, so it cannot reuse the per-user encrypted embedding file `facelock.md` §5.2 stores in the user's own protected-settings area. It needs its own **machine-scoped, SYSTEM-readable** copy of the embedding, stored and ACL'd the same deliberate way `camera.md` §9.4's media store is — and that machine-scoped copy is a second thing (alongside the password) that a local admin/SYSTEM-level attacker could extract. Say this plainly in the UI before the user turns this on.
5. **This still inherits every RGB spoofing caveat from `facelock.md` §2.2.** At the sign-in screen, a successful spoof signs the attacker all the way into Windows, not just past an app-lock screen — materially higher stakes than the in-app version. The liveness challenge is mandatory here, not optional, and the sensitivity default should be stricter than the in-app default.
6. **No UAC exists yet at this stage either** (same note as `auto-unlock.md`), and there is no user present to approve anything — the entire flow must be self-contained between the credential provider tile and the SYSTEM service.
7. **This feature should default OFF, require it to be turned on from inside the already-signed-in AppLock app** (never configurable from the lock screen itself), and should show a strong, explicit warning — comparable to a security-downgrade warning — the first time it's enabled, naming the password-release design in plain words, not just "uses your face to sign in."
8. **Never remote, never synced** — same rule as `facelock.md` §2.7 and `auto-unlock.md`: this cannot be triggered, configured, or disabled from Sync's web dashboard.

## 3. Architecture

Reuses `auto-unlock.md`'s split almost exactly, with the trigger swapped:

- **`AppLock.CredentialProvider`** (native, COM, registered `ICredentialProvider`/`ICredentialProviderCredential`): renders the sign-in tile (camera preview + "Looking for your face…" / liveness prompt + a visible, always-clickable **"Use password instead"** link), shown alongside the normal password tile — never replacing it.
- **`AppLock.FaceUnlockService`** (SYSTEM, Windows service, started at boot, independent of any user session): owns the camera at the lock screen, runs face detection + the SFace-class embedding match + liveness challenge (same models and logic already built for `facelock.md` §5.2, pointed at the machine-scoped embedding copy from §2.4 above), and on success releases the stored password over a **local named pipe with client-process verification** (same pattern as `auto-unlock.md`'s pipe) to the credential provider, which calls through to LSA the normal way a credential provider does.
- **Provisioning the machine-scoped embedding:** when the user turns this on inside AppLock (already signed in), AppLock copies/re-derives the already-enrolled face embedding from `facelock.md` into a new SYSTEM-ACL'd store (admin-elevated one-time operation), the same ACL discipline as `camera.md` §9.4's media store.
- **One attempt per episode, with a real cooldown**, same spirit as `auto-unlock.md`'s PIN-replay note: a failed face attempt at the lock screen does not lock out the password tile, but does rate-limit further face attempts (e.g. 3 fails → face tile disabled for that sign-in session, password still works immediately).

## 4. Settings model (extends `FaceLockSettings`)

```csharp
public class FaceLockScreenUnlockSettings
{
    public bool Enabled { get; set; }                 // off by default
    public bool AcknowledgedPasswordReleaseWarning { get; set; } // must be true before Enabled can be set
    public string MachineScopedEmbeddingPath { get; set; }       // SYSTEM ACL, separate from the per-user one
    public FaceSensitivity Sensitivity { get; set; } = FaceSensitivity.Strict; // stricter default than in-app
    public bool LivenessRequired { get; set; } = true;            // cannot be turned off here, unlike the in-app toggle
    public int FailuresBeforeTileDisabled { get; set; } = 3;
    public DateTimeOffset? ProvisionedUtc { get; set; }
}
```

- `LivenessRequired` is **not** user-configurable for this feature (hardcode `true` in the credential provider/service, don't even expose the setting) — the in-app version can afford to let an advanced user turn it off for convenience; the sign-in-screen version cannot.
- This settings block, the machine-scoped embedding, and the released password are all added, by name, to the existing "never exported, never synced" list alongside the Vault key, the per-user embedding, and `auto-unlock.md`'s stored password.

## 5. Recovery and uninstall

- **`docs/facelock-credprov-recovery.md`**: how to disable the credential provider from outside Windows if sign-in is ever broken (boot into Safe Mode / Recovery Environment and unregister the COM class / delete its registry key), mirroring whatever recovery doc already exists for `auto-unlock.md`'s credential provider, since they're the same class of risk.
- Turning this off from inside AppLock removes the machine-scoped embedding and the released-password material immediately; uninstalling AppLock does the same, plus unregisters the credential provider.

## 6. Delivery

1. **Spike (VM, throwaway account only):** get a minimal credential provider tile showing on the lock screen without breaking normal sign-in; prove the SYSTEM service can own the camera before any user session exists; prove the named-pipe handoff pattern from `auto-unlock.md` works for releasing a password from this service instead of the scheduled-unlock one. Write results to `docs/facelock-credprov-spike.md`. Stop and report honestly if any part doesn't work — this is the step most likely to reveal a dead end.
2. **Foundation:** machine-scoped embedding provisioning flow (triggered from inside AppLock, elevated), SYSTEM service skeleton, settings model, the mandatory warning/acknowledgment screen.
3. **Tile and matching:** credential provider UI (preview, liveness prompt, visible password fallback link), wiring the service's SFace match + liveness into the tile's pass/fail, cooldown-disables-tile-not-password logic.
4. **Password release path:** named-pipe handoff with client verification, LSA logon call, failure handling (service crash, camera busy, no match) all falling back to the password tile with no extra user steps.
5. **Polish, recovery, and tests (VM only, throwaway accounts):** `facelock-credprov-recovery.md`, manual checklist — normal password sign-in still works with the feature on; face sign-in works; wrong face fails safely; photo/video spoof attempt fails under the stricter + mandatory-liveness settings; service crash or camera-busy falls back cleanly; disabling the feature wipes the machine-scoped embedding and released password; Safe Mode recovery path actually restores sign-in if the provider is misbehaving.

After each milestone: build, **test only in the VM with the throwaway account**, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue."** Never test an unverified credential provider build on your real Windows installation. Never let this ship enabled by default. Never let it be the only way to sign in. Never let it be configurable from the lock screen, from Sync, or without the explicit warning acknowledgment.
