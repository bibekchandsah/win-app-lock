import { describe, expect, it } from 'vitest';
import {
  COMMAND_LIFETIME_MS,
  buildCommand,
  cleanResults,
  commandLabel,
  describeResult,
  newCommandId,
  newNonce,
} from './commands';
import { COMMAND_ID_PATTERN } from './protocol';

describe('buildCommand', () => {
  it('builds a pending 60-second command the rules accept', () => {
    const now = 1_790_000_000_000;
    const command = buildCommand({ type: 'power.lock' }, now, 'web-session-1');

    expect(command.type).toBe('power.lock');
    expect(command.payload).toBe('{}');
    expect(command.createdAt).toBe(now);
    expect(command.expiresAt).toBe(now + COMMAND_LIFETIME_MS);
    expect(command.tier).toBe(1);
    expect(command.status).toBe('pending');
    expect(command.session).toBe('web-session-1');
    expect(command.nonce).toHaveLength(16);
    expect(command.nonce).toMatch(/^[A-Za-z0-9+/]{16}$/);
  });

  it('serializes the payload as JSON text', () => {
    const command = buildCommand({ type: 'display.brightness.set', payload: { value: 42 } });
    expect(JSON.parse(command.payload)).toEqual({ value: 42 });
  });

  it('refuses an oversized payload', () => {
    expect(() =>
      buildCommand({ type: 'display.brightness.set', payload: { value: 'x'.repeat(9000) } }),
    ).toThrow(/too large/);
  });

  it('makes command ids and nonces that match the id pattern', () => {
    expect(newCommandId()).toMatch(COMMAND_ID_PATTERN);
    expect(newCommandId()).not.toBe(newCommandId());
    expect(newNonce()).toHaveLength(16);
  });
});

describe('cleanResults', () => {
  it('keeps well-formed results and drops junk', () => {
    const clean = cleanResults({
      cmd_0001: { status: 'ok', message: 'Locked.', at: 1_790_000_000_000 },
      cmd_0002: { status: 'made-up', at: 1_790_000_000_000 },
      cmd_0003: { status: 'ok' },
      cmd_0004: 'nope',
    });

    expect(Object.keys(clean)).toEqual(['cmd_0001']);
    expect(clean['cmd_0001']?.message).toBe('Locked.');
  });
});

describe('labels', () => {
  it('describes each status in plain language', () => {
    expect(describeResult({ status: 'rejected', at: 1 })).toMatch(/remote-control settings/);
    expect(describeResult({ status: 'needs_elevation', at: 1 })).toMatch(/administrator/);
    expect(describeResult({ status: 'expired', at: 1 })).toMatch(/expired/);
    expect(commandLabel('audio.render.setVolume')).toBe('Volume');
    expect(commandLabel('power.unknown')).toBe('power.unknown');
  });
});
