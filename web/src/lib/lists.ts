/**
 * The decrypted lists from milestone 7 (sync.md features 9, 14, 16 and 17). The PC sends them as an
 * envelope, so this module only parses the plaintext it gets back: every field is checked and clamped
 * because a malformed list must never break the page.
 */

export interface AudioDevice {
  id: string;
  name: string;
  volume: number;
  muted: boolean;
  isDefault: boolean;
}

export interface AudioLists {
  speakers: AudioDevice[];
  microphones: AudioDevice[];
}

export interface AppVolume {
  id: string;
  name: string;
  volume: number;
  muted: boolean;
}

export interface CameraCapture {
  url: string;
  at: number;
}

export interface MediaSession {
  id: string;
  app: string;
  title: string;
  artist: string;
  playing: boolean;
  canNext: boolean;
  canPrev: boolean;
}

const MAX_ROWS = 40;

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function text(value: unknown, max = 200): string {
  return typeof value === 'string' ? value.slice(0, max) : '';
}

function percent(value: unknown): number {
  return typeof value === 'number' && Number.isFinite(value)
    ? Math.min(100, Math.max(0, Math.round(value)))
    : 0;
}

/** Keeps the first row of each id so a keyed list never meets the same key twice. */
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

function devices(value: unknown): AudioDevice[] {
  if (!Array.isArray(value)) return [];

  const parsed = value
    .map((entry) => {
      const item = asObject(entry);
      if (!item) return null;

      const id = text(item['id']);
      if (id.length === 0) return null;

      return {
        id,
        name: text(item['name'], 120) || 'Unnamed device',
        volume: percent(item['volume']),
        muted: item['muted'] === true,
        isDefault: item['isDefault'] === true,
      };
    })
    .filter((item): item is AudioDevice => item !== null);

  return unique(parsed, (item) => item.id).slice(0, MAX_ROWS);
}

/** `{ speakers: [...], microphones: [...] }`; empty lists when the plaintext is missing or wrong. */
export function parseAudioLists(json: string | null): AudioLists {
  if (!json) return { speakers: [], microphones: [] };

  let root: Record<string, unknown> | null = null;
  try {
    root = asObject(JSON.parse(json));
  } catch {
    return { speakers: [], microphones: [] };
  }

  if (!root) return { speakers: [], microphones: [] };

  return { speakers: devices(root['speakers']), microphones: devices(root['microphones']) };
}

/** `{ apps: [{ id, name, volume, muted }] }` from the volume mixer. */
export function parseAudioApps(json: string | null): AppVolume[] {
  if (!json) return [];

  let root: Record<string, unknown> | null = null;
  try {
    root = asObject(JSON.parse(json));
  } catch {
    return [];
  }

  if (!root || !Array.isArray(root['apps'])) return [];

  const parsed = root['apps']
    .map((entry) => {
      const item = asObject(entry);
      if (!item) return null;

      const id = text(item['id'], 400);
      if (id.length === 0) return null;

      return {
        id,
        name: text(item['name'], 80) || 'App',
        volume: percent(item['volume']),
        muted: item['muted'] === true,
      };
    })
    .filter((item): item is AppVolume => item !== null);

  return unique(parsed, (item) => item.id).slice(0, MAX_ROWS);
}

/** `{ sessions: [{ id, app, title, artist, state, canNext, canPrev }] }`. */
export function parseMediaSessions(json: string | null): MediaSession[] {
  if (!json) return [];

  let root: Record<string, unknown> | null = null;
  try {
    root = asObject(JSON.parse(json));
  } catch {
    return [];
  }

  if (!root || !Array.isArray(root['sessions'])) return [];

  const parsed = root['sessions']
    .map((entry) => {
      const item = asObject(entry);
      if (!item) return null;

      const id = text(item['id']);
      if (id.length === 0) return null;

      return {
        id,
        app: text(item['app'], 80) || 'Unknown app',
        title: text(item['title'], 200),
        artist: text(item['artist'], 200),
        playing: item['state'] === 'playing',
        canNext: item['canNext'] === true,
        canPrev: item['canPrev'] === true,
      };
    })
    .filter((item): item is MediaSession => item !== null);

  return unique(parsed, (item) => item.id).slice(0, MAX_ROWS);
}

/** `{ at, mime, data }` for the last remote camera photo; only JPEG or PNG data URLs are kept. */
export function parseCameraCapture(json: string | null): CameraCapture | null {
  if (!json) return null;

  let root: Record<string, unknown> | null = null;
  try {
    root = asObject(JSON.parse(json));
  } catch {
    return null;
  }

  if (!root) return null;

  const mime = text(root['mime'], 32);
  if (mime !== 'image/jpeg' && mime !== 'image/png') return null;

  const data = root['data'];
  if (typeof data !== 'string' || data.length === 0 || data.length > 800000) return null;
  if (!/^[A-Za-z0-9+/]+={0,2}$/.test(data)) return null;

  const at = typeof root['at'] === 'number' && Number.isFinite(root['at']) ? root['at'] : 0;
  return { url: `data:${mime};base64,${data}`, at };
}

/** "Spotify — Song name" style caption for one media card. */
export function describeSession(session: MediaSession): string {
  const track = [session.title || 'Nothing playing', session.artist].filter(Boolean).join(' · ');
  return `${session.app}: ${track}`;
}
