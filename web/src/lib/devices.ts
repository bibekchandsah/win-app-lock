import { onValue, ref, set, type Database } from 'firebase/database';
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

/** The public IP details the PC reads from ipinfo.io (`users/{uid}/devices/{id}/ip`). */
export interface DeviceIpRecord {
  ip: string;
  city: string;
  region: string;
  country: string;
  loc: string;
  org: string;
  timezone: string;
  postal: string;
  hostname: string;
  updatedAt?: number | undefined;
}

/** The network that owns the address, from iplocate.io. */
export interface IpLocateAsn {
  asn: string;
  route: string;
  netname: string;
  name: string;
  countryCode: string;
  domain: string;
  type: string;
  rir: string;
}

/** The privacy flags that iplocate.io reports. */
export interface IpLocatePrivacy {
  isAbuser: boolean;
  isAnonymous: boolean;
  isBogon: boolean;
  isHosting: boolean;
  isIcloudRelay: boolean;
  isProxy: boolean;
  isTor: boolean;
  isVpn: boolean;
}

export interface IpLocateCompany {
  name: string;
  domain: string;
  countryCode: string;
  type: string;
}

export interface IpLocateAbuse {
  address: string;
  countryCode: string;
  email: string;
  name: string;
  network: string;
  phone: string;
}

/** The full IP details the PC reads from iplocate.io on request (`devices/{id}/ipDetails`). */
export interface DeviceIpDetails {
  ip: string;
  country: string;
  countryCode: string;
  isEu: boolean;
  city: string;
  continent: string;
  latitude: number | null;
  longitude: number | null;
  timeZone: string;
  postalCode: string;
  subdivision: string;
  currencyCode: string;
  callingCode: string;
  isAnycast: boolean;
  isSatellite: boolean;
  asn: IpLocateAsn | null;
  privacy: IpLocatePrivacy | null;
  company: IpLocateCompany | null;
  abuse: IpLocateAbuse | null;
  updatedAt: number | null;
}

export interface DeviceRecord {
  meta?: DeviceMetaRecord | undefined;
  presence?: PresenceRecord | undefined;
  ip?: DeviceIpRecord | undefined;
  ipDetails?: DeviceIpDetails | undefined;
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
  /** Public IP address of the PC, empty when the PC has not sent its IP details yet. */
  ip: string;
  /** City, region and country, for example "Mumbai, Maharashtra, IN". */
  ipLocation: string;
  /** ISP or network name from ipinfo.io. */
  ipOrg: string;
  ipTimezone: string;
  /** One line for a device card: "Mumbai, Maharashtra, IN · 49.36.10.20 · Jio". */
  ipLine: string;
  /** Full details from iplocate.io, loaded only after the user asks for them. */
  ipDetails: DeviceIpDetails | null;
}

function text(value: unknown): string {
  return typeof value === 'string' ? value.trim() : '';
}

/** Reads the plain ipinfo.io record; an entry with no IP address is dropped. */
export function cleanDeviceIp(value: unknown): DeviceIpRecord | undefined {
  const ip = asObject(value);
  if (!ip) return undefined;

  const address = text(ip['ip']);
  if (address.length === 0) return undefined;

  return {
    ip: address,
    city: text(ip['city']),
    region: text(ip['region']),
    country: text(ip['country']),
    loc: text(ip['loc']),
    org: text(ip['org']),
    timezone: text(ip['timezone']),
    postal: text(ip['postal']),
    hostname: text(ip['hostname']),
    updatedAt: typeof ip['updatedAt'] === 'number' ? ip['updatedAt'] : undefined,
  };
}

function flag(node: Record<string, unknown>, key: string): boolean {
  return node[key] === true;
}

function numberOrNull(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

/** Reads the full iplocate.io record; an entry with no IP address is dropped. */
export function cleanIpDetails(value: unknown): DeviceIpDetails | undefined {
  const node = asObject(value);
  if (!node) return undefined;

  const ip = text(node['ip']);
  if (ip.length === 0) return undefined;

  const asnNode = asObject(node['asn']);
  const privacyNode = asObject(node['privacy']);
  const companyNode = asObject(node['company']);
  const abuseNode = asObject(node['abuse']);

  return {
    ip,
    country: text(node['country']),
    countryCode: text(node['country_code']),
    isEu: flag(node, 'is_eu'),
    city: text(node['city']),
    continent: text(node['continent']),
    latitude: numberOrNull(node['latitude']),
    longitude: numberOrNull(node['longitude']),
    timeZone: text(node['time_zone']),
    postalCode: text(node['postal_code']),
    subdivision: text(node['subdivision']),
    currencyCode: text(node['currency_code']),
    callingCode: text(node['calling_code']),
    isAnycast: flag(node, 'is_anycast'),
    isSatellite: flag(node, 'is_satellite'),
    asn: asnNode
      ? {
          asn: text(asnNode['asn']),
          route: text(asnNode['route']),
          netname: text(asnNode['netname']),
          name: text(asnNode['name']),
          countryCode: text(asnNode['country_code']),
          domain: text(asnNode['domain']),
          type: text(asnNode['type']),
          rir: text(asnNode['rir']),
        }
      : null,
    privacy: privacyNode
      ? {
          isAbuser: flag(privacyNode, 'is_abuser'),
          isAnonymous: flag(privacyNode, 'is_anonymous'),
          isBogon: flag(privacyNode, 'is_bogon'),
          isHosting: flag(privacyNode, 'is_hosting'),
          isIcloudRelay: flag(privacyNode, 'is_icloud_relay'),
          isProxy: flag(privacyNode, 'is_proxy'),
          isTor: flag(privacyNode, 'is_tor'),
          isVpn: flag(privacyNode, 'is_vpn'),
        }
      : null,
    company: companyNode
      ? {
          name: text(companyNode['name']),
          domain: text(companyNode['domain']),
          countryCode: text(companyNode['country_code']),
          type: text(companyNode['type']),
        }
      : null,
    abuse: abuseNode
      ? {
          address: text(abuseNode['address']),
          countryCode: text(abuseNode['country_code']),
          email: text(abuseNode['email']),
          name: text(abuseNode['name']),
          network: text(abuseNode['network']),
          phone: text(abuseNode['phone']),
        }
      : null,
    updatedAt: numberOrNull(node['updatedAt']),
  };
}

function joinParts(parts: string[], separator: string): string {
  return parts.filter((part) => part.length > 0).join(separator);
}

/** The rows the dashboard shows under "Full details": label and value, empty values left out. */
export function describeIpDetails(details: DeviceIpDetails): Array<{ label: string; value: string }> {
  const rows: Array<{ label: string; value: string }> = [];
  const add = (label: string, value: string) => {
    if (value.length > 0) rows.push({ label, value });
  };

  add('IP address', details.ip);
  add('Country', details.countryCode ? `${details.country} (${details.countryCode})` : details.country);
  add('Place', joinParts([details.city, details.subdivision, details.continent], ', '));
  add(
    'Coordinates',
    details.latitude !== null && details.longitude !== null
      ? `${details.latitude.toFixed(4)}, ${details.longitude.toFixed(4)}`
      : '',
  );
  add('Time zone', details.timeZone);
  add('Postal code', details.postalCode);
  add('Currency', details.currencyCode);
  add('Calling code', details.callingCode);
  add(
    'Network',
    joinParts([details.asn?.asn ?? '', details.asn?.name ?? '', details.asn?.netname ?? ''], ' · '),
  );
  add('Route', details.asn?.route ?? '');
  add('Network type', details.asn?.type ?? '');
  add('Registry', details.asn?.rir ?? '');
  add('Domain', joinParts([details.asn?.domain ?? '', details.company?.domain ?? ''], ' · '));
  add('Company', joinParts([details.company?.name ?? '', details.company?.type ?? ''], ' · '));

  if (details.privacy) {
    const flags: string[] = [];
    if (details.privacy.isAbuser) flags.push('Abuser');
    if (details.privacy.isAnonymous) flags.push('Anonymous');
    if (details.privacy.isBogon) flags.push('Bogon');
    if (details.privacy.isHosting) flags.push('Hosting');
    if (details.privacy.isIcloudRelay) flags.push('iCloud relay');
    if (details.privacy.isProxy) flags.push('Proxy');
    if (details.privacy.isTor) flags.push('Tor');
    if (details.privacy.isVpn) flags.push('VPN');
    rows.push({ label: 'Privacy flags', value: flags.length > 0 ? flags.join(' · ') : 'None' });
  }

  if (details.abuse) {
    add('Abuse contact', joinParts([details.abuse.name, details.abuse.email, details.abuse.phone], ' · '));
    add('Abuse network', details.abuse.network);
    add('Abuse address', details.abuse.address);
  }

  return rows;
}

/** Asks the PC for one iplocate.io lookup; the PC writes the answer to `ipDetails`. */
export async function requestIpDetails(db: Database, uid: string, deviceId: string): Promise<void> {
  await set(ref(db, `users/${uid}/devices/${deviceId}/ipDetailsRequest`), { at: Date.now() });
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
    const ip = cleanDeviceIp(device['ip']);
    const ipDetails = cleanIpDetails(device['ipDetails']);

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
      ip,
      ipDetails,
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
      const location = record.ip
        ? [record.ip.city, record.ip.region, record.ip.country].filter(Boolean).join(', ')
        : '';
      const ipLine = record.ip
        ? [location, record.ip.ip, record.ip.org].filter(Boolean).join(' · ')
        : '';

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
        ip: record.ip?.ip ?? '',
        ipLocation: location,
        ipOrg: record.ip?.org ?? '',
        ipTimezone: record.ip?.timezone ?? '',
        ipLine,
        ipDetails: record.ipDetails ?? null,
      };
    })
    .sort((a, b) => {
      if (a.online !== b.online) return a.online ? -1 : 1;
      return (b.lastSeen ?? 0) - (a.lastSeen ?? 0) || a.shortId.localeCompare(b.shortId);
    });
}
