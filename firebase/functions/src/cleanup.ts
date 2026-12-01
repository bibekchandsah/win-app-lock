/**
 * Pure decision helpers for the scheduled cleanup function. Keeping the "what may be deleted" rules
 * here means they can be tested without the emulator or a real database.
 *
 * The caps mirror the client-side retention in sync.md §15: commands and results are short-lived,
 * sessions are historical rows, and a revoked session is kept long enough to stay visible.
 */

export const HOUR_MS = 60 * 60 * 1000;

/** A command node is safe to delete once it expired at least this long ago. */
export const COMMAND_GRACE_MS = 24 * HOUR_MS;

/** Results are the PC's answer to a command; the dashboard only shows the newest five. */
export const RESULT_TTL_MS = 24 * HOUR_MS;

/** A browser row with no heartbeat for this long is history, not a session. */
export const SESSION_STALE_MS = 30 * 24 * HOUR_MS;

/** A revoked row stays visible for a week so the user can see what happened. */
export const REVOKED_SESSION_TTL_MS = 7 * 24 * HOUR_MS;

export interface CleanupInput {
  commands?: unknown;
  results?: unknown;
  sessions?: unknown;
  now: number;
}

export interface CleanupPlan {
  commands: string[];
  results: string[];
  sessions: string[];
}

type Record_ = Record<string, unknown>;

function asRecord(value: unknown): Record_ | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Record_) : null;
}

function asNumber(node: Record_, key: string): number {
  const value = node[key];
  return typeof value === 'number' && Number.isFinite(value) && value > 0 ? value : 0;
}

/**
 * Commands are judged by `expiresAt` (the PC refuses anything older anyway), results by `at`, and
 * sessions by `revokedAt` or the newest of `lastSeen`/`createdAt`. Unknown shapes are left alone.
 */
export function planCleanup(input: CleanupInput): CleanupPlan {
  const plan: CleanupPlan = { commands: [], results: [], sessions: [] };

  for (const [id, raw] of Object.entries(asRecord(input.commands) ?? {})) {
    const node = asRecord(raw);
    if (!node) continue;

    const expiresAt = asNumber(node, 'expiresAt');
    const createdAt = asNumber(node, 'createdAt');
    const lastActivity = expiresAt > 0 ? expiresAt : createdAt;

    if (lastActivity > 0 && lastActivity < input.now - COMMAND_GRACE_MS) plan.commands.push(id);
  }

  for (const [id, raw] of Object.entries(asRecord(input.results) ?? {})) {
    const node = asRecord(raw);
    if (!node) continue;

    const at = asNumber(node, 'at');
    if (at > 0 && at < input.now - RESULT_TTL_MS) plan.results.push(id);
  }

  for (const [id, raw] of Object.entries(asRecord(input.sessions) ?? {})) {
    const node = asRecord(raw);
    if (!node) continue;

    const revokedAt = asNumber(node, 'revokedAt');
    if (revokedAt > 0) {
      if (revokedAt < input.now - REVOKED_SESSION_TTL_MS) plan.sessions.push(id);
      continue;
    }

    const seen = Math.max(asNumber(node, 'lastSeen'), asNumber(node, 'createdAt'));
    if (seen > 0 && seen < input.now - SESSION_STALE_MS) plan.sessions.push(id);
  }

  plan.commands.sort();
  plan.results.sort();
  plan.sessions.sort();
  return plan;
}
