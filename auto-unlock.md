# Scheduled PC Unlock (Windows Credential Provider) — Add-on Spec for AppLock

This is an add-on to `instructions.md`. Read that file first. It extends the **existing scheduled PC lock** feature (the one that already locks Windows at the scheduled time) with a **scheduled unlock**: at the configured time the Windows lock screen is unlocked automatically using the **Windows account password the user saved in AppLock settings**.

Implement it next to the existing scheduled-lock settings (find where they live in the code and UI; the new "Unlock automatically" options go in the same place and reuse the same schedule blocks and `IClock`/`ScheduleEvaluator`). Use the same MVVM structure, theme rules, and AppLock admin password / Windows Hello verification as the rest of the app.

## 1. Read this first: what is possible, and what is not

- **A normal app cannot unlock the Windows lock screen.** There is no API for it, and the lock screen runs on a separate secure desktop that user-session apps cannot type into. The only supported way is a **credential provider** (a native COM component loaded by Windows' LogonUI), plus a **service** that decides when it may sign in. That is what this spec builds.
- **Password only. A PIN cannot be used.** The Windows Hello PIN is a TPM-bound credential and cannot be replayed by another component. The user must save the **Windows account password** (the one used with "Password" sign-in), even if they normally sign in with a PIN. Show this explanation in the UI.
- **Not supported in v1:** work/school (Azure AD or domain-joined) accounts, Microsoft accounts where "Require Windows Hello sign-in for Microsoft accounts" is enforced (password sign-in disabled), accounts with an empty password, remote desktop sessions, fast-user-switching to other users, and the boot-time sign-in screen (this only unlocks an **already signed-in session that is locked**).
- **Security trade-off (state it plainly in the UI and in the final report):** a stored, recoverable password is the same level of exposure as Windows **AutoLogon**. Anyone with administrator/SYSTEM access to the PC can recover it, and **during the unlock time the PC is intentionally unlocked**, so anyone physically at the PC then gets in. Recommend using it on a home PC, with a password not reused elsewhere.
- Failure modes are serious: a bug in a credential provider can break sign-in. The design below is built around **never blocking normal Windows sign-in** and **being removable from Safe Mode**.

## 2. Hard safety rules (non-negotiable)

1. **Never develop or test this first on the main PC.** Use a **Windows VM with a snapshot and a throwaway local account**. Document this in `docs/unlock-spike.md` and refer to it in every milestone report.
2. The provider **only handles the "unlock workstation" scenario**, never the boot/sign-in scenario, and **never replaces, hides, or disables** Windows' own password/PIN/Hello providers. Normal password entry always keeps working.
3. The provider must **fail open**: any error, timeout, missing service, or exception means "offer no credentials" and let Windows continue normally. It must never crash or hang LogonUI.
4. **One attempt per unlock episode.** If it fails (for example the password changed), stop, mark the saved password as stale, and do not retry, so the account is not locked out by bad-password counting.
5. Auto-unlock applies **only to a lock that AppLock's own schedule created** (a "lock episode"). A manual lock (Win+L, Start menu) is **never** auto-unlocked.
6. **No remote or on-demand unlock.** There is no "unlock now" command anywhere. The `sync.md` remote control must never be able to trigger it (add it to that spec's never-remote list). "Skip next unlock" and "Pause auto-unlock" are allowed remotely and locally because they only make things safer.
7. The saved password is **never** stored in the user-level AppLock settings, never logged, never sent over the network, never shown again after saving, and wiped from memory after use.

## 3. Architecture

```
AppLock UI (WinUI, user session)
   │  1) NotifyScheduledLock(blockId, unlockAt)  →  LockWorkStation()
   │  2) settings, status (elevated for changes)
   ▼  named pipe "AppLockUnlock.Control"
AppLockUnlockService  (.NET 8 Windows service, LocalSystem, auto-start)
   ├─ encrypted credential store, schedule copy, safeguards, audit log
   ├─ session tracker (WTS lock/unlock events, console session)
   ├─ scheduler: arm at unlock time if all conditions pass
   ▼  named pipe "AppLockUnlock.Provider" (SYSTEM only)
AppLock.UnlockProvider.dll  (native C++ COM credential provider, loaded by LogonUI)
   └─ when armed: one auto-logon credential for the locked user, serialized for unlock
```

Why a service and not the AppLock UI process: the password must not be reachable by processes running as the normal user (malware). The service runs as SYSTEM and only hands the password to LogonUI.

## 4. Components

### 4.1 Credential provider (`AppLock.UnlockProvider`, native C++, x64 and ARM64 if the app ships ARM64)
- **Native C++ only** (static CRT, no managed code; managed code in LogonUI is unsupported and unsafe). Follow **Microsoft's official Credential Provider samples** (V2 sample) for `ICredentialProvider`, `ICredentialProviderCredential` (and `ICredentialProviderSetUserArray` / user SID binding). Do not guess API details; verify against the sample and the documentation.
- `SetUsageScenario`: accept **`CPUS_UNLOCK_WORKSTATION`** only; return `E_NOTIMPL` for every other scenario.
- **Invisible unless armed:** when not armed the provider reports **zero credentials** (no extra tile on the lock screen). When armed, it reports one credential bound to the **target user SID**, and sets the **auto-logon-with-default** behavior in `GetCredentialCount` so LogonUI submits it immediately. The service triggers re-enumeration (`ICredentialProviderEvents::CredentialsChanged`) when arming/disarming.
- `GetSerialization` builds the **unlock logon** buffer (`KERB_INTERACTIVE_UNLOCK_LOGON`-style packing as in the sample) from the user name/domain resolved from the SID and the password fetched **at that moment** from the service. Zero all buffers with `SecureZeroMemory` immediately after use. Never cache the password in the DLL.
- IPC to the service: connect to `AppLockUnlock.Provider`, short timeout (2 s), request a **one-time grant** for this episode, receive the password once. Any failure → "no credentials".
- Must be crash-proof: wrap every entry point in structured exception handling, validate every pointer, no unbounded allocation, no blocking calls on the UI thread, tiny code size, no third-party dependencies. **Sign the DLL** (Authenticode, EV or standard code-signing certificate) and publish its hash for the service's integrity check.
- COM registration: new CLSID; `HKCR\CLSID\{CLSID}\InprocServer32` (ThreadingModel Apartment) and `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CLSID}`. Registration is done only by the installer (section 6).

### 4.2 Service (`AppLockUnlockService`, C# .NET 8 worker, runs as LocalSystem)
- Auto-start, **recovery actions: restart on failure**, delayed start not required.
- Owns: credential store, unlock schedule, safeguards, session tracking, audit log, and both pipes.
- **Credential store** (`%ProgramData%\AppLock\Unlock\config.dat`, ACL: SYSTEM and Administrators only, not writable by standard users): the password is encrypted with **DPAPI in the SYSTEM user scope** plus application entropy (so a standard-user process or another account cannot decrypt it), and the whole config is integrity-protected with an HMAC whose key is DPAPI-protected. Optional hardening: wrap the data key with a **non-exportable TPM key** (CNG Microsoft Platform Crypto Provider) when a TPM is present. State honestly that a local admin who can run as SYSTEM can still recover it.
- Stores per user: user SID, account name (for display), encrypted password, unlock schedule, safeguard settings, trusted-network fingerprints (hashed), last result, version. Never store the password anywhere else.
- **Session tracker:** receives session change notifications (`SERVICE_CONTROL_SESSIONCHANGE`: `WTS_SESSION_LOCK`, `WTS_SESSION_UNLOCK`, logon/logoff, remote connect/disconnect), tracks the **console session** only, and the SID of the user in it.

### 4.3 AppLock UI additions
- A small `UnlockServiceClient` (named pipe client) and view models for settings and status. The UI never sees the saved password again after it is sent.

## 5. Settings UI (next to the existing "Lock on schedule" settings)

New subsection **"Unlock automatically"** under the scheduled lock:

- **Status card:** `Not installed` / `Installed · Password not saved` / `Ready — next unlock Mon 07:00` / `Paused` / `Password may be out of date`, each with the right action button (Install, Save password, Pause/Resume, Update password).
- **Install unlock component** button (shows what will be installed: a service and a Windows sign-in component, needs administrator approval) and **Uninstall**.
- **Account:** the current Windows user (read-only), with the notice *"Auto-unlock uses your Windows account password. A PIN cannot be used."* If the account is unsupported (domain/Azure AD, Hello-only Microsoft account, blank password) show why and disable the feature.
- **Save password:** a PasswordBox + confirm. AppLock **verifies the password** with `LogonUser` (logon type interactive/network-cleartext as appropriate) in the service or an elevated helper **before saving** (a wrong password must never be stored). Requires **AppLock admin password / Windows Hello** first, and an administrator (UAC) approval because the change is sent to the SYSTEM service. A **Remove saved password** button needs **no** authentication (it only removes access).
- **Unlock times:** for each schedule lock block, a choice **"Unlock at the end of the block"** (default) or **"Unlock at a different time"** (time picker + days), and an on/off per block. Validation: unlock time must be after the lock time (midnight-spanning blocks handled like the lock schedule).
- **Safeguards** (each a toggle with a one-line explanation):
  - **Only unlock if the PC has stayed locked since the scheduled lock** (default on): if the user unlocked and re-locked in between, the episode is cancelled.
  - **Only unlock within N minutes of the scheduled time** (default 15, range 1–120): if the PC was asleep/off and wakes later, it stays locked.
  - **Only unlock on trusted networks** (default **on for laptops**, off for desktops): pick the current network(s) to trust (stored as hashed gateway MAC + SSID fingerprints, never the names in clear text).
  - **Only unlock on AC power** (default off).
  - **Show a notification when the PC is unlocked automatically** (default on).
- **Test:** **"Test auto-unlock (locks now, unlocks in 30 seconds)"** with a clear message that the normal Windows password still works if the test fails. Disabled until installed and a password is saved.
- **Skip next unlock** and **Pause auto-unlock** (no authentication needed; resume needs authentication). Show **Unlock history** (last 30 events: time, result such as `Unlocked`, `Skipped`, `Failed: password out of date`, `Cancelled: manual unlock`).
- **Weakening/strengthening rules (same pattern as the rest of AppLock):** enabling auto-unlock, saving or changing the password, changing unlock times, and turning safeguards **off** need AppLock authentication + UAC. Pausing, skipping, removing the password, turning safeguards on, and uninstalling do not need AppLock authentication (uninstall still needs UAC).

## 6. Installer and uninstaller (`AppLock.UnlockSetup`, run elevated from the UI)

- Copies the signed DLL and service to `%ProgramFiles%\AppLock\Unlock\` (ACL: SYSTEM/Administrators write, Users read/execute), registers the service (via the service-control APIs, not by building shell strings from user input), sets failure actions, registers the credential provider (COM + Credential Providers key), writes the uninstall entry, and starts the service.
- Verifies the DLL and service signatures/hashes before registering.
- **Uninstall:** stops and removes the service, removes both registry registrations, deletes the files, **securely wipes the credential store**, and is also called when AppLock itself is uninstalled (make the main uninstaller invoke it).
- **Recovery documentation** `docs/unlock-recovery.md` (also shown in the UI under *If something goes wrong*): the normal Windows password always works; to remove the component from **Safe Mode** or the recovery environment, delete the registry key `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CLSID}` (give the exact CLSID) and the service; and the command-line `AppLock.UnlockSetup.exe /uninstall`.

## 7. Episode logic (the state machine, in the service)

A **lock episode** is created only when the AppLock UI reports a scheduled lock:

1. **Before** calling `LockWorkStation`, the UI sends `NotifyScheduledLock { blockId, userSid, lockedAt, unlockAt }`. The service validates the caller (the interactive console user, the signed AppLock executable) and that the user has auto-unlock enabled for that block.
2. Within 5 s the service must observe `WTS_SESSION_LOCK` for that session; otherwise the episode is discarded (**fail-closed: stay locked**).
3. At `unlockAt` (computed with a monotonic clock plus a wall-clock sanity check against tampering, like Screen Time's clock guard), the service re-checks **every condition**: auto-unlock enabled and not paused, episode still valid (no unlock/re-lock in between, no logoff, same console session), within the late window, trusted network (if enabled), AC power (if enabled), the user for the session matches the saved user, not skipped, password not marked stale, component integrity (provider DLL hash) OK.
4. If all pass, the service **arms** the provider for that session and signals it. The provider requests the one-time grant; the service returns the password **once** and disarms.
5. The service watches for `WTS_SESSION_UNLOCK` within 15 s. **Success** → log, notify the user, clear the episode. **No unlock** → mark `Failed`, **do not retry**, set the password-stale flag if the failure looks like a rejected credential, and notify on the next unlock (`Auto-unlock failed. Check your saved password.`).
6. Any other path (manual unlock, logoff, shutdown, time change beyond tolerance, service restart) **ends the episode without unlocking**. Episodes are not persisted across a service restart or reboot.

Edge cases: system asleep at `unlockAt` (nothing happens; a wake timer is a phase 2 option); time zone/DST changes; clock moved backwards; several schedule blocks overlapping; UI crash before notifying (no episode, stays locked); user manually locks during a block (not an episode); fast user switching or RDP (ignored); Windows updating/restarting.

## 8. IPC and tamper protection

- **`AppLockUnlock.Control` (UI ↔ service):** length-prefixed JSON with strict schema, size limits (e.g. 8 KB), and a fuzz-tested parser. Operations: `GetStatus` (allowed for the matching interactive user), `NotifyScheduledLock` (the signed AppLock executable, matching interactive user), **mutating operations** (`SetPassword`, `RemovePassword`, `SetSchedule`, `SetSafeguards`, `Pause/Resume`, `SkipNext`, `Install/Uninstall`) accepted only from **elevated** clients (admin token with full elevation) after the UI has completed AppLock authentication. Verify the client with `GetNamedPipeClientProcessId`, token elevation, image path, and signature.
- **`AppLockUnlock.Provider` (LogonUI ↔ service):** the pipe ACL allows **SYSTEM only**; the service checks the client's process image is `%SystemRoot%\System32\LogonUI.exe`, runs in the target session, and presents a valid one-time grant that expires in 30 s; the DLL's hash matches the expected one.
- **Schedule and safeguards live in the service's protected config**, not in the user-writable AppLock settings, so a user-level process cannot add an unlock time. The UI's schedule view is a copy.
- **Audit:** every notify/arm/unlock/fail/skip/pause/config-change is written to the Windows Event Log (source `AppLockUnlock`) and a bounded local log (no secrets). Show recent events in the UI.
- Service self-protection: reject being stopped by non-admins (default ACL), restart on failure, detect a replaced or modified DLL and **refuse to arm** (show `Component changed — reinstall`).

## 9. Data model (UI side; the service has its own protected copy)

```csharp
public class AutoUnlockSettings    // summary only; the real config + secret live in the service
{
    public bool Enabled { get; set; }
    public bool ComponentInstalled { get; set; }
    public bool PasswordSaved { get; set; }          // flag only, never the password
    public bool PasswordStale { get; set; }
    public bool Paused { get; set; }
    public bool NotifyOnUnlock { get; set; } = true;
    public List<UnlockRule> Rules { get; set; } = new();
    public UnlockSafeguards Safeguards { get; set; } = new();
}

public class UnlockRule { public Guid LockBlockId; public bool UseBlockEnd = true; public TimeOnly? UnlockTime; public bool[] Days; public bool Enabled = true; }

public class UnlockSafeguards
{
    public bool RequireContinuousLock { get; set; } = true;
    public int  LateWindowMinutes { get; set; } = 15;
    public bool TrustedNetworksOnly { get; set; }            // default true on laptops
    public bool AcPowerOnly { get; set; }
}
```
Migrate older settings without errors.

## 10. Project structure (additions)

```
AppLock/
  Unlock/Client/UnlockServiceClient.cs, UnlockStatusViewModel.cs
  Views/AutoUnlockSection.xaml(.cs), Dialogs/SavePasswordDialog.xaml, UnlockHistoryView.xaml
AppLock.UnlockService/            (.NET 8 worker, LocalSystem)
  Program.cs, EpisodeManager.cs, SessionTracker.cs, Scheduler.cs, CredentialStore.cs, ConfigStore.cs,
  ControlPipeServer.cs, ProviderPipeServer.cs, ClientVerifier.cs, IntegrityChecker.cs, AuditLog.cs, SafeguardEvaluator.cs
AppLock.UnlockProvider/           (native C++ DLL, vcxproj, ARM64 optional)
  Provider.cpp, Credential.cpp, ServiceClient.cpp, Registration.cpp, Guids.h, .def
AppLock.UnlockSetup/              (elevated installer/uninstaller)
docs/unlock-spike.md, docs/unlock-recovery.md, docs/unlock-threat-model.md
tests/AppLock.UnlockService.Tests/
```
The C++ project needs the Visual Studio "Desktop development with C++" workload; document the build and signing steps.

## 11. Tests and manual checklist (all in a VM first)

Unit tests (service): episode state machine (every transition, including fail-closed paths) with a fake clock and fake session events; safeguard evaluator (late window, trusted network, AC power, continuous lock); schedule and midnight/DST handling; pipe message parser (malformed, oversized, fuzz); client verification logic; config HMAC tamper detection; credential store round-trip and permission checks; stale-password handling (exactly one attempt).

Manual (in a VM with a throwaway local account and a snapshot):
- [ ] Install adds the service and provider; Windows sign-in with the normal password is unaffected
- [ ] Save password: wrong password is rejected; correct password is saved; UI never shows it again
- [ ] Scheduled lock → PC locks → at the unlock time the PC unlocks by itself and a notification appears
- [ ] **Win+L manual lock is never auto-unlocked**
- [ ] Unlocking manually during the block cancels the episode (no unlock afterwards)
- [ ] PC asleep past the late window: stays locked
- [ ] Wrong/stale password: **exactly one attempt**, then `Failed`, history and notice, no retries, account not locked out
- [ ] Service stopped or provider DLL replaced: no unlock, clear status, normal sign-in works
- [ ] Trusted-network and AC-power safeguards block unlock when not satisfied
- [ ] Pause and Skip next work without authentication; resume and enabling need authentication + UAC
- [ ] A standard-user process cannot read the credential file, call mutating pipe operations, or connect to the provider pipe
- [ ] PIN-only/Hello-only Microsoft account and domain accounts show the "not supported" message
- [ ] Test auto-unlock (30 s) works; Uninstall removes service, registration, and the stored password; Safe Mode removal steps from `unlock-recovery.md` work
- [ ] Remote control (`sync.md`) has no way to trigger an unlock
- [ ] Light/Dark theme correct; all strings localized

## 12. Known risks to mention in the final report

- Antivirus/Windows Defender and enterprise policies (WDAC, Smart App Control) may flag or block an auto-submitting credential provider; **code-sign** it and expect to submit it to Microsoft for analysis.
- Future Windows builds may change credential-provider behavior; keep all Windows-specific code isolated and covered by the VM spike tests.
- This feature is only as safe as the saved password's exposure; recommend a unique password, BitLocker on the OS drive, and the trusted-network safeguard on laptops.
- An independent security review of the provider, IPC, and credential storage is recommended before any public release.

## 13. Delivery

Implement in this order, **one milestone at a time**, always in a **VM with a snapshot and a throwaway account**:

1. **Spike (VM only):** minimal native credential provider + minimal service that arms it from a test flag, auto-unlocks a throwaway local account at a set time. Record what worked and what did not (local account, Microsoft account, Hello-only, auto-logon default behavior, serialization format) in `docs/unlock-spike.md`. Do not build UI yet.
2. **Service core:** credential store (SYSTEM DPAPI + HMAC), config store, session tracker, episode state machine with tests, both pipes with client verification and fuzzed parsers.
3. **Provider hardening and installer:** fail-open behavior, no-crash review, zeroization, signing pipeline, installer/uninstaller, `unlock-recovery.md`, verify uninstall and Safe Mode removal.
4. **UI:** the "Unlock automatically" section, status card, save/verify password with authentication + UAC, unlock rules, safeguards, pause/skip, history, install/uninstall buttons.
5. **Integration:** hook the existing scheduled lock to `NotifyScheduledLock` before `LockWorkStation`, notifications (Island card/toast), the 30 s test, stale-password handling, `sync.md` never-remote update.
6. **Polish and review:** full checklist in the VM, threat-model document, packaging with the main installer/uninstaller, list what needs an external security review.

After each milestone: build everything (`dotnet build -c Release`, plus the C++ project), run the tests, **launch the app and show the settings section** (and report what happened in the VM), report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue"**. Never test on the main PC before milestone 6, never commit passwords, certificates, or private keys, and never log or display the saved password.
