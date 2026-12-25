# Log Page — Activity & Screenshot Logging Implementation Specification

> **Project:** AppLock  
> **Platform:** C# / .NET 8 / WinUI 3  
> **Architecture:** Existing MVVM architecture with CommunityToolkit.Mvvm  
> **Implementation rule:** Extend the existing Log page and reuse existing project services. Do not create a separate application or duplicate existing infrastructure.

---

## 1. Instructions to the AI coding agent

Before changing code:

1. Inspect the complete solution structure and identify the existing Log page, its ViewModel, navigation registration, settings models, storage services, and styles.
2. Read `instructions.md` and the existing project specifications. In particular, follow the conventions in `sync.md` if it is part of this solution.
3. Inspect **PC Checker → Hardware Test → Keyboard & Mouse**. Identify the existing keyboard event detection implementation and determine whether its event source can be reused safely.
4. Inspect existing screenshot, active-window detection, notification/toast, Island, theme, and protected-settings implementations. Reuse them where appropriate.
5. Preserve the existing page layout, navigation, naming conventions, theme resources, and MVVM patterns. Add the requested functionality to the current page instead of replacing the page with a new design.
6. Do not invent class names or assume that a service exists. Confirm actual project symbols before referencing them.
7. Implement in small, buildable milestones. Do not break or rewrite unrelated AppLock features.

If a referenced service or capability does not exist, create a small interface and implementation that follows the existing architecture.

## 2. Feature overview

Implement an opt-in activity logging feature on the existing **Log page**.

The page should let the local Windows user:

- Start, pause, resume, and stop an activity logging session.
- View permitted keyboard event metadata.
- View active-window activity entries.
- View timestamps and organize activity chronologically.
- Capture screenshots manually.
- Enable automatic screenshot capture using a selectable interval.
- Browse, preview, and delete saved screenshots.
- Search and filter local logs.
- Configure storage, retention, and screenshot settings.
- Export selected logs when requested.

The feature is intended for transparent activity history on the user's own PC. It is not a covert surveillance or remote keylogging feature.

### Important collection boundary

The logger must never record arbitrary text typed into other applications.

It may record:
- Explicitly supported special-key names, such as `Enter`, `Tab`, `Esc`, `Backspace`, `Delete`, arrow keys, and function keys.
- Allow-listed shortcut identifiers, such as `Ctrl+Shift+S`, when the event can be identified without recording arbitrary text.
- Approved active-window metadata, subject to the user's settings.
- Screenshot images captured under the user's explicit capture settings.
- Characters typed into other applications.
- Full text from WhatsApp, browsers, email, documents, chat applications, or other windows.
- Passwords, PINs, authentication codes, clipboard contents, or form values.
- Raw global key-down/key-up streams that could reconstruct arbitrary typed text.
- Secure desktop, Windows sign-in, lock-screen, or password-entry content.

---

## 3. Existing keyboard detection integration

### Source

Reuse the functionality from:

`PC Checker → Hardware Test → Keyboard & Mouse`

The AI agent must inspect how the hardware test detects pressed keys and identify reusable event models, services, or native Windows APIs.

### Integration requirements

1. Prefer sharing an existing keyboard event source or extracting a reusable abstraction from the hardware test.
2. Do not duplicate low-level keyboard detection code if a suitable implementation already exists.
3. Keep hardware testing behavior unchanged.
4. The Log page must subscribe only while its logging session is active and unsubscribe when stopped.
5. If the existing hardware test reports printable characters, discard those values in the logging pipeline before they reach storage.


### Example permitted key-event entries

```text
[2026-01-21 06:16:09] - Active Window: Search
----------------
2026-01-21 06:16:16: note

[2026-01-20 20:49:24] - Active Window: Milliku Cantik ☺️- WhatsApp
----------------
2026-01-20 21:50:24: how was ur exam
aapan easy sudah exo[Backspace]pose paper 
[Enter] [Left-Ctrl] [Tab] [Backspace] [F1] [Left Arrow] [Right Arrow]
```

The list of supported special keys should include, when available:

- Left-Ctrl, Right-Ctrl
- Left-Alt, Right-Alt
- Left-Shift, Right-Shift
- Tab, CapsLock, Esc
- Backspace, Enter, Delete
- PrtSc, ScrollLock, NumLock
- Insert, Home, End
- PageUp, PageDown
- F1 through F12
- Left Arrow, Right Arrow, Up Arrow, Down Arrow
- Windows key, represented as metadata only

Use consistent display labels. Avoid duplicate key-down events caused by key repeat; define and test a sensible repeat/debounce policy.

### Shortcut metadata

Where reliable, record a known shortcut as one event:

```text
[2026-01-21 06:16:30] [Ctrl+Shift+S]
```

Only support an explicit allow-list of shortcut identifiers. Never save arbitrary key combinations or printable key sequences.

---

## 4. Active-window activity

The Log page may display the active application's window metadata when the user explicitly enables this category.

Example presentation:

```text
[2026-01-21 06:16:09] - Active Window: Search
----------------
[2026-01-20 20:49:24] - Active Window: WhatsApp
```

### Requirements

- Record a window-change event rather than writing an identical window title repeatedly.
- Store the timestamp in UTC and display it in the user's local time.
- Debounce rapid focus changes.
- Provide a setting to disable active-window metadata collection.
- Avoid collecting window titles from protected or sensitive applications where feasible.
- Keep this data local by default.
- Do not send active-window history to Firebase or a remote dashboard unless a separate, explicit future consent and security review authorizes that category.

Suggested event:

```json
{
  "timestampUtc": "2026-01-21T00:31:09.000Z",
  "eventType": "active_window_changed",
  "window": {
    "application": "WhatsApp",
    "title": "WhatsApp"
  }
}
```

---

## 5. Screenshot capture

### 5.1 Manual screenshot

Provide a **Capture screenshot** action on the Log page.

When clicked:

1. Capture the permitted display using the existing screenshot service if one exists.
2. Save the image in the configured screenshot directory.
3. Record a `screenshot_saved` metadata event.
4. Refresh the screenshot list.
5. Show a success or failure toast using the existing shared toast service.

### 5.2 Automatic screenshot intervals

Provide a selector for the following intervals:

| Option | Interval |
|---|---:|
| 5 seconds | 5,000 ms |
| 10 seconds | 10,000 ms |
| 30 seconds | 30,000 ms |
| 1 minute | 60,000 ms |
| 5 minutes | 300,000 ms |
| 10 minutes | 600,000 ms |
| Custom | User-defined |

The selector should display readable labels rather than raw milliseconds.

Example:

```text
Automatic screenshot

Interval: [ 30 seconds ▼ ]

[ ] Enable automatic screenshots
```

For Custom:
- Show a numeric duration input.
- Allow a clearly defined minimum and maximum.
- Validate the value before enabling capture.
- Display the resulting interval in a readable format.
- Do not accept zero, negative, or invalid values.

Use an asynchronous, cancellable scheduling mechanism. Do not block the UI thread or create multiple concurrent screenshot timers.

### 5.3 Capture controls

Provide:

- Start automatic capture
- Pause automatic capture
- Resume automatic capture
- Stop automatic capture
- Capture now

The capture indicator must remain visible while automatic capture is active.

When the user stops the logging session, automatic screenshot capture must also stop unless the user explicitly chose a separate capture session.

### 5.4 Screenshot privacy

- Do not capture the, sign-in screen, lock screen.
- Provide an immediate pause/stop control.
- Do not upload screenshots automatically.
- Keep screenshot capture local by default.
- Clearly explain that screenshots may contain personal information.

### 5.5 Screenshot filename

Use a sortable timestamp:

```text
yyyy-MM-dd_HH-mm-ss-fff.png
```

Example:

```text
2026-01-21_06-16-09-125.png
```

Use milliseconds or a unique suffix to prevent filename collisions.

---

## 6. Log page UI

Inspect the actual existing page first. Preserve its established visual language and extend it with the following functional areas. Adapt layout to existing controls rather than forcing an unrelated redesign.

### 6.1 Session header

Display:

- Page title: `Log`
- Current status: `Stopped`, `Recording`, or `Paused`
- Session start time
- Session duration
- Start / Pause / Resume / Stop controls

Example:

```text
Log
Activity history and screenshots

Status: Recording
Started: 06:16:09
Duration: 00:12:45

[Pause] [Stop] [Capture screenshot]
```

Do not show `Recording` if only one category is enabled; display the actual active categories.

### 6.2 Activity timeline

Show a chronological timeline grouped by date.

Example:

```text
21 January 2026

06:16:09  Active Window
          Search

06:16:16  Special Key
          Enter

06:16:18  Special Key
          Left-Ctrl

06:16:30  Shortcut
          Ctrl+Shift+S

06:17:00  Screenshot
          screenshot_2026-01-21_06-17-00.png
```

Each item should have:
- Timestamp
- Event type
- Human-readable event description
- Optional associated screenshot thumbnail
- Context menu for supported actions, such as deleting an entry or opening its screenshot

Do not display or store typed text.

### 6.3 Screenshots section

Provide a screenshot gallery with:
- Thumbnail
- Capture timestamp
- Filename
- Preview action
- Delete action
- Optional multi-select deletion
- Empty state when no screenshots exist

Use lazy loading or virtualization for large collections.

### 6.4 Filters and search

Provide filters for:
- All activity
- Active-window changes
- Special keys
- Shortcuts
- Screenshots
- Date range

Search may match permitted stored metadata only. It must not search arbitrary text typed by the user because such text must not be collected.

### 6.5 Settings section

Provide controls for:

- Enable activity logging
- Enable active-window metadata
- Enable special-key metadata
- Enable screenshot capture
- Screenshot interval
- Custom interval
- Storage location
- Retention period
- Clear local logs
- Clear screenshots
- Export logs

Use the existing AppLock settings UI conventions and theme resources.

---

## 7. Storage layout

Use the existing AppLock application data directory and storage conventions. Do not create an unrelated directory under the repository or user Documents folder unless the user explicitly selects it.

Suggested layout:

```text
<AppData>/
└── Logs/
    ├── settings.json
    ├── activity/
    │   ├── 2026-01-20.jsonl
    │   └── 2026-01-21.jsonl
    └── screenshots/
        ├── 2026-01-20/
        │   └── 2026-01-20_20-49-24-125.png
        └── 2026-01-21/
            └── 2026-01-21_06-16-09-125.png
```

Use the existing protected settings mechanism for sensitive configuration. Do not store credentials or secrets in log files.

### 7.1 Activity log format

Use JSON Lines (`.jsonl`), one JSON object per line.

Example:

```json
{"timestampUtc":"2026-01-21T00:31:09.000Z","eventType":"active_window_changed","application":"Search","windowTitle":"Search"}
{"timestampUtc":"2026-01-21T00:31:16.000Z","eventType":"special_key","key":"Enter"}
{"timestampUtc":"2026-01-21T00:31:18.000Z","eventType":"special_key","key":"Left-Ctrl"}
{"timestampUtc":"2026-01-21T00:31:30.000Z","eventType":"shortcut","shortcut":"Ctrl+Shift+S"}
{"timestampUtc":"2026-01-21T00:32:00.000Z","eventType":"screenshot_saved","fileName":"2026-01-21_06-32-00-125.png"}
```

Use a versioned schema. Add a `schemaVersion` field to newly written events if compatible with the project's existing serialization conventions.

### 7.2 Storage behavior

- Append events asynchronously.
- Use a single coordinated writer to prevent concurrent write corruption.
- Flush periodically and on graceful stop.
- Rotate by date and optionally by a configurable file-size limit.
- Recover gracefully from an incomplete final JSONL line.
- Never let logging exceptions crash the application.
- Do not log screenshot image data into JSONL.

---

## 8. Retention and cleanup

Provide retention options:

- 10 days
- 20 days
- 30 days
- Custom number of days
- Never automatically delete

Requirements:

1. Default retention must be clearly shown to the user.
2. Cleanup must only touch files inside the configured Log directory.
3. Validate normalized paths before deleting anything.
4. Do not follow arbitrary external paths or delete files outside the application-owned directory.
5. Delete expired activity files and screenshots consistently.
6. Report cleanup errors without crashing.
7. Provide a manual **Clear all logs** action with confirmation.
8. Make clear that deleting local logs does not delete any separately exported copy.

---

## 9. Data model

Follow existing project naming and serialization conventions. The following is a conceptual model, not a requirement to duplicate existing classes.

```csharp
public enum LogEventType
{
    ActiveWindowChanged,
    SpecialKey,
    Shortcut,
    ScreenshotSaved,
    SessionStarted,
    SessionPaused,
    SessionResumed,
    SessionStopped,
    RetentionCleanup
}

public sealed class ActivityLogEntry
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset TimestampUtc { get; set; }
    public LogEventType EventType { get; set; }

    // Only permitted metadata. Never store typed text.
    public string? Application { get; set; }
    public string? WindowTitle { get; set; }
    public string? Key { get; set; }
    public string? Shortcut { get; set; }
    public string? ScreenshotFileName { get; set; }
}
```

Validate events before writing them. In particular, reject any event containing a raw typed-character or text-content field.

Suggested settings:

```csharp
public sealed class LogSettings
{
    public bool ActivityLoggingEnabled { get; set; }
    public bool ActiveWindowLoggingEnabled { get; set; }
    public bool SpecialKeyLoggingEnabled { get; set; }

    public bool AutomaticScreenshotsEnabled { get; set; }
    public int ScreenshotIntervalSeconds { get; set; } = 60;

    public int RetentionDays { get; set; } = 10;
    public bool AutomaticCleanupEnabled { get; set; } = true;

    public string? CustomStoragePath { get; set; }
}
```

Merge or migrate these settings into the existing settings model if the project already has an appropriate shared model. Do not introduce duplicate settings files unnecessarily.

---

## 10. Recommended service boundaries

Reuse existing services first. Create only missing abstractions.

Potential responsibilities:

| Component | Responsibility |
|---|---|
| `LogService` | Session lifecycle and coordination |
| `ActivityLogWriter` | Append and rotate JSONL files |
| `KeyboardMetadataService` | Adapt approved special-key/shortcut events from PC Checker |
| `ActiveWindowService` | Read permitted active-window metadata |
| `ScreenshotService` | Manual and scheduled screenshots |
| `ScreenshotScheduler` | Cancellable interval scheduling |
| `LogStorageService` | Paths, file operations, and validation |
| `LogRetentionService` | Safe age-based cleanup |
| `LogExportService` | User-requested export |
| `LogSettings` | User preferences |

These names are suggestions. Follow the actual project architecture and avoid creating a second implementation of a service that already exists.

### Lifecycle

```text
User starts logging
       |
       v
Check consent and selected categories
       |
       v
Start selected metadata event sources
       |
       +------> Active-window metadata (if enabled)
       |
       +------> Special-key metadata (if enabled)
       |
       +------> Screenshot scheduler (if enabled)
       |
       v
Validate event metadata
       |
       v
Write JSONL / save image locally
       |
       v
Update the Log page
       |
       v
Pause / Resume / Stop and release resources
```

All event subscriptions and scheduled tasks must be disposed or cancelled on stop and application shutdown.

---

## 11. MVVM and WinUI implementation

- Use the existing CommunityToolkit.Mvvm conventions.
- Keep file I/O and screenshot work off the UI thread.
- Use `ObservableCollection` or the project's existing collection pattern for timeline updates.
- Use `IAsyncRelayCommand` for asynchronous operations where appropriate.
- Use cancellation tokens for session stop, scheduler cancellation, and page disposal.
- Avoid `async void` except where required by a framework event handler.
- Prevent duplicate Start operations and overlapping screenshot captures.
- Ensure UI updates are dispatched safely to the UI thread.
- Follow the existing Light / Dark / System theme behavior.
- Reuse shared toast and confirmation dialogs.
- Keep the page responsive when the log contains thousands of entries.

Do not add a new global keyboard hook if the existing PC Checker service can provide the required safe metadata. Do not subscribe to global input merely to collect printable characters.

---

## 12. Privacy, security, and consent

Before first use, explain:

- Which event categories are collected.
- That screenshots can contain sensitive information.
- Where local files are stored.
- The selected retention period.
- Whether any export or upload is enabled.

Defaults:

| Feature | Default |
|---|---|
| Activity logging | Off |
| Active-window metadata | Off |
| Special-key metadata | Off |
| Automatic screenshots | Off |
| Screenshot interval | 3 minute |
| Remote upload | Off |
| Retention | 10 days |
| Active capture indicator | Always on while capturing |

Additional requirements:

- The user must be able to pause and stop immediately.
- Do not sync activity logs or screenshots through the existing Sync feature by default.
- Do not add a remote command that silently enables logging or screenshot capture.
- Do not expose logs or screenshots to another account or device without a separate explicit consent and security review.

---

## 13. Error handling

Handle these conditions:

- Storage path missing or inaccessible.
- Insufficient disk space.
- JSONL write failure.
- Screenshot capture failure.
- Screenshot filename collision.
- Invalid custom interval.
- Invalid retention value.
- Duplicate session start.
- Cancellation while screenshot capture is running.
- Page navigation while logging is active.
- Application shutdown while data is being written.
- Existing log file with an older schema.
- Corrupted or partially written JSONL file.

Show clear errors using the existing custom noification/toast/dialog service. Preserve already-written data wherever possible.

---

## 14. Testing requirements

### Unit tests

- JSONL serialization and deserialization.
- Timestamp conversion and local display.
- Special-key allow-list validation.
- Printable-text rejection.
- Shortcut allow-list validation.
- Active-window change deduplication.
- Screenshot filename uniqueness.
- Custom interval validation.
- Retention cutoff calculation.
- Path traversal and deletion-boundary protection.
- Log rotation and recovery from an incomplete final line.

### Integration tests

- Start, pause, resume, and stop.
- Keyboard metadata subscription and unsubscription.
- Confirm PC Checker hardware test still works.
- Manual screenshot capture.
- Automatic screenshot interval selection.
- Custom interval capture.
- No overlapping screenshot operations.
- Application shutdown cancels scheduled capture safely.
- Filtering and date grouping.
- Deleting selected screenshots.
- Exporting selected log records.

### Manual acceptance checklist

- [ ] Existing Log page is extended rather than unnecessarily replaced.
- [ ] Existing navigation and theme behavior remain correct.
- [ ] PC Checker keyboard detection is reused where possible.
- [ ] Hardware test still functions normally.
- [ ] Printable text is never persisted.
- [ ] Special keys display with consistent names.
- [ ] Active-window changes are timestamped and deduplicated.
- [ ] Manual screenshot works.
- [ ] 5-second interval works.
- [ ] 10-second interval works.
- [ ] 30-second interval works.
- [ ] 1-minute interval works.
- [ ] 5-minute interval works.
- [ ] 10-minute interval works.
- [ ] Custom interval validates and works.
- [ ] Pause and resume work without creating duplicate schedulers.
- [ ] Stop cancels all event subscriptions and scheduled tasks.
- [ ] Timeline updates without freezing the UI.
- [ ] Screenshots can be previewed and deleted.
- [ ] Retention cleanup only deletes files inside the Log directory.
- [ ] No remote upload occurs by default.
- [ ] A visible indicator is shown while logging or screenshot capture is active.
- [ ] No unrelated AppLock feature regresses.

---

## 15. Implementation milestones

Implement one milestone at a time.

### Milestone 1 — Inspect and integrate the existing page

- Inspect the current Log page, ViewModel, navigation, settings, and services.
- Inspect PC Checker → Hardware Test → Keyboard & Mouse.
- Report the reusable keyboard detection source and screenshot implementation, if any.
- Add the Log page controls and view-model state without changing unrelated pages.
- Build the solution.

### Milestone 2 — Local activity storage

- Implement or reuse the JSONL writer.
- Add session lifecycle.
- Add special-key metadata with printable-text rejection.
- Add active-window metadata as an opt-in category.
- Add date grouping and timeline rendering.
- Build and test.

### Milestone 3 — Screenshot capture

- Add manual screenshot capture.
- Add interval selector: 5 seconds, 10 seconds, 30 seconds, 1 minute, 5 minutes, 10 minutes, Custom.
- Implement a cancellable scheduler.
- Add gallery, preview, and delete actions.
- Build and test.

### Milestone 4 — Retention and export

- Add retention settings and cleanup.
- Add safe clear-all confirmation.
- Add user-requested export.
- Build and test.

### Milestone 5 — Final verification

- Run the acceptance checklist.
- Verify theme behavior and UI responsiveness.
- Confirm all event subscriptions and scheduled tasks are cleaned up.
- Report modified files, tests, build status, and known limitations.

After each milestone, provide a concise report and stop for review before proceeding to the next milestone.

## 16. Final instructions

The existing application is the source of truth for layout, naming, navigation, architecture, and reusable services.

Do not:
- Replace the existing Log page with an unrelated design.
- Duplicate PC Checker keyboard detection without inspecting it first.
- Add covert background capture.
- Enable screenshot capture or logging by default.
- Upload local logs or screenshots automatically.
- Claim that a screenshot was captured or a log was saved unless the operation succeeded.

The final result should feel like a native, integrated AppLock feature—not a separate utility bolted onto the application.
