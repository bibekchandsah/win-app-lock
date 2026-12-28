import { describe, expect, it } from 'vitest';
import {
  ADMIN_KEY_ID,
  ADMIN_PUBLIC_JWK,
  parseAdminPrivateKey,
  parseAdminSlot,
  unwrapAdminSlot,
  wrapAdminSlot,
  type AdminPrivateRecord,
} from './adminEscrow';

const UID = 'GuoVdM3TmwTcKzTWnu4b8QAB33H3';

async function testKeyPair() {
  return crypto.subtle.generateKey(
    {
      name: 'RSA-OAEP',
      modulusLength: 2048,
      publicExponent: new Uint8Array([1, 0, 1]),
      hash: 'SHA-256',
    },
    true,
    ['encrypt', 'decrypt'],
  );
}

describe('admin escrow public key', () => {
  it('is an RSA-OAEP public key with a 3072-bit modulus', async () => {
    expect(ADMIN_PUBLIC_JWK.kty).toBe('RSA');
    expect(ADMIN_PUBLIC_JWK.e).toBe('AQAB');
    expect((ADMIN_PUBLIC_JWK.n ?? '').length).toBeGreaterThan(480);
    const key = await crypto.subtle.importKey(
      'jwk',
      ADMIN_PUBLIC_JWK,
      { name: 'RSA-OAEP', hash: 'SHA-256' },
      false,
      ['encrypt'],
    );
    expect(key.type).toBe('public');
  });
});

describe('admin slot wrap and unwrap', () => {
  it('wraps the SMK for one account and opens it with the private key', async () => {
    const pair = await testKeyPair();
    const smk = crypto.getRandomValues(new Uint8Array(32));

    const slot = await wrapAdminSlot(smk, UID, ADMIN_KEY_ID, pair.publicKey);
    expect(slot.v).toBe(1);
    expect(slot.kid).toBe(ADMIN_KEY_ID);
    expect(slot.n.length).toBe(16);

    const parsed = parseAdminSlot(slot);
    expect(parsed).not.toBeNull();
    const opened = await unwrapAdminSlot(parsed!, pair.privateKey, UID);
    expect(Array.from(opened)).toEqual(Array.from(smk));
  });

  it('does not open the slot for another UID or with another key', async () => {
    const pair = await testKeyPair();
    const other = await testKeyPair();
    const smk = crypto.getRandomValues(new Uint8Array(32));
    const slot = await wrapAdminSlot(smk, UID, ADMIN_KEY_ID, pair.publicKey);

    await expect(unwrapAdminSlot(slot, pair.privateKey, 'another-uid')).rejects.toThrow(
      'could not be opened for this account',
    );
    await expect(unwrapAdminSlot(slot, other.privateKey, UID)).rejects.toThrow(
      'cannot open this account slot',
    );
  });

  it('rejects a changed ciphertext', async () => {
    const pair = await testKeyPair();
    const smk = crypto.getRandomValues(new Uint8Array(32));
    const slot = await wrapAdminSlot(smk, UID, ADMIN_KEY_ID, pair.publicKey);
    const flipped = `${slot.c.slice(0, -2)}${slot.c.slice(-2) === 'AA' ? 'AB' : 'AA'}`;

    await expect(unwrapAdminSlot({ ...slot, c: flipped }, pair.privateKey, UID)).rejects.toThrow(
      'could not be opened',
    );
  });
});

describe('admin slot and private key parsing', () => {
  const validSlot = {
    v: 1,
    kid: 'admin-2026-12',
    ek: 'A'.repeat(128),
    n: 'AAAAAAAAAAAAAAAA',
    c: 'A'.repeat(64),
  };

  it('keeps a well-formed slot and drops malformed ones', () => {
    expect(parseAdminSlot(validSlot)).not.toBeNull();
    expect(parseAdminSlot({ ...validSlot, v: 2 })).toBeNull();
    expect(parseAdminSlot({ ...validSlot, kid: '' })).toBeNull();
    expect(parseAdminSlot({ ...validSlot, ek: '' })).toBeNull();
    expect(parseAdminSlot({ ...validSlot, n: 'AAAA' })).toBeNull();
    expect(parseAdminSlot({ ...validSlot, n: '!!!!' })).toBeNull();
    expect(parseAdminSlot({ ...validSlot, c: '' })).toBeNull();
    expect(parseAdminSlot(null)).toBeNull();
  });

  it('reads an RSA private key record and rejects missing fields', () => {
    const record: AdminPrivateRecord = {
      kid: 'admin-2026-12',
      kty: 'RSA',
      n: 'abc',
      e: 'AQAB',
      d: 'd',
      p: 'p',
      q: 'q',
      dp: 'dp',
      dq: 'dq',
      qi: 'qi',
    };
    expect(parseAdminPrivateKey(record)).toEqual(record);
    expect(parseAdminPrivateKey({ ...record, kty: 'EC' })).toBeNull();
    expect(parseAdminPrivateKey({ ...record, kid: '' })).toBeNull();
    expect(parseAdminPrivateKey({ ...record, d: '' })).toBeNull();
    expect(parseAdminPrivateKey(null)).toBeNull();
  });
});
