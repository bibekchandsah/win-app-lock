// Regenerates docs/crypto-vectors.json, the file both the C# tests and the web tests must pass.
//
//   cd web && node scripts/gen-crypto-vectors.mjs
//
// Every value here is produced with a published primitive: Argon2id comes from hash-wasm (the same
// pinned WASM library the dashboard uses), and HKDF-SHA256, AES-256-GCM and HMAC-SHA256 come from
// Node's OpenSSL bindings. Changing the scheme means regenerating this file and fixing both sides
// until the tests are green again.

import { writeFileSync } from 'node:fs';
import { createCipheriv, createHash, createHmac, hkdfSync } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { argon2id } from 'hash-wasm';

const b64 = (buffer) => Buffer.from(buffer).toString('base64');
const utf8 = (text) => Buffer.from(text, 'utf8');

const VERSION = 1;
const VERIFIER_PLAINTEXT = 'applock-sync-verifier-v1';

const kdf = { alg: 'argon2id', m: 65536, t: 3, p: 1, salt: b64(Buffer.from('0102030405060708090a0b0c0d0e0f10', 'hex')) };

// ---------------------------------------------------------------- canonical JSON (mirrors both sides)

function quote(text) {
  let out = '"';
  for (const character of text) {
    const code = character.codePointAt(0);
    switch (character) {
      case '"': out += '\\"'; break;
      case '\\': out += '\\\\'; break;
      case '\b': out += '\\b'; break;
      case '\f': out += '\\f'; break;
      case '\n': out += '\\n'; break;
      case '\r': out += '\\r'; break;
      case '\t': out += '\\t'; break;
      default:
        out += code < 0x20 ? `\\u${code.toString(16).toUpperCase().padStart(4, '0')}` : character;
    }
  }
  return out + '"';
}

function canonical(value) {
  if (value === null) return 'null';
  if (typeof value === 'number') {
    if (!Number.isInteger(value)) throw new Error('canonical JSON only supports integers');
    return String(value);
  }
  if (typeof value === 'string') return quote(value);
  if (typeof value === 'boolean') return value ? 'true' : 'false';
  if (Array.isArray(value)) return `[${value.map(canonical).join(',')}]`;
  const keys = Object.keys(value).sort();
  return `{${keys.map((key) => `${quote(key)}:${canonical(value[key])}`).join(',')}}`;
}

// ---------------------------------------------------------------- primitives

const hkdf = (ikm, info) => Buffer.from(hkdfSync('sha256', ikm, Buffer.alloc(0), utf8(info), 32));

function seal(key, plaintext, aad, nonce) {
  const cipher = createCipheriv('aes-256-gcm', key, Buffer.from(nonce));
  cipher.setAAD(aad);
  const ciphertext = Buffer.concat([cipher.update(plaintext), cipher.final()]);
  return { v: 1, n: b64(nonce), c: b64(Buffer.concat([ciphertext, cipher.getAuthTag()])) };
}

const aad = (path, schema) => utf8(`${path}|${schema}`);

// ---------------------------------------------------------------- recovery key format (Crockford Base32, 8x5)

const ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';

function base32Encode(bytes) {
  let bits = 0;
  let value = 0;
  let out = '';
  for (const byte of bytes) {
    value = (value << 8) | byte;
    bits += 8;
    while (bits >= 5) {
      bits -= 5;
      out += ALPHABET[(value >> bits) & 0x1f];
    }
  }
  if (bits > 0) out += ALPHABET[(value << (5 - bits)) & 0x1f];
  return out;
}

// ---------------------------------------------------------------- build the file

const saltBytes = Buffer.from(kdf.salt, 'base64');
const argon2Cases = [];
for (const passphrase of ['correct horse battery staple', 'Tr0ub4dor&3']) {
  const key = await argon2id({
    password: passphrase,
    salt: saltBytes,
    parallelism: kdf.p,
    iterations: kdf.t,
    memorySize: kdf.m,
    hashLength: 32,
    outputType: 'binary',
  });
  argon2Cases.push({ passphrase, key: b64(key) });
}

const smk = Buffer.from(Array.from({ length: 32 }, (_, i) => i + 1));
const passphrase = 'correct horse battery staple';
const passKek = await argon2id({
  password: passphrase,
  salt: saltBytes,
  parallelism: kdf.p,
  iterations: kdf.t,
  memorySize: kdf.m,
  hashLength: 32,
  outputType: 'binary',
});

const uid = 'alice-uid-1234567890';
const passPath = `users/${uid}/crypto/slots/pass`;
const recoveryPath = `users/${uid}/crypto/slots/recovery`;
const verifierPath = `users/${uid}/crypto/verifier`;

const rawRecovery = Buffer.from(Array.from({ length: 20 }, (_, i) => 0xa0 + i));
const recoveryKek = hkdf(rawRecovery, 'sync-recovery-v1');
const metaKey = hkdf(smk, 'meta-v1');

const command = {
  deviceId: '0123456789abcdef0123456789abcdef',
  cmdId: 'cmd_0001-abcdef',
  type: 'power.lock',
  payload: { note: 'line\nbreak "quoted" \\ and ünïcode', flags: [true, false, null], count: 3, zeta: 'z', alpha: 'a' },
  expiresAt: 1790000030000,
  nonce: 'BBBBBBBBBBBBBBBB',
  tier: 1,
  stepUpAt: null,
};

const canonicalCommand = `{"deviceId":${quote(command.deviceId)},"cmdId":${quote(command.cmdId)},"type":${quote(command.type)},"payload":${canonical(command.payload)},"expiresAt":${command.expiresAt},"nonce":${quote(command.nonce)},"tier":${command.tier},"stepUpAt":null}`;
const cmdKey = hkdf(smk, 'cmd-v1');
const proof = createHmac('sha256', cmdKey).update(utf8(canonicalCommand)).digest();

const envelopeOne = seal(hkdf(smk, 'data-v1'), utf8('note: café ☕'), aad('users/alice/sync/notes/note_1', 1), Buffer.from('000102030405060708090a0b', 'hex'));
const envelopeTwo = seal(hkdf(smk, 'data-v1'), Buffer.alloc(0), aad('users/alice/devices/0123456789abcdef0123456789abcdef/data/media', 1), Buffer.from('101112131415161718191a1b', 'hex'));

const vectors = {
  version: VERSION,
  notes: 'Shared C#/TypeScript crypto vectors for AppLock Sync. Generated by web/scripts/gen-crypto-vectors.mjs. Both implementations must pass every case before any data is synced.',
  argon2id: {
    params: kdf,
    cases: argon2Cases,
  },
  hkdf: {
    smk: b64(smk),
    cases: [
      { info: 'data-v1', key: b64(hkdf(smk, 'data-v1')) },
      { info: 'cmd-v1', key: b64(hkdf(smk, 'cmd-v1')) },
      { info: 'meta-v1', key: b64(hkdf(smk, 'meta-v1')) },
    ],
  },
  envelope: {
    cases: [
      {
        key: b64(hkdf(smk, 'data-v1')),
        plaintext: 'note: café ☕',
        path: 'users/alice/sync/notes/note_1',
        schemaVersion: 1,
        nonce: '000102030405060708090a0b',
        envelope: envelopeOne,
      },
      {
        key: b64(hkdf(smk, 'data-v1')),
        plaintext: '',
        path: `users/alice/devices/0123456789abcdef0123456789abcdef/data/media`,
        schemaVersion: 1,
        nonce: '101112131415161718191a1b',
        envelope: envelopeTwo,
      },
    ],
  },
  slots: {
    uid,
    smk: b64(smk),
    kdf,
    passphrase,
    passSlot: {
      path: passPath,
      nonce: '202122232425262728292a2b',
      envelope: seal(passKek, smk, aad(passPath, 1), Buffer.from('202122232425262728292a2b', 'hex')),
    },
    recoveryKey: {
      raw: b64(rawRecovery),
      formatted: '', // filled in below
      kek: b64(recoveryKek),
    },
    recoverySlot: {
      path: recoveryPath,
      nonce: '303132333435363738393a3b',
      envelope: seal(recoveryKek, smk, aad(recoveryPath, 1), Buffer.from('303132333435363738393a3b', 'hex')),
    },
  },
  verifier: {
    uid,
    metaKey: b64(metaKey),
    path: verifierPath,
    plaintext: VERIFIER_PLAINTEXT,
    nonce: '404142434445464748494a4b',
    envelope: seal(metaKey, utf8(VERIFIER_PLAINTEXT), aad(verifierPath, 1), Buffer.from('404142434445464748494a4b', 'hex')),
  },
  commandProof: {
    smk: b64(smk),
    commandKey: b64(cmdKey),
    command,
    canonical: canonicalCommand,
    proof: b64(proof),
  },
};

// Recovery key formatting: 20 bytes + first 5 bytes of SHA-256, Crockford Base32, 8 groups of 5.
const digest = createHash('sha256').update(rawRecovery).digest();
const encoded = base32Encode(Buffer.concat([rawRecovery, digest.subarray(0, 5)]));
vectors.slots.recoveryKey.formatted = encoded.match(/.{5}/g).join('-');

const outPath = fileURLToPath(new URL('../../docs/crypto-vectors.json', import.meta.url));
writeFileSync(outPath, `${JSON.stringify(vectors, null, 2)}\n`, 'utf8');
console.log(`Wrote ${outPath}`);
console.log(`recovery key: ${vectors.slots.recoveryKey.formatted}`);
