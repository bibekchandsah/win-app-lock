/**
 * Read-only mirrors (spec features 22, 23, 27, 28 and 29). The PC encrypts each list under
 * `users/{uid}/devices/{deviceId}/data/<category>`; these parsers only see the decrypted JSON and
 * clamp every field, because a malformed list must never break the page.
 */

export interface RunningApp {
  name: string;
  exe: string;
}

export interface ProtectedApp {
  id: string;
  name: string;
  mode: string;
  process: string;
}

export interface LanDevice {
  name: string;
  ip: string;
  mac: string;
  type: string;
  lastSeen: number;
  trusted: boolean;
}

export interface PortRow {
  proto: string;
  port: number;
  app: string;
  scope: string;
}

export interface WebLists {
  allow: string[];
  block: string[];
  categories: string[];
}

const MAX_ROWS = 200;

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function text(value: unknown, max = 200): string {
  return typeof value === 'string' ? value.slice(0, max) : '';
}

function rows(value: unknown): Record<string, unknown>[] {
  if (!Array.isArray(value)) return [];

  return value
    .map(asObject)
    .filter((row): row is Record<string, unknown> => row !== null)
    .slice(0, MAX_ROWS);
}

function parseJson(json: string | null): unknown {
  if (!json) return null;

  try {
    return JSON.parse(json);
  } catch {
    return null;
  }
}

export function parseRunningApps(json: string | null): RunningApp[] {
  return rows(parseJson(json))
    .map((row) => ({ name: text(row['name'], 80), exe: text(row['exe'], 200) }))
    .filter((row) => row.name.length > 0);
}

export function parseProtectedApps(json: string | null): ProtectedApp[] {
  return rows(parseJson(json))
    .map((row) => ({
      id: text(row['id'], 64),
      name: text(row['name'], 120) || 'Protected app',
      mode: text(row['mode'], 16) || 'locked',
      process: text(row['process'], 120),
    }))
    .filter((row) => row.id.length > 0);
}

export function parseLanDevices(json: string | null): LanDevice[] {
  return rows(parseJson(json))
    .map((row) => ({
      name: text(row['name'], 80) || text(row['ip'], 45) || 'Device',
      ip: text(row['ip'], 45),
      mac: text(row['mac'], 17),
      type: text(row['type'], 24) || 'Unknown',
      lastSeen: typeof row['lastSeen'] === 'number' ? row['lastSeen'] : 0,
      trusted: row['trusted'] === true,
    }))
    .filter((row) => row.ip.length > 0 || row.mac.length > 0);
}

export function parsePorts(json: string | null): PortRow[] {
  return rows(parseJson(json))
    .map((row) => ({
      proto: (text(row['proto'], 8) || 'TCP').toUpperCase(),
      port: typeof row['port'] === 'number' ? row['port'] : 0,
      app: text(row['app'], 120),
      scope: text(row['scope'], 24),
    }))
    .filter((row) => row.port > 0)
    .sort((a, b) => a.port - b.port);
}

function domains(value: unknown): string[] {
  if (!Array.isArray(value)) return [];

  return value
    .map((entry) => text(entry, 200).trim().toLowerCase())
    .filter((entry) => entry.length > 0)
    .slice(0, MAX_ROWS);
}

export function parseWebLists(json: string | null): WebLists {
  const root = asObject(parseJson(json));

  if (!root) return { allow: [], block: [], categories: [] };

  return {
    allow: domains(root['allow']),
    block: domains(root['block']),
    categories: domains(root['categories']),
  };
}

/** "2 min ago" style caption for a last-seen stamp. */
export function describeSeen(lastSeen: number, now = Date.now()): string {
  if (!Number.isFinite(lastSeen) || lastSeen <= 0) return 'unknown';

  const minutes = Math.max(0, Math.round((now - lastSeen) / 60_000));

  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes} min ago`;

  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${hours} h ago`;

  return `${Math.round(hours / 24)} d ago`;
}
