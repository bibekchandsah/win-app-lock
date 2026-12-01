import { initializeApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getDatabase, ServerValue } from 'firebase-admin/database';
import { logger } from 'firebase-functions';
import { HttpsError, onCall } from 'firebase-functions/v2/https';
import { onSchedule } from 'firebase-functions/v2/scheduler';
import { COMMAND_GRACE_MS, planCleanup, RESULT_TTL_MS, REVOKED_SESSION_TTL_MS, SESSION_STALE_MS } from './cleanup.js';

initializeApp();

const SESSION_ID = /^[A-Za-z0-9_-]{8,64}$/;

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
