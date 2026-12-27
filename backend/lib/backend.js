// Shared helpers for the AppLock backend on Vercel.
// Every secret comes from the environment variables set in the Vercel project.

import net from 'node:net';

const IDENTITY_TOOLKIT = 'https://identitytoolkit.googleapis.com/v1';
const TOKEN_CACHE_MS = 5 * 60 * 1000;
const tokenCache = new Map();

export function sendJson(res, status, body) {
  sendText(res, status, JSON.stringify(body), 'application/json; charset=utf-8');
}

export function sendText(res, status, text, contentType) {
  res.statusCode = status;
  res.setHeader('content-type', contentType || 'text/plain; charset=utf-8');
  res.setHeader('cache-control', 'no-store');
  res.end(text);
}

export function env(name) {
  return (process.env[name] || '').trim();
}

export function bearerToken(req) {
  const headers = req.headers || {};
  const raw = headers.authorization || headers.Authorization || '';
  const value = Array.isArray(raw) ? raw[0] : String(raw);
  return value.toLowerCase().startsWith('bearer ') ? value.slice(7).trim() : '';
}

/** The public IP address of the PC that called this backend. */
export function clientIp(req) {
  const headers = req.headers || {};
  const candidates = [];
  const real = headers['x-real-ip'];
  if (real) candidates.push(String(real));

  const forwarded = headers['x-forwarded-for'];
  if (forwarded) {
    const value = Array.isArray(forwarded) ? forwarded.join(',') : String(forwarded);
    candidates.push(...value.split(','));
  }

  for (const candidate of candidates) {
    const ip = candidate.trim();
    if (net.isIP(ip) !== 0) return ip;
  }
  return '';
}

function isAllowed(uid) {
  const allowed = env('ALLOWED_UIDS')
    .split(',')
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
  return allowed.length === 0 || allowed.includes(uid);
}

/**
 * Checks the Firebase ID token of the caller and writes the error response when it is missing,
 * invalid or not allowed. Returns { uid, token } when the call may continue, or null.
 */
export async function requireUser(req, res) {
  const apiKey = env('FIREBASE_API_KEY');
  if (!apiKey) {
    sendJson(res, 500, { message: 'The backend has no FIREBASE_API_KEY set.' });
    return null;
  }

  const token = bearerToken(req);
  if (!token) {
    sendJson(res, 401, { message: 'Sign in first.' });
    return null;
  }

  const now = Date.now();
  const cached = tokenCache.get(token);
  if (cached && cached.expiresAt > now) {
    if (!isAllowed(cached.uid)) {
      sendJson(res, 403, { message: 'This account is not allowed to use this backend.' });
      return null;
    }
    return { uid: cached.uid, token };
  }

  const response = await fetch(
    `${IDENTITY_TOOLKIT}/accounts:lookup?key=${encodeURIComponent(apiKey)}`,
    {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ idToken: token }),
    },
  );

  const data = await response.json().catch(() => ({}));
  const user = Array.isArray(data.users) ? data.users[0] : null;
  const uid = user && typeof user.localId === 'string' ? user.localId : '';

  if (!response.ok || !uid) {
    sendJson(res, 401, { message: 'The sign-in session is not valid. Sign in again.' });
    return null;
  }

  if (tokenCache.size > 500) tokenCache.clear();
  tokenCache.set(token, { uid, expiresAt: now + TOKEN_CACHE_MS });

  if (!isAllowed(uid)) {
    sendJson(res, 403, { message: 'This account is not allowed to use this backend.' });
    return null;
  }

  return { uid, token };
}

/** Reads the request body as bytes, also when Vercel already parsed it. */
export async function readRawBody(req) {
  const body = req.body;
  if (Buffer.isBuffer(body)) return body;
  if (body instanceof Uint8Array) return Buffer.from(body);
  if (typeof body === 'string') return Buffer.from(body, 'utf8');

  const chunks = [];
  for await (const chunk of req) {
    chunks.push(Buffer.isBuffer(chunk) ? chunk : Buffer.from(chunk));
  }
  return Buffer.concat(chunks);
}

/** Reads the request body as text, also when Vercel already parsed it as JSON. */
export async function readTextBody(req) {
  const body = req.body;
  if (typeof body === 'string') return body;
  if (Buffer.isBuffer(body)) return body.toString('utf8');
  if (body && typeof body === 'object' && !(body instanceof Uint8Array)) {
    return JSON.stringify(body);
  }
  return (await readRawBody(req)).toString('utf8');
}
