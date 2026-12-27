// GitHub helpers shared by the proxy routes.

import { env } from './backend.js';

export const GITHUB_API = 'https://api.github.com';

let cachedOwner = '';

export function githubToken() {
  return env('GITHUB_TOKEN');
}

export function githubRepo() {
  return env('GITHUB_REPO');
}

export function githubHeaders(token, extra) {
  return {
    authorization: `Bearer ${token}`,
    accept: 'application/vnd.github+json',
    'user-agent': 'AppLock-Backend',
    'x-github-api-version': '2022-11-28',
    ...(extra || {}),
  };
}

/** The owner of the token: GITHUB_OWNER when set, otherwise the login of the token. */
export async function ensureOwner(token) {
  const configured = env('GITHUB_OWNER');
  if (configured) return configured;
  if (cachedOwner) return cachedOwner;

  const response = await fetch(`${GITHUB_API}/user`, { headers: githubHeaders(token) });
  if (!response.ok) return '';
  const data = await response.json().catch(() => ({}));
  cachedOwner = typeof data.login === 'string' ? data.login : '';
  return cachedOwner;
}

/** Creates one git blob from raw bytes and returns the GitHub status and body text. */
export async function createBlob(owner, repo, token, bytes) {
  const response = await fetch(
    `${GITHUB_API}/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/git/blobs`,
    {
      method: 'POST',
      headers: githubHeaders(token, { 'content-type': 'application/json' }),
      body: JSON.stringify({ content: Buffer.from(bytes).toString('base64'), encoding: 'base64' }),
    },
  );
  return { status: response.status, text: await response.text() };
}
