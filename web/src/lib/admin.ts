import type { Database } from 'firebase/database';
import type { SessionUser } from './auth';

/** Must match the admin emails in firebase/database.rules.json. */
export const ADMIN_EMAILS: readonly string[] = ['bibeksha48@gmail.com', 'bibekchandsah@gmail.com'];

const UID_PATTERN = /^[A-Za-z0-9_-]{1,128}$/;

/** True for a signed-in account with a verified email that is on the admin list. */
export function isAdminUser(user: SessionUser | null | undefined): boolean {
  if (!user || !user.emailVerified) return false;
  const email = user.email.trim().toLowerCase();
  return ADMIN_EMAILS.includes(email);
}

/** Trims the text typed in the UID box. */
export function normalizeAdminUid(value: string): string {
  return (value ?? '').trim();
}

/** Firebase UIDs use letters, digits, - and _ only. */
export function isValidUid(value: string): boolean {
  return UID_PATTERN.test(value);
}

/**
 * Lists the user ids under `users` with the REST shallow read, so the page does not download
 * every user's data. The admin read rule on `users` allows this only for admin accounts.
 */
export async function listUserIds(db: Database, idToken: string): Promise<string[]> {
  const databaseUrl = String(db.app.options.databaseURL ?? '').trim().replace(/\/+$/, '');
  if (!databaseUrl) throw new Error('The database URL is missing from the Firebase config.');
  if (!idToken) throw new Error('Sign in again to list users.');

  let response: Response;
  try {
    response = await fetch(`${databaseUrl}/users.json?shallow=true&auth=${encodeURIComponent(idToken)}`, {
      headers: { accept: 'application/json' },
    });
  } catch {
    throw new Error('Could not reach Firebase. Check your connection and try again.');
  }

  const text = await response.text();
  let data: unknown = null;
  if (text.trim().length > 0) {
    try {
      data = JSON.parse(text);
    } catch {
      data = null;
    }
  }

  if (!response.ok) {
    if (response.status === 401 || response.status === 403) {
      throw new Error('Only an admin account can list users.');
    }
    const reason =
      typeof data === 'object' &&
      data !== null &&
      typeof (data as { error?: unknown }).error === 'string'
        ? (data as { error: string }).error
        : '';
    throw new Error(reason ? `Could not list users: ${reason}` : `Could not list users (HTTP ${response.status}).`);
  }

  if (data === null) return [];
  if (typeof data !== 'object' || Array.isArray(data)) {
    throw new Error('Firebase returned an unexpected user list.');
  }

  return Object.keys(data as Record<string, unknown>)
    .map((id) => id.trim())
    .filter((id) => id.length > 0)
    .sort();
}
