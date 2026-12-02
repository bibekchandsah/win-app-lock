import { get, onValue, ref, remove, update, type Database } from 'firebase/database';
import { getFunctions, httpsCallable } from 'firebase/functions';
import { getFirebase } from './firebase-app';
import type { AuditEntry, CommandStatus } from './protocol';

/**
 * The account-side helpers of sync.md §11.1 "Security": the list of browsers that opened this
 * dashboard, the metadata-only audit trail the PC writes, and the two destructive actions the
 * spec asks for (export everything, delete everything).
 *
 * Nothing here can read secrets: the audit node holds no payload, and the export is the account
 * subtree exactly as the database stores it, so encrypted values stay encrypted.
 */

export const SESSION_HEARTBEAT_MS = 60_000;

export interface WebSession {
  id: string;
  createdAt: number;
  lastSeen: number;
  ua: string;
  /** Set by the Cloud Function when the user signs other browsers out. */
  revokedAt: number;
}

export interface AuditRow {
  id: string;
  at: number;
  type: string;
  tier: number;
  status: string;
  session: string;
}

type Record_ = Record<string, unknown>;

function asRecord(value: unknown): Record_ | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Record_) : null;
}

function asNumber(value: unknown): number {
  return typeof value === 'number' && Number.isFinite(value) ? value : 0;
}

function asString(value: unknown, max: number): string {
  return typeof value === 'string' ? value.slice(0, max) : '';
}

/** 16 hex characters, inside the rules' `[A-Za-z0-9_-]{8,64}` session id. */
export function newWebSessionId(): string {
  const bytes = new Uint8Array(8);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
}

/**
 * Records this browser in `sessions/{sessionId}` and refreshes `lastSeen` while the tab is visible.
 * The row is deliberately kept after the tab closes: the list is how the user notices a browser
 * they do not recognise. Revoking another browser needs the `revokeOtherSessions` Cloud Function.
 */
export function startWebSession(db: Database, uid: string, sessionId = newWebSessionId()): () => void {
  const sessionRef = ref(db, `users/${uid}/sessions/${sessionId}`);
  const createdAt = Date.now();
  const ua = navigator.userAgent.slice(0, 200);
  let timer: number | undefined;
  let stopped = false;

  const beat = (): void => {
    if (stopped || document.visibilityState !== 'visible') return;

    // `update` merges, so a revocation mark written by the function is not wiped by a heartbeat.
    void update(sessionRef, { createdAt, ua, lastSeen: Date.now() }).catch(() => {
      // Offline or refused by the rules; the next beat retries and the page keeps working.
    });
  };

  beat();
  timer = window.setInterval(beat, SESSION_HEARTBEAT_MS);

  const onVisibility = (): void => {
    if (document.visibilityState === 'visible') beat();
  };

  document.addEventListener('visibilitychange', onVisibility);

  return () => {
    stopped = true;
    if (timer !== undefined) window.clearInterval(timer);
    document.removeEventListener('visibilitychange', onVisibility);
  };
}

export function subscribeWebSessions(
  db: Database,
  uid: string,
  onData: (sessions: WebSession[]) => void,
  onError: (reason: string) => void,
): () => void {
  return onValue(
    ref(db, `users/${uid}/sessions`),
    (snapshot) => onData(parseWebSessions(snapshot.val())),
    (failure) => onError(failure.message),
  );
}

/** Drops one row from the list; it does not sign that browser out. Use `revokeOtherBrowsers` for that. */
export async function forgetWebSession(db: Database, uid: string, sessionId: string): Promise<void> {
  await remove(ref(db, `users/${uid}/sessions/${sessionId}`));
}

/** True once the Cloud Function marked this row; that tab signs itself out. */
export function isSessionRevoked(session: Pick<WebSession, 'revokedAt'>): boolean {
  return session.revokedAt > 0;
}

/**
 * Revokes every other browser's refresh token through the phase-2 function and marks their session
 * rows. This tab is excluded from the marks, so it keeps its current ID token for up to an hour.
 *
 * The function only exists after phase 2 is deployed; the caller turns a failure into a clear
 * "not deployed yet" message instead of pretending the other browsers are gone.
 */
export async function revokeOtherBrowsers(sessionId: string): Promise<number> {
  const services = getFirebase();
  if (!services) throw new Error('Firebase is not configured for this build.');

  const callable = httpsCallable<{ sessionId: string }, { revoked: number }>(
    getFunctions(services.app),
    'revokeOtherSessions',
  );

  const response = await callable({ sessionId });
  const revoked = response.data?.revoked;
  return typeof revoked === 'number' && Number.isFinite(revoked) ? Math.max(0, Math.round(revoked)) : 0;
}

/**
 * Marks every other browser row as revoked without the Cloud Function.
 *
 * Each open tab watches its own row and signs itself out the moment it sees the mark, so this path
 * gives the same visible result on a project that has no functions deployed. What it cannot do is
 * invalidate the other browsers' refresh tokens: that needs the Admin SDK, so the caller says so
 * instead of claiming a full revocation.
 */
export async function markOtherSessionsRevoked(
  db: Database,
  uid: string,
  sessionId: string,
): Promise<number> {
  const sessions = ref(db, `users/${uid}/sessions`);
  const snapshot = await get(sessions);
  const marks: Record<string, number> = {};
  const stamped = Date.now();

  snapshot.forEach((child) => {
    if (child.key && child.key !== sessionId) marks[`${child.key}/revokedAt`] = stamped;
  });

  const revoked = Object.keys(marks).length;
  if (revoked > 0) await update(sessions, marks);

  return revoked;
}

export function parseWebSessions(value: unknown): WebSession[] {
  const root = asRecord(value);
  if (!root) return [];

  return Object.entries(root)
    .flatMap(([id, raw]) => {
      const node = asRecord(raw);
      if (!node) return [];

      const createdAt = asNumber(node['createdAt']);
      const ua = asString(node['ua'], 200);
      if (createdAt <= 0 || ua.length === 0) return [];

      const lastSeen = asNumber(node['lastSeen']);

      return [
        {
          id,
          createdAt,
          lastSeen: lastSeen > 0 ? lastSeen : createdAt,
          ua,
          revokedAt: asNumber(node['revokedAt']),
        },
      ];
    })
    .sort((left, right) => right.lastSeen - left.lastSeen);
}

/** "Chrome on Windows", so a row is recognisable without showing a full user-agent string. */
export function describeBrowser(ua: string): string {
  const browser = ua.includes('Edg/')
    ? 'Edge'
    : ua.includes('OPR/')
      ? 'Opera'
      : ua.includes('Firefox/')
        ? 'Firefox'
        : ua.includes('Chrome/')
          ? 'Chrome'
          : ua.includes('Safari/')
            ? 'Safari'
            : 'Browser';

  const system = ua.includes('Android')
    ? 'Android'
    : ua.includes('iPhone') || ua.includes('iPad')
      ? 'iOS'
      : ua.includes('Windows')
        ? 'Windows'
        : ua.includes('Mac OS X')
          ? 'macOS'
          : ua.includes('Linux')
            ? 'Linux'
            : 'an unknown system';

  return `${browser} on ${system}`;
}

export function subscribeAudit(
  db: Database,
  uid: string,
  deviceId: string,
  onData: (rows: AuditRow[]) => void,
  onError: (reason: string) => void,
): () => void {
  return onValue(
    ref(db, `users/${uid}/devices/${deviceId}/audit`),
    (snapshot) => onData(parseAudit(snapshot.val())),
    (failure) => onError(failure.message),
  );
}

export function parseAudit(value: unknown): AuditRow[] {
  const root = asRecord(value);
  if (!root) return [];

  return Object.entries(root)
    .flatMap(([id, raw]) => {
      const node = asRecord(raw) as (Record_ & Partial<AuditEntry>) | null;
      if (!node) return [];

      const at = asNumber(node['at']);
      const type = asString(node['type'], 40);
      if (at <= 0 || type.length === 0) return [];

      return [
        {
          id,
          at,
          type,
          tier: Math.min(3, Math.max(1, Math.round(asNumber(node['tier']) || 1))),
          status: asString(node['status'], 32),
          session: asString(node['session'], 64),
        } satisfies AuditRow,
      ];
    })
    .sort((left, right) => right.at - left.at);
}

const STATUS_LABELS: Record<CommandStatus, string> = {
  ok: 'ok',
  failed: 'failed',
  rejected: 'blocked by the PC',
  expired: 'expired',
  needs_elevation: 'needs administrator',
  needs_local_approval: 'waiting for approval on the PC',
  cancelled: 'cancelled',
};

export function describeAuditStatus(status: string): string {
  return STATUS_LABELS[status as CommandStatus] ?? status;
}

/** The audit view's own CSV, matching the PC's local export columns. */
export function auditCsv(rows: readonly AuditRow[]): string {
  const escape = (value: string): string => {
    const cleaned = value.replace(/[\r\n]+/g, ' ');
    return cleaned.includes(',') || cleaned.includes('"') ? `"${cleaned.replace(/"/g, '""')}"` : cleaned;
  };

  const lines = ['time,type,tier,status,session'];

  for (const row of [...rows].sort((left, right) => left.at - right.at)) {
    lines.push(
      [
        new Date(row.at).toISOString(),
        escape(row.type),
        String(row.tier),
        escape(row.status),
        escape(row.session),
      ].join(','),
    );
  }

  return `${lines.join('\r\n')}\r\n`;
}

/** Everything the account stores, exactly as the rules allow it to be read: encrypted stays encrypted. */
export async function exportAccountSnapshot(db: Database, uid: string): Promise<string> {
  const snapshot = await get(ref(db, `users/${uid}`));

  return JSON.stringify(
    {
      exportedAt: new Date().toISOString(),
      account: uid,
      note: 'Encrypted values stay encrypted. Only the Sync passphrase on a linked PC opens them.',
      data: snapshot.val(),
    },
    null,
    2,
  );
}

/** Removes the whole `users/{uid}` subtree: devices, mirrors, content, sessions and key slots. */
export async function deleteAccountData(db: Database, uid: string): Promise<void> {
  await remove(ref(db, `users/${uid}`));
}
