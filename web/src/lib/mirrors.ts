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

/** The protected rules plus whether app protection is on, so the page can say if a new rule will act. */
export interface ProtectedAppsMirror {
  /** null when the PC did not report it (an older build), so the page stays quiet instead of guessing. */
  enabled: boolean | null;
  apps: ProtectedApp[];
}

export interface LanDevice {
  name: string;
  ip: string;
  mac: string;
  type: string;
  lastSeen: number;
  trusted: boolean;
}

/** The scanned devices plus whether the PC's background scanner is running. */
export interface LanDevicesMirror {
  /** null when the PC did not report it (an older build). */
  enabled: boolean | null;
  devices: LanDevice[];
}

export interface PortRow {
  proto: string;
  port: number;
  app: string;
  scope: string;
}

export interface AppTime {
  app: string;
  seconds: number;
}

export interface ScreenTimeMirror {
  /** null when the PC did not report it (an older build). */
  enabled: boolean | null;
  from: string;
  to: string;
  unlocks: number;
  apps: AppTime[];
}

export interface UsageMirror {
  days: { day: string; seconds: number }[];
}

export interface NetRule {
  id: string;
  app: string;
  blocked: boolean;
}

export interface BitLockerDrive {
  letter: string;
  label: string;
  status: string;
  protection: string;
  percent: number;
}

export interface SavedWifi {
  ssid: string;
}

export interface WebLists {
  /** null when the PC did not report it (an older build). */
  enabled: boolean | null;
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

/** A reported on/off switch: absent or malformed stays unknown rather than claiming "off". */
function state(value: unknown): boolean | null {
  return typeof value === 'boolean' ? value : null;
}

function rows(value: unknown): Record<string, unknown>[] {
  if (!Array.isArray(value)) return [];

  return value
    .map(asObject)
    .filter((row): row is Record<string, unknown> => row !== null)
    .slice(0, MAX_ROWS);
}

/** Keeps the first row of each identity so a keyed list never meets the same key twice. */
function unique<T>(items: T[], key: (item: T) => string): T[] {
  const seen = new Set<string>();
  const result: T[] = [];

  for (const item of items) {
    const id = key(item).toLowerCase();
    if (seen.has(id)) continue;
    seen.add(id);
    result.push(item);
  }

  return result;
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
  return unique(
    rows(parseJson(json))
      .map((row) => ({ name: text(row['name'], 80), exe: text(row['exe'], 200) }))
      .filter((row) => row.name.length > 0),
    (row) => row.exe || row.name,
  );
}

export function parseProtectedApps(json: string | null): ProtectedAppsMirror {
  const parsed = parseJson(json);
  const root = asObject(parsed);

  // A bare array is the older payload, which carried the rules and no protection state.
  const list = Array.isArray(parsed) ? parsed : root?.['apps'];

  return {
    enabled: state(root?.['enabled']),
    apps: unique(
      rows(list)
        .map((row) => ({
          id: text(row['id'], 64),
          name: text(row['name'], 120) || 'Protected app',
          mode: text(row['mode'], 16) || 'locked',
          process: text(row['process'], 120),
        }))
        .filter((row) => row.id.length > 0),
      (row) => row.id,
    ),
  };
}

export function parseLanDevices(json: string | null): LanDevicesMirror {
  const parsed = parseJson(json);
  const root = asObject(parsed);

  // A bare array is the older payload, which carried the devices and no scanner state.
  const list = Array.isArray(parsed) ? parsed : root?.['devices'];

  return {
    enabled: state(root?.['enabled']),
    devices: unique(
      rows(list)
        .map((row) => ({
          name: text(row['name'], 80) || text(row['ip'], 45) || 'Device',
          ip: text(row['ip'], 45),
          mac: text(row['mac'], 17),
          type: text(row['type'], 24) || 'Unknown',
          lastSeen: typeof row['lastSeen'] === 'number' ? row['lastSeen'] : 0,
          trusted: row['trusted'] === true,
        }))
        .filter((row) => row.ip.length > 0 || row.mac.length > 0),
      (row) => row.mac || row.ip,
    ),
  };
}

export function parsePorts(json: string | null): PortRow[] {
  const parsed = rows(parseJson(json))
    .map((row) => ({
      proto: (text(row['proto'], 8) || 'TCP').toUpperCase(),
      port: typeof row['port'] === 'number' ? row['port'] : 0,
      app: text(row['app'], 120),
      scope: text(row['scope'], 24),
    }))
    .filter((row) => row.port > 0)
    .sort((a, b) => a.port - b.port);

  return unique(parsed, (row) => `${row.proto}:${row.port}:${row.app}:${row.scope}`);
}

function domains(value: unknown): string[] {
  if (!Array.isArray(value)) return [];

  const parsed = value
    .map((entry) => text(entry, 200).trim().toLowerCase())
    .filter((entry) => entry.length > 0);

  return unique(parsed, (entry) => entry).slice(0, MAX_ROWS);
}

export function parseWebLists(json: string | null): WebLists {
  const root = asObject(parseJson(json));

  if (!root) return { enabled: null, allow: [], block: [], categories: [] };

  return {
    enabled: state(root['enabled']),
    allow: domains(root['allow']),
    block: domains(root['block']),
    categories: domains(root['categories']),
  };
}

/** The control switches whose state decides which single action a button offers. */
export interface ControlsMirror {
  /** null when the PC did not report it (an older build or the mirror is off). */
  keyboardEnabled: boolean | null;
  micLocked: boolean | null;
}

export function parseControls(json: string | null): ControlsMirror {
  const root = asObject(parseJson(json));

  return {
    keyboardEnabled: state(root?.['keyboardEnabled']),
    micLocked: state(root?.['micLocked']),
  };
}

export function parseBitLockerDrives(json: string | null): BitLockerDrive[] {
  return unique(
    rows(parseJson(json))
      .map((row) => ({
        letter: text(row['letter'], 4).toUpperCase(),
        label: text(row['label'], 80),
        status: text(row['status'], 24) || 'Unknown',
        protection: text(row['protection'], 24) || 'Unknown',
        percent: Math.min(100, count(row['percent'])),
      }))
      .filter((row) => row.letter.length > 0),
    (row) => row.letter,
  );
}

export function parseSavedWifi(json: string | null): SavedWifi[] {
  return unique(
    rows(parseJson(json))
      .map((row) => ({ ssid: text(row['ssid'], 32) }))
      .filter((row) => row.ssid.length > 0),
    (row) => row.ssid,
  );
}

function count(value: unknown): number {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0 ? Math.floor(value) : 0;
}

export function parseScreenTime(json: string | null): ScreenTimeMirror {
  const root = asObject(parseJson(json));

  if (!root) return { enabled: null, from: '', to: '', unlocks: 0, apps: [] };

  return {
    enabled: state(root['enabled']),
    from: text(root['from'], 10),
    to: text(root['to'], 10),
    unlocks: count(root['unlocks']),
    apps: unique(
      rows(root['apps'])
        .map((row) => ({ app: text(row['app'], 120), seconds: count(row['seconds']) }))
        .filter((row) => row.app.length > 0 && row.seconds > 0)
        .sort((a, b) => b.seconds - a.seconds),
      (row) => row.app,
    ),
  };
}

export function parseUsage(json: string | null): UsageMirror {
  const root = asObject(parseJson(json));

  if (!root) return { days: [] };

  return {
    days: unique(
      rows(root['days'])
        .map((row) => ({ day: text(row['day'], 10), seconds: count(row['seconds']) }))
        .filter((row) => row.day.length > 0),
      (row) => row.day,
    ),
  };
}

export function parseNetRules(json: string | null): NetRule[] {
  return unique(
    rows(parseJson(json))
      .map((row) => ({
        id: text(row['id'], 64),
        app: text(row['app'], 120) || 'App',
        blocked: row['blocked'] !== false,
      }))
      .filter((row) => row.id.length > 0),
    (row) => row.id,
  );
}

/** "1 h 20 min" style caption for a number of seconds. */
export function describeDuration(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds <= 0) return '0 min';
  if (seconds < 60) return '<1 min';

  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min`;

  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;

  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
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
