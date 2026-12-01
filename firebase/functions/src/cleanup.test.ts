import { describe, expect, it } from 'vitest';
import {
  COMMAND_GRACE_MS,
  RESULT_TTL_MS,
  REVOKED_SESSION_TTL_MS,
  SESSION_STALE_MS,
  planCleanup,
} from './cleanup.js';

const NOW = 1_790_000_000_000;

describe('planCleanup', () => {
  it('keeps fresh commands and results and removes only what is past its window', () => {
    const plan = planCleanup({
      now: NOW,
      commands: {
        old: { type: 'power.lock', expiresAt: NOW - COMMAND_GRACE_MS - 1 },
        fresh: { type: 'power.lock', expiresAt: NOW + 60_000 },
        pendingWithoutTimestamps: { type: 'power.lock' },
        notAnObject: 'nope',
      },
      results: {
        old: { status: 'ok', at: NOW - RESULT_TTL_MS - 1 },
        fresh: { status: 'ok', at: NOW - 1000 },
        noTimestamp: { status: 'ok' },
      },
    });

    expect(plan.commands).toEqual(['old']);
    expect(plan.results).toEqual(['old']);
    expect(plan.sessions).toEqual([]);
  });

  it('falls back to createdAt when a command has no expiresAt', () => {
    const plan = planCleanup({
      now: NOW,
      commands: {
        ancient: { createdAt: NOW - COMMAND_GRACE_MS - 5_000 },
        recent: { createdAt: NOW - 60_000 },
      },
    });

    expect(plan.commands).toEqual(['ancient']);
  });

  it('drops stale sessions, and revoked sessions only after the longer retention', () => {
    const plan = planCleanup({
      now: NOW,
      sessions: {
        stale: { createdAt: NOW - SESSION_STALE_MS - 1, lastSeen: NOW - SESSION_STALE_MS - 1, ua: 'x' },
        active: { createdAt: NOW - SESSION_STALE_MS * 2, lastSeen: NOW - 60_000, ua: 'x' },
        revokedOld: { createdAt: NOW - 2_000, revokedAt: NOW - REVOKED_SESSION_TTL_MS - 1, ua: 'x' },
        revokedRecent: { createdAt: NOW - 2_000, revokedAt: NOW - 60_000, ua: 'x' },
      },
    });

    expect(plan.sessions).toEqual(['revokedOld', 'stale']);
  });

  it('returns empty lists for missing or malformed nodes', () => {
    expect(planCleanup({ now: NOW })).toEqual({ commands: [], results: [], sessions: [] });
    expect(planCleanup({ now: NOW, sessions: 'nope', commands: [], results: null })).toEqual({
      commands: [],
      results: [],
      sessions: [],
    });
  });
});
