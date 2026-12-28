import { describe, expect, it } from 'vitest';
import {
  COMMAND_LIFETIME_MS,
  buildCommand,
  cleanResults,
  commandLabel,
  describeResult,
  needsPassphrase,
  newCommandId,
  newNonce,
  requiredTier,
  stepUpTimestamp,
  STEP_UP_WINDOW_MS,
  wifiSchedulePayload,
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

  it('labels the milestone 6 controls', () => {
    expect(commandLabel('power.shutdown')).toBe('Shut down');
    expect(commandLabel('power.unlock')).toBe('Unlock PC');
    expect(commandLabel('radio.wifi.set')).toBe('Wi-Fi');
    expect(commandLabel('input.keyboard.set')).toBe('Keyboard');
    expect(commandLabel('audio.capture.lock')).toBe('Microphone lock');
    expect(commandLabel('audio.ring')).toBe('Ring PC');
    expect(commandLabel('camera.capture')).toBe('Capture photo');
  });

  it('marks the commands that need a passphrase proof on the PC', () => {
    expect(needsPassphrase('radio.wifi.set')).toBe(true);
    expect(needsPassphrase('power.restart')).toBe(true);
    expect(needsPassphrase('power.lock')).toBe(false);
    expect(needsPassphrase('power.unlock')).toBe(true);
    expect(needsPassphrase('camera.capture')).toBe(true);
    expect(needsPassphrase('audio.ring')).toBe(true);
    expect(needsPassphrase('display.brightness.set')).toBe(false);
  });
});

describe('stepUpTimestamp', () => {
  const now = 1_800_000_000_000;

  it('only returns a timestamp for a recent, non-future T3 unlock', () => {
    expect(stepUpTimestamp(2, now, now)).toBeNull();
    expect(stepUpTimestamp(3, null, now)).toBeNull();
    expect(stepUpTimestamp(3, now + 1, now)).toBeNull();
    expect(stepUpTimestamp(3, now - STEP_UP_WINDOW_MS - 1, now)).toBeNull();
    expect(stepUpTimestamp(3, now - 60_000, now)).toBe(now - 60_000);
  });
});

describe('requiredTier', () => {
  it('keeps the harmless commands at tier 1', () => {
    expect(requiredTier('power.lock')).toBe(1);
    expect(requiredTier('display.brightness.set')).toBe(1);
    expect(requiredTier('media.pause', { sessionId: 'abc12345' })).toBe(1);
    expect(requiredTier('audio.app.setVolume', { id: 'app', value: 30 })).toBe(1);
  });

  it('charges a proof for restart, shutdown and the risky switch directions', () => {
    expect(requiredTier('power.unlock')).toBe(3);
    expect(requiredTier('power.restart')).toBe(3);
    expect(requiredTier('power.shutdown')).toBe(3);
    expect(requiredTier('camera.capture')).toBe(3);
    expect(requiredTier('audio.ring')).toBe(2);
    expect(requiredTier('radio.wifi.set', { enabled: true })).toBe(2);
    expect(requiredTier('audio.capture.mute', { muted: false })).toBe(2);
    expect(requiredTier('audio.capture.mute', { muted: true })).toBe(1);
    expect(requiredTier('audio.app.mute', { id: 'app', muted: false })).toBe(2);
    expect(requiredTier('media.play', { sessionId: 'abc12345' })).toBe(1);
  });

  it('agrees with needsPassphrase, which only knows the type', () => {
    expect(needsPassphrase('power.restart')).toBe(true);
    expect(needsPassphrase('radio.wifi.set')).toBe(true);
    expect(needsPassphrase('media.next')).toBe(false);
  });
});

describe('wifi schedule payload', () => {
  it('serializes windows as JSON text the PC validates', () => {
    const command = buildCommand({
      type: 'schedule.wifi.set',
      payload: wifiSchedulePayload([
        { days: [true, true, false, false, false, false, false], offTime: '23:00', onTime: '07:00' },
      ]),
    });

    expect(JSON.parse(command.payload)).toEqual({
      blocks: [
        { days: [true, true, false, false, false, false, false], offTime: '23:00', onTime: '07:00' },
      ],
    });
    expect(JSON.parse(command.payload).blocks).toHaveLength(1);
    expect(wifiSchedulePayload([])).toEqual({ blocks: [] });
  });
});
