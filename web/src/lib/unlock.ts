import { get, ref, type Database } from 'firebase/database';
import {
  SyncCryptoError,
  deriveCommandKey,
  deriveDataKey,
  deriveKdfKey,
  deriveMetaKey,
  openString,
  passSlotPath,
  unwrapMasterKey,
  validateKdfParams,
  verifierPath,
  verifyVerifier,
  type KdfParams,
} from './crypto';

/** The stored envelope shape; crypto.ts keeps its own copy private. */
export interface Envelope {
  readonly v: 1;
  readonly n: string;
  readonly c: string;
}

/**
 * Unlocking the dashboard (sync.md §6). The cloud only stores the wrapped master key and the KDF
 * parameters, so the passphrase is derived here with Argon2id (WASM) and the keys live in this tab's
 * memory only. Nothing is written to storage and everything is dropped on sign-out or after the idle
 * timeout — the PC keeps its own DPAPI copy so it can sync unattended.
 */

export const UNLOCK_IDLE_MS = 15 * 60 * 1000;

export interface SyncKeys {
  readonly masterKey: Uint8Array;
  readonly dataKey: Uint8Array;
  readonly commandKey: Uint8Array;
  readonly unlockedAt: number;
}

export interface SlotBundle {
  readonly kdf: KdfParams;
  readonly passSlot: Envelope;
  readonly verifier: Envelope;
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function asEnvelope(value: unknown): Envelope | null {
  const node = asObject(value);
  if (!node) return null;

  const version = node['v'];
  const nonce = node['n'];
  const ciphertext = node['c'];

  if (version !== 1) return null;
  if (typeof nonce !== 'string' || nonce.length !== 16) return null;
  if (typeof ciphertext !== 'string' || ciphertext.length === 0) return null;

  return { v: 1, n: nonce, c: ciphertext };
}

/** Reads the KDF parameters, passphrase slot and verifier; null when this account has no setup yet. */
export async function loadSlotBundle(db: Database, uid: string): Promise<SlotBundle | null> {
  const [kdfValue, passValue, verifierValue] = await Promise.all([
    get(ref(db, `users/${uid}/crypto/kdf`)),
    get(ref(db, `users/${uid}/crypto/slots/pass`)),
    get(ref(db, `users/${uid}/crypto/verifier`)),
  ]);

  const kdf = asObject(kdfValue.val());
  const passSlot = asEnvelope(passValue.val());
  const verifier = asEnvelope(verifierValue.val());

  if (!kdf || !passSlot || !verifier) return null;

  if (kdf['alg'] !== 'argon2id') return null;

  const parameters: KdfParams = {
    alg: 'argon2id',
    m: Number(kdf['m']),
    t: Number(kdf['t']),
    p: Number(kdf['p']),
    salt: String(kdf['salt'] ?? ''),
  };

  const problem = validateKdfParams(parameters);
  if (problem) return null;

  return { kdf: parameters, passSlot, verifier };
}

/** Derives the keys, unwraps the SMK and checks the verifier; throws a readable error otherwise. */
export async function unlockWithPassphrase(
  uid: string,
  passphrase: string,
  bundle: SlotBundle,
): Promise<SyncKeys> {
  const kek = await deriveKdfKey(passphrase, bundle.kdf);

  let masterKey: Uint8Array;
  try {
    masterKey = await unwrapMasterKey(bundle.passSlot, kek, passSlotPath(uid));
  } catch {
    throw new SyncCryptoError('That passphrase does not unlock this account.');
  }

  // The verifier is the second check: it catches a slot that belongs to another account or was changed.
  const metaKey = await deriveMetaKey(masterKey);
  const verified = await verifyVerifier(metaKey, verifierPath(uid), bundle.verifier);
  if (!verified) throw new SyncCryptoError('That passphrase does not unlock this account.');

  return {
    masterKey,
    dataKey: await deriveDataKey(masterKey),
    commandKey: await deriveCommandKey(masterKey),
    unlockedAt: Date.now(),
  };
}

/** Decrypts one encrypted live node; null when it is not an envelope or the key is wrong. */
export async function readEncrypted(
  keys: SyncKeys | null,
  value: unknown,
  path: string,
): Promise<string | null> {
  if (!keys) return null;

  const envelope = asEnvelope(value);
  if (!envelope) return null;

  try {
    return await openString(keys.dataKey, envelope, path, 1);
  } catch {
    return null;
  }
}

/** Forgets everything unlocked. The arrays are wiped so a heap dump does not keep the keys. */
export function lockKeys(keys: SyncKeys | null): void {
  if (!keys) return;

  keys.masterKey.fill(0);
  keys.dataKey.fill(0);
  keys.commandKey.fill(0);
}

export function idleExpired(keys: SyncKeys | null, now = Date.now()): boolean {
  return keys !== null && now - keys.unlockedAt > UNLOCK_IDLE_MS;
}
