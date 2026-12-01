# Phase 2: Cloud Functions

Phase 2 needs a **Blaze** plan. Two functions are implemented here; the rest of the phase-2 list is
deliberately not shipped yet (see §5) because it needs credentials and devices this repository cannot
supply or test.

## 1. What is deployed

`firebase/functions/` is an independent TypeScript package:

| Function | Trigger | What it does |
|---|---|---|
| `revokeOtherSessions` | Callable HTTPS, signed-in owner | `revokeRefreshTokens` for the account, and marks every *other* `sessions/{id}` row with `revokedAt`. Returns `{ revoked }`. The calling tab is not marked and keeps its current ID token for up to an hour. |
| `cleanupExpired` | Scheduler, every 6 hours (UTC) | Deletes nodes past their retention window: expired commands (24 h grace), results (24 h), stale browser rows (30 days), revoked rows (7 days). At most 200 accounts and 1500 nodes per run. |

The dashboard calls `revokeOtherSessions` from **Account & security → Sign out other browsers**, and
every open tab listens to its own session row: a tab that sees `revokedAt` signs itself out
immediately (the revoked refresh token is the enforcement; the row is the fast signal).

The PC needs no change: its next token refresh fails with `TOKEN_EXPIRED`/`USER_NOT_FOUND`, and
`SyncAuthService` signs out locally.

## 2. Deploy

```bash
cd firebase/functions
npm install
npm run build
npm test

cd ..
npx firebase login
npx firebase use <your-project>
npx firebase deploy --only functions
```

`firebase.json` registers the `functions` codebase (`nodejs20`) and an emulator port (`5001`). The
function reads the database URL from `FIREBASE_CONFIG`; no service-account key or database secret is
stored in this repository. The Admin SDK bypasses database rules, so the callable validates the
request itself:

- authenticated caller, `email_verified === true`
- `sessionId` optional, `[A-Za-z0-9_-]{8,64}` when present
- the uid always comes from the verified token, never from the request body

## 3. Emulator

`npm run serve` inside `functions/` builds and starts the Functions emulator. It needs the Auth and
Database emulators for a full callable test:

```bash
cd firebase
npx firebase emulators:start --only auth,database,functions --project demo-applock
```

The web app does **not** connect to emulators (there is no `VITE_USE_EMULATORS` wiring in `web/src`),
so the button is tested against a deployed project only. The retention logic is covered by
`firebase/functions/src/cleanup.test.ts` without any emulator.

## 4. Cost

- `revokeOtherSessions` runs once per click and reads one account's session rows: negligible.
- `cleanupExpired` runs 4 times a day, reads at most 200 accounts, and writes at most 1500 deletions:
  well inside the Blaze free monthly allowance. Raise `USERS_PER_RUN` only after checking the console.

## 5. Not implemented in this pass

1. **FCM push alerts.** Needs a VAPID key pair, a local `firebase-messaging-sw.js` (the CSP forbids
   loading the Firebase worker from gstatic), token storage and lifecycle, and a real phone to verify
   delivery. Shipping it untested would be worse than leaving it out.
2. **`role: "device"` custom claims.** Requires the PC to exchange a custom token at link time and the
   rules to separate device writes from dashboard writes, plus a migration for already-linked PCs.
   That is its own milestone, not a toggle.

Both are tracked in `docs/release-checks.md`; until then the honest fallbacks are the account password
(global sign-out is now real) and the PC's own policy.

## 6. Review items

The functions handle identity and deletion, so they belong in the external review described in
`docs/threat-model.md` §9:

- confirm the callable cannot be used for another uid (it derives the uid from the token)
- confirm `revokeRefreshTokens` is called before marking rows, so a failure cannot leave a tab marked
  but still able to refresh
- confirm the cleanup paths are built from database keys, never from user input
- confirm the scheduler's per-run caps fit the project's data volume
