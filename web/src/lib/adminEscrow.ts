import { get, ref, set, type Database } from 'firebase/database';
import { deriveCommandKey, deriveDataKey, fromBase64, toBase64 } from './crypto';
import type { SyncKeys } from './unlock';

/**
 * Admin key escrow: each account stores its Sync Master Key (SMK) wrapped for the admin public key
 * under `users/{uid}/crypto/slots/admin`. The private key lives in `adminEscrow/private` and only
 * verified admin accounts can read it (see database.rules.json). The admin view opens an account
 * with that key, so an admin never needs the account's Sync passphrase.
 */

export const ADMIN_KEY_ID = 'admin-2026-12';

/** Public half of the admin escrow key. The private half is never in this bundle. */
export const ADMIN_PUBLIC_JWK: JsonWebKey = {
  kty: 'RSA',
  n: 'xeaOjl65vaK7j8zx08lKV4pHi1SBMu3TERnfEvaAywtp1WyeLrmgy6K784rtH9sV7b8amDved0ejhQGj0a61_ZMRRxXX799zHxsgQ9bFmGbrCXucoc_1Hu5ZEL7HSocUGI5Y2gHSy_pPwg-ZwhUZmN8UljHlAS7QrJ8Hzbq415jHuYWcm4QUdwytDddXNToklq0-QjjwA8_SlSptel7LKiTrkDXdnH7dQAv4MJxz4p4sPPWEU0lMnGC-389uq7vHOQUTb4PEzZ-7oiyH0-5WPvHBOG_fBb8cP2O84Fw7SKNGOZ-9RC9XOZmxtTGyXFjrJHH1h1IPDbG-xB_PIZLjgRxQ6U5AcyvWbZnmfLuxUdcte44eYkgTRCZ--nv8dfLGqJMR9QyiExdOVvXVGAzNgnctY40jfc7_lqv_19gv_QgfoGfJ7dMuHaRPZTxo9MOsrOYeuwBS310-4sRZdjhvkcgfT-ckh6y_8O151TEhj3T2qubZeEcyov-ubJ7jJ5G3',
  e: 'AQAB',
  alg: 'RSA-OAEP-256',
  ext: true,
};

export const ADMIN_SLOT_VERSION = 1;

/** The wrapped SMK: a random AES key (wrapped with RSA-OAEP) seals the SMK with AES-256-GCM. */
export interface AdminSlot {
  v: 1;
  kid: string;
  ek: string;
  n: string;
  c: string;
}

/** The admin private key, stored as a RSA private JWK plus the key id. */
export interface AdminPrivateRecord {
  kid: string;
  kty: 'RSA';
  n: string;
  e: string;
  d: string;
  p: string;
  q: string;
  dp: string;
  dq: string;
  qi: string;
}

function owned(bytes: Uint8Array): Uint8Array<ArrayBuffer> {
  return new Uint8Array(bytes);
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function text(value: unknown): string {
  return typeof value === 'string' ? value : '';
}

export function adminSlotPath(uid: string): string {
  return `users/${uid}/crypto/slots/admin`;
}

export function adminPrivatePath(): string {
  return 'adminEscrow/private';
}

/** The AES-GCM associated data binds the wrapped SMK to this account's slot path. */
export function adminSlotAad(uid: string): Uint8Array<ArrayBuffer> {
  return owned(new TextEncoder().encode(`${adminSlotPath(uid)}|${ADMIN_SLOT_VERSION}`));
}

export function parseAdminSlot(value: unknown): AdminSlot | null {
  const node = asObject(value);
  if (!node || node['v'] !== ADMIN_SLOT_VERSION) return null;

  const kid = text(node['kid']);
  const ek = text(node['ek']);
  const nonce = text(node['n']);
  const ciphertext = text(node['c']);

  if (kid.length === 0 || kid.length > 64) return null;
  if (ek.length === 0 || ek.length > 2048) return null;
  if (ciphertext.length === 0 || ciphertext.length > 512) return null;

  let nonceLength = 0;
  try {
    nonceLength = fromBase64(nonce).length;
  } catch {
    return null;
  }
  if (nonceLength !== 12) return null;

  return { v: 1, kid, ek, n: nonce, c: ciphertext };
}

export function parseAdminPrivateKey(value: unknown): AdminPrivateRecord | null {
  const node = asObject(value);
  if (!node) return null;

  const kid = text(node['kid']);
  if (kid.length === 0 || kid.length > 64) return null;
  if (node['kty'] !== 'RSA') return null;

  const required = ['n', 'e', 'd', 'p', 'q', 'dp', 'dq', 'qi'] as const;
  const fields: Partial<Record<(typeof required)[number], string>> = {};
  for (const key of required) {
    const field = text(node[key]);
    if (field.length === 0) return null;
    fields[key] = field;
  }

  return {
    kid,
    kty: 'RSA',
    n: fields.n as string,
    e: fields.e as string,
    d: fields.d as string,
    p: fields.p as string,
    q: fields.q as string,
    dp: fields.dp as string,
    dq: fields.dq as string,
    qi: fields.qi as string,
  };
}

export async function importAdminPublicKey(): Promise<CryptoKey> {
  return crypto.subtle.importKey(
    'jwk',
    ADMIN_PUBLIC_JWK,
    { name: 'RSA-OAEP', hash: 'SHA-256' },
    false,
    ['encrypt'],
  );
}

export async function importAdminPrivateKey(record: AdminPrivateRecord): Promise<CryptoKey> {
  const jwk: JsonWebKey = {
    kty: 'RSA',
    n: record.n,
    e: record.e,
    d: record.d,
    p: record.p,
    q: record.q,
    dp: record.dp,
    dq: record.dq,
    qi: record.qi,
    ext: true,
  };
  return crypto.subtle.importKey('jwk', jwk, { name: 'RSA-OAEP', hash: 'SHA-256' }, false, ['decrypt']);
}

/** Wraps the SMK for the admin public key; the slot is bound to the account UID. */
export async function wrapAdminSlot(
  masterKey: Uint8Array,
  uid: string,
  kid = ADMIN_KEY_ID,
  publicKey?: CryptoKey,
): Promise<AdminSlot> {
  if (masterKey.length !== 32) throw new Error('The Sync Master Key must be 32 bytes.');

  const pub = publicKey ?? (await importAdminPublicKey());
  const wrapKey = crypto.getRandomValues(new Uint8Array(32));
  const iv = crypto.getRandomValues(new Uint8Array(12));

  try {
    const wrapped = await crypto.subtle.encrypt({ name: 'RSA-OAEP' }, pub, owned(wrapKey));
    const aes = await crypto.subtle.importKey('raw', owned(wrapKey), 'AES-GCM', false, ['encrypt']);
    const sealed = await crypto.subtle.encrypt(
      { name: 'AES-GCM', iv: owned(iv), additionalData: adminSlotAad(uid), tagLength: 128 },
      aes,
      owned(masterKey),
    );

    return {
      v: 1,
      kid,
      ek: toBase64(new Uint8Array(wrapped)),
      n: toBase64(iv),
      c: toBase64(new Uint8Array(sealed)),
    };
  } finally {
    wrapKey.fill(0);
  }
}

/** Opens one account's admin slot with the admin private key and returns the SMK. */
export async function unwrapAdminSlot(
  slot: AdminSlot,
  privateKey: CryptoKey,
  uid: string,
): Promise<Uint8Array> {
  if (slot.v !== ADMIN_SLOT_VERSION) throw new Error('Unsupported admin key slot version.');

  let wrapKey: Uint8Array;
  try {
    wrapKey = new Uint8Array(await crypto.subtle.decrypt({ name: 'RSA-OAEP' }, privateKey, owned(fromBase64(slot.ek))));
  } catch {
    throw new Error('The admin key cannot open this account slot.');
  }

  try {
    if (wrapKey.length !== 32) throw new Error('The admin key slot is malformed.');
    const aes = await crypto.subtle.importKey('raw', owned(wrapKey), 'AES-GCM', false, ['decrypt']);

    let opened: ArrayBuffer;
    try {
      opened = await crypto.subtle.decrypt(
        {
          name: 'AES-GCM',
          iv: owned(fromBase64(slot.n)),
          additionalData: adminSlotAad(uid),
          tagLength: 128,
        },
        aes,
        owned(fromBase64(slot.c)),
      );
    } catch {
      throw new Error('The admin key slot could not be opened for this account.');
    }

    const masterKey = new Uint8Array(opened);
    if (masterKey.length !== 32) throw new Error('The admin key slot does not hold a valid master key.');
    return masterKey;
  } finally {
    wrapKey.fill(0);
  }
}

/** Reads the account's admin slot and returns the derived Sync keys; null when no slot exists yet. */
export async function unlockWithAdminKey(
  db: Database,
  uid: string,
  record: AdminPrivateRecord,
  privateKey?: CryptoKey,
): Promise<SyncKeys | null> {
  const snapshot = await get(ref(db, adminSlotPath(uid)));
  const slot = parseAdminSlot(snapshot.val());
  if (!slot) return null;
  if (slot.kid !== record.kid) throw new Error('This account uses a different admin key.');

  const key = privateKey ?? (await importAdminPrivateKey(record));
  const masterKey = await unwrapAdminSlot(slot, key, uid);

  return {
    masterKey,
    dataKey: await deriveDataKey(masterKey),
    commandKey: await deriveCommandKey(masterKey),
    unlockedAt: Date.now(),
  };
}

/** Called after a normal passphrase unlock, so admins can open this account without the passphrase. */
export async function enrollAdminSlot(db: Database, uid: string, masterKey: Uint8Array): Promise<void> {
  const slot = await wrapAdminSlot(masterKey, uid);
  await set(ref(db, adminSlotPath(uid)), slot);
}
