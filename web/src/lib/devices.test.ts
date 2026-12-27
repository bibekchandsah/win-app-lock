import { describe, expect, it } from 'vitest';
import { cleanDeviceRecords, describeIpDetails, deviceNamePath, toDeviceSummaries } from './devices';

const NOW = 1_790_000_000_000;
const ONLINE = '0123456789abcdef0123456789abcdef';
const OFFLINE = 'fedcba9876543210fedcba9876543210';

const ENVELOPE = { v: 1, n: 'AAAAAAAAAAAAAAAA', c: 'AAAA' };

function records() {
  return {
    [ONLINE]: {
      meta: { app: '1.0', os: 'Windows 11', platform: 'windows', createdAt: NOW - 5_000, nameEnc: ENVELOPE },
      presence: { online: true, lastSeen: NOW - 10_000 },
    },
    [OFFLINE]: {
      meta: { app: '1.0', os: 'Windows 10', platform: 'windows', createdAt: NOW - 90_000_000 },
      presence: { online: false, lastSeen: NOW - 3_600_000 },
    },
  };
}

describe('devices', () => {
  it('keeps only hex device ids with object values', () => {
    const cleaned = cleanDeviceRecords({
      ...records(),
      'not-a-device': { meta: {} },
      commands: 'nope',
    });

    expect(Object.keys(cleaned).sort()).toEqual([OFFLINE, ONLINE].sort());
  });

  it('tolerates a missing or malformed subtree', () => {
    expect(cleanDeviceRecords(null)).toEqual({});
    expect(cleanDeviceRecords('oops')).toEqual({});
    expect(cleanDeviceRecords({ [ONLINE]: 42 })).toEqual({});
  });

  it('lists the online PC first and labels each heartbeat', () => {
    const summaries = toDeviceSummaries(cleanDeviceRecords(records()), NOW);

    expect(summaries.map((device) => device.id)).toEqual([ONLINE, OFFLINE]);
    expect(summaries[0].online).toBe(true);
    expect(summaries[0].presenceLabel).toBe('Online now');
    expect(summaries[1].online).toBe(false);
    expect(summaries[1].presenceLabel).toBe('Offline · last seen 1 h ago');
  });

  it('marks a device whose name is still encrypted and hides the ciphertext', () => {
    const summaries = toDeviceSummaries(cleanDeviceRecords(records()), NOW);

    expect(summaries[0].nameEncrypted).toBe(true);
    expect(summaries[0].nameReadable).toBe(false);
    expect(summaries[0].name).toBe(`PC ${ONLINE.slice(0, 8)}`);
    expect(summaries[0].name).not.toContain('AAAA');
    expect(summaries[0].os).toBe('Windows 11');
  });

  it('shows the name the unlocked data key opened', () => {
    const summaries = toDeviceSummaries(cleanDeviceRecords(records()), NOW, { [ONLINE]: 'DESKTOP-4F2K' });

    expect(summaries[0].name).toBe('DESKTOP-4F2K');
    expect(summaries[0].nameReadable).toBe(true);
    expect(summaries[1].nameReadable).toBe(false);
    expect(summaries[1].name).toBe(`PC ${OFFLINE.slice(0, 8)}`);
  });

  it('binds the sealed name to the path the PC used', () => {
    expect(deviceNamePath('uid-1', ONLINE)).toBe(`users/uid-1/devices/${ONLINE}/meta/nameEnc`);
  });

  it('falls back to an unnamed PC and never crashes on partial metadata', () => {
    const summaries = toDeviceSummaries(cleanDeviceRecords({ [OFFLINE]: { presence: {} } }), NOW);

    expect(summaries).toHaveLength(1);
    expect(summaries[0].nameEncrypted).toBe(false);
    expect(summaries[0].app).toBe('');
    expect(summaries[0].presenceLabel).toBe('Not seen yet');
  });

  it('shows the public IP details the PC sent', () => {
    const summaries = toDeviceSummaries(
      cleanDeviceRecords({
        [ONLINE]: {
          presence: { online: true, lastSeen: NOW },
          ip: {
            ip: '49.36.10.20',
            city: 'Mumbai',
            region: 'Maharashtra',
            country: 'IN',
            org: 'Jio',
            timezone: 'Asia/Kolkata',
          },
        },
        [OFFLINE]: { presence: { online: false, lastSeen: NOW - 3_600_000 }, ip: { ip: '' } },
      }),
      NOW,
    );

    expect(summaries[0].ip).toBe('49.36.10.20');
    expect(summaries[0].ipLocation).toBe('Mumbai, Maharashtra, IN');
    expect(summaries[0].ipOrg).toBe('Jio');
    expect(summaries[0].ipTimezone).toBe('Asia/Kolkata');
    expect(summaries[0].ipLine).toBe('Mumbai, Maharashtra, IN · 49.36.10.20 · Jio');

    // A record with no IP address is ignored, so the card stays clean.
    expect(summaries[1].ip).toBe('');
    expect(summaries[1].ipLine).toBe('');
  });

  it('reads the full iplocate.io details and lists them as rows', () => {
    const summaries = toDeviceSummaries(
      cleanDeviceRecords({
        [ONLINE]: {
          presence: { online: true, lastSeen: NOW },
          ipDetails: {
            ip: '27.34.111.208',
            country: 'Nepal',
            country_code: 'NP',
            is_eu: false,
            city: 'Kathmandu',
            continent: 'Asia',
            latitude: 27.70169,
            longitude: 85.3206,
            time_zone: 'Asia/Kathmandu',
            postal_code: null,
            subdivision: 'Bagmati Province',
            currency_code: 'NPR',
            calling_code: '977',
            is_anycast: false,
            is_satellite: false,
            asn: {
              asn: 'AS17501',
              route: '27.34.0.0/17',
              netname: 'WLINK-NEPAL-AS-AP',
              name: 'WorldLink Communications',
              country_code: 'NP',
              domain: 'worldlink.com.np',
              type: 'isp',
              rir: 'APNIC',
            },
            privacy: { is_abuser: true, is_vpn: false },
            company: { name: 'Dynamic allocation', domain: 'worldlink.com.np', type: 'isp' },
            abuse: { email: 'abuse@worldlink.com.np', network: '27.34.111.0 - 27.34.111.255' },
            updatedAt: NOW - 1_000,
          },
        },
      }),
      NOW,
    );

    const details = summaries[0].ipDetails;
    expect(details?.ip).toBe('27.34.111.208');
    expect(details?.postalCode).toBe('');
    expect(details?.asn?.netname).toBe('WLINK-NEPAL-AS-AP');
    expect(details?.privacy?.isAbuser).toBe(true);
    expect(details?.privacy?.isVpn).toBe(false);
    expect(details?.updatedAt).toBe(NOW - 1_000);

    const rows = describeIpDetails(details!);
    const value = (label: string) => rows.find((row) => row.label === label)?.value;
    expect(value('Country')).toBe('Nepal (NP)');
    expect(value('Place')).toBe('Kathmandu, Bagmati Province, Asia');
    expect(value('Network')).toBe('AS17501 · WorldLink Communications · WLINK-NEPAL-AS-AP');
    expect(value('Privacy flags')).toBe(
      'Abuser: Yes · Anonymous: No · Bogon: No · Hosting: No · iCloud relay: No · Proxy: No · Tor: No · VPN: No',
    );
    expect(value('Abuse contact')).toBe('abuse@worldlink.com.np');

    // No details yet stays null.
    expect(toDeviceSummaries(cleanDeviceRecords({ [OFFLINE]: { presence: {} } }), NOW)[0].ipDetails).toBeNull();
  });
});
