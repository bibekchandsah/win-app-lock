import { describe, expect, it } from 'vitest';
import {
  describeDuration,
  describeSeen,
  parseControls,
  parseLanDevices,
  parseBitLockerDrives,
  parseNetRules,
  parseSavedWifi,
  parsePorts,
  parseProtectedApps,
  parseRunningApps,
  parseScreenTime,
  parseUsage,
  parseWebLists,
} from './mirrors';

describe('mirror decoders', () => {
  it('reads running apps and drops nameless rows', () => {
    const apps = parseRunningApps(
      JSON.stringify([{ name: 'Chrome', exe: 'C:/chrome.exe' }, { name: '', exe: 'x' }]),
    );

    expect(apps).toEqual([{ name: 'Chrome', exe: 'C:/chrome.exe', process: 'chrome' }]);
    expect(parseRunningApps('nope')).toEqual([]);
    expect(parseRunningApps(null)).toEqual([]);
  });

  it('drops repeated rows so keyed lists never carry the same key twice', () => {
    const apps = parseRunningApps(
      JSON.stringify([
        { name: 'Chrome', exe: 'C:/chrome.exe' },
        { name: 'Chrome', exe: 'C:/chrome.exe' },
        { name: 'Edge', exe: 'C:/edge.exe' },
      ]),
    );
    expect(apps.map((app) => app.exe)).toEqual(['C:/chrome.exe', 'C:/edge.exe']);

    const ports = parsePorts(
      JSON.stringify([
        { proto: 'tcp', port: 445, app: 'System', scope: 'LAN' },
        { proto: 'TCP', port: 445, app: 'System', scope: 'LAN' },
        { proto: 'TCP', port: 445, app: 'System', scope: 'Loopback' },
      ]),
    );
    expect(ports).toHaveLength(2);

    const lan = parseLanDevices(
      JSON.stringify([
        { ip: '192.168.1.5', mac: 'AA:BB:CC:DD:EE:FF' },
        { ip: '192.168.1.5', mac: 'aa:bb:cc:dd:ee:ff' },
      ]),
    );
    expect(lan.devices).toHaveLength(1);

    expect(parseWebLists(JSON.stringify({ block: ['a.com', 'A.COM', 'b.com'] })).block).toEqual([
      'a.com',
      'b.com',
    ]);
  });

  it('reads protected apps with their mode and the protection switch', () => {
    const mirror = parseProtectedApps(
      JSON.stringify({
        enabled: false,
        apps: [{ id: 'abc', name: 'Steam', mode: 'limit', process: 'steam.exe' }, { name: 'no id' }],
      }),
    );

    expect(mirror.enabled).toBe(false);
    expect(mirror.apps).toEqual([
      { id: 'abc', name: 'Steam', mode: 'limit', process: 'steam.exe' },
    ]);
  });

  it('keeps an older protected payload readable but claims no protection state', () => {
    const mirror = parseProtectedApps(JSON.stringify([{ id: 'abc', name: 'Steam', mode: 'locked' }]));

    expect(mirror.enabled).toBeNull();
    expect(mirror.apps).toHaveLength(1);
    expect(parseProtectedApps('nope')).toEqual({ enabled: null, apps: [] });
  });

  it('reads LAN devices and falls back to the IP as a name', () => {
    const mirror = parseLanDevices(
      JSON.stringify([
        { ip: '192.168.1.5', mac: 'AA:BB:CC:DD:EE:FF', type: 'Phone', lastSeen: 1000, trusted: true },
      ]),
    );

    expect(mirror.devices[0]?.name).toBe('192.168.1.5');
    expect(mirror.devices[0]?.trusted).toBe(true);
  });

  it('reads the scanner switch alongside the devices and keeps older payloads quiet', () => {
    const mirror = parseLanDevices(
      JSON.stringify({ enabled: false, devices: [{ ip: '192.168.1.9', mac: 'AA:BB:CC:DD:EE:01' }] }),
    );

    expect(mirror.enabled).toBe(false);
    expect(mirror.devices).toHaveLength(1);
    expect(parseLanDevices(JSON.stringify([{ ip: '192.168.1.9' }])).enabled).toBeNull();
    expect(parseLanDevices('nope')).toEqual({ enabled: null, devices: [] });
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
    expect(lists.enabled).toBeNull();
    expect(parseWebLists(JSON.stringify({ enabled: true })).enabled).toBe(true);
    expect(parseWebLists('{}')).toEqual({ enabled: null, allow: [], block: [], categories: [] });
  });

  it('describes how long ago a device was seen', () => {
    const now = 1_700_000_000_000;

    expect(describeSeen(now - 20_000, now)).toBe('just now');
    expect(describeSeen(now - 5 * 60_000, now)).toBe('5 min ago');
    expect(describeSeen(now - 3 * 3_600_000, now)).toBe('3 h ago');
    expect(describeSeen(0, now)).toBe('unknown');
  });
});

describe('screen time, usage and internet rule decoders', () => {
  it('summarises per-app time, drops empty rows and formats durations', () => {
    const time = parseScreenTime(
      JSON.stringify({
        enabled: false,
        from: '2026-11-24',
        to: '2026-11-30',
        unlocks: 7,
        apps: [
          { app: 'Chrome', seconds: 5400 },
          { app: 'Idle', seconds: 0 },
        ],
      }),
    );

    expect(time.enabled).toBe(false);
    expect(time.unlocks).toBe(7);
    expect(time.apps).toHaveLength(1);
    expect(time.apps[0]?.app).toBe('Chrome');
    expect(describeDuration(5400)).toBe('1 h 30 min');
    expect(describeDuration(45)).toBe('<1 min');
    expect(describeDuration(0)).toBe('0 min');
    expect(parseScreenTime(null)).toEqual({ enabled: null, from: '', to: '', unlocks: 0, apps: [] });
  });

  it('reads the daily usage totals and the internet block list', () => {
    const usage = parseUsage(JSON.stringify({ days: [{ day: '2026-11-30', seconds: 7200 }] }));
    expect(usage.days).toEqual([{ day: '2026-11-30', seconds: 7200 }]);

    const id = 'a'.repeat(32);
    const rules = parseNetRules(JSON.stringify([{ id, app: 'Steam', blocked: true }]));
    expect(rules).toEqual([{ id, app: 'Steam', blocked: true }]);
    expect(parseNetRules('not json')).toEqual([]);
  });
});

describe('control state decoder', () => {
  it('reads the keyboard and microphone lock switches', () => {
    expect(parseControls(JSON.stringify({ keyboardEnabled: false, micLocked: true }))).toEqual({
      keyboardEnabled: false,
      micLocked: true,
      clipboardItems: null,
    });
    expect(parseControls(JSON.stringify({ keyboardEnabled: true }))).toEqual({
      keyboardEnabled: true,
      micLocked: null,
      clipboardItems: null,
    });
    expect(parseControls('nope')).toEqual({
      keyboardEnabled: null,
      micLocked: null,
      clipboardItems: null,
    });
  });
});

describe('BitLocker and saved Wi-Fi decoders', () => {
  it('reads drives and clamps their encryption percent', () => {
    const drives = parseBitLockerDrives(
      JSON.stringify([
        { letter: 'd:', label: 'Backup', status: 'Locked', protection: 'On', percent: 140 },
        { letter: '', label: 'No letter', status: 'Unlocked', protection: 'On', percent: 100 },
      ]),
    );

    expect(drives).toHaveLength(1);
    expect(drives[0]?.letter).toBe('D:');
    expect(drives[0]?.percent).toBe(100);
  });

  it('reads saved SSIDs and drops empty names', () => {
    const networks = parseSavedWifi(JSON.stringify([{ ssid: 'Home' }, { ssid: '' }]));
    expect(networks).toEqual([{ ssid: 'Home' }]);
    expect(parseSavedWifi(null)).toEqual([]);
  });
});
