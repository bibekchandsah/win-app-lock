# Tab Groups — Milestone 1 Spike Report

**Date:** 2026-12-30  
**Environment:** Windows `10.0.26300.0` (x64), non-elevated shell (`ShellIsElevated=False`), **1 monitor attached** (`MonitorCount=1`).  
**Prototype:** [`WindowReparentingService.cs`](../src/AppLock/Services/TabGroups/WindowReparentingService.cs), [`PanicRestoreService.cs`](../src/AppLock/Services/TabGroups/PanicRestoreService.cs), [`SpikeHostWindow.cs`](../src/AppLock/Views/TabGroups/SpikeHostWindow.cs), [`TabGroupsPage.xaml`](../src/AppLock/Views/TabGroups/TabGroupsPage.xaml).

---

## 1. Honest Summary of What Was Actually Tested

| Scenario | Tested? | Actual Observed Result |
| --- | --- | --- |
| **Plain Win32 window — Place tabs above** | Yes (isolated WinForms/Win32 test host + child) | `reparented=True`, `err=0`, `parentRestored=True`, `styleRestored=True`, `sizeMatch=True`. |
| **Plain Win32 window — Integrate mode** | Yes (same isolated harness, stripped `WS_CAPTION`/`WS_POPUP`) | `reparented=True`, `err=0`, `parentRestored=True`, `styleRestored=True`, `sizeMatch=True`. |
| **UWP / Packaged app (`ApplicationFrameWindow`)** | Yes (launched Windows Calculator via `calc.exe`, closed cleanly afterward) | **Failed as expected.** `SetParent` returned `actualParentEqHost=False` with `GetLastError=87` (`ERROR_INVALID_PARAMETER`). Original parent remained intact (`parentRestored=True`). |
| **Elevated (admin) app → non-elevated AppLock** | Code path implemented; **not live-tested with an elevated target window** in this session | Current shell is non-elevated. `WindowReparentingService` checks `TokenIntegrityLevel` and returns `ERROR_ACCESS_DENIED (5)` with a clear UIPI message instead of attempting `SetParent`. Needs manual verification both ways (elevated target + elevated AppLock). |
| **Electron app** | **Not live-tested** in this session | Did not reparent the user's active `Antigravity IDE` window to avoid disrupting the session. Needs manual test in the Tab Groups spike page (expect *Place tabs above* to be safer than *Integrate* for custom frameless Electron title bars). |
| **DirectX / exclusive-fullscreen app** | **Not live-tested** in this session | No game/fullscreen app launched in this session. Should remain excluded by default in the block list per spec §2.1. |
| **Multi-monitor / mixed-DPI drag** | **Not testable in this session** | Only 1 monitor is connected (`MonitorCount=1`). Must be manually tested on a dual-monitor mixed-DPI setup before shipping. |
| **Sleep / resume with a group open** | **Not testable in this session** | Cannot trigger system sleep/resume inside an automated session. Must be manually tested with the spike host open. |

---

## 2. Key Technical Findings

1. **UWP `ApplicationFrameWindow` hard-rejects `SetParent` with Win32 error 87.**  
   On Windows 11 Build `26300`, reparenting Calculator (`ApplicationFrameWindow`) fails immediately with `ERROR_INVALID_PARAMETER (87)`. AppLock must treat `SetParent` failure as a normal, non-fatal outcome, roll back any style changes immediately, and show a clear message rather than crashing or stranding the window.
2. **Classic Win32 windows reparent and restore cleanly in both horizontal modes.**  
   Saving `OriginalParentHandle`, `OriginalStyle`, `OriginalExStyle`, and `WINDOWPLACEMENT` before changing style/`SetParent` allowed exact restoration (`parentRestored=True`, `styleRestored=True`, `sizeMatch=True`).
3. **Host window choice matters.**  
   A lightweight native Win32 host window (`WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN`) avoids WinUI 3 XAML-island airspace conflicts when hosting arbitrary foreign HWNDs. It is simple and deterministic for horizontal tab strips and panic restoration.
4. **Crash-safe panic recovery is non-negotiable.**  
   `PanicRestoreService` tracks every reparented HWND in memory and persists `%LocalAppData%\AppLock\tabgroups-active.json`. On startup (`App.OnLaunched`), any leftover manifest triggers immediate restoration of surviving HWNDs before the user touches the UI.
5. **Note on existing environment.**  
   `Stardock Groupy 2` (`GroupyCtrl` / `GroupyConfig`) was observed running on this machine during the spike. Manual testing should be run both with Groupy paused/off and noted carefully so Groupy's own hooks are not confused with AppLock's behavior.

---

## 3. Recommendation: Vertical Tabs in v1 vs. Waiting

**Recommendation: Wait — defer vertical tabs until horizontal mode is solid (after Milestone 4).**

Reasons:
1. Horizontal **"Place tabs above"** is already proven to fail cleanly on UWP (`err=87`) and has not yet been tested on real Electron apps, DirectX apps, mixed-DPI multi-monitor moves, or sleep/resume.
2. Vertical tabs add continuous live-resize coupling between a collapsible sidebar, auto-hide edge hover, and child windows with arbitrary minimum-size constraints (`WM_GETMINMAXINFO`). That doubles the surface area for clipping, flicker, and stuck windows before the core reparenting lifecycle (`SetWinEventHook`, drag-to-group, focus/Alt+Tab, crash recovery) is battle-tested.
3. Once horizontal mode survives real daily testing across mixed apps (including Electron, Office, Explorer, and browsers) plus DPI change and sleep/resume, vertical tabs can be layered on top of the exact same `GroupHostWindow` content-rect calculation as a dedicated milestone (Milestone 5) rather than destabilizing v1.

---

## 4. Open Manual Verification Items Before Moving Past Beta

- Run the spike page on a **non-elevated** AppLock targeting an **elevated** Notepad/CMD (and the reverse: elevated AppLock targeting a normal window).
- Test **Microsoft Edge / Chrome / VS Code / Electron** in both *Place tabs above* and *Integrate* modes.
- Test **Excel / Word** (Ribbon custom chrome).
- Test **Windows Explorer** and **Windows 11 Notepad** (native tabs conflict check).
- Test **dragging a grouped host across monitors with different DPI**.
- Test **sleep and resume** with two windows grouped.
- Test **Narrator** on a grouped host.
