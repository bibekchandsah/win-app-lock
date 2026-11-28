import { describe, expect, it } from 'vitest';
import { OFFLINE_AFTER_MS, describeLastSeen, describePresence, isOnline } from './presence';

const NOW = 1_790_000_000_000;

describe('presence', () => {
  it('treats a fresh heartbeat as online', () => {
    expect(isOnline({ online: true, lastSeen: NOW - 1_000 }, NOW)).toBe(true);
    expect(isOnline({ online: true, lastSeen: NOW - OFFLINE_AFTER_MS }, NOW)).toBe(true);
  });

  it('goes offline once the heartbeat is older than 150 s', () => {
    expect(isOnline({ online: true, lastSeen: NOW - OFFLINE_AFTER_MS - 1 }, NOW)).toBe(false);
  });

  it('never reports a device online when it said goodbye', () => {
    expect(isOnline({ online: false, lastSeen: NOW - 1_000 }, NOW)).toBe(false);
  });

  it('ignores missing, empty and nonsense heartbeats', () => {
    expect(isOnline(null, NOW)).toBe(false);
    expect(isOnline({}, NOW)).toBe(false);
    expect(isOnline({ online: true }, NOW)).toBe(false);
    expect(isOnline({ online: true, lastSeen: Number.NaN }, NOW)).toBe(false);
  });

  it('tolerates a heartbeat a moment in the future', () => {
    expect(isOnline({ online: true, lastSeen: NOW + 2_000 }, NOW)).toBe(true);
    expect(isOnline({ online: true, lastSeen: NOW + 5 * 60_000 }, NOW)).toBe(false);
  });

  it('describes how long ago the heartbeat arrived', () => {
    expect(describeLastSeen(null, NOW)).toBe('never seen');
    expect(describeLastSeen(NOW - 10_000, NOW)).toBe('just now');
    expect(describeLastSeen(NOW - 5 * 60_000, NOW)).toBe('5 min ago');
    expect(describeLastSeen(NOW - 3 * 3_600_000, NOW)).toBe('3 h ago');
    expect(describeLastSeen(NOW - 26 * 3_600_000, NOW)).toBe('yesterday');
    expect(describeLastSeen(NOW - 4 * 24 * 3_600_000, NOW)).toBe('4 days ago');
  });

  it('renders the device card line', () => {
    expect(describePresence(null, NOW)).toBe('Not seen yet');
    expect(describePresence({ online: true, lastSeen: NOW - 2_000 }, NOW)).toBe('Online now');
    expect(describePresence({ online: true, lastSeen: NOW - 10 * 60_000 }, NOW)).toBe(
      'Offline · last seen 10 min ago',
    );
  });
});
