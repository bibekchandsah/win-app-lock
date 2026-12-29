# Phase 2: Cloud Functions

Phase 2 needs a **Blaze** plan. This package ships global web sign-out, scheduled cleanup and Web Push
command alerts. The custom `role: "device"` claim is deliberately left out (see §6) because it needs a
PC sign-in migration and rule changes that cannot be verified here.

## 1. What is deployed

`firebase/functions/` is an independent TypeScript package:

| Function | Trigger | What it does |
|---|---|---|
| `revokeOtherSessions` | Callable HTTPS, signed-in owner | `revokeRefreshTokens` for the account, and marks every *other* `sessions/{id}` row with `revokedAt`. Returns `{ revoked }`. The calling tab is not marked and keeps its current ID token for up to an hour. |
| `cleanupExpired` | Scheduler, every 6 hours (UTC) | Deletes nodes past their retention window: expired commands (24 h grace), results (24 h), stale browser rows (30 days), revoked rows (7 days). At most 200 accounts and 1500 nodes per run. |
| `notifyCommandResult` | Realtime Database `onValueCreated` on `devices/{deviceId}/audit/{id}` | Sends one Web Push notification to every subscription stored on the account, then removes endpoints the push service reports as gone (404/410). Suppressed while a dashboard viewer heartbeat is fresh (60 s). |

The dashboard calls `revokeOtherSessions` from **Account & security → Sign out other browsers**, and
every open tab listens to its own session row: a tab that sees `revokedAt` signs itself out
immediately (the revoked refresh token is the enforcement; the row is the fast signal).

Without the function deployed the button still works: it stamps `revokedAt` on the other rows
itself, which the owner's own rules allow, and those tabs sign out. Only the refresh-token
revocation is missing in that case, and the note under the button says so.

The PC needs no change for sign-out: its next token refresh fails with
`TOKEN_EXPIRED`/`USER_NOT_FOUND`, and `SyncAuthService` signs out locally.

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
functions read the database URL from `FIREBASE_CONFIG`; no service-account key or database secret is
stored in this repository. The Admin SDK bypasses database rules, so the callable validates the
request itself:

- authenticated caller, `email_verified === true`
- `sessionId` optional, `[A-Za-z0-9_-]{8,64}` when present
- the uid always comes from the verified token, never from the request body

## 3. Web Push alerts

Alerts use the standard Push API + VAPID, not the Firebase Messaging SDK. That keeps the strict CSP
working (`script-src 'self'`) and lets the existing `web/public/sw.js` show the notification without a
second service worker at the same scope.

1. Generate a key pair once:

   ```bash
   npx web-push generate-vapid-keys
   ```

2. Put both keys and the VAPID subject in `firebase/functions/.env` (copied from `.env.example`;
   the file is git-ignored and is deployed with the functions). Use a `mailto:` address or an
   `https:` URL you control:

   ```
   WEB_PUSH_SUBJECT=mailto:you@example.com
   WEB_PUSH_PUBLIC_KEY=<public key>
   WEB_PUSH_PRIVATE_KEY=<private key>
   ```

   These plain function environment variables work without Secret Manager. If you prefer Secret
   Manager on Blaze, set the two keys with `firebase functions:secrets:set` and switch the
   `notifyCommandResult` handler back to `defineSecret`.

4. Put the **public** key in `web/.env.local` and rebuild:

   ```
   VITE_WEB_PUSH_PUBLIC_KEY=<public key>
   ```

5. Deploy functions and Hosting. In **Account & security → Alerts in this browser**, the user grants
   notification permission; the subscription is stored at `users/{uid}/pushSubscriptions/{id}`.

Without `WEB_PUSH_SUBJECT` or the VAPID keys, the function logs a warning and skips sending; without the
web key, the panel explains that the build is not configured. Nothing crashes and no alert is faked.

Payload policy: the notification body is `status — message` truncated to 200 characters. The message
is omitted when the result carries a sealed `secret` node, so Wi-Fi and BitLocker passwords never
reach a push service. A fresh dashboard viewer suppresses the notification, because that tab already
shows the result.

The push endpoint is a capability URL. It lives only in the owner-only account subtree, is never put
in a URL or log, and is deleted when the browser unsubscribes or the push service reports it gone.

## 4. Emulator

`npm run serve` inside `functions/` builds and starts the Functions emulator. It needs the Auth and
Database emulators for a full callable test:

```bash
cd firebase
npx firebase emulators:start --only auth,database,functions --project demo-applock
```

The web app does **not** connect to emulators (there is no `VITE_USE_EMULATORS` wiring in `web/src`),
so the callable and a real push can only be checked against a deployed project. Payload construction,
retention and subscription validation are covered by `push.test.ts` and `cleanup.test.ts` without any
emulator or push service.

## 5. Cost

- `revokeOtherSessions` runs once per click and reads one account's session rows: negligible.
- `notifyCommandResult` runs once per command result, reads one account's subscriptions, and sends at
  most 20 pushes: negligible at household scale.
- `cleanupExpired` runs 4 times a day, reads at most 200 accounts, and writes at most 1500 deletions:
  well inside the Blaze free monthly allowance. Raise `USERS_PER_RUN` only after checking the console.

## 6. Not implemented in this pass

**`role: "device"` custom claims — rejected as designed.** Firebase custom claims belong to the user,
not to a device or a session. Minting `role: "device"` for the PC would also stamp every dashboard
token for that same account on its next refresh, so rules still could not tell the PC from the web and
the claim would add no boundary. A device-specific identity means a separate Firebase account per PC
plus an ownership/ACL layer — a different architecture, not the optional milestone sync.md describes.
The PC-side revalidation and its own policy remain the enforcement.

## 7. Review items

The functions handle identity, deletion and outbound notifications, so they belong in the external
review described in `docs/threat-model.md` §9:

- confirm the callable cannot be used for another uid (it derives the uid from the token)
- confirm `revokeRefreshTokens` is called before marking rows, so a failure cannot leave a tab marked
  but still able to refresh
- confirm the cleanup paths are built from database keys, never from user input
- confirm the scheduler's per-run caps fit the project's data volume
- confirm a push payload can never contain a sealed secret, and that subscription endpoints are not
  logged
