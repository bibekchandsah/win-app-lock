import { describe, expect, it } from 'vitest';
import { commandLabel, commandNotification, describeStatus, parsePushRows } from './push.js';

const row = {
  endpoint: 'https://push.example/sub/1',
  p256dh: 'B'.repeat(40),
  auth: 'A'.repeat(20),
  at: 1,
};

describe('commandLabel', () => {
  it('uses the friendly name for known commands and humanizes unknown ones', () => {
    expect(commandLabel('power.lock')).toBe('Lock');
    expect(commandLabel('display.brightness.set')).toBe('Brightness');
    expect(commandLabel('something.new')).toBe('Something New');
    expect(commandLabel('')).toBe('Remote command');
  });
});

describe('describeStatus', () => {
  it('maps every shipped status and falls back to a neutral word', () => {
    expect(describeStatus('ok')).toBe('Done');
    expect(describeStatus('needs_elevation')).toBe('Needs administrator rights on the PC');
    expect(describeStatus('unknown-status')).toBe('Finished');
  });
});

describe('commandNotification', () => {
  it('keeps the notification short and uses the command id as its tag', () => {
    const notification = commandNotification({
      type: 'power.lock',
      status: 'ok',
      message: 'x'.repeat(500),
      cmdId: 'cmd_0001-abcdef',
    });

    expect(notification.title).toBe('AppLock · Lock');
    expect(notification.body.length).toBe(200);
    expect(notification.body.startsWith('Done — ')).toBe(true);
    expect(notification.tag).toBe('cmd_0001-abcdef');
    expect(notification.url).toBe('/');
  });

  it('omits the message when the PC did not send one', () => {
    const notification = commandNotification({ type: 'power.lock', status: 'rejected', cmdId: 'cmd_1' });
    expect(notification.body).toBe('Refused by the PC');
  });
});

describe('parsePushRows', () => {
  it('accepts complete rows and drops malformed or oversized ones', () => {
    const rows = parsePushRows({
      aaaa1111: row,
      bbbb2222: { ...row, endpoint: 'http://not-https' },
      cccc3333: { ...row, auth: '' },
      dddd4444: { ...row, p256dh: 'short' },
      broken: 'nope',
    });

    expect(rows.map((entry) => entry.id)).toEqual(['aaaa1111']);
    expect(rows[0]?.endpoint).toBe(row.endpoint);
  });

  it('caps how many subscriptions one notification may fan out to', () => {
    const many = Object.fromEntries(
      Array.from({ length: 25 }, (_, index) => [`row${String(index).padStart(4, '0')}`, row]),
    );

    expect(parsePushRows(many, 10)).toHaveLength(10);
    expect(parsePushRows(null)).toEqual([]);
  });
});
