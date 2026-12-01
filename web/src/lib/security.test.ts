import { describe, expect, it } from 'vitest';
import {
  auditCsv,
  describeAuditStatus,
  describeBrowser,
  isSessionRevoked,
  parseAudit,
  parseWebSessions,
} from './security';

describe('parseWebSessions', () => {
  it('reads the rows the dashboard writes and sorts them by last seen', () => {
    const sessions = parseWebSessions({
      aaaa1111: { createdAt: 1_700_000_000_000, ua: 'Mozilla/5.0 Chrome/120', lastSeen: 1_700_000_100_000 },
      bbbb2222: { createdAt: 1_700_000_200_000, ua: 'Mozilla/5.0 Safari/605', revokedAt: 1_700_000_300_000 },
    });

    expect(sessions).toHaveLength(2);
    expect(sessions[0]?.id).toBe('bbbb2222');
    expect(sessions[0]?.lastSeen).toBe(1_700_000_200_000);
    expect(sessions[0]?.revokedAt).toBe(1_700_000_300_000);
    expect(sessions[1]?.lastSeen).toBe(1_700_000_100_000);
    expect(sessions[1]?.revokedAt).toBe(0);
  });

  it('drops malformed rows instead of rendering blanks', () => {
    expect(
      parseWebSessions({
        ok: { createdAt: 10, ua: 'x' },
        noUa: { createdAt: 10 },
        noCreatedAt: { ua: 'x' },
        wrongType: 'nope',
      }).map((session) => session.id),
    ).toEqual(['ok']);
    expect(parseWebSessions(null)).toEqual([]);
  });
});

describe('isSessionRevoked', () => {
  it('treats a marked row as revoked and an unmarked row as active', () => {
    expect(isSessionRevoked({ revokedAt: 1_700_000_000_000 })).toBe(true);
    expect(isSessionRevoked({ revokedAt: 0 })).toBe(false);
  });
});

describe('describeBrowser', () => {
  it('names the common browsers and systems', () => {
    expect(describeBrowser('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36')).toBe(
      'Chrome on Windows',
    );
    expect(describeBrowser('Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120 Mobile Safari/537.36')).toBe(
      'Chrome on Android',
    );
    expect(describeBrowser('Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/120 Safari/537.36 Edg/120')).toBe(
      'Edge on Windows',
    );
    expect(describeBrowser('curl/8.0')).toBe('Browser on an unknown system');
  });
});

describe('parseAudit', () => {
  it('keeps metadata only and clamps the tier', () => {
    const rows = parseAudit({
      x1: { type: 'power.lock', tier: 9, status: 'ok', at: 5, session: 's', payload: '{"a":1}' },
      x2: { type: 'wifi.password.get', tier: 3, status: 'rejected', at: 9 },
      broken: { status: 'ok' },
    });

    expect(rows).toHaveLength(2);
    expect(rows[0]?.id).toBe('x2');
    expect(rows[0]?.session).toBe('');
    expect(rows[1]?.tier).toBe(3);
    expect(Object.keys(rows[1] as object)).not.toContain('payload');
  });

  it('turns statuses into sentences', () => {
    expect(describeAuditStatus('rejected')).toBe('blocked by the PC');
    expect(describeAuditStatus('weird')).toBe('weird');
  });
});

describe('auditCsv', () => {
  it('writes the PC export columns and escapes punctuation', () => {
    const csv = auditCsv([
      { id: 'b', at: 2_000, type: 'a,b', tier: 2, status: 'ok', session: 's"1' },
      { id: 'a', at: 1_000, type: 'power.lock', tier: 1, status: 'ok', session: 's1' },
    ]);

    const lines = csv.trimEnd().split('\r\n');
    expect(lines[0]).toBe('time,type,tier,status,session');
    expect(lines[1]).toContain('power.lock');
    expect(lines[2]).toContain('"a,b"');
    expect(lines[2]).toContain('"s""1"');
  });
});
