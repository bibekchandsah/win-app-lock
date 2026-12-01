# Release checks

Status of the manual checklist in `sync.md` §17 at the end of milestone 12. "Automated" means a unit
or integration test in this repository; "not run" means it needs real hardware, two devices, a real
Firebase project, or is destructive. Nothing below was re-verified on hardware during milestone 12.

| Checklist item | Evidence | Status |
|---|---|---|
| Sign up, verify email, sign in (PC), Google sign-in (PC + web) | `SyncAuthCoreTests`, `SyncAuthEmulatorTests`, web `auth` tests | Automated against the emulator; not run against the production project |
| Passphrase + recovery key, web unlock, wrong passphrase rejected | `SyncCryptoTests`, shared `docs/crypto-vectors.json`, web `crypto` tests | Automated; no browser-to-PC round trip run |
| Device online within seconds, offline within ~2.5 min | `SyncDeviceService` presence tests, web `devices` tests | Automated; not observed live |
| Live battery/radios/brightness/volume; perf every 2 s only with a viewer | `SyncEngineTests` (viewer-aware cadence) | Automated with fakes |
| Lock, sleep, shutdown countdown, cancel from PC and web | `SyncCommandTests`, `SyncDeviceControlTests` | Automated; **not executed on the real machine** |
| Wi-Fi off + auto-restore, Wi-Fi schedule | `SyncDeviceControlTests` | Automated with fakes; radio state not toggled on hardware |
| Mic mute/lock re-mute, unlock | `SyncDeviceControlTests` | Automated with fakes |
| Media: two sessions, per-session controls | `SyncDeviceControlTests`, web `media` tests | Automated with fakes |
| Keyboard disable, OSK works, recovery chord | `SyncDeviceControlTests` | Automated with fakes; **hook not exercised on hardware** |
| Notes/reminders/clipboard sync, conflicts, exclusions, TTL | `ContentSyncTests`, web `content` tests | Automated |
| Notes rich text: RTF from the PC, formatting, lists and checklists | web `richtext` tests | Automated; not captured from a live RichEditBox note |
| Protected-app lock, step-up unlock/remove, website allow | `SyncCommandTests`, web `commands` tests | Automated |
| Dashboard T3 step-up goes stale after 5 min and re-prompts | web `commands` tests (`stepUpTimestamp`) | Automated; modal not clicked in a browser |
| BitLocker lock/unlock, command deleted after unlock | `BitLockerDriveTests`, `SyncDeviceControlTests` | Automated with fakes; **no real BitLocker volume touched** |
| Wi-Fi password request: opt-in, 30 s, nothing stored | `SyncDeviceControlTests` | Automated with fakes |
| Forged and replayed commands rejected and logged | `SyncCommandTests` (proof, replay, duplicate), `SyncCryptoTests` | Automated |
| Pause stops execution; resume needs auth | `SyncCommandTests`, web `commands` tests | Automated |
| Delete cloud data empties `/users/{uid}`; account deletion | web `security` tests, `SyncAuthCoreTests` | Automated; not run against a real account |
| Sign out other browsers revokes refresh tokens and their tabs | functions `cleanup.test.ts`, web `security` tests | Function not deployed; callable path untested |
| Scheduled cleanup respects command/result/session windows | functions `cleanup.test.ts` | Automated; not run against a real database |
| Push alerts: opt-in per browser, metadata only, suppressed while watching | functions `push.test.ts`, web `push` tests | Payload/validation automated; **no alert delivered** (needs VAPID keys, a deploy and a real browser) |
| Light/Dark/System theme, phone layout, CSP without violations | web build + `security`/layout tests | Not verified on Firebase Hosting (headers only apply there) |

## Failure injection added in milestone 12

- **Offline:** uploads stay queued and flush later (`SyncEngineTests`), the queue survives restart and
  is capped at 5 MB.
- **Token expiry / revocation:** the REST client now forces a fresh ID token and retries exactly once
  on 401/403; the SSE client refreshes on `auth_revoked` and on a rejected stream (`SyncRtdbTests`).
  A second rejection is reported, not looped.
- **Clock skew:** a command dated within 2 minutes of the future runs; beyond that it is refused
  (`SyncCommandTests`); `ServerClock` ignores bad samples and flags skew ≥ 5 minutes (`SyncRtdbTests`).
- **Duplicate commands:** two deliveries at once run once, write one result and one audit entry
  (`SyncCommandTests`); the processed-id list survives restarts.

## Still needed before calling this release-ready

1. A full pass of the table above on two real devices with a real Firebase project.
2. Destructive commands (shutdown, restart, BitLocker, keyboard disable) once, with the safeguards in
   place and a local recovery path.
3. Firebase Hosting deployment to confirm CSP, `frame-ancestors`, Trusted Types and the service worker
   in a production origin.
4. The external reviews listed in `docs/threat-model.md` §9.
