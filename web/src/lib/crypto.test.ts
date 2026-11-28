import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import {
  SyncCryptoError,
  canonicalCommand,
  canonicalJson,
  computeCommandProof,
  createVerifier,
  deriveDataKey,
  deriveKdfKey,
  deriveKey,
  deriveRecoveryKek,
  formatRecoveryKey,
  fromBase64,
  fromUtf8,
  openEnvelope,
  parseRecoveryKey,
  passSlotPath,
  recoverySlotPath,
  sealEnvelope,
  unwrapMasterKey,
  utf8,
  validateKdfParams,
  verifyCommandProof,
  verifyVerifier,
  verifierPath,
  wrapMasterKey,
} from './crypto';
import type { CommandProofInput, KdfParams } from './crypto';
import type { Envelope } from './protocol';

/**
 * The same docs/crypto-vectors.json the C# tests read. If this file passes on
 * both sides, the PC and the dashboard agree byte for byte on every derivation.
 */

interface Argon2Case {
  passphrase: string;
  key: string;
}

interface EnvelopeCase {
  key: string;
  plaintext: string;
  path: string;
  schemaVersion: number;
  nonce: string;
  envelope: Envelope;
}

interface Vectors {
  version: number;
  argon2id: { params: KdfParams; cases: Argon2Case[] };
  hkdf: { smk: string; cases: { info: string; key: string }[] };
  envelope: { cases: EnvelopeCase[] };
  slots: {
    uid: string;
    smk: string;
    kdf: KdfParams;
    passphrase: string;
    passSlot: { path: string; nonce: string; envelope: Envelope };
    recoveryKey: { raw: string; formatted: string; kek: string };
    recoverySlot: { path: string; nonce: string; envelope: Envelope };
  };
  verifier: { uid: string; metaKey: string; path: string; plaintext: string; nonce: string; envelope: Envelope };
  commandProof: {
    smk: string;
    commandKey: string;
    command: {
      deviceId: string;
      cmdId: string;
      type: string;
      payload: Record<string, unknown>;
      expiresAt: number;
      nonce: string;
      tier: number;
      stepUpAt: number | null;
    };
    canonical: string;
    proof: string;
  };
}

const vectorsPath = fileURLToPath(new URL('../../../docs/crypto-vectors.json', import.meta.url));
const vectors = JSON.parse(readFileSync(vectorsPath, 'utf8')) as Vectors;

/** Argon2id at 64 MiB / 3 passes is deliberately slow, so give these tests room. */
const SLOW = 60_000;

describe('KDF vectors', () => {
  it(
    'Argon2id derives the shared keys',
    async () => {
      for (const item of vectors.argon2id.cases) {
        const key = await deriveKdfKey(item.passphrase, vectors.argon2id.params);
        expect(key).toEqual(fromBase64(item.key));
      }
    },
    SLOW,
  );

  it('rejects weakened or malformed parameters', async () => {
    const base = vectors.argon2id.params;
    const weak = [
      { ...base, alg: 'argon2i' },
      { ...base, m: 32768 },
      { ...base, t: 2 },
      { ...base, p: 2 },
      { ...base, salt: 'AQIDBAUGBwg=' },
      { ...base, salt: 'not base64' },
      { ...base, m: 2_097_152 },
      { ...base, t: 17 },
    ];

    for (const params of weak) expect(validateKdfParams(params)).not.toBeNull();
    expect(validateKdfParams(base)).toBeNull();

    await expect(deriveKdfKey('correct horse battery staple', { ...base, m: 32768 })).rejects.toThrow(
      SyncCryptoError,
    );
  });
});

describe('HKDF vectors', () => {
  it('derives the data, command and metadata keys', async () => {
    const smk = fromBase64(vectors.hkdf.smk);

    for (const item of vectors.hkdf.cases) {
      const key = await deriveKey(smk, item.info);
      expect(key).toEqual(fromBase64(item.key));
    }

    expect(await deriveDataKey(smk)).toEqual(fromBase64(vectors.hkdf.cases[0]?.key ?? ''));
  });
});

describe('envelope vectors', () => {
  it('seals to the shared envelope and opens back to the plaintext', async () => {
    for (const item of vectors.envelope.cases) {
      const key = fromBase64(item.key);
      const nonce = fromBase64(fromHex(item.nonce));

      const sealed = await sealEnvelope(key, utf8(item.plaintext), item.path, item.schemaVersion, nonce);
      expect(sealed).toEqual(item.envelope);

      const opened = await openEnvelope(key, sealed, item.path, item.schemaVersion);
      expect(fromUtf8(opened)).toBe(item.plaintext);
    }
  });

  it('rejects tampered bytes, another path and another key', async () => {
    const item = vectors.envelope.cases[0];
    if (!item) throw new Error('the vectors file has no envelope case');

    const key = fromBase64(item.key);
    const combined = fromBase64(item.envelope.c);
    combined[0] = (combined[0] ?? 0) ^ 0x01;

    await expect(
      openEnvelope(key, { ...item.envelope, c: toBase64(combined) }, item.path, item.schemaVersion),
    ).rejects.toThrow(SyncCryptoError);

    await expect(openEnvelope(key, item.envelope, `${item.path}-other`, item.schemaVersion)).rejects.toThrow(
      SyncCryptoError,
    );

    const otherKey = await deriveKey(fromBase64(vectors.hkdf.smk), 'meta-v1');
    await expect(openEnvelope(otherKey, item.envelope, item.path, item.schemaVersion)).rejects.toThrow(
      SyncCryptoError,
    );
  });
});

describe('key slot vectors', () => {
  it(
    'unlocks the master key with the passphrase and with the recovery key',
    async () => {
      const slots = vectors.slots;
      const smk = fromBase64(slots.smk);

      const passKek = await deriveKdfKey(slots.passphrase, slots.kdf);
      const fromPassphrase = await unwrapMasterKey(slots.passSlot.envelope, passKek, passSlotPath(slots.uid));
      expect(fromPassphrase).toEqual(smk);

      const recoveryRaw = fromBase64(slots.recoveryKey.raw);
      expect(await deriveRecoveryKek(recoveryRaw)).toEqual(fromBase64(slots.recoveryKey.kek));

      const recoveryKek = await deriveRecoveryKek(recoveryRaw);
      const fromRecovery = await unwrapMasterKey(
        slots.recoverySlot.envelope,
        recoveryKek,
        recoverySlotPath(slots.uid),
      );
      expect(fromRecovery).toEqual(smk);

      const wrongKey = await deriveKdfKey('not the right passphrase', slots.kdf);
      await expect(unwrapMasterKey(slots.passSlot.envelope, wrongKey, passSlotPath(slots.uid))).rejects.toThrow(
        SyncCryptoError,
      );
    },
    SLOW,
  );

  it('round-trips the master key through a fresh wrap', async () => {
    const smk = fromBase64(vectors.slots.smk);
    const kek = await deriveKey(smk, 'data-v1');
    const path = passSlotPath('uid-wrap-test');

    const slot = await wrapMasterKey(smk, kek, path);
    expect(await unwrapMasterKey(slot, kek, path)).toEqual(smk);
  });
});

describe('recovery key', () => {
  it(
    'formats the shared raw key and parses it back',
    async () => {
      const raw = fromBase64(vectors.slots.recoveryKey.raw);

      expect(await formatRecoveryKey(raw)).toBe(vectors.slots.recoveryKey.formatted);
      expect(await parseRecoveryKey(vectors.slots.recoveryKey.formatted)).toEqual(raw);
      expect(await parseRecoveryKey(vectors.slots.recoveryKey.formatted.toLowerCase())).toEqual(raw);
    },
    SLOW,
  );

  it('rejects a wrong checksum and short input', async () => {
    const formatted = vectors.slots.recoveryKey.formatted;
    const corrupted = `${formatted.slice(0, -1)}H`;

    await expect(parseRecoveryKey(corrupted)).rejects.toThrow(SyncCryptoError);
    await expect(parseRecoveryKey('M2GT5-8X4MP')).rejects.toThrow(SyncCryptoError);
    await expect(parseRecoveryKey('')).rejects.toThrow(SyncCryptoError);
  });
});

describe('passphrase verifier', () => {
  it('accepts the metadata key and rejects any other key', async () => {
    const verifier = vectors.verifier;
    const metaKey = fromBase64(verifier.metaKey);
    const path = verifierPath(verifier.uid);

    expect(await verifyVerifier(metaKey, path, verifier.envelope)).toBe(true);

    const dataKey = await deriveKey(fromBase64(vectors.hkdf.smk), 'data-v1');
    expect(await verifyVerifier(dataKey, path, verifier.envelope)).toBe(false);
    expect(await verifyVerifier(metaKey, `${path}-other`, verifier.envelope)).toBe(false);

    const fresh = await createVerifier(metaKey, path);
    expect(await verifyVerifier(metaKey, path, fresh)).toBe(true);
  });
});

describe('command proof', () => {
  const block = vectors.commandProof;
  const command = block.command;
  const input: CommandProofInput = {
    deviceId: command.deviceId,
    cmdId: command.cmdId,
    type: command.type,
    payload: command.payload as unknown as CommandProofInput['payload'],
    expiresAt: command.expiresAt,
    nonce: command.nonce,
    tier: command.tier,
    stepUpAt: command.stepUpAt,
  };
  const commandKey = fromBase64(block.commandKey);

  it('produces the shared canonical form and proof', async () => {
    expect(canonicalCommand(input)).toBe(block.canonical);
    expect(await computeCommandProof(commandKey, input)).toBe(block.proof);
    expect(await verifyCommandProof(commandKey, input, block.proof)).toBe(true);
  });

  it('rejects a changed payload, another key and a malformed proof', async () => {
    const changed: CommandProofInput = { ...input, payload: { note: 'something else' } };

    expect(await verifyCommandProof(commandKey, changed, block.proof)).toBe(false);

    const dataKey = await deriveDataKey(fromBase64(block.smk));
    expect(await verifyCommandProof(dataKey, input, block.proof)).toBe(false);

    expect(await verifyCommandProof(commandKey, input, 'not base64!')).toBe(false);
    expect(await verifyCommandProof(commandKey, input, undefined)).toBe(false);
  });

  it('sorts keys and escapes exactly like the PC', () => {
    expect(canonicalJson({ b: 2, a: [1, true, null], 'é': 'ü' })).toBe('{"a":[1,true,null],"b":2,"é":"ü"}');
    expect(canonicalJson({ control: 'tab\tnul\u0001' })).toBe('{"control":"tab\\tnul\\u0001"}');
    expect(() => canonicalJson({ float: 1.5 })).toThrow(SyncCryptoError);
  });
});

function fromHex(hex: string): string {
  const bytes = new Uint8Array(hex.length / 2);
  for (let i = 0; i < bytes.length; i += 1) bytes[i] = Number.parseInt(hex.slice(i * 2, i * 2 + 2), 16);
  return toBase64(bytes);
}

function toBase64(bytes: Uint8Array): string {
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}
