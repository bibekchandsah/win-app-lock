import { onValue, ref, type Database } from 'firebase/database';

/**
 * The plain live state the PC writes under `users/{uid}/devices/{id}/live` (sync.md §7.1). Nothing
 * here is trusted: every field is a number or boolean, clamped to the range the rules enforce, and
 * anything malformed is dropped so one bad value cannot break the page.
 */

export const PERF_HISTORY = 30;

export interface BatteryLive {
  percent: number;
  charging: boolean;
  pluggedIn: boolean;
  saver: boolean;
  remainingMinutes?: number | undefined;
}

export interface LiveState {
  battery?: BatteryLive | undefined;
  radios?: { wifi?: boolean | undefined; bluetooth?: boolean | undefined } | undefined;
  display?: { brightness?: number | undefined; blur?: boolean | undefined } | undefined;
  audio?: { volume?: number | undefined; muted?: boolean | undefined } | undefined;
  perf?: PerfSample | undefined;
}

export interface PerfSample {
  cpu?: number | undefined;
  ram?: number | undefined;
  disk?: number | undefined;
  gpu?: number | undefined;
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function num(value: unknown, min: number, max: number): number | undefined {
  return typeof value === 'number' && Number.isFinite(value)
    ? Math.min(max, Math.max(min, value))
    : undefined;
}

function bool(value: unknown): boolean | undefined {
  return typeof value === 'boolean' ? value : undefined;
}

/** Subscribes to one device's live subtree; returns the unsubscribe function. */
export function subscribeLive(
  db: Database,
  uid: string,
  deviceId: string,
  onLive: (state: LiveState) => void,
  onError?: (message: string) => void,
): () => void {
  return onValue(
    ref(db, `users/${uid}/devices/${deviceId}/live`),
    (snapshot) => onLive(cleanLive(snapshot.val())),
    (error) => onError?.(error.message),
  );
}

export function cleanLive(value: unknown): LiveState {
  const root = asObject(value);
  if (!root) return {};

  const state: LiveState = {};

  const battery = asObject(root['battery']);
  if (battery) {
    const percent = num(battery['percent'], 0, 100);
    const charging = bool(battery['charging']);
    const pluggedIn = bool(battery['pluggedIn']);

    if (percent !== undefined && charging !== undefined && pluggedIn !== undefined) {
      state.battery = {
        percent,
        charging,
        pluggedIn,
        saver: bool(battery['saver']) ?? false,
        remainingMinutes: num(battery['remainingMinutes'], 0, 100_000),
      };
    }
  }

  const radios = asObject(root['radios']);
  if (radios) {
    const wifi = bool(radios['wifi']);
    const bluetooth = bool(radios['bluetooth']);
    if (wifi !== undefined || bluetooth !== undefined) {
      state.radios = { wifi, bluetooth };
    }
  }

  const display = asObject(root['display']);
  if (display) {
    const brightness = num(display['brightness'], 0, 100);
    const blur = bool(display['blur']);
    if (brightness !== undefined || blur !== undefined) state.display = { brightness, blur };
  }

  const audio = asObject(root['audio']);
  if (audio) {
    const volume = num(audio['volume'], 0, 100);
    const muted = bool(audio['muted']);
    if (volume !== undefined && muted !== undefined) {
      state.audio = { volume, muted };
    }
  }

  const perf = asObject(root['perf']);
  if (perf) {
    const sample: PerfSample = {
      cpu: num(perf['cpu'], 0, 100),
      ram: num(perf['ram'], 0, 100),
      disk: num(perf['disk'], 0, 100),
      gpu: num(perf['gpu'], 0, 100),
    };

    if (Object.values(sample).some((value) => value !== undefined)) state.perf = sample;
  }

  return state;
}

/** One reading per sample while the perf node updates; the newest is last. */
export function perfHistory(
  previous: readonly PerfSample[],
  next: PerfSample | null | undefined,
  limit = PERF_HISTORY,
): PerfSample[] {
  if (!next) return [];
  return [...previous, next].slice(-limit);
}

/** SVG path for a 0..100 series, drawn inside width × height with the newest value on the right. */
export function sparklinePath(
  values: readonly number[],
  width = 160,
  height = 40,
  max = 100,
): string {
  if (values.length === 0) return '';

  const safeMax = max > 0 ? max : 100;
  const step = values.length > 1 ? width / (values.length - 1) : 0;

  return values
    .map((value, index) => {
      const clamped = Math.min(safeMax, Math.max(0, Number.isFinite(value) ? value : 0));
      const x = index * step;
      const y = height - (clamped / safeMax) * height;
      return `${index === 0 ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)}`;
    })
    .join(' ');
}

/** "2 h 15 min" for the battery estimate; the desktop sends whole minutes. */
export function describeRemaining(minutes: number | undefined): string {
  if (minutes === undefined || minutes <= 0) return 'estimating';
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest} min left`;
  return rest === 0 ? `${hours} h left` : `${hours} h ${rest} min left`;
}
