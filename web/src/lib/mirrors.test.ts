import { describe, expect, it } from 'vitest';
import {
  describeSeen,
  parseLanDevices,
  parsePorts,
  parseProtectedApps,
  parseRunningApps,
  parseWebLists,
} from './mirrors';

describe('mirror decoders', () => {
  it('reads running apps and drops nameless rows', () => {
    const apps = parseRunningApps(
      JSON.stringify([{ name: 'Chrome', exe: 'C:/chrome.exe' }, { name: '', exe: 'x' }]),
    );

    expect(apps).toEqual([{ name: 'Chrome', exe: 'C:/chrome.exe' }]);
    expect(parseRunningApps('nope')).toEqual([]);
    expect(parseRunningApps(null)).toEqual([]);
  });

  it('reads protected apps with their mode', () => {
    const apps = parseProtectedApps(
      JSON.stringify([{ id: 'abc', name: 'Steam', mode: 'limit', process: 'steam.exe' }, { name: 'no id' }]),
    );

    expect(apps).toEqual([
      { id: 'abc', name: 'Steam', mode: 'limit', process: 'steam.exe' },
    ]);
  });

  it('reads LAN devices and falls back to the IP as a name', () => {
    const devices = parseLanDevices(
      JSON.stringify([
        { ip: '192.168.1.5', mac: 'AA:BB:CC:DD:EE:FF', type: 'Phone', lastSeen: 1000, trusted: true },
      ]),
    );

    expect(devices[0]?.name).toBe('192.168.1.5');
    expect(devices[0]?.trusted).toBe(true);
  });

  it('reads ports sorted by number and skips bad rows', () => {
    const ports = parsePorts(
      JSON.stringify([
        { proto: 'tcp', port: 443, app: 'svc', scope: 'Any' },
        { proto: 'udp', port: 53, app: 'dns', scope: 'Local' },
        { proto: 'tcp', port: 0 },
      ]),
    );

    expect(ports.map((row) => row.port)).toEqual([53, 443]);
    expect(ports[0]?.proto).toBe('UDP');
  });

  it('reads the website lists and lower-cases domains', () => {
    const lists = parseWebLists(
      JSON.stringify({ allow: ['Example.com'], block: ['ads.test'], categories: ['adult'] }),
    );

    expect(lists.allow).toEqual(['example.com']);
    expect(lists.block).toEqual(['ads.test']);
    expect(lists.categories).toEqual(['adult']);
    expect(parseWebLists('{}')).toEqual({ allow: [], block: [], categories: [] });
  });

  it('describes how long ago a device was seen', () => {
    const now = 1_700_000_000_000;

    expect(describeSeen(now - 20_000, now)).toBe('just now');
    expect(describeSeen(now - 5 * 60_000, now)).toBe('5 min ago');
    expect(describeSeen(now - 3 * 3_600_000, now)).toBe('3 h ago');
    expect(describeSeen(0, now)).toBe('unknown');
  });
});
