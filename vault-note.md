# Vault — Private Notes (addendum to vault.md)

This is an add-on to `vault.md`. **Read that file first — this spec assumes its architecture and reuses it exactly, it does not invent a second one.** Private Notes is a new section **inside an existing, already-unlocked vault**, not a separate feature with its own password, key, database, or encryption. If any instruction below seems to conflict with `vault.md`, `vault.md` wins — stop and ask.

## 1. What this is

A **Notes** tab inside the Vault browser (alongside the existing Files tab), for writing and keeping private Markdown notes — diary entries, API keys and recovery codes, configuration notes, reminders — fully encrypted using the vault's existing cryptography, with no new key hierarchy, no new password, and no new storage format invented from scratch.

**In scope (version 1):** create/edit/delete notes, Markdown editing with a safe native preview, autosave, tags, pin, archive, search (titles/body/tags, decrypted in memory only), sort, a sensitive-note flag, and attachments that reuse the vault's existing file pipeline.

**Not in version 1** (do not build unless asked): cloud sync, sharing/collaboration, AI processing of note content, a separate export/import format, and anything that writes decrypted note content to disk, logs, or telemetry.

## 2. How this fits the existing Vault architecture (read this before writing any code)

- **No new keys.** Notes are protected by the vault's existing **VMK** and derived keys (`vault.md` §6.1). There is no separate notes password and no separate key slot.
- **Note metadata (title, tags, timestamps, pinned/archived/sensitive flags) lives inside the vault's existing encrypted index** (`index.enc`, `vault.md` §6.3/§6.1 `index-key`). It does **not** need its own per-field encryption — the whole index is already one authenticated, encrypted blob. Add a `Notes` collection to the index model alongside the existing file/folder tree; do not create a second index file.
- **Note body content is stored as a vault file object**, through the **same `FileObjectWriter`/`FileObjectReader`/`ChunkedCryptoStream` pipeline** used for ordinary vault files (`vault.md` §6.3). A note's body is just an encrypted object in `data/`, referenced by object ID from its index entry — this is what makes autosave cheap and crash-safe for free (see §5 below), and it means **no new cryptographic code is written for this feature at all.**
- **Attachments are ordinary vault files**, added through the existing "Add files" pipeline (`vault.md` §5.1) and linked to a note by object ID. Do not build a second attachment-storage mechanism.
- **Trash, auto-lock, screen-capture exclusion, memory hygiene, and the single-writer lock all apply unchanged** (`vault.md` §6.7, §7.1–§7.5). A deleted note's index entry and body object move into the vault's existing encrypted trash with the existing retention setting — there is no separate "Notes trash."
- **Markdown preview is rendered natively (WinUI controls built from the parsed Markdown tree), never through WebView2/HTML.** This isn't just a style preference — it removes an entire class of risk (script injection, remote resource loading, unsafe link schemes) that a sanitized-HTML approach only mitigates. Use **Markdig** (MIT-licensed, actively maintained) to parse Markdown into an AST; walk the AST to build `TextBlock`/`RichTextBlock`/`Grid`/`CheckBox` trees for preview. Check whether Markdig (or any Markdown parser) is already a dependency before adding it.

## 3. Entry point and layout

- Vault browser gets a second tab next to **Files**: **Notes**. Same header/command-bar pattern as the Files tab (`vault.md` §4.4): vault name, Lock now, auto-lock countdown stay visible regardless of tab.
- **Notes sidebar filters:** All Notes, Pinned, Recent (updated in the last 7 days), Archived, and a Tags list — same `ListView`/`NavigationView` pattern already used elsewhere in the app, not a new visual language.
- **Note list** (middle pane): search box, sort dropdown (Recently updated / Recently created / A–Z / Z–A), and items showing title (or *Untitled note*), a short plaintext preview generated locally, updated time, pin indicator, tags, and a lock glyph if marked sensitive. Never show the preview text for a sensitive note; show "Sensitive note" instead.
- **Editor** (right pane, or full view on narrow windows exactly as `vault.md` §4.1's responsive rule): title field, tag editor, Edit/Preview/Split toggle, a save-status chip (**Saving… / Saved / Unable to save — Retry**), and a **⋯** menu (Pin/Unpin, Archive/Unarchive, Mark sensitive, Duplicate, Delete, Attachments).
- Reuse the existing **"This vault is encrypted…"** banner and sensitive-content handling already established for files; do not write a second privacy banner with different wording.

## 4. Data model

Add to the vault's existing index model (do not create a parallel database):

```csharp
// Lives inside the same encrypted index.enc blob as the file/folder tree.
public class NoteIndexEntry
{
    public Guid Id { get; set; }
    public string Title { get; set; }              // "" allowed; UI shows "Untitled note"
    public List<string> Tags { get; set; } = new();
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public bool IsPinned { get; set; }
    public bool IsArchived { get; set; }
    public bool IsSensitive { get; set; }
    public Guid BodyObjectId { get; set; }          // points into data/ — same object format as a vault file
    public long BodyPlaintextLength { get; set; }    // for quick list previews without a full decrypt, if cached
    public List<Guid> AttachmentObjectIds { get; set; } = new(); // ordinary vault file objects
    public int SchemaVersion { get; set; } = 1;
}
```

- Tag rules: trim whitespace, case-insensitive de-duplication, max 40 characters, no empty tags. Tags can be stored as a simple string list on each note (simplest, and perfectly fine since the whole index is already encrypted) rather than a separate Tag table — **do not build a relational tag system** unless duplication actually becomes a problem at realistic note counts (a few thousand).
- `BodyPlaintextLength` is an optional cache for showing size without decrypting; if you don't cache it, recompute from the decrypted body on demand instead of guessing.

## 5. Autosave (reusing the vault's existing atomic-write pattern)

This is the one place version 1 has to get exactly right, so follow `vault.md` §7.4's write order precisely, applied to a note body:

1. Mark the note dirty on any title/body/tag change; debounce **~800 ms** after the last keystroke (configurable later, not now).
2. On save (debounced or explicit `Ctrl+S`): encrypt the current body into a **new** file object under a temporary name (do not overwrite the existing object in place) using the existing `FileObjectWriter`.
3. Flush it, then update the in-memory index entry's `BodyObjectId` to the new object and `UpdatedAtUtc`, and write the index back using the **same atomic write-temp-then-replace sequence** `vault.md` §7.4 already defines (`index.enc.bak` kept).
4. **Only after the index write succeeds**, delete the old body object. If the index write fails, the old object is still valid and nothing is lost — this is exactly why object IDs are never reused in place.
5. Title and tag changes go through the same index update (they don't need a new body object, just a new index write).
6. Show `Saving…` during steps 2–4, `Saved` only after step 4's index write is confirmed, and `Unable to save` with a **Retry** button if any step fails — never show `Saved` speculatively, and never discard the in-memory draft on failure.
7. **Switching notes, locking the vault, or exiting AppLock** must attempt one more save first if the current note is dirty, following `vault.md`'s existing "attempt a safe save first, warn if it fails" auto-lock rule (§7.1) — do not add a second, different data-loss policy for notes.
8. Previous-revision objects are not kept and are not versioned in v1 — only the current body and the vault's regular backup (§7.3) protect against loss; say so plainly if the user asks about note history.

## 6. Markdown editing and preview

- Support headings, bold/italic, strikethrough, ordered/unordered lists, checklists, links, blockquotes, inline code, fenced code blocks, horizontal rules, and tables.
- Edit / Preview / Split view; preserve the raw Markdown source exactly when switching views (the source is the single source of truth — never round-trip through the rendered tree and back).
- Preview is built by walking the Markdig AST into native controls, per §2. **Links open only on explicit click**, through the app's existing safe link-opening mechanism (the same one used elsewhere in AppLock), never automatically and never for `javascript:`/unknown schemes. **No remote images are ever fetched automatically** — if you support image syntax at all in v1, resolve only `attachment:<id>`-style references to the note's own vault attachments, never an external URL.
- Malformed Markdown must render whatever it can rather than crash or show a blank preview.
- A small formatting toolbar (Bold, Italic, Link, Checklist, Code) plus the keyboard shortcuts in §9.

## 7. Search, filters, tags, pin, archive

- **Search** matches title, body, and tags, case-insensitively, with a short debounce, combined with the active filter/tag. It runs over **already-decrypted, in-memory note data** (the index is decrypted on unlock; bodies can be decrypted lazily and cached in memory per note as they're opened or searched, never written to disk). **No persistent search index of any kind.**
- **Filters:** All Notes, Pinned, Recent (updated within 7 days — make this a named constant, not a magic number scattered around), Archived, and per-tag.
- **Pin/unpin** toggles `IsPinned` without touching `UpdatedAtUtc` (pinning is not an edit).
- **Archive** sets `IsArchived` and removes the note from "All Notes" without deleting it; **Restore** clears the flag.
- **Delete** asks for confirmation naming the note's title (or "this untitled note"), then moves its index entry and body object into the **vault's existing trash** (`vault.md` §7.5) — same retention window, same Restore/Empty trash UI already built for files. Do not add a second trash mechanism or a different retention setting for notes.

## 8. Sensitive notes and attachments

- **Sensitive flag:** when on, hide the list preview text (show "Sensitive note" instead), exclude the note editor window from screen capture the same way vault windows already are (`vault.md` §6.7), and require the vault to be unlocked to view — which is already true for everything in the vault, so this flag only changes *within-app* preview hiding, not encryption (the content is encrypted either way, flag or not — say this plainly in the UI, matching the original idea's own instruction not to treat the flag as a substitute for encryption).
- **Attachments:** adding one calls the existing vault "Add files" flow (`vault.md` §5.1) with the resulting object ID recorded on the note's `AttachmentObjectIds`. Preview and "Open with another app" reuse the existing Secure Preview and temp-session machinery (`vault.md` §5.2/§5.3) unchanged. Deleting a note's attachment removes that object the same way deleting a vault file does (into trash, same retention). Do not write a parallel attachment viewer.

## 9. Keyboard shortcuts

`Ctrl+N` new note, `Ctrl+S` save now, `Ctrl+F` focus note search, `Ctrl+B`/`Ctrl+I` bold/italic in the editor, `Ctrl+K` link, `Esc` closes search/dismisses a transient panel, `Ctrl+Shift+P` pin/unpin — all checked against AppLock's existing global hotkeys first so nothing collides, and none of them intercepted while the user is typing somewhere a different meaning applies (e.g. `Ctrl+B` inside a non-editor text box).

## 10. States and acceptance criteria

Implement and visually verify: vault locked, no notes yet, loading, loaded, no search results, no notes for the selected filter/tag, new unsaved note, saving, saved, save failed with retry, archived, restored, deleted, decryption/integrity failure on a note body, and attachment-add failure.

- [ ] Create, edit, and reopen a note; content matches exactly after reopening
- [ ] Untitled notes show "Untitled note" in the list without that text being written into the stored title
- [ ] Autosave triggers after the debounce; manual save works; save status is always accurate and never shows "Saved" before the index write actually succeeds
- [ ] Killing the app mid-edit never leaves the vault's index/body objects in a half-written state (verify by killing the process during step 2 and step 3 of §5 and reopening)
- [ ] Switching notes, locking the vault, and exiting AppLock all attempt a save of the open note first, consistent with `vault.md`'s existing lock-time save behavior
- [ ] Tags: add, remove, rename, filter, case-insensitive de-duplication, 40-char limit, no empty tags
- [ ] Pin/unpin doesn't change `UpdatedAtUtc`; Archive/Restore work; Delete moves the note into the vault's existing trash and it's recoverable there within the retention window
- [ ] Search matches title, body, and tags; combines correctly with an active filter/tag; clears quickly
- [ ] Markdown: every listed element renders correctly in preview; switching Edit/Preview/Split never alters the stored source; a pasted `<script>` or an `![img](http://…)` remote image never executes or fetches anything; clicking a link requires an explicit click and goes through the existing safe-open path
- [ ] Marking a note sensitive hides its list preview and excludes its editor window from screen capture
- [ ] Adding, previewing, and opening an attachment reuses the existing vault file flow with no new write-to-disk path for plaintext
- [ ] Locking the vault clears all decrypted note bodies and cached search state from memory, exactly like it already clears file previews (`vault.md` §6.7)
- [ ] No note title, body, tag, or attachment content ever appears in logs, crash reports, or notifications

## 11. Project structure additions

```
src/AppLock/
  Views/Vault/ NotesTab.xaml(.cs), NoteList, NoteEditor, MarkdownPreview, TagPicker, SaveStatusChip
  ViewModels/Vault/ NotesViewModel, NoteEditorViewModel
  Services/Vault/
    NotesService.cs        // create/edit/archive/pin/restore/delete, calls VaultIndex + FileObjectWriter/Reader
    NotesSearchService.cs  // in-memory search over decrypted titles/bodies/tags, no persistence
    MarkdownService.cs     // Markdig parse + AST→native-control preview builder
  Models/Vault/ NoteIndexEntry.cs (added to the existing index model, not a new file store)
tests/AppLock.Tests/Vault/Notes/   // see §10's checklist plus autosave crash-injection tests
```

No new `Crypto/` files — `NotesService` calls the existing `FileObjectWriter`/`FileObjectReader`/`VaultIndex` directly.

## 12. Delivery

1. **Data model and index integration:** add `NoteIndexEntry` to the existing index model and migration, with unit tests for serialization round-trips inside the existing encrypted index (no UI).
2. **NotesService core:** create/read/update/delete/archive/pin wired to `VaultIndex` + the existing file-object pipeline, with the atomic autosave sequence from §5 and crash-injection tests (kill between each write step, verify no corruption and no silent data loss).
3. **Notes tab UI:** list, sidebar filters, editor skeleton (plain text first, no Markdown rendering yet), save-status chip, empty/loading states.
4. **Markdown:** Markdig integration, native AST-to-control preview renderer, Edit/Preview/Split, toolbar, safe link-opening, malformed-input handling.
5. **Tags, search, sort, sensitive flag, attachments:** wired into the existing vault file/search/screen-capture-exclusion mechanisms per §7–§8.
6. **Polish and tests:** full checklist in §10, accessibility pass (keyboard nav, screen-reader names, no color-only state), performance check with a few thousand notes and some large ones, confirm nothing new appears in logs.

After each milestone: `dotnet build -c Release` (fix all errors and warnings), launch the app, open the Vault, go to the Notes tab, report in 5 lines or fewer, commit, then **stop and wait for me to reply "continue."** Do not invent a new encryption scheme, a new key, or a new trash/retention mechanism at any point — if something in this spec seems to require one, stop and flag it instead of building it.
