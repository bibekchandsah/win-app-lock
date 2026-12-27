import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Database } from 'firebase/database';
import { ADMIN_EMAILS, isAdminUser, isValidUid, listUserIds, normalizeAdminUid } from './admin';

function fakeDb(databaseURL = 'https://demo-default-rtdb.firebaseio.com'): Database {
  return { app: { options: { databaseURL } } } as unknown as Database;
}

afterEach(() => vi.unstubAllGlobals());

describe('admin access list', () => {
  it('accepts the two verified admin emails in any case', () => {
    for (const email of ADMIN_EMAILS) {
      expect(isAdminUser({ uid: 'u', email, emailVerified: true })).toBe(true);
      expect(isAdminUser({ uid: 'u', email: email.toUpperCase(), emailVerified: true })).toBe(true);
      expect(isAdminUser({ uid: 'u', email: ` ${email} `, emailVerified: true })).toBe(true);
    }
  });

  it('rejects other emails, unverified admin emails and missing users', () => {
    expect(isAdminUser({ uid: 'u', email: 'someone@example.com', emailVerified: true })).toBe(false);
    expect(isAdminUser({ uid: 'u', email: 'bibeksha48@gmail.com', emailVerified: false })).toBe(false);
    expect(isAdminUser(null)).toBe(false);
  });
});

describe('uid input', () => {
  it('accepts Firebase UIDs and rejects path or space characters', () => {
    expect(isValidUid('GuoVdM3TmwTcKzTWnu4b8QAB33H3')).toBe(true);
    expect(isValidUid('uid-1_test')).toBe(true);
    expect(isValidUid('')).toBe(false);
    expect(isValidUid('users/abc')).toBe(false);
    expect(isValidUid('a.b')).toBe(false);
    expect(isValidUid('has space')).toBe(false);
    expect(normalizeAdminUid('  abc123  ')).toBe('abc123');
  });
});

describe('listUserIds', () => {
  it('reads the shallow user list with the ID token', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValue(new Response(JSON.stringify({ 'uid-b': true, 'uid-a': true }), { status: 200 }));
    vi.stubGlobal('fetch', fetchMock);

    const ids = await listUserIds(fakeDb(), 'token-1');

    expect(ids).toEqual(['uid-a', 'uid-b']);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(String(fetchMock.mock.calls[0][0])).toBe(
      'https://demo-default-rtdb.firebaseio.com/users.json?shallow=true&auth=token-1',
    );
  });

  it('returns an empty list when the database has no users', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('null', { status: 200 })));
    await expect(listUserIds(fakeDb(), 'token-1')).resolves.toEqual([]);
  });

  it('explains a denied request', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(new Response(JSON.stringify({ error: 'Permission denied' }), { status: 401 })),
    );
    await expect(listUserIds(fakeDb(), 'token-1')).rejects.toThrow('Only an admin account can list users.');
  });

  it('fails when the database URL is missing', async () => {
    await expect(listUserIds(fakeDb(''), 'token-1')).rejects.toThrow('database URL is missing');
  });

  it('turns a network error into a short message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    await expect(listUserIds(fakeDb(), 'token-1')).rejects.toThrow('Could not reach Firebase');
  });
});
