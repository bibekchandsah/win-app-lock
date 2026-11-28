import { describe, expect, it } from 'vitest';
import { cleanLive, describeRemaining, perfHistory, sparklinePath } from './live';

describe('cleanLive', () => {
  it('maps a full snapshot', () => {
    const state = cleanLive({
      battery: { percent: 82, charging: true, pluggedIn: true, saver: false, remainingMinutes: 135 },
      radios: { wifi: true, bluetooth: false },
      display: { brightness: 60 },
      audio: { volume: 35, muted: false },
      perf: { cpu: 12.5, ram: 48, disk: 3, gpu: 7 },
    });

    expect(state.battery?.percent).toBe(82);
    expect(state.radios).toEqual({ wifi: true, bluetooth: false });
    expect(state.display?.brightness).toBe(60);
    expect(state.audio?.volume).toBe(35);
    expect(state.perf?.cpu).toBe(12.5);
  });

  it('clamps numbers to the ranges the rules allow', () => {
    const state = cleanLive({
      battery: { percent: 150, charging: true, pluggedIn: true },
      display: { brightness: -20 },
      audio: { volume: 300, muted: true },
      perf: { cpu: 400 },
    });

    expect(state.battery?.percent).toBe(100);
    expect(state.display?.brightness).toBe(0);
    expect(state.audio?.volume).toBe(100);
    expect(state.perf?.cpu).toBe(100);
  });

  it('drops malformed values instead of guessing', () => {
    expect(cleanLive(null)).toEqual({});
    expect(cleanLive('nope')).toEqual({});
    expect(cleanLive({ battery: { percent: '82' } })).toEqual({});
    expect(cleanLive({ radios: {} })).toEqual({});
    expect(cleanLive({ audio: { volume: 40 } })).toEqual({});
    expect(cleanLive({ perf: { cpu: 'high' } })).toEqual({});
  });

  it('accepts a battery without the optional estimate', () => {
    const state = cleanLive({ battery: { percent: 5, charging: false, pluggedIn: false } });

    expect(state.battery).toEqual({
      percent: 5,
      charging: false,
      pluggedIn: false,
      saver: false,
      remainingMinutes: undefined,
    });
  });
});

describe('perfHistory', () => {
  it('keeps the newest samples up to the limit', () => {
    let history = perfHistory([], { cpu: 1 });
    history = perfHistory(history, { cpu: 2 });
    history = perfHistory(history, { cpu: 3 }, 2);

    expect(history).toEqual([{ cpu: 2 }, { cpu: 3 }]);
  });

  it('clears when the PC stops reporting', () => {
    expect(perfHistory([{ cpu: 10 }], null)).toEqual([]);
  });
});

describe('sparklinePath', () => {
  it('draws an empty path for no samples', () => {
    expect(sparklinePath([])).toBe('');
  });

  it('maps values across the width and inverts the y axis', () => {
    expect(sparklinePath([0, 100], 100, 40)).toBe('M0.0,40.0 L100.0,0.0');
  });

  it('handles a single sample and out-of-range values', () => {
    expect(sparklinePath([50], 100, 40)).toBe('M0.0,20.0');
    expect(sparklinePath([-10, 500], 100, 40)).toBe('M0.0,40.0 L100.0,0.0');
  });
});

describe('describeRemaining', () => {
  it('formats the battery estimate', () => {
    expect(describeRemaining(undefined)).toBe('estimating');
    expect(describeRemaining(0)).toBe('estimating');
    expect(describeRemaining(45)).toBe('45 min left');
    expect(describeRemaining(120)).toBe('2 h left');
    expect(describeRemaining(135)).toBe('2 h 15 min left');
  });
});
