import { onValue, ref, set, type Database } from 'firebase/database';
import { computeCommandProof, type CanonicalValue } from './crypto';
import type { CommandEnvelope, CommandResult, CommandStatus, CommandTier } from './protocol';

/**
 * Commands from the dashboard (sync.md §5.5 and §11). The browser only writes a well-formed envelope;
 * the PC re-validates every field, checks its own policy and decides the tier, so nothing here can
 * grant a permission. A command expires in 60 seconds, so a PC that wakes up late does not act on an
 * old click.
 */

export const COMMAND_LIFETIME_MS = 60_000;
export const MAX_PAYLOAD_BYTES = 8192;

const COMMAND_TYPES = {
  'power.lock': 'Lock',
  'power.unlock': 'Unlock PC',
  'power.sleep': 'Sleep',
  'power.restart': 'Restart',
  'power.shutdown': 'Shut down',
  'power.cancel': 'Cancel restart',
  'power.batterySaver.set': 'Battery saver',
  'display.brightness.set': 'Brightness',
  'display.blur.set': 'Blur overlay',
  'audio.render.setVolume': 'Volume',
  'audio.render.setDefault': 'Default speakers',
  'audio.ring': 'Ring PC',
  'radio.wifi.set': 'Wi-Fi',
  'radio.bluetooth.set': 'Bluetooth',
  'schedule.wifi.set': 'Wi-Fi schedule',
  'input.keyboard.set': 'Keyboard',
  'audio.capture.mute': 'Microphone mute',
  'audio.capture.lock': 'Microphone lock',
  'audio.capture.setDefault': 'Default microphone',
  'audio.capture.setVolume': 'Microphone volume',
  'audio.render.mute': 'Speaker mute',
  'audio.app.setVolume': 'App volume',
  'audio.app.mute': 'App mute',
  'camera.brightness.set': 'Camera brightness',
  'camera.capture': 'Capture photo',
  'media.play': 'Play',
  'media.pause': 'Pause',
  'media.next': 'Next track',
  'media.prev': 'Previous track',
  'clipboard.set': 'Send text to clipboard',
  'clipboard.items.set': 'Clipboard history size',
  'remote.dnd.set': 'Remote notifications DND',
  'protected.lock': 'Protect app',
  'protected.add': 'Add protected app',
  'protected.remove': 'Unprotect app',
  'web.block.add': 'Block website',
  'web.block.remove': 'Unblock website',
  'web.allow.add': 'Always allow website',
  'web.allow.remove': 'Remove allowed website',
  'web.category.set': 'Website category',
  'bitlocker.lock': 'Lock drive',
  'bitlocker.unlock': 'Unlock drive',
  'wifi.password.get': 'Read Wi-Fi password',
  'window.focus': 'Focus window',
  'window.maximize': 'Maximize window',
  'window.minimize': 'Minimize window',
  'window.close': 'Close window',
} as const;

export type CommandType = keyof typeof COMMAND_TYPES;

/** One window of the Wi-Fi schedule; the PC evaluates these itself, so they work offline. */
export interface WifiScheduleWindow {
  days: boolean[];
  offTime: string;
  onTime: string;
}

/** A sealed value, such as a drive password, before it is handed to the PC. */
export interface CommandEnvelopeValue {
  v: number;
  n: string;
  c: string;
}

export type CommandPayloadValue =
  | string
  | number
  | boolean
  | boolean[]
  | WifiScheduleWindow[]
  | CommandEnvelopeValue;
export type CommandPayload = Record<string, CommandPayloadValue>;

export interface CommandRequest {
  type: CommandType;
  payload?: Record<string, CommandPayloadValue> | undefined;
  tier?: CommandTier | undefined;
}

const BASE64 = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';

/** Manual base64 so this module works the same in the browser and in the Node test runner. */
function toBase64(bytes: Uint8Array): string {
  let output = '';

  for (let i = 0; i < bytes.length; i += 3) {
    const first = bytes[i] ?? 0;
    const second = bytes[i + 1];
    const third = bytes[i + 2];

    output += BASE64[first >> 2];
    output += BASE64[((first & 0x03) << 4) | ((second ?? 0) >> 4)];
    output += second === undefined ? '=' : BASE64[((second & 0x0f) << 2) | ((third ?? 0) >> 6)];
    output += third === undefined ? '=' : BASE64[third & 0x3f];
  }

  return output;
}

function randomBytes(length: number): Uint8Array {
  const bytes = new Uint8Array(length);
  crypto.getRandomValues(bytes);
  return bytes;
}

export function newCommandId(): string {
  return toBase64(randomBytes(16)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

/** 12 random bytes as 16 base64 characters, the shape the database rules require. */
export function newNonce(): string {
  return toBase64(randomBytes(12));
}

export function newSessionId(): string {
  return toBase64(randomBytes(9)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

/** Builds the envelope exactly as the rules and the PC expect it. */
export function buildCommand(
  request: CommandRequest,
  now = Date.now(),
  session = newSessionId(),
): CommandEnvelope {
  const payload = JSON.stringify(request.payload ?? {});

  if (new TextEncoder().encode(payload).length > MAX_PAYLOAD_BYTES) {
    throw new Error('The command payload is too large.');
  }

  return {
    type: request.type,
    payload,
    createdAt: now,
    expiresAt: now + COMMAND_LIFETIME_MS,
    nonce: newNonce(),
    tier: request.tier ?? 1,
    session,
    status: 'pending',
  };
}

/** Writes one command and returns its id, so the page can follow the matching result. */
export async function sendCommand(
  db: Database,
  uid: string,
  deviceId: string,
  request: CommandRequest,
  now = Date.now(),
): Promise<string> {
  const cmdId = newCommandId();
  const command = buildCommand(request, now);

  await set(ref(db, `users/${uid}/devices/${deviceId}/commands/${cmdId}`), command);
  return cmdId;
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

const STATUSES: readonly CommandStatus[] = [
  'ok',
  'failed',
  'rejected',
  'expired',
  'needs_elevation',
  'needs_local_approval',
  'cancelled',
];

/** Keeps only the result entries the page can render; a malformed node is dropped, never trusted. */
export function cleanResults(value: unknown): Record<string, CommandResult> {
  const root = asObject(value);
  if (!root) return {};

  const results: Record<string, CommandResult> = {};

  for (const [cmdId, raw] of Object.entries(root)) {
    const entry = asObject(raw);
    if (!entry) continue;

    const status = entry['status'];
    const at = entry['at'];

    if (typeof status !== 'string' || !STATUSES.includes(status as CommandStatus)) continue;
    if (typeof at !== 'number' || !Number.isFinite(at) || at <= 0) continue;

    const result: CommandResult = { status: status as CommandStatus, at };
    if (typeof entry['message'] === 'string') result.message = entry['message'].slice(0, 400);

    const secret = asObject(entry['secret']);
    if (
      secret &&
      secret['v'] === 1 &&
      typeof secret['n'] === 'string' &&
      secret['n'].length === 16 &&
      typeof secret['c'] === 'string' &&
      secret['c'].length > 0 &&
      secret['c'].length <= 8192
    ) {
      result.secret = { v: 1, n: secret['n'], c: secret['c'] };
    }

    results[cmdId] = result;
  }

  return results;
}

/** Subscribes to one device's command results; returns the unsubscribe function. */
export function subscribeResults(
  db: Database,
  uid: string,
  deviceId: string,
  onResults: (results: Record<string, CommandResult>) => void,
  onError?: (message: string) => void,
): () => void {
  return onValue(
    ref(db, `users/${uid}/devices/${deviceId}/results`),
    (snapshot) => onResults(cleanResults(snapshot.val())),
    (error) => onError?.(error.message),
  );
}

export function commandLabel(type: string): string {
  return COMMAND_TYPES[type as CommandType] ?? type;
}

/**
 * The tier this command needs, mirroring the PC's shipped minimums. The risky direction of a switch
 * (unmute, unlock) costs a proof, so the tier depends on the payload as well as the type.
 */
export function requiredTier(type: CommandType, payload?: CommandPayload): CommandTier {
  if (
    type === 'power.unlock' ||
    type === 'power.restart' ||
    type === 'power.shutdown' ||
    type === 'protected.remove' ||
    type === 'web.block.remove' ||
    type === 'web.allow.add' ||
    type === 'web.category.set' ||
    type === 'bitlocker.unlock' ||
    type === 'wifi.password.get' ||
    type === 'camera.capture'
  ) {
    return 3;
  }

  if (
    type === 'radio.wifi.set' ||
    type === 'radio.bluetooth.set' ||
    type === 'schedule.wifi.set' ||
    type === 'input.keyboard.set' ||
    type === 'audio.render.setDefault' ||
    type === 'audio.ring' ||
    type === 'audio.capture.setDefault' ||
    type === 'clipboard.set' ||
    type === 'protected.lock' ||
    type === 'protected.add' ||
    type === 'web.block.add' ||
    type === 'web.allow.remove' ||
    type === 'bitlocker.lock' ||
    type === 'clipboard.items.set' ||
    type === 'window.close'
  ) {
    return 2;
  }

  if (payload?.['muted'] === false || payload?.['locked'] === false) return 2;

  return 1;
}

/** True when the click needs the passphrase-owning key before the PC would accept it. */
export function needsPassphrase(type: CommandType): boolean {
  return requiredTier(type) > 1;
}

/** A single-window schedule request; an empty array clears it. */
export function wifiSchedulePayload(windows: WifiScheduleWindow[]): Record<string, CommandPayloadValue> {
  return { blocks: windows };
}

/** How fresh a T3 passphrase entry must be; the PC checks the same window. */
export const STEP_UP_WINDOW_MS = 5 * 60 * 1000;

/**
 * The timestamp a T3 proof may claim, or null when the entry is missing or older than five minutes.
 * The PC cannot verify when the passphrase was really entered, so the dashboard has to be honest:
 * it sends the time of the actual unlock, not "now".
 */
export function stepUpTimestamp(
  tier: CommandTier,
  unlockedAt: number | null | undefined,
  now: number,
): number | null {
  if (tier !== 3) return null;
  if (typeof unlockedAt !== 'number' || !Number.isFinite(unlockedAt)) return null;
  if (unlockedAt > now || now - unlockedAt > STEP_UP_WINDOW_MS) return null;
  return unlockedAt;
}

/**
 * Writes one command with the proof the PC's tier requires (sync.md §5.5). The proof is an HMAC over the
 * canonical command with the `cmd-v1` key, so a tier-2 or tier-3 command cannot be sent without the
 * passphrase having been entered in this tab.
 *
 * A tier-3 command must pass the `unlockedAt` time of a recent passphrase entry; otherwise it is
 * refused here instead of pretending a step-up happened.
 */
export async function sendSignedCommand(
  db: Database,
  uid: string,
  deviceId: string,
  request: CommandRequest,
  commandKey?: Uint8Array | undefined,
  now = Date.now(),
  options?: { stepUpAt?: number | null },
): Promise<string> {
  const tier = request.tier ?? requiredTier(request.type, request.payload);
  const cmdId = newCommandId();
  const command = buildCommand({ ...request, tier }, now);

  if (tier >= 2) {
    if (!commandKey) {
      throw new Error('Enter the Sync passphrase on this dashboard before sending this command.');
    }

    const payload = JSON.parse(command.payload) as CanonicalValue;
    const stepUpAt = stepUpTimestamp(tier, options?.stepUpAt, now);

    if (tier === 3 && stepUpAt === null) {
      throw new Error('Enter the Sync passphrase again before sending this command.');
    }

    command.proof = await computeCommandProof(commandKey, {
      deviceId,
      cmdId,
      type: command.type,
      payload,
      expiresAt: command.expiresAt,
      nonce: command.nonce,
      tier,
      stepUpAt,
    });

    if (stepUpAt !== null) command.stepUpAt = stepUpAt;
  }

  await set(ref(db, `users/${uid}/devices/${deviceId}/commands/${cmdId}`), command);
  return cmdId;
}

/** A short, honest sentence for each status the PC can report. */
export function describeResult(result: CommandResult): string {
  switch (result.status) {
    case 'ok':
      return result.message ?? 'Done.';
    case 'failed':
      return result.message ?? 'The PC could not do it.';
    case 'rejected':
      return result.message ?? "Blocked by this PC's remote-control settings.";
    case 'expired':
      return 'The command expired before the PC picked it up.';
    case 'needs_elevation':
      return 'The PC must run AppLock as administrator for this.';
    case 'needs_local_approval':
      return 'Waiting for someone at the PC to approve it.';
    case 'cancelled':
      return 'Cancelled on the PC.';
    default:
      return 'Waiting for the PC…';
  }
}
