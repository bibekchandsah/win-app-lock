/**
 * Browser mirror of the C# Sync crypto core (sync.md §6).
 *
 * Only the primitives the spec names are used: Argon2id (hash-wasm, the same
 * pinned build the dashboard ships), HKDF-SHA256, AES-256-GCM and HMAC-SHA256
 * through WebCrypto, plus the existing Crockford-Base32 recovery key format.
 * The shared vectors in docs/crypto-vectors.json are the contract between this
 * file and src/AppLock/Sync/Crypto; both test suites read the same file.
 */

import { argon2id } from 'hash-wasm';
import type { Envelope } from './protocol';

/** A crypto precondition failed; the UI shows the message instead of crashing. */
export class SyncCryptoError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'SyncCryptoError';
  }
}

export const ENVELOPE_VERSION = 1;
export const NONCE_BYTES = 12;
export const TAG_BYTES = 16;
export const KEY_BYTES = 32;

/** HKDF info labels; the byte values must match SyncKeys in C#. */
export const KEY_INFO = {
  data: 'data-v1',
  command: 'cmd-v1',
  meta: 'meta-v1',
  recovery: 'sync-recovery-v1',
} as const;

/** The constant the verifier encrypts; decrypting it proves the passphrase is right. */
export const VERIFIER_PLAINTEXT = 'applock-sync-verifier-v1';

// ---------------------------------------------------------------- bytes and base64

const encoder = new TextEncoder();
const decoder = new TextDecoder();

export function utf8(text: string): Uint8Array<ArrayBuffer> {
  return new Uint8Array(encoder.encode(text));
}

/** WebCrypto only accepts ArrayBuffer-backed views, so hand it an owned copy. */
function webCryptoBytes(bytes: Uint8Array): Uint8Array<ArrayBuffer> {
  return new Uint8Array(bytes);
}

export function fromUtf8(bytes: Uint8Array): string {
  return decoder.decode(bytes);
}

export function toBase64(bytes: Uint8Array): string {
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}

/** Throws SyncCryptoError when the text is not valid base64. */
export function fromBase64(text: string): Uint8Array<ArrayBuffer> {
  let binary: string;
  try {
    binary = atob(text);
  } catch {
    throw new SyncCryptoError('The value is not valid base64.');
  }

  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) bytes[i] = binary.charCodeAt(i);
  return bytes;
}

function bytesEqualConstantTime(a: Uint8Array, b: Uint8Array): boolean {
  if (a.length !== b.length) return false;

  let difference = 0;
  for (let i = 0; i < a.length; i += 1) difference |= (a[i] ?? 0) ^ (b[i] ?? 0);
  return difference === 0;
}

// ---------------------------------------------------------------- KDF (Argon2id)

/** The stored, versioned Argon2id parameters; floors are enforced on read as well as write. */
export interface KdfParams {
  readonly alg: string;
  readonly m: number;
  readonly t: number;
  readonly p: number;
  readonly salt: string;
}

export const KDF_ALGORITHM = 'argon2id';
export const KDF_MIN_MEMORY_KB = 65536; // 64 MiB
export const KDF_MIN_ITERATIONS = 3;
export const KDF_PARALLELISM = 1;
export const KDF_MIN_SALT_BYTES = 16;
export const KDF_MAX_SALT_BYTES = 64;

/** Null when the parameters meet the shipped minimums, otherwise the reason. */
export function validateKdfParams(params: KdfParams): string | null {
  if (params.alg !== KDF_ALGORITHM) return 'Only Argon2id is accepted.';
  if (!Number.isInteger(params.m) || params.m < KDF_MIN_MEMORY_KB) {
    return `Argon2id memory must be at least ${KDF_MIN_MEMORY_KB} KiB (64 MiB).`;
  }
  if (!Number.isInteger(params.t) || params.t < KDF_MIN_ITERATIONS) {
    return `Argon2id needs at least ${KDF_MIN_ITERATIONS} iterations.`;
  }
  if (params.p !== KDF_PARALLELISM) return 'Argon2id parallelism must be 1.';
  if (params.m > 1_048_576) return 'Argon2id memory is unreasonably large.';
  if (params.t > 16) return 'Argon2id iterations are unreasonably high.';

  let salt: Uint8Array;
  try {
    salt = fromBase64(params.salt);
  } catch {
    return 'The KDF salt is not valid base64.';
  }

  if (salt.length < KDF_MIN_SALT_BYTES || salt.length > KDF_MAX_SALT_BYTES) {
    return 'The KDF salt must be 16 to 64 bytes.';
  }

  return null;
}

/** Argon2id (RFC 9106) with floors-checked parameters; 32-byte output. */
export async function deriveKdfKey(passphrase: string, params: KdfParams): Promise<Uint8Array> {
  const problem = validateKdfParams(params);
  if (problem !== null) throw new SyncCryptoError(problem);

  return argon2id({
    password: passphrase,
    salt: fromBase64(params.salt),
    parallelism: params.p,
    iterations: params.t,
    memorySize: params.m,
    hashLength: KEY_BYTES,
    outputType: 'binary',
  });
}

// ---------------------------------------------------------------- HKDF-SHA256

/** HKDF-SHA256 with no salt and a fixed info label, mirrored exactly by the PC. */
export async function deriveKey(ikm: Uint8Array, info: string, length = KEY_BYTES): Promise<Uint8Array> {
  if (ikm.length === 0) throw new SyncCryptoError('HKDF input key material is missing.');
  if (length < 16 || length > 64) throw new SyncCryptoError('HKDF output must be 16 to 64 bytes.');

  const base = await crypto.subtle.importKey('raw', webCryptoBytes(ikm), 'HKDF', false, ['deriveBits']);
  const bits = await crypto.subtle.deriveBits(
    { name: 'HKDF', hash: 'SHA-256', salt: new Uint8Array(0), info: utf8(info) },
    base,
    length * 8,
  );

  return new Uint8Array(bits);
}

export function deriveDataKey(smk: Uint8Array): Promise<Uint8Array> {
  return deriveKey(smk, KEY_INFO.data);
}

export function deriveCommandKey(smk: Uint8Array): Promise<Uint8Array> {
  return deriveKey(smk, KEY_INFO.command);
}

export function deriveMetaKey(smk: Uint8Array): Promise<Uint8Array> {
  return deriveKey(smk, KEY_INFO.meta);
}

// ---------------------------------------------------------------- envelopes

/** AAD is `<database path>|<schema version>`, so a value cannot move to another node. */
export function buildAad(databasePath: string, schemaVersion: number): Uint8Array {
  return utf8(`${databasePath}|${schemaVersion}`);
}

async function importAesKey(key: Uint8Array): Promise<CryptoKey> {
  if (key.length !== KEY_BYTES) throw new SyncCryptoError('Sync keys are 32 bytes (AES-256).');
  return crypto.subtle.importKey('raw', webCryptoBytes(key), 'AES-GCM', false, ['encrypt', 'decrypt']);
}

/** Deterministic-nonce variant, used by the shared vectors and by callers that drew a nonce. */
export async function sealEnvelope(
  key: Uint8Array,
  plaintext: Uint8Array,
  databasePath: string,
  schemaVersion: number,
  nonce?: Uint8Array,
): Promise<Envelope> {
  const iv = nonce ?? crypto.getRandomValues(new Uint8Array(NONCE_BYTES));
  if (iv.length !== NONCE_BYTES) throw new SyncCryptoError('The envelope nonce must be 12 bytes.');

  const aesKey = await importAesKey(key);
  const sealed = await crypto.subtle.encrypt(
    {
      name: 'AES-GCM',
      iv: webCryptoBytes(iv),
      additionalData: webCryptoBytes(buildAad(databasePath, schemaVersion)),
      tagLength: TAG_BYTES * 8,
    },
    aesKey,
    webCryptoBytes(plaintext),
  );

  return { v: ENVELOPE_VERSION, n: toBase64(iv), c: toBase64(new Uint8Array(sealed)) };
}

export function sealString(
  key: Uint8Array,
  plaintext: string,
  databasePath: string,
  schemaVersion: number,
): Promise<Envelope> {
  return sealEnvelope(key, utf8(plaintext), databasePath, schemaVersion);
}

export async function openEnvelope(
  key: Uint8Array,
  envelope: Envelope,
  databasePath: string,
  schemaVersion: number,
): Promise<Uint8Array> {
  if (envelope.v !== ENVELOPE_VERSION) {
    throw new SyncCryptoError(`Unsupported envelope version ${String(envelope.v)}.`);
  }

  const nonce = fromBase64(envelope.n);
  const combined = fromBase64(envelope.c);
  if (nonce.length !== NONCE_BYTES || combined.length < TAG_BYTES) {
    throw new SyncCryptoError('The envelope has an invalid nonce or ciphertext length.');
  }

  const aesKey = await importAesKey(key);
  try {
    const opened = await crypto.subtle.decrypt(
      {
        name: 'AES-GCM',
        iv: webCryptoBytes(nonce),
        additionalData: webCryptoBytes(buildAad(databasePath, schemaVersion)),
        tagLength: TAG_BYTES * 8,
      },
      aesKey,
      webCryptoBytes(combined),
    );
    return new Uint8Array(opened);
  } catch {
    throw new SyncCryptoError(
      'Could not decrypt: the key is wrong, the data was changed, or it belongs to another node.',
    );
  }
}

export async function openString(
  key: Uint8Array,
  envelope: Envelope,
  databasePath: string,
  schemaVersion: number,
): Promise<string> {
  return fromUtf8(await openEnvelope(key, envelope, databasePath, schemaVersion));
}

// ---------------------------------------------------------------- key slots and verifier

export function passSlotPath(uid: string): string {
  return `users/${uid}/crypto/slots/pass`;
}

export function recoverySlotPath(uid: string): string {
  return `users/${uid}/crypto/slots/recovery`;
}

export function verifierPath(uid: string): string {
  return `users/${uid}/crypto/verifier`;
}

/** AES-256-GCM wrap of the Sync Master Key under a KEK, bound to its slot path. */
export function wrapMasterKey(masterKey: Uint8Array, kek: Uint8Array, slotPath: string): Promise<Envelope> {
  return sealEnvelope(kek, masterKey, slotPath, ENVELOPE_VERSION);
}

export async function unwrapMasterKey(envelope: Envelope, kek: Uint8Array, slotPath: string): Promise<Uint8Array> {
  const masterKey = await openEnvelope(kek, envelope, slotPath, ENVELOPE_VERSION);
  if (masterKey.length !== KEY_BYTES) throw new SyncCryptoError('The key slot does not hold a valid master key.');

  return masterKey;
}

export function createVerifier(metaKey: Uint8Array, path: string): Promise<Envelope> {
  return sealString(metaKey, VERIFIER_PLAINTEXT, path, ENVELOPE_VERSION);
}

/** True when the verifier decrypts to the constant; a wrong key or tampering is false. */
export async function verifyVerifier(
  metaKey: Uint8Array,
  path: string,
  verifier: Envelope,
): Promise<boolean> {
  try {
    const plaintext = await openEnvelope(metaKey, verifier, path, ENVELOPE_VERSION);
    return bytesEqualConstantTime(plaintext, utf8(VERIFIER_PLAINTEXT));
  } catch {
    return false;
  }
}

// ---------------------------------------------------------------- canonical JSON and command proofs

export type CanonicalValue =
  | null
  | boolean
  | number
  | string
  | CanonicalValue[]
  | { readonly [key: string]: CanonicalValue };

function quote(text: string): string {
  let out = '"';

  for (const character of text) {
    switch (character) {
      case '"':
        out += '\\"';
        break;
      case '\\':
        out += '\\\\';
        break;
      case '\b':
        out += '\\b';
        break;
      case '\f':
        out += '\\f';
        break;
      case '\n':
        out += '\\n';
        break;
      case '\r':
        out += '\\r';
        break;
      case '\t':
        out += '\\t';
        break;
      default: {
        const code = character.codePointAt(0) ?? 0;
        out += code < 0x20 ? `\\u${code.toString(16).toUpperCase().padStart(4, '0')}` : character;
        break;
      }
    }
  }

  return `${out}"`;
}

/**
 * No whitespace, keys in ordinal order, integers only, a fixed escape table and
 * raw UTF-8 for everything else — the same rules as CanonicalJson.cs.
 */
export function canonicalJson(value: CanonicalValue): string {
  if (value === null) return 'null';

  switch (typeof value) {
    case 'boolean':
      return value ? 'true' : 'false';
    case 'number':
      // Command payloads only carry integers; a float would make the canonical
      // form depend on number formatting, so refuse it instead.
      if (!Number.isInteger(value)) throw new SyncCryptoError('Canonical JSON only supports integer numbers.');
      return String(value);
    case 'string':
      return quote(value);
    case 'object': {
      if (Array.isArray(value)) return `[${value.map(canonicalJson).join(',')}]`;

      const record = value as { readonly [key: string]: CanonicalValue };
      const keys = Object.keys(record).sort();
      return `{${keys.map((key) => `${quote(key)}:${canonicalJson(record[key])}`).join(',')}}`;
    }
    default:
      throw new SyncCryptoError('Canonical JSON does not support this value.');
  }
}

/** The fields a command proof covers (sync.md §5.5). */
export interface CommandProofInput {
  readonly deviceId: string;
  readonly cmdId: string;
  readonly type: string;
  readonly payload: CanonicalValue;
  readonly expiresAt: number;
  readonly nonce: string;
  readonly tier: number;
  readonly stepUpAt: number | null;
}

export function canonicalCommand(input: CommandProofInput): string {
  return (
    `{"deviceId":${quote(input.deviceId)}` +
    `,"cmdId":${quote(input.cmdId)}` +
    `,"type":${quote(input.type)}` +
    `,"payload":${input.payload === null ? 'null' : canonicalJson(input.payload)}` +
    `,"expiresAt":${String(input.expiresAt)}` +
    `,"nonce":${quote(input.nonce)}` +
    `,"tier":${String(input.tier)}` +
    `,"stepUpAt":${input.stepUpAt === null ? 'null' : String(input.stepUpAt)}}`
  );
}

async function hmacSha256(key: Uint8Array, message: Uint8Array): Promise<Uint8Array> {
  if (key.length !== KEY_BYTES) throw new SyncCryptoError('The command key is 32 bytes.');

  const hmacKey = await crypto.subtle.importKey('raw', webCryptoBytes(key), { name: 'HMAC', hash: 'SHA-256' }, false, [
    'sign',
  ]);
  return new Uint8Array(await crypto.subtle.sign('HMAC', hmacKey, webCryptoBytes(message)));
}

/** HMAC-SHA256 over the canonical command, keyed with cmd-v1. */
export async function computeCommandProof(commandKey: Uint8Array, input: CommandProofInput): Promise<string> {
  return toBase64(await hmacSha256(commandKey, utf8(canonicalCommand(input))));
}

/** Constant-time comparison; malformed base64 is simply a failed proof. */
export async function verifyCommandProof(
  commandKey: Uint8Array,
  input: CommandProofInput,
  proof: string | undefined,
): Promise<boolean> {
  if (!proof) return false;

  let provided: Uint8Array;
  try {
    provided = fromBase64(proof);
  } catch {
    return false;
  }

  const expected = await hmacSha256(commandKey, utf8(canonicalCommand(input)));
  return bytesEqualConstantTime(provided, expected);
}

// ---------------------------------------------------------------- recovery key

// Crockford Base32 (no I, L, O, U) with the friendly aliases the Vault already accepts.
const BASE32_ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
const RECOVERY_KEY_BYTES = 20;

const charToValue = new Map<string, number>();
for (let index = 0; index < BASE32_ALPHABET.length; index += 1) {
  const character = BASE32_ALPHABET[index] ?? '';
  charToValue.set(character, index);
  charToValue.set(character.toLowerCase(), index);
}
charToValue.set('O', 0);
charToValue.set('o', 0);
charToValue.set('I', 1);
charToValue.set('i', 1);
charToValue.set('L', 1);
charToValue.set('l', 1);

function encodeBase32(bytes: Uint8Array): string {
  let out = '';
  let bitBuffer = 0;
  let bitCount = 0;

  for (const byte of bytes) {
    bitBuffer = (bitBuffer << 8) | byte;
    bitCount += 8;
    while (bitCount >= 5) {
      bitCount -= 5;
      out += BASE32_ALPHABET[(bitBuffer >> bitCount) & 0x1f];
    }
  }

  if (bitCount > 0) out += BASE32_ALPHABET[(bitBuffer << (5 - bitCount)) & 0x1f];
  return out;
}

function decodeBase32(text: string): Uint8Array {
  const output = new Uint8Array(Math.floor((text.length * 5) / 8));
  let bitBuffer = 0;
  let bitCount = 0;
  let index = 0;

  for (const character of text) {
    const value = charToValue.get(character);
    if (value === undefined) throw new SyncCryptoError('Recovery key contains invalid characters.');

    bitBuffer = (bitBuffer << 5) | value;
    bitCount += 5;

    if (bitCount >= 8) {
      bitCount -= 8;
      output[index] = (bitBuffer >> bitCount) & 0xff;
      index += 1;
    }
  }

  return output;
}

async function checksum(rawKey: Uint8Array): Promise<Uint8Array> {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', webCryptoBytes(rawKey)));
  return digest.slice(0, 5);
}

/** 20 raw bytes as eight groups of five Crockford Base32 characters plus a 5-byte checksum. */
export async function formatRecoveryKey(rawKey: Uint8Array): Promise<string> {
  if (rawKey.length !== RECOVERY_KEY_BYTES) {
    throw new SyncCryptoError('Recovery key raw bytes must be exactly 20 bytes (160 bits).');
  }

  const combined = new Uint8Array(RECOVERY_KEY_BYTES + 5);
  combined.set(rawKey, 0);
  combined.set(await checksum(rawKey), RECOVERY_KEY_BYTES);

  const characters = encodeBase32(combined);
  return Array.from({ length: 8 }, (_, group) => characters.slice(group * 5, group * 5 + 5)).join('-');
}

/** Validates the format and checksum and returns the 20 raw bytes. */
export async function parseRecoveryKey(formattedKey: string): Promise<Uint8Array> {
  if (formattedKey.trim().length === 0) throw new SyncCryptoError('Recovery key cannot be empty.');

  const clean = formattedKey.replace(/-/g, '').replace(/ /g, '').trim().toUpperCase();
  if (clean.length !== 40) {
    throw new SyncCryptoError(`Recovery key must be 40 characters (8 groups of 5). Got ${String(clean.length)}.`);
  }

  const combined = decodeBase32(clean);
  const rawKey = combined.slice(0, RECOVERY_KEY_BYTES);
  const given = combined.slice(RECOVERY_KEY_BYTES);

  if (!bytesEqualConstantTime(given, await checksum(rawKey))) {
    throw new SyncCryptoError('Recovery key checksum verification failed. Please check for typing mistakes.');
  }

  return rawKey;
}

/** Expands the 160-bit key into the 256-bit recovery KEK. */
export function deriveRecoveryKek(rawKey: Uint8Array): Promise<Uint8Array> {
  return deriveKey(rawKey, KEY_INFO.recovery);
}
