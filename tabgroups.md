# Tab Groups — add-on spec

This is an add-on to `instructions.md`. Read that file first. Implement it in the existing C# / .NET 8 / WinUI 3 AppLock project, using the same MVVM structure, services, hotkey service and Fluent look as the other pages.

> **This is the riskiest low-level feature in AppLock so far — riskier than Island, closer to BitLocker in how much it can go wrong.** It works by reparenting other processes' top-level windows into a container AppLock owns, which is the same technique Stardock Groupy and the open-source **United Sets** app use. It is not a documented, supported Windows API for this purpose; it is a well-known but inherently fragile hack. Build the spike first, be honest in the report about which real apps break, and ship this labeled **Beta**, the same way United Sets itself ships as a preview beta.

## 1. What this feature is

A **"Tab Groups"** card in the **Others** page (order **95**, between Island at 90 and Sync at 100 — both are window/desktop-management features) that lets the user combine separate running windows — any mix of apps — into one browser-style tabbed window, the way **Stardock Groupy** and **United Sets** do:

- Drag one window's title bar onto another's to group them, or press a hotkey/drop target to add the active window to a group.
- Switch between a window's tabs by clicking a tab, or with a hotkey.
- Choose how grouped taskbar icons behave, how tabs look, and whether new windows auto-join a group.

**The feature that makes this different from Groupy and United Sets: vertical tabs**, like Microsoft Edge's — a collapsible tab list docked to the left or right side of the window instead of a horizontal strip above it, usable per-group or as the default. Nothing in the two apps you showed me does this; it's the one piece of this spec that isn't just "match what they do."

## 2. Reality check (read before designing anything — this determines what's actually possible)

1. **Window reparenting is a hack that works on most ordinary apps and fails on a predictable, real set of others.** Expect these to **not** work, or to need a documented fallback to "can't be grouped, shown as a normal window" rather than crashing:
   - **Elevated (admin) processes** cannot be reparented by a non-elevated AppLock process, and the reverse is also blocked by UIPI — this is a Windows integrity-level rule, not a bug to work around. If AppLock itself is ever run elevated, grouping normal windows gets harder, not easier; the spike must test both directions.
   - **UWP/packaged "immersive" apps** (most Store apps, some Settings pages) use window styles that generally do not tolerate `SetParent` into a foreign host; expect most of these to be ungroupable in v1.
   - **Apps with their own custom non-client chrome** (your own AppLock windows, Office's ribbon-colored title bar in some themes, many Electron apps with frameless windows) can visually conflict with an injected tab strip; some of these may need "integrate" mode disabled and tabs forced into **"place tabs above"** mode instead (exactly the distinction Groupy's own settings draw, per your screenshots).
   - **DirectX/exclusive-fullscreen apps and most games** should be **excluded from grouping by default** (block list in §9) — reparenting a swapchain-owning window is a common source of black screens and crashes in this class of tool.
   - **Explorer and Notepad already have native OS tabs on current Windows versions.** Grouping them with this feature is redundant and more fragile than their built-in tabs; default them to **excluded**, and only let an advanced user re-enable it with a warning, the same spirit as Groupy's own note recommending Notepad open new documents in a new window rather than a tab for compatibility.
2. **Multi-monitor, DPI changes, and display disconnect/reconnect** are the most common real-world crash sources for this class of tool. The spike must specifically test: dragging a tabbed group between monitors with different DPI, unplugging the monitor a group is on, and waking from sleep with a group open.
3. **Screen readers and accessibility tools** can be confused by a reparented window (the accessibility tree now has an unexpected ancestor). Test with Narrator before shipping, and provide a one-click **"Disable Tab Groups and restore all windows"** panic action for exactly this kind of problem.
4. **This changes Alt+Tab and taskbar behavior system-wide while active.** Be explicit in the UI and in the report about exactly how grouped windows show up in Alt+Tab, Task View, and virtual desktops — don't guess, test it, and document what you found.
5. **This is not a sandboxed feature** — a bug here can make another app's window disappear, freeze, or lose its content temporarily. Every operation needs a working ungroup/restore path, and the global "Tab Groups" toggle must be able to **instantly release every reparented window back to normal** (reverse of grouping), including if AppLock itself crashes — a watchdog or safe-mode flag that un-reparents everything on the next AppLock launch after an unclean shutdown.
6. **No capture, no content reading, no remote control of grouped windows** — this is UI chrome around other windows, never anything that reads what's inside them; keep it out of `sync.md`'s command set entirely, same as Vault and the admin password.

## 3. Entry point (Others page)

- New card, order **95**: title **"Tab Groups"**, icon a stacked-tabs/window glyph, subtitle: *"Off"* / *"On — N groups open"* / *"Needs a restart to finish disabling"* (if a clean restore is in progress).
- First-run flyout: a short explainer plus the **Beta** label and the one-line honest limit: *"Works with most apps. Some apps (games, admin-elevated apps, some Store apps) can't be grouped."*

## 4. How grouping actually works (the mechanism)

- **Group container:** a lightweight, borderless **AppLock-owned host window** (WinUI 3 `Window` with the system title-bar chrome removed) that owns the tab strip (horizontal or vertical, §5) and a content area. When a window joins a group, AppLock:
  1. Records the window's original style, parent, and placement.
  2. Strips its native title bar/border styles (`WS_CAPTION`, `WS_THICKFRAME` adjusted, not fully removed, so resize-by-edge still works) — only in **"Integrate the tabs"** mode; in **"Place tabs above"** mode the child keeps its own title bar and the tab strip sits as a separate bar above it, exactly like Groupy's two modes in your screenshot.
  3. Calls `SetParent` to make it a child of the host, and positions/resizes it to fill the content area below (or beside, for vertical tabs) the tab strip.
  4. Adds a tab representing it: icon (from the window's process), title (from the window's caption, live-updated), close button.
- **Ungrouping** (closing a tab's group membership, or the panic/"disable Tab Groups" action) reverses this exactly: restore original style, `SetParent` back to the desktop, restore its last placement, and remove the tab.
- **Window tracking:** `SetWinEventHook` for foreground, move/resize, title-change (`EVENT_OBJECT_NAMECHANGE`), and destroy events on tracked top-level windows, so a tab's title/icon stay live and a tab is removed automatically (without crashing the group) if its window is closed from outside AppLock (e.g. Alt+F4, or the app itself exits).
- **Drag-to-group detection:** while the user drags a window by its title bar (own OS drag, not something AppLock intercepts), poll the cursor position against other tracked windows'/group hosts' title-bar rects; on drop, if the delay threshold (§8) is met and the target allows it, group them. This mirrors Groupy's own "only group if held above for at least 1/3 second" anti-accidental-grouping setting from your screenshot.
- **Taskbar button behavior** (per your screenshot's three options) via `ITaskbarList3`: **Show all** (default, one button per original window), **Show only active window** (hide inactive tabs' buttons while grouped), or **Show one combined button** (single button, custom icon, that cycles or shows a jump-list of tabs).

## 5. Tab appearance, including vertical tabs (the differentiator)

### 5.1 Horizontal mode (parity with Groupy/United Sets)
- **Placement:** *Place tabs above* (separate bar above the window, always compatible) or *Integrate the tabs* (tabs drawn inside the native title-bar area, only offered for windows without a custom/owner-drawn title bar — detect this instead of guessing, and silently fall back to "place tabs above" when integration isn't safe).
- **Visibility:** *Always visible* / *Show on active windows* / *Hide when maximized* / *Always hide (show on hover)* — the same four states shown in your Groupy screenshot.
- **Look:** background bar under the tabs (on/off), taller tabs (on/off), per-tab or per-group accent color (§7).

### 5.2 Vertical mode (new — not in Groupy or United Sets)
- A **resizable sidebar** (default 240px, drag to resize, collapsible to an icon-only rail like Edge's collapsed vertical tabs) docked to the **left** (default) or **right** of the group host window.
- Each tab row: app icon, title (truncated with ellipsis, full title on hover/tooltip), a close button, and a drag handle for reordering.
- **Auto-hide/pin** toggle: pinned (always visible, reserves layout space) or auto-hide (slides in on hover near the edge, like Edge's "always visible" vs. edge-hover modes) — reuse the same four-state visibility language as horizontal mode so the settings feel like one system, not two bolted together.
- **Per-group or global default:** a per-group toggle (small button on the host's frame) switches that group between horizontal and vertical without losing its tabs; a global default setting decides what new groups start as.
- **Content area offset:** the hosted child window's rect is reduced by the sidebar's width (or the horizontal bar's height) — resizing the sidebar live-resizes the child window underneath, so test this doesn't fight with apps that have their own minimum-size constraints.
- Honest limit to state in the UI: vertical tabs are an AppLock-only idea for this tool, built and tested by this project — expect more edge cases here than in the horizontal mode that mirrors two already-mature apps, and say so in the first-run flyout.

## 6. Grouping settings (General / Grouping settings)

- **Closing groups:** *The close button in a native-title-bar window closes the entire group* vs *closing an integrated tab closes the entire group* toggles, each with "hold Ctrl to close only the current window" as the override — matching your Groupy screenshot's own wording and behavior exactly, since it's a sensible, already-understood convention.
- **Manual grouping by drag and drop:** *Always group windows when moved on top of each other* / *Hold a modifier key to group* / *Off*; a **delay threshold** dropdown (Instant / Held for ~1/3 second / Held for ~1 second) to prevent accidental grouping; **"Use the entire window as a drop target"** (off by default — title-bar-only is safer and matches most users' mental model); **"Only allow windows from the same app unless Shift is held"** (off by default, since cross-app grouping is the whole point of this feature, but offered for users who group many windows of one app, like several Explorer or Notepad windows).
- **Moving and creating new tabs:** *Only allow tabs to be moved when Shift or the right mouse button is held* (off by default); middle-click-on-a-tab behavior (Nothing / Close tab); **"+ add tab" button behavior** — show a dropdown of running ungrouped windows (default, always works) vs. try to launch a new instance of the active tab's app (opt-in per-app, since "new document" vs "most recent document" behavior varies wildly by app — mirror Groupy's specific carve-out for Word/Excel defaulting to a blank document rather than the recent-files list).
- **Hotkey settings:** cycle tabs forward/back (default **Win+`** — document the OS-shortcut-collision caution from your screenshot: recommend an unused key near Escape/1, and detect and warn on a conflict with an existing AppLock or Windows hotkey rather than silently failing), rename-tab hotkey, optional Ctrl+Tab/Ctrl+Shift+Tab support **only** if the focused app doesn't already use Ctrl+Tab for its own tabs (detect common cases — browsers, IDEs — and exclude them from this binding by default), optional Ctrl+N/Ctrl+T to open a new tab **only** per-app opt-in, never global by default (too many collisions otherwise), with an explicit **exclude list** the user can edit.
- **Explorer enhancement settings** (optional, off by default on current Windows versions that already have native Explorer tabs — offer this only as a legacy/compatibility toggle): middle-click to open a folder in the current tab group and navigate up on empty space; new Explorer tabs open the same folder as the one they were split from.

## 7. Tab colors

- **Manage accent colors:** create, rename, delete named colors (a simple palette list, per your screenshot), applied per tab or per whole group.
- Color is **never the only way a state is shown** (per AppLock's existing accessibility rule elsewhere in the app) — pair it with the icon/title, not as a replacement for them.

## 8. Automatic grouping rules

- **Automatically group identical windows together** (same process + same window class) **unless they're already in another group** — opt-in toggle, off by default (it's surprising behavior for a first-time user).
- **Group newly opened windows when a modifier key is held at creation** — mirrors your screenshot's "Ctrl held whilst opening the new window" rule.
- **Saved groups:** save the current set of grouped windows (process paths + launch arguments where safely capturable, plus their tab order and color) to a small file; **double-click to relaunch** everything and re-form the group. Be honest about the limit here: this relaunches the **apps**, it does not restore unsaved documents/state inside them — say so plainly, don't imply session restore.
- **Block/allow applications:** a list of apps that can never be grouped (defaults pre-filled per §2.1: known games/exclusive-fullscreen apps, UWP apps, AppLock's own windows) and an optional **"Only allow specified applications to be grouped"** allow-list mode for a locked-down opposite configuration.
- **Custom rules:** simple per-app or per-window-title rules ("always group these two together", "never group this one") with an explicit **"Allow blank rules that group everything"** opt-in (off by default — a blank catch-all rule is powerful and easy to regret).

## 9. Settings model

```csharp
public class TabGroupsSettings
{
    public bool Enabled { get; set; }
    public TabPlacement DefaultPlacement { get; set; } = TabPlacement.Above;  // Above | Integrated
    public TabOrientation DefaultOrientation { get; set; } = TabOrientation.Horizontal; // Horizontal | Vertical
    public TabVisibility Visibility { get; set; } = TabVisibility.AlwaysVisible; // AlwaysVisible | ShowOnActive | HideWhenMaximized | AlwaysHide
    public bool BackgroundBar { get; set; } = true;
    public bool TallerTabs { get; set; }
    public TaskbarButtonMode TaskbarButtons { get; set; } = TaskbarButtonMode.ShowAll; // ShowAll | ShowActiveOnly | ShowCombined
    public int VerticalSidebarWidth { get; set; } = 240;
    public DockSide VerticalDockSide { get; set; } = DockSide.Left;
    public bool VerticalPinned { get; set; } = true;

    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.ClosesGroup; // ClosesGroup | ClosesWindowOnly
    public DragGroupMode DragGroupMode { get; set; } = DragGroupMode.Always;       // Always | ModifierKey | Off
    public DragDelay DragDelayThreshold { get; set; } = DragDelay.ThirdSecond;     // Instant | ThirdSecond | OneSecond
    public bool UseWholeWindowAsDropTarget { get; set; }
    public bool SameAppOnlyUnlessShift { get; set; }
    public bool ShiftOrRightMouseToMoveTabs { get; set; }
    public MiddleClickTabAction MiddleClickTab { get; set; } = MiddleClickTabAction.None;

    public string CycleHotkey { get; set; } = "Win+`";
    public string RenameTabHotkey { get; set; } = "Ctrl+Shift+F1";
    public bool CtrlTabSwitchesTabs { get; set; }
    public List<string> CtrlNtOptInAppIds { get; set; } = new();

    public bool AutoGroupIdenticalWindows { get; set; }
    public bool GroupNewWindowsOnModifierKey { get; set; } = true;
    public List<string> BlockedAppIds { get; set; } = new();     // pre-filled per §2.1
    public List<string> AllowedAppIdsOnly { get; set; } = new(); // used only if AllowListModeEnabled
    public bool AllowListModeEnabled { get; set; }
    public bool AllowBlankCatchAllRules { get; set; }
    public List<TabGroupRule> CustomRules { get; set; } = new();
    public List<SavedGroup> SavedGroups { get; set; } = new();
    public List<NamedTabColor> AccentColors { get; set; } = new();
}

public enum TabPlacement { Above, Integrated }
public enum TabOrientation { Horizontal, Vertical }
public enum TabVisibility { AlwaysVisible, ShowOnActive, HideWhenMaximized, AlwaysHide }
public enum TaskbarButtonMode { ShowAll, ShowActiveOnly, ShowCombined }
public enum CloseBehavior { ClosesGroup, ClosesWindowOnly }
public enum DragGroupMode { Always, ModifierKey, Off }
public enum DragDelay { Instant, ThirdSecond, OneSecond }
public enum MiddleClickTabAction { None, CloseTab }
public enum DockSide { Left, Right }

public class TabGroupRule { public string Id, Name; public List<string> AppIds; public bool AlwaysGroupTogether; public bool NeverGroup; }
public class SavedGroup { public string Id, Name; public List<SavedGroupMember> Members; public TabOrientation Orientation; }
public class SavedGroupMember { public string ProcessPath, Arguments, AccentColorId; public int TabOrder; }
public class NamedTabColor { public string Id, Name, Hex; }
```

## 10. Project structure additions

```
src/AppLock/
  Views/TabGroups/ TabGroupsPage.xaml(.cs), GroupHostWindow, HorizontalTabStrip, VerticalTabSidebar, TabColorPicker, SavedGroupsList, RulesEditor
  ViewModels/TabGroups/ TabGroupsSettingsViewModel, GroupHostViewModel, TabItemViewModel
  Services/TabGroups/
    WindowReparentingService.cs   // SetParent, style save/restore, placement math for both orientations
    WindowTrackingService.cs      // SetWinEventHook: foreground, move/resize, name-change, destroy
    DragGroupDetectionService.cs  // cursor-vs-title-bar-rect polling during a native drag, delay threshold
    TaskbarButtonService.cs       // ITaskbarList3 integration for the three button modes
    GroupPersistenceService.cs    // saved groups: serialize/relaunch
    PanicRestoreService.cs        // instant "ungroup everything", crash-safe restore-on-next-launch flag
    TabGroupRulesEngine.cs        // block/allow/custom rules, identical-window auto-grouping
  Models/TabGroups/ TabGroupsSettings.cs, TabGroupRule.cs, SavedGroup.cs, NamedTabColor.cs
docs/tabgroups-spike.md
docs/tabgroups-compatibility.md   // living list of tested apps: works / works with caveats / excluded, updated as you test
tests/AppLock.Tests/TabGroups/
```

## 11. Edge cases

- Grouped window's app crashes or is force-closed externally; last tab in a group closes (host should close or revert to a plain window, not linger empty); dragging a group between monitors with different DPI; monitor the group was on disconnects; sleep/resume with groups open; a window in a group goes full-screen/exclusive from inside the app itself (e.g. a video player's fullscreen button) — must detach cleanly rather than trap the fullscreen inside the host's content rect; AppLock itself updates/restarts while groups are open (must restore cleanly, not strand reparented windows); user runs AppLock elevated while target apps are not (and the reverse); a tab's app requests to always-on-top; multiple AppLock instances or a stuck process from an unclean previous exit found on next launch (the panic/safe-restore flag from §2.5).

## 12. Tests and manual checklist

- [ ] Group two ordinary apps (e.g. Notepad + Calculator) in both "place tabs above" and "integrate" modes
- [ ] Vertical mode: dock left and right, resize the sidebar, pin vs auto-hide, switch an existing group between horizontal and vertical without losing tabs
- [ ] Taskbar button modes: Show all / active only / combined, verified visually against the actual Windows taskbar
- [ ] Drag-to-group with each delay threshold; Shift-only cross-app exception; whole-window vs title-bar-only drop target
- [ ] Close behavior: close button closes the group vs. Ctrl-held closes only the active tab
- [ ] Hotkeys: cycle forward/back, rename, and a deliberately-conflicting hotkey shows a clear warning instead of silently failing
- [ ] Auto-group identical windows; Ctrl-at-launch auto-join; saved group relaunch (apps reopen, tabs reform, unsaved state is correctly NOT implied to be restored)
- [ ] Block list pre-fills correctly for a known game/exclusive-fullscreen app and a UWP app; allow-list-only mode restricts grouping to the specified apps
- [ ] An elevated app cannot be grouped with AppLock running non-elevated, and the failure is a clear message, not a crash
- [ ] Multi-monitor drag with mixed DPI; unplugging the active monitor; sleep/resume; all with a group open
- [ ] Force-kill a grouped app's process externally — its tab is removed cleanly, the rest of the group keeps working
- [ ] Narrator/accessibility pass on a grouped window
- [ ] The global "Disable Tab Groups" panic action instantly restores every window to normal, and an unclean-shutdown safe-restore works on the next launch
- [ ] `docs/tabgroups-compatibility.md` lists at least Explorer, Notepad, a browser, an Office app, a game, and a UWP Settings page with their actual tested result

## 13. Delivery

1. **Spike (the step most likely to reshape this spec):** build a minimal reparenting prototype — group two plain Win32 windows in both horizontal modes, then deliberately test an elevated app, a UWP app, a DirectX/fullscreen app, and an Electron app. Test both monitor-DPI-change and sleep/resume. Write real findings, not optimistic ones, into `docs/tabgroups-spike.md` and start `docs/tabgroups-compatibility.md`. Recommend, in writing, whether vertical mode should ship in v1 or wait until horizontal mode is solid.
2. **Foundation:** Tab Groups card (order 95) + page skeleton, settings model, `WindowReparentingService` + `WindowTrackingService`, horizontal "place tabs above" mode only, manual grouping via a simple command (no drag yet).
3. **Drag-to-group and closing behavior:** `DragGroupDetectionService`, delay threshold, whole-window vs title-bar drop target, same-app-only/Shift exception, close-behavior toggle with Ctrl override.
4. **Tab appearance:** integrate-into-title-bar mode (with the safe-fallback detection from §5.1), visibility states, background bar/taller tabs, tab colors.
5. **Vertical tabs (only if the spike didn't recommend deferring it):** sidebar UI, resize, pin/auto-hide, per-group orientation switch, content-area offset math.
6. **Taskbar and hotkeys:** `TaskbarButtonService` (all three modes), cycle/rename hotkeys with conflict detection, opt-in Ctrl+N/Ctrl+T per app.
7. **Rules and persistence:** block/allow lists (pre-filled defaults), custom rules, identical-window and Ctrl-at-launch auto-grouping, saved groups with relaunch.
8. **Safety and recovery:** the global panic "disable Tab Groups" action, crash-safe restore-on-next-launch, and the full edge-case pass from §11.
9. **Polish and tests:** full manual checklist (§12), accessibility/Narrator pass, finish `docs/tabgroups-compatibility.md` with a real tested-app list, and a plain-language "What might not work" section in the UI itself.

After each milestone: `dotnet build -c Release` (fix all errors and warnings), launch the app and open the Tab Groups page, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue"**. Never claim an app works with Tab Groups without actually testing it on that app, never ship without the panic/restore-everything path working, and keep this feature labeled Beta until the compatibility doc covers a real, varied set of tested apps.
