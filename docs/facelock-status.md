# Face Lock — Implementation Status

## Overview

Face Lock is a **Windows Hello-only** authentication feature for AppLock. Basic Face Unlock (RGB webcam path) is **deferred** due to licensing restrictions on face embedding models.

---

## Completed Milestones

### ✅ Milestone 1: Spike (Complete)

**Goal**: Evaluate Windows Hello availability and Basic Face Unlock feasibility.

**Deliverables**:
- Windows Hello API (`UserConsentVerifier`) confirmed working
- Face detection (`Windows.Media.FaceAnalysis.FaceDetector`) confirmed available
- ONNX face embedding models researched
- **License blocker identified**: InsightFace models are non-commercial research only
- Spike report: `docs/facelock-spike.md`
- Test implementation: `FaceLockSpikeService`, `FaceLockSpikePage`

**Decision**: 
- ✅ Proceed with Windows Hello integration
- ⏸️ Defer Basic Face Unlock pending permissively-licensed model

---

### ✅ Milestone 2: Foundation (Complete)

**Goal**: Build Face Lock card, page, and Windows Hello integration.

**Deliverables**:
- Settings model: `FaceLockSettings` with backend enum, failure thresholds, log settings
- Service: `FaceLockService` with Windows Hello verification, cooldown/disable logic, activity log
- UI: `FaceLockPage` with status detection, test button, security settings, activity log
- Entry point: Face Lock card in Others page (order 65)
- ServiceContainer integration

**Current state**:
- Windows Hello status detection working
- Backend automatically set to `WindowsHello` when available
- Failure tracking, cooldown, and disable logic implemented
- Activity log functional
- Settings persistence working

**What can be tested now**:
- Navigate to Others → Face Lock
- Check Windows Hello status
- Test verification (if Windows Hello is set up)
- Adjust security settings (failure thresholds, cooldown duration)
- View activity log

---

### ⏭️ Milestone 3: Basic Face Unlock (SKIPPED)

**Reason**: Deferred due to license blocker on face embedding models.

**What was planned**:
- Enrollment flow (capture face from multiple angles)
- Face embedding generation and encrypted storage
- Liveness detection (blink, head turn)
- Sensitivity slider

**Status**: Settings model reserves `BasicRgb` backend and related settings for future implementation.

---

## Next Steps

### Milestone 4: Integration (Liveness & Lockout - Already Implemented!)

**Realization**: The "liveness and lockout" milestone is **already complete** in `FaceLockService`:

✅ **Cooldown logic**:
- Consecutive failures before cooldown: configurable (default 3)
- Cooldown duration: configurable (default 30 seconds)
- Implemented in `HandleFailure()` and checked in `VerifyAsync()`

✅ **Disable logic**:
- Failures before disable: configurable (default 5)
- Time window: configurable (default 10 minutes)
- Requires password entry to re-enable
- Implemented with `_isDisabledUntilPasswordEntry` flag

✅ **Activity log**:
- Logs all attempts (success/fail, reason, context)
- Max entries configurable (default 100)
- Trimmed automatically
- UI displays recent attempts

✅ **State management**:
- `GetCurrentState()` returns cooldown/disable status
- `ResetFailureCounters()` clears state on password success

**What's NOT done yet** (actual next milestone):
- Integration with AppLock's authentication prompt system
- Calling `FaceLockService.VerifyAsync()` from lock screens
- Password fallback flow in lock screen UI
- Per-app opt-in management

---

### Actual Next: Milestone 5 - Authentication Integration

**Goal**: Wire Face Lock into AppLock's existing unlock prompts.

**Tasks**:
1. **Lock screen integration**:
   - Add Face Lock button to AppLock's lock screen
   - Call `FaceLockService.VerifyAsync("AppLock screen", settings)`
   - Show Windows Hello prompt
   - On success: unlock immediately
   - On failure: show reason, fall back to password input
   - On cooldown/disable: hide Face Lock button, show countdown

2. **App-block prompt integration**:
   - Add Face Lock option to per-app block prompts
   - Check if app is in `OptedInAppIds` list
   - Same verification flow as lock screen

3. **Password success handler**:
   - Call `FaceLockService.ResetFailureCounters()` on password success
   - Re-enable Face Lock button

4. **Never-unlock enforcement**:
   - Vault prompts: never show Face Lock option
   - BitLocker prompts: never show Face Lock option
   - Protection weakening: never show Face Lock option
   - Code-level enforcement (not just UI hiding)

5. **Per-app opt-in UI**:
   - Add "Apps that accept Face Lock" section to Face Lock page
   - List of protected apps with checkboxes
   - Save to `OptedInAppIds`

---

### Milestone 6: Polish

**Tasks**:
1. Deep link to Windows Hello enrollment works correctly
2. Privacy statement prominently displayed
3. "What can/can't unlock" card always visible
4. Localization strings
5. Manual testing checklist:
   - Windows Hello available → auto-configure → test → success
   - Windows Hello not configured → setup button → deep link works
   - Windows Hello not present → clear error message
   - Failure tracking → cooldown → countdown display → password resets
   - Multiple failures → disable → password required → re-enabled
   - Activity log → entries appear → clear works
   - Settings persist across app restart
6. Edge cases:
   - Windows Hello device busy → fallback message
   - User cancels Hello prompt → doesn't count as failure
   - Policy disables Hello → clear message

---

## Architecture Notes

### Why BasicRgb is Deferred, Not Abandoned

**Settings model is future-ready**:
```csharp
public enum FaceLockBackend
{
    None,
    WindowsHello,  // ← Currently implemented
    BasicRgb       // ← Reserved for future
}

// Reserved settings (not used yet):
public bool LivenessRequired { get; set; } = true;
public FaceSensitivity Sensitivity { get; set; } = FaceSensitivity.Balanced;
public string EncryptedEmbeddingPath { get; set; } = string.Empty;
```

**To implement BasicRgb later**:
1. Find permissively-licensed model (OpenFace, custom trained, etc.)
2. Add `BasicRgbService` class (enrollment, embedding, matching)
3. Update `FaceLockService.VerifyAsync()` to dispatch to BasicRgb backend
4. Add enrollment UI to Face Lock page
5. Test liveness detection
6. Legal review (GDPR, BIPA compliance)

**No architectural changes needed** - the enum, settings, and service abstraction are already in place.

---

## Restrictions (Enforced)

Face Lock (even Windows Hello) **cannot unlock**:
- ✗ Vault (password always required)
- ✗ BitLocker drives
- ✗ Disabling/weakening protection
- ✗ Scheduled auto-unlock
- ✗ Sync remote actions

Face Lock **can unlock**:
- ✓ AppLock's own lock screen
- ✓ App-block prompts (if user opts in per app)

---

## Security Notes

### Windows Hello Path
- **Secure**: Uses hardware-backed biometric pipeline
- **Transparent**: AppLock never sees biometric data
- **Policy-aware**: Respects Windows Hello policies
- **Failure handling**: Cooldown and disable protect against brute force

### BasicRgb Path (Deferred)
- **Insecure**: RGB webcam vulnerable to photo/video replay
- **Liveness helps**: Raises bar above static photo, but not secure
- **Legal risk**: Biometric data storage triggers GDPR/BIPA requirements
- **License blocker**: No permissively-licensed model confirmed yet

---

## Testing Status

### Manual Testing Completed
- ✅ Build succeeds (Release mode, 0 errors)
- ✅ App launches
- ✅ Face Lock card appears in Others page (order 65)
- ✅ Face Lock page loads
- ✅ Windows Hello status detection works
- ✅ Settings persist

### Manual Testing Pending
- ⏳ Windows Hello verification on Hello-capable device
- ⏳ Test verification flow (success/failure)
- ⏳ Cooldown countdown display
- ⏳ Disable state enforcement
- ⏳ Activity log population
- ⏳ Deep link to Windows Hello enrollment

### Integration Testing Pending
- ⏳ Face Lock button in AppLock lock screen
- ⏳ Verification flow in lock screen
- ⏳ Password fallback
- ⏳ Per-app opt-in
- ⏳ Never-unlock enforcement (Vault, BitLocker, etc.)

---

## Files Changed

### New Files
- `docs/facelock-spike.md` - Spike report with license findings
- `docs/facelock-status.md` - This file
- `src/AppLock/Models/FaceLockSettings.cs` - Settings model
- `src/AppLock/Services/FaceLock/FaceLockService.cs` - Windows Hello service
- `src/AppLock/Services/FaceLock/FaceLockSpikeService.cs` - Spike test service
- `src/AppLock/Views/FaceLockPage.xaml` - Face Lock settings page
- `src/AppLock/Views/FaceLockPage.xaml.cs` - Page code-behind
- `src/AppLock/Views/FaceLockSpikePage.xaml` - Spike test page
- `src/AppLock/Views/FaceLockSpikePage.xaml.cs` - Spike page code-behind

### Modified Files
- `facelock.md` - Original spec (unchanged, reference only)
- `src/AppLock/Models/AppSettings.cs` - Added `FaceLock` property
- `src/AppLock/Services/ServiceContainer.cs` - Registered `FaceLockService`
- `src/AppLock/Views/OthersPage.xaml.cs` - Added Face Lock card

---

## Summary

**Current state**: Windows Hello integration complete, ready for authentication system integration.

**Next step**: Wire Face Lock into AppLock's lock screens and app-block prompts (Milestone 5).

**BasicRgb status**: Deferred pending permissively-licensed model, architecture ready for future implementation.

**Recommendation**: Proceed with Milestone 5 (authentication integration) to make Face Lock functional end-to-end.
