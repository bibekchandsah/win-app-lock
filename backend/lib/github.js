// GitHub helpers shared by the proxy routes. Each call works on one project.

export const GITHUB_API = 'https://api.github.com';

const ownerCache = new Map();

export function githubHeaders(token, extra) {
  return {
    authorization: `Bearer ${token}`,
    accept: 'application/vnd.github+json',
    'user-agent': 'AppLock-Backend',
    'x-github-api-version': '2022-11-28',
    ...(extra || {}),
  };
}

/** The owner of the project's repository: githubOwner when set, otherwise the login of the token. */
export async function ensureOwner(project) {
  if (project.githubOwner) return project.githubOwner;

  const cacheKey = `${project.githubToken}\n${project.githubRepo}`;
  const cached = ownerCache.get(cacheKey);
  if (cached) return cached;

  const response = await fetch(`${GITHUB_API}/user`, { headers: githubHeaders(project.githubToken) });
  if (!response.ok) return '';
  const data = await response.json().catch(() => ({}));
  const login = typeof data.login === 'string' ? data.login : '';
  if (login) {
    if (ownerCache.size > 200) ownerCache.clear();
    ownerCache.set(cacheKey, login);
  }
  return login;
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
