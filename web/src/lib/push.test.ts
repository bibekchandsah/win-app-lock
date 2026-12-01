import { describe, expect, it } from 'vitest';
import { applicationServerKey, pushSubscriptionId } from './push';

describe('applicationServerKey', () => {
  it('decodes base64url into the bytes the browser expects', () => {
    expect(Array.from(applicationServerKey('AQIDBA'))).toEqual([1, 2, 3, 4]);
    expect(Array.from(applicationServerKey('-_8'))).toEqual([0xfb, 0xff]);
    expect(applicationServerKey('AQIDBA==').length).toBe(4);
  });
});

describe('pushSubscriptionId', () => {
  it('is stable for one endpoint and changes with a different endpoint', async () => {
    const first = await pushSubscriptionId('https://push.example/one');
    const again = await pushSubscriptionId('https://push.example/one');
    const other = await pushSubscriptionId('https://push.example/two');

    expect(first).toBe(again);
    expect(first).not.toBe(other);
    expect(first).toMatch(/^[0-9a-f]{24}$/);
  });
});
