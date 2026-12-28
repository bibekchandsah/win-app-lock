// Shared helpers for the AppLock backend on Vercel.
// One deployment can serve several projects. The caller picks a project with the
// X-Backend-Project header. Without the header the backend uses DEFAULT_PROJECT
// (default: "applock"), which reads the flat environment variables.
// Other projects are defined in the BACKEND_PROJECTS JSON environment variable.
// Every secret comes from the environment variables set in the Vercel project.

import net from 'node:net';

const IDENTITY_TOOLKIT = 'https://identitytoolkit.googleapis.com/v1';
const TOKEN_CACHE_MS = 5 * 60 * 1000;
const tokenCache = new Map();
const PROJECT_NAME = /^[a-z0-9][a-z0-9_-]{0,63}$/;

let projectListCache = { raw: null, projects: {}, error: '' };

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

export function defaultProjectName() {
  return (env('DEFAULT_PROJECT') || 'applock').toLowerCase();
}

/** The project name from the X-Backend-Project header, or the default project. */
export function projectName(req) {
  const headers = req.headers || {};
  const raw = headers['x-backend-project'] ?? headers['X-Backend-Project'] ?? '';
  const value = (Array.isArray(raw) ? raw[0] : String(raw)).trim().toLowerCase();
  return value || defaultProjectName();
}

function clean(value) {
  return typeof value === 'string' ? value.trim() : '';
}

function listOf(value) {
  if (Array.isArray(value)) return value.map((item) => String(item).trim()).filter((item) => item.length > 0);
  if (typeof value === 'string') return value.split(',').map((item) => item.trim()).filter((item) => item.length > 0);
  return [];
}

function firebaseKeysOf(entry) {
  const keys = listOf(entry.firebaseApiKeys);
  const single = clean(entry.firebaseApiKey);
  if (single && !keys.includes(single)) keys.unshift(single);
  return keys;
}

function normalizeProject(name, entry) {
  return {
    name,
    firebaseApiKeys: firebaseKeysOf(entry),
    allowedUids: listOf(entry.allowedUids),
    githubToken: clean(entry.githubToken),
    githubOwner: clean(entry.githubOwner),
    githubRepo: clean(entry.githubRepo),
    ipinfoToken: clean(entry.ipinfoToken),
    iplocateToken: clean(entry.iplocateToken),
  };
}

/** Reads and caches BACKEND_PROJECTS. Returns { projects, error }. */
function loadProjects() {
  const raw = env('BACKEND_PROJECTS');
  if (projectListCache.raw === raw) return projectListCache;

  if (!raw) {
    projectListCache = { raw, projects: {}, error: '' };
    return projectListCache;
  }

  let parsed;
  try {
    parsed = JSON.parse(raw);
  } catch {
    projectListCache = { raw, projects: {}, error: 'BACKEND_PROJECTS is not valid JSON.' };
    return projectListCache;
  }

  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed) ||
      !parsed.projects || typeof parsed.projects !== 'object' || Array.isArray(parsed.projects)) {
    projectListCache = { raw, projects: {}, error: 'BACKEND_PROJECTS must be JSON with a "projects" object.' };
    return projectListCache;
  }

  const projects = {};
  for (const [key, value] of Object.entries(parsed.projects)) {
    const name = key.trim().toLowerCase();
    if (!PROJECT_NAME.test(name) || !value || typeof value !== 'object' || Array.isArray(value)) continue;
    projects[name] = normalizeProject(name, value);
  }

  projectListCache = { raw, projects, error: '' };
  return projectListCache;
}

/**
 * Finds the project of this request and writes the error response when it is missing, unknown
 * or not set up. Returns the project object (all values trimmed) or null.
 */
export function getProject(req, res) {
  if (!bearerToken(req)) {
    sendJson(res, 401, { message: 'Sign in first.' });
    return null;
  }

  const name = projectName(req);
  if (!PROJECT_NAME.test(name)) {
    sendJson(res, 400, { message: 'The project name is not valid.' });
    return null;
  }

  const list = loadProjects();
  if (list.error) {
    sendJson(res, 500, { message: list.error });
    return null;
  }

  const entry = list.projects[name];
  if (entry) {
    if (entry.firebaseApiKeys.length === 0) {
      sendJson(res, 500, { message: 'The project has no firebaseApiKey or firebaseApiKeys set.' });
      return null;
    }
    return entry;
  }

  if (name !== defaultProjectName()) {
    sendJson(res, 404, { message: 'Unknown project.' });
    return null;
  }

  // The default project can also be configured with the old flat variables.
  const flat = normalizeProject(name, {
    firebaseApiKey: env('FIREBASE_API_KEY'),
    firebaseApiKeys: env('FIREBASE_API_KEYS'),
    allowedUids: env('ALLOWED_UIDS'),
    githubToken: env('GITHUB_TOKEN'),
    githubOwner: env('GITHUB_OWNER'),
    githubRepo: env('GITHUB_REPO'),
    ipinfoToken: env('IPINFO_TOKEN'),
    iplocateToken: env('IPLOCATE_TOKEN'),
  });
  if (flat.firebaseApiKeys.length === 0) {
    sendJson(res, 500, { message: 'The backend has no FIREBASE_API_KEY or FIREBASE_API_KEYS set.' });
    return null;
  }
  return flat;
}

function isAllowed(project, uid) {
  return project.allowedUids.length === 0 || project.allowedUids.includes(uid);
}

/**
 * Checks the Firebase ID token of the caller for the given project and writes the error response
 * when it is missing, invalid or not allowed. Returns { uid, token } when the call may continue,
 * or null.
 */
export async function requireUser(req, res, project) {
  const apiKeys = project && Array.isArray(project.firebaseApiKeys) ? project.firebaseApiKeys : [];
  if (apiKeys.length === 0) {
    sendJson(res, 500, { message: 'The project has no firebaseApiKey or firebaseApiKeys set.' });
    return null;
  }

  const token = bearerToken(req);
  if (!token) {
    sendJson(res, 401, { message: 'Sign in first.' });
    return null;
  }

  const now = Date.now();
  const cacheKey = `${project.name}\n${apiKeys.join(',')}\n${token}`;
  const cached = tokenCache.get(cacheKey);
  if (cached && cached.expiresAt > now) {
    if (!isAllowed(project, cached.uid)) {
      sendJson(res, 403, { message: 'This account is not allowed to use this backend.' });
      return null;
    }
    return { uid: cached.uid, token };
  }

  // A token is accepted only when one of the project's own Firebase API keys checks it.
  // A token from any other Firebase project fails the check for every key.
  let uid = '';
  for (const apiKey of apiKeys) {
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
    const candidate = user && typeof user.localId === 'string' ? user.localId : '';
    if (response.ok && candidate) {
      uid = candidate;
      break;
    }
  }

  if (!uid) {
    sendJson(res, 401, { message: 'The sign-in session is not valid. Sign in again.' });
    return null;
  }

  if (tokenCache.size > 500) tokenCache.clear();
  tokenCache.set(cacheKey, { uid, expiresAt: now + TOKEN_CACHE_MS });

  if (!isAllowed(project, uid)) {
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
