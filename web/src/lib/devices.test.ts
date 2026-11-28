import { describe, expect, it } from 'vitest';
import { cleanDeviceRecords, toDeviceSummaries } from './devices';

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
    expect(summaries[0].name).toBe(`PC ${ONLINE.slice(0, 8)}`);
    expect(summaries[0].name).not.toContain('AAAA');
    expect(summaries[0].os).toBe('Windows 11');
  });

  it('falls back to an unnamed PC and never crashes on partial metadata', () => {
    const summaries = toDeviceSummaries(cleanDeviceRecords({ [OFFLINE]: { presence: {} } }), NOW);

    expect(summaries).toHaveLength(1);
    expect(summaries[0].nameEncrypted).toBe(false);
    expect(summaries[0].app).toBe('');
    expect(summaries[0].presenceLabel).toBe('Not seen yet');
  });
});
