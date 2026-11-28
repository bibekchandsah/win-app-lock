/**
 * Presence rules from sync.md §8.1: the web treats a device as offline when its last heartbeat is
 * older than 150 s. The PC writes `{online, lastSeen}` with a server timestamp, so a wrong local
 * clock cannot make a device look alive.
 */

export const OFFLINE_AFTER_MS = 150_000;

export interface PresenceRecord {
  online?: boolean | undefined;
  lastSeen?: number | undefined;
}

/** True only for a fresh heartbeat that is not explicitly offline. */
export function isOnline(presence: PresenceRecord | null | undefined, now: number): boolean {
  if (!presence || typeof presence.lastSeen !== 'number' || !Number.isFinite(presence.lastSeen)) return false;
  if (presence.online === false) return false;

  // A heartbeat slightly in the future comes from a skewed server sample; it is still "now".
  const age = now - presence.lastSeen;
  return age <= OFFLINE_AFTER_MS && age >= -60_000;
}

/** Short, human label for the last heartbeat. */
export function describeLastSeen(lastSeen: number | null | undefined, now: number): string {
  if (typeof lastSeen !== 'number' || !Number.isFinite(lastSeen) || lastSeen <= 0) return 'never seen';

  const age = Math.max(0, now - lastSeen);
  const minutes = Math.floor(age / 60_000);

  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes} min ago`;

  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ago`;

  const days = Math.floor(hours / 24);
  return days === 1 ? 'yesterday' : `${days} days ago`;
}

/** What the device card shows: online, offline with last seen, or never linked. */
export function describePresence(presence: PresenceRecord | null | undefined, now: number): string {
  if (!presence || typeof presence.lastSeen !== 'number') return 'Not seen yet';

  return isOnline(presence, now)
    ? 'Online now'
    : `Offline · last seen ${describeLastSeen(presence.lastSeen, now)}`;
}
