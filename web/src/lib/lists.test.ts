import { describe, expect, it } from 'vitest';
import {
  describeSession,
  parseAudioApps,
  parseAudioLists,
  parseCameraCapture,
  parseMediaSessions,
} from './lists';

describe('parseCameraCapture', () => {
  it('builds a JPEG data URL and rejects other types', () => {
    const capture = parseCameraCapture(JSON.stringify({ at: 123, mime: 'image/jpeg', data: 'QUJD' }));
    expect(capture).toEqual({ at: 123, url: 'data:image/jpeg;base64,QUJD' });
    expect(parseCameraCapture(JSON.stringify({ at: 123, mime: 'image/svg+xml', data: 'QUJD' }))).toBeNull();
    expect(parseCameraCapture(JSON.stringify({ at: 123, mime: 'image/jpeg', data: 'not base64!' }))).toBeNull();
    expect(parseCameraCapture(null)).toBeNull();
  });
});

describe('parseAudioLists', () => {
  it('reads speakers and microphones with clamped volumes', () => {
    const lists = parseAudioLists(
      JSON.stringify({
        speakers: [
          { id: 's1', name: 'Speakers (Realtek)', volume: 130, muted: false, isDefault: true },
          { id: 's2', name: 'Headphones', volume: -20, muted: true, isDefault: false },
        ],
        microphones: [{ id: 'm1', name: 'Yeti', volume: 55.6, muted: false, isDefault: true }],
      }),
    );

    expect(lists.speakers).toHaveLength(2);
    expect(lists.speakers[0]?.volume).toBe(100);
    expect(lists.speakers[0]?.isDefault).toBe(true);
    expect(lists.speakers[1]?.volume).toBe(0);
    expect(lists.speakers[1]?.muted).toBe(true);
    expect(lists.microphones[0]?.volume).toBe(56);
  });

  it('drops entries without an id and survives junk', () => {
    expect(parseAudioLists('not json')).toEqual({ speakers: [], microphones: [] });
    expect(parseAudioLists(null)).toEqual({ speakers: [], microphones: [] });
    expect(parseAudioLists(JSON.stringify({ speakers: [{ name: 'no id' }, { id: 'ok', name: 'A' }] })))
      .toEqual({
        speakers: [{ id: 'ok', name: 'A', volume: 0, muted: false, isDefault: false }],
        microphones: [],
      });
  });
});

describe('parseAudioApps', () => {
  it('reads the mixer sessions', () => {
    const apps = parseAudioApps(
      JSON.stringify({ apps: [{ id: 'chrome|0', name: 'Chrome', volume: 40, muted: false }] }),
    );

    expect(apps).toEqual([{ id: 'chrome|0', name: 'Chrome', volume: 40, muted: false }]);
  });

  it('returns nothing for a missing or broken body', () => {
    expect(parseAudioApps('')).toEqual([]);
    expect(parseAudioApps('{}')).toEqual([]);
    expect(parseAudioApps(JSON.stringify({ apps: 'nope' }))).toEqual([]);
  });
});

describe('parseMediaSessions', () => {
  it('reads sessions and describes them', () => {
    const sessions = parseMediaSessions(
      JSON.stringify({
        sessions: [
          {
            id: 'abcdef123456',
            app: 'Spotify',
            title: 'Song',
            artist: 'Artist',
            state: 'playing',
            canNext: true,
            canPrev: true,
          },
        ],
      }),
    );

    expect(sessions).toHaveLength(1);
    expect(sessions[0]?.playing).toBe(true);
    expect(describeSession(sessions[0]!)).toBe('Spotify: Song · Artist');
  });

  it('treats a paused session as not playing and skips entries with no id', () => {
    const sessions = parseMediaSessions(
      JSON.stringify({ sessions: [{ id: 'a', app: 'VLC', state: 'paused' }, { app: 'no id' }] }),
    );

    expect(sessions).toHaveLength(1);
    expect(sessions[0]?.playing).toBe(false);
    expect(sessions[0]?.artist).toBe('');
    expect(describeSession(sessions[0]!)).toBe('VLC: Nothing playing');
  });
});
