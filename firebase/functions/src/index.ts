import { initializeApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getDatabase, ServerValue } from 'firebase-admin/database';
import { logger } from 'firebase-functions';
import { onValueCreated } from 'firebase-functions/v2/database';
import { HttpsError, onCall } from 'firebase-functions/v2/https';
import { defineSecret } from 'firebase-functions/params';
import { onSchedule } from 'firebase-functions/v2/scheduler';
import webpush from 'web-push';
import { COMMAND_GRACE_MS, planCleanup, RESULT_TTL_MS, REVOKED_SESSION_TTL_MS, SESSION_STALE_MS } from './cleanup.js';
import { commandNotification, parsePushRows } from './push.js';

initializeApp();

const SESSION_ID = /^[A-Za-z0-9_-]{8,64}$/;

const pushPublicKey = defineSecret('WEB_PUSH_PUBLIC_KEY');
const pushPrivateKey = defineSecret('WEB_PUSH_PRIVATE_KEY');

/** The scheduled function reads at most this many accounts per run, to bound its runtime and cost. */
const USERS_PER_RUN = 200;

/** One run deletes at most this many nodes, whatever the account size. */
const MAX_UPDATES_PER_RUN = 1500;

/**
 * Signs out every other browser that opened the dashboard for this account.
 *
 * `revokeRefreshTokens` invalidates every refresh token immediately; marking the other session rows
 * lets those tabs notice and sign out without waiting for their ID token to expire. The tab that
 * called the function is left unmarked, and keeps its current ID token for up to an hour.
 */
export const revokeOtherSessions = onCall(async (request) => {
  const auth = request.auth;

  if (!auth) throw new HttpsError('unauthenticated', 'Sign in first.');
  if (auth.token.email_verified !== true) {
    throw new HttpsError('permission-denied', 'Verify your email address first.');
  }

  const data = (request.data ?? {}) as { sessionId?: unknown };
  const sessionId = typeof data.sessionId === 'string' ? data.sessionId : '';

  if (sessionId.length > 0 && !SESSION_ID.test(sessionId)) {
    throw new HttpsError('invalid-argument', 'That session id is not valid.');
  }

  await getAuth().revokeRefreshTokens(auth.uid);

  const sessions = getDatabase().ref(`users/${auth.uid}/sessions`);
  const snapshot = await sessions.get();
  const marked: Record<string, unknown> = {};

  snapshot.forEach((child) => {
    if (child.key !== sessionId) marked[`${child.key}/revokedAt`] = ServerValue.TIMESTAMP;
  });

  const revoked = Object.keys(marked).length;
  if (revoked > 0) await sessions.update(marked);

  logger.info('revoked other web sessions', { uid: auth.uid, revoked });
  return { revoked };
});

// ---------------------------------------------------------------- push alerts

/**
 * Sends one Web Push notification per finished command, to the browsers the user opted in on.
 *
 * The audit node is the trigger because it carries the command type and status and is written after
 * the result. A dashboard tab that is watching the PC already shows the result, so a fresh viewer
 * heartbeat suppresses the notification. Payloads are metadata only; a result that carries a sealed
 * secret (Wi-Fi/BitLocker passwords) never contributes its message text.
 */
export const notifyCommandResult = onValueCreated(
  {
    ref: '/users/{uid}/devices/{deviceId}/audit/{id}',
    region: 'us-central1',
    secrets: [pushPublicKey, pushPrivateKey],
    memory: '256MiB',
    maxInstances: 5,
  },
  async (event) => {
    const audit = event.data.val() as { type?: unknown; status?: unknown } | null;
    if (!audit) return;

    const type = typeof audit.type === 'string' ? audit.type : '';
    const status = typeof audit.status === 'string' ? audit.status : '';
    if (type.length === 0 || status.length === 0) return;

    const { uid, deviceId, id } = event.params;
    const db = getDatabase();

    // Someone is looking at this PC right now; the dashboard already shows the answer.
    const viewersNode = (await db.ref(`users/${uid}/devices/${deviceId}/viewers`).get()).val();
    const viewers = typeof viewersNode === 'object' && viewersNode !== null ? Object.values(viewersNode) : [];
    const now = Date.now();
    const watched = viewers.some((viewer) => {
      if (typeof viewer !== 'object' || viewer === null) return false;
      const ts = (viewer as { ts?: unknown }).ts;
      return typeof ts === 'number' && ts > now - 60_000;
    });
    if (watched) return;

    const subscriptions = parsePushRows((await db.ref(`users/${uid}/pushSubscriptions`).get()).val());
    if (subscriptions.length === 0) return;

    const subject = process.env.WEB_PUSH_SUBJECT ?? '';
    const publicKey = pushPublicKey.value();
    const privateKey = pushPrivateKey.value();

    if (subject.length === 0 || publicKey.length === 0 || privateKey.length === 0) {
      logger.warn('push: WEB_PUSH_SUBJECT or the VAPID secrets are not set; skipping');
      return;
    }

    webpush.setVapidDetails(subject, publicKey, privateKey);

    const result = (await db.ref(`users/${uid}/devices/${deviceId}/results/${id}`).get()).val() as {
      message?: unknown;
      secret?: unknown;
    } | null;

    const message = result && !result.secret && typeof result.message === 'string' ? result.message : '';
    const payload = JSON.stringify(commandNotification({ type, status, message, cmdId: id }));

    await Promise.all(
      subscriptions.map(async (row) => {
        try {
          await webpush.sendNotification(
            { endpoint: row.endpoint, keys: { p256dh: row.p256dh, auth: row.auth } },
            payload,
            { TTL: 12 * 60 * 60, urgency: 'normal' },
          );
        } catch (error) {
          const code =
            typeof error === 'object' && error !== null && 'statusCode' in error
              ? Number((error as { statusCode?: unknown }).statusCode)
              : 0;

          // The browser unsubscribed or the endpoint expired; drop the row instead of retrying forever.
          if (code === 404 || code === 410) {
            await db.ref(`users/${uid}/pushSubscriptions/${row.id}`).remove();
            return;
          }

          logger.warn('push: send failed', { code });
        }
      }),
    );

    logger.info('push: command alert sent', { uid, count: subscriptions.length });
  },
);

/**
 * Deletes nodes that are past their retention window: expired commands, answers the dashboard no
 * longer shows, stale browser rows and revoked rows older than a week.
 *
 * Commands and results are written by the PC, sessions by the dashboard. Only metadata is removed;
 * no encrypted content is touched. The database instance comes from FIREBASE_CONFIG, so nothing
 * secret lives here.
 */
export const cleanupExpired = onSchedule(
  { schedule: 'every 6 hours', timeZone: 'UTC', timeoutSeconds: 300, memory: '256MiB' },
  async () => {
    const db = getDatabase();
    const now = Date.now();
    const updates: Record<string, null> = {};

    const usersSnapshot = await db.ref('users').orderByKey().limitToFirst(USERS_PER_RUN).get();
    const users: { uid: string; snapshot: typeof usersSnapshot }[] = [];

    usersSnapshot.forEach((child) => {
      if (child.key) users.push({ uid: child.key, snapshot: child });
    });

    const add = (path: string): void => {
      if (Object.keys(updates).length < MAX_UPDATES_PER_RUN) updates[path] = null;
    };

    for (const { uid, snapshot } of users) {
      if (Object.keys(updates).length >= MAX_UPDATES_PER_RUN) break;

      const sessions = planCleanup({ now, sessions: snapshot.child('sessions').val() });
      for (const id of sessions.sessions) add(`users/${uid}/sessions/${id}`);

      const devices: string[] = [];
      snapshot.child('devices').forEach((device) => {
        if (device.key) devices.push(device.key);
      });

      for (const deviceId of devices) {
        if (Object.keys(updates).length >= MAX_UPDATES_PER_RUN) break;

        const device = snapshot.child('devices').child(deviceId);
        const plan = planCleanup({
          now,
          commands: device.child('commands').val(),
          results: device.child('results').val(),
        });

        for (const id of plan.commands) add(`users/${uid}/devices/${deviceId}/commands/${id}`);
        for (const id of plan.results) add(`users/${uid}/devices/${deviceId}/results/${id}`);
      }
    }

    const count = Object.keys(updates).length;
    if (count === 0) {
      logger.info('cleanup: nothing to delete');
      return;
    }

    await db.ref().update(updates);
    logger.info('cleanup: deleted nodes', {
      count,
      commandGraceHours: COMMAND_GRACE_MS / 3_600_000,
      resultHours: RESULT_TTL_MS / 3_600_000,
      staleSessionDays: SESSION_STALE_MS / 86_400_000,
      revokedSessionDays: REVOKED_SESSION_TTL_MS / 86_400_000,
    });
  },
);
