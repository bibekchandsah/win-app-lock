import { onValue, ref, type Database } from 'firebase/database';
import { describePresence, isOnline, type PresenceRecord } from './presence';
import { DEVICE_ID_PATTERN, type Envelope } from './protocol';

/** The readable part of one PC, as written by the desktop app (sync.md §7.1). */
export interface DeviceMetaRecord {
  app?: string | undefined;
  os?: string | undefined;
  platform?: string | undefined;
  createdAt?: number | undefined;
  nameEnc?: Envelope | undefined;
}

export interface DeviceRecord {
  meta?: DeviceMetaRecord | undefined;
  presence?: PresenceRecord | undefined;
}

export interface DeviceSummary {
  id: string;
  shortId: string;
  /** The decrypted name once the Sync passphrase is entered, otherwise `PC <short id>`. */
  name: string;
  nameEncrypted: boolean;
  /** True when `name` came from the sealed `meta/nameEnc` envelope. */
  nameReadable: boolean;
  app: string;
  os: string;
  platform: string;
  online: boolean;
  presenceLabel: string;
  lastSeen: number | null;
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

/**
 * Keeps only well-formed device entries: the subtree also holds lists this page does not render, and
 * a malformed entry must never break the whole dashboard.
 */
export function cleanDeviceRecords(value: unknown): Record<string, DeviceRecord> {
  const root = asObject(value);
  if (!root) return {};

  const records: Record<string, DeviceRecord> = {};

  for (const [id, raw] of Object.entries(root)) {
    if (!DEVICE_ID_PATTERN.test(id)) continue;

    const device = asObject(raw);
    if (!device) continue;

    const meta = asObject(device['meta']);
    const presence = asObject(device['presence']);

    records[id] = {
      meta: meta
        ? {
            app: typeof meta['app'] === 'string' ? meta['app'] : undefined,
            os: typeof meta['os'] === 'string' ? meta['os'] : undefined,
            platform: typeof meta['platform'] === 'string' ? meta['platform'] : undefined,
            createdAt: typeof meta['createdAt'] === 'number' ? meta['createdAt'] : undefined,
            nameEnc: asObject(meta['nameEnc']) ? (meta['nameEnc'] as unknown as Envelope) : undefined,
          }
        : undefined,
      presence: presence
        ? {
            online: typeof presence['online'] === 'boolean' ? presence['online'] : undefined,
            lastSeen: typeof presence['lastSeen'] === 'number' ? presence['lastSeen'] : undefined,
          }
        : undefined,
    };
  }

  return records;
}

/** Subscribes to the account's device list; returns the unsubscribe function. */
export function subscribeDevices(
  db: Database,
  uid: string,
  onDevices: (records: Record<string, DeviceRecord>) => void,
  onError?: (message: string) => void,
): () => void {
  return onValue(
    ref(db, `users/${uid}/devices`),
    (snapshot) => onDevices(cleanDeviceRecords(snapshot.val())),
    (error) => onError?.(error.message),
  );
}

/** Where the PC seals this PC's name, used as the envelope's associated data. */
export function deviceNamePath(uid: string, deviceId: string): string {
  return `users/${uid}/devices/${deviceId}/meta/nameEnc`;
}

/** Online PCs first, then the most recent heartbeat. */
export function toDeviceSummaries(
  records: Record<string, DeviceRecord>,
  now: number,
  names: Record<string, string> = {},
): DeviceSummary[] {
  return Object.entries(records)
    .map(([id, record]): DeviceSummary => {
      const shortId = id.slice(0, 8);
      const presence = record.presence ?? null;
      const readable = names[id] ?? '';

      return {
        id,
        shortId,
        name: readable.length > 0 ? readable : `PC ${shortId}`,
        nameEncrypted: Boolean(record.meta?.nameEnc),
        nameReadable: readable.length > 0,
        app: record.meta?.app ?? '',
        os: record.meta?.os ?? '',
        platform: record.meta?.platform ?? '',
        online: isOnline(presence, now),
        presenceLabel: describePresence(presence, now),
        lastSeen: presence?.lastSeen ?? null,
      };
    })
    .sort((a, b) => {
      if (a.online !== b.online) return a.online ? -1 : 1;
      return (b.lastSeen ?? 0) - (a.lastSeen ?? 0) || a.shortId.localeCompare(b.shortId);
    });
}
