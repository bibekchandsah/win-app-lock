# Tab Groups — Compatibility List (Living Document)

Status legend:
- **Works** — tested live, reparented and restored cleanly with no obvious issues.
- **Works with caveats** — tested live, usable with documented limitations.
- **Excluded / Fails** — tested live and fails, or excluded by default for safety.
- **Not yet tested** — must be verified manually before claiming support.

*Environment tested so far:* Windows `10.0.26300.0` (x64), non-elevated, 1 monitor.

| App / Window Type | Window Class | Status | Notes |
| --- | --- | --- | --- |
| Plain Win32 / WinForms test window | `WindowsForms10.Window.8.app.*` | **Works** | Tested in both *Place tabs above* and *Integrate* modes. `SetParent` succeeded (`err=0`); parent, style, and bounds restored cleanly. |
| Windows Calculator (UWP) | `ApplicationFrameWindow` | **Excluded / Fails** | Tested live on 2026-12-30. `SetParent` rejected with `GetLastError=87` (`ERROR_INVALID_PARAMETER`). Original parent remained intact. |
| Elevated (admin) apps | Any | **Not yet tested live** | Blocked by Windows UIPI by design. `WindowReparentingService` detects `TokenIntegrityLevel` mismatch and returns error `5` cleanly; manual test needed in both directions. |
| File Explorer | `CabinetWClass` | **Not yet tested** | No longer blocked by default. Tab appearance has Replace / Do not replace options for native Windows 11 tabs; Replace tries integrated mode and falls back to tabs above. |
| Windows 11 Notepad | `Notepad` | **Not yet tested** | No longer blocked by default. Tab appearance has Replace / Do not replace options for native Windows 11 tabs; native tab row may stay visible. |
| Microsoft Edge / Chrome | `Chrome_WidgetWin_1` | **Not yet tested** | Did not reparent user's active browser during automated spike. |
| Electron apps (e.g. VS Code / Antigravity) | `Chrome_WidgetWin_1` | **Not yet tested** | Did not reparent user's active IDE during automated spike. Expect *Place tabs above* to be safer than *Integrate*. |
| Microsoft Excel / Office | `XLMAIN` | **Not yet tested** | Did not reparent user's active spreadsheet during automated spike. Ribbon chrome may require *Place tabs above*. |
| UWP Settings | `ApplicationFrameWindow` | **Not yet tested** | Expected to fail identically to Calculator (`err=87`). |
| DirectX / exclusive-fullscreen games | Various | **Excluded by default** | Not live-tested. Keep on default block list per spec §2.1 to avoid black screens/crashes. |

## Delivery & Verification Status (2026-12-30)

- **Automated tests added:** `tests/AppLock.Tests/TabGroups/TabGroupsTests.cs` covers default block list, allow-list mode, blank catch-all guard, `NeverGroup` rules, and hotkey chord parsing.
- **Safety path verified in code:** One-click panic restore, `ProcessExit`/`UnhandledException` restore hooks, crash-manifest recovery on startup, `WM_DISPLAYCHANGE`/`WM_DPICHANGED` off-screen clamp, and dead-tab pruning.
- **Manual checks still required before dropping the Beta label:**
  - Elevated app ↔ non-elevated AppLock (both directions)
  - Multi-monitor mixed-DPI drag & monitor disconnect
  - Sleep/resume with a group open
  - Live testing on Explorer, Notepad, Edge/Chrome, Electron (VS Code), Office, and Narrator accessibility pass
  - Vertical tabs (Milestone 5) remain deferred until horizontal mode passes the manual checklist above.
