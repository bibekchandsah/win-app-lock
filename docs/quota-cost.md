# Sync quota and cost

What the Sync add-on sends to Firebase, what it costs on the free (Spark) plan, and what has actually
been measured. Firebase's console stays the authority; the app's own counter is a convenience.

## 1. What counts

- **Uploads:** every PATCH/PUT/DELETE the PC makes (live state, presence, results, audit, content).
- **Downloads:** every REST read and every SSE frame the PC receives (commands, viewer heartbeats,
  sync content). The REST/SSE client now reports both directions to one counter, so the Sync page's
  "Data used today" is no longer upload-only.
- **Not counted:** TLS/HTTP header overhead (roughly 0.5–1 KB per request), Firebase-side storage
  accounting, and traffic from the web dashboard itself.

The counter is persisted per local day in `%APPDATA%\AppLock\sync-usage.json` and resets at local
midnight. It contains counters only, never payloads.

## 2. Measured fixed overhead

These are asserted by `tests/AppLock.Tests/Sync/SyncCostTests.cs` on this build, so they cannot drift
silently:

| Message | Size on the wire | Frequency | Cost |
|---|---|---|---|
| Presence heartbeat `{online,lastSeen}` | 46 B | 60 s | ≈ 65 KB/day |
| Audit entry (type, tier, status, at, session) | ≈ 90 B | per command | ≈ 18 KB per full 200-entry cap |
| Command result (status, message, at) | ≈ 455 B with a 400-character message | per command | ≈ 90 KB per 200 results |
| 8 KB encrypted snapshot | ≈ 11 KB (base64 + 16-byte GCM tag + envelope) | on change | ×1.34 expansion |

The upload queue is capped at 5 MB locally (`UploadQueue.MaxBytes`, oldest entries dropped), so an
offline PC cannot grow an unbounded backlog. Per-value, per-note and per-account storage caps are
200 KB / 100 KB / 20 MB (spec §7.1), all far below the Spark 1 GB storage allowance.

## 3. Traffic model

**No dashboard open** (`RequiresViewer` modules are skipped, `perf` is never sent):

- presence: 65 KB/day
- battery, radios, volume/display changes: uploaded only when the serialized snapshot differs; a
  typical day is a few dozen small writes (45–200 B each), well under 100 KB
- media, apps, mirrors, histories: not uploaded at all

Realistic idle total: **under 0.5 MB/day**, against the 5 MB/day target in spec §8.3.

**Dashboard open** (a viewer heartbeat in the last 45 s):

- `perf` every 2 s (≈ 100 B per sample): ≈ 0.7 MB/hour
- media every 3 s, audio apps/devices every 5 s, audio/display/radios every 10–15 s, mirrors every 15 s
  — each only when changed
- rule of thumb for an active dashboard: **1–3 MB/hour**, against the 15 MB/hour target

A stuck dashboard cannot flood the PC: the viewer heartbeat expires after 45 s, and unchanged
snapshots are never re-sent (the engine hashes the plaintext first).

## 4. Firebase plan

Spark limits that matter here: 100 simultaneous Realtime Database connections, 1 GB stored,
10 GB/month downloaded. Hosting and Auth have their own free quotas.

- One PC plus a few browser tabs stays far below 100 connections; both PC streams (commands, viewers)
  and the dashboard's listeners are the only ones.
- 20 MB of content per account and a 200-entry metadata audit fit the 1 GB storage allowance by
  orders of magnitude.
- The model above is below 10 GB/month for any plausible use of one household.
- **Blaze is needed only for phase 2**: Cloud Functions for push alerts, custom `device` claims,
  global session revocation and scheduled cleanup. Nothing in this milestone requires it.

## 5. What has not been measured

- No production project was used for this milestone: the numbers above are fixed overheads measured
  in tests plus the documented cadences, not a week of real console data.
- The per-request TLS/header overhead and Firebase's own accounting are not in the counter.
- Web dashboard traffic is not counted by the PC.

To get real numbers: sign in on the PC, leave it idle for 24 h, read **Sync → Data used today**, then
compare with Firebase console → Realtime Database → Usage. Do the same with a dashboard tab open for
an hour. Record both in this file before quoting costs to anyone.
