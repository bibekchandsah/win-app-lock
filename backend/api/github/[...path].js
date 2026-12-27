// /api/github/<path>
// Forwards the small GitHub API calls of the uploader to GitHub with the server-side
// token of the selected project. Only that project's repository can be used.

import { requireUser, getProject, sendJson, sendText, readTextBody } from '../../lib/backend.js';
import { GITHUB_API, ensureOwner, githubHeaders } from '../../lib/github.js';

export default async function handler(req, res) {
  const project = getProject(req, res);
  if (!project) return;

  const user = await requireUser(req, res, project);
  if (!user) return;

  const token = project.githubToken;
  const repo = project.githubRepo;
  if (!token || !repo) {
    return sendJson(res, 500, { message: 'The project has no githubToken or githubRepo set.' });
  }

  const url = new URL(req.url || '/', 'http://localhost');
  // The vercel.json rewrite passes the rest of the path as ?path=repos/...
  // Without a rewrite, the path is in the URL itself.
  const pathParam = url.searchParams.get('path') || '';
  const path = (pathParam || url.pathname.replace(/^\/api\/github\/?/, '').replace(/^\/+/, ''))
    .replace(/^\/+/, '');
  if (pathParam) url.searchParams.delete('path');
  if (!path) return sendJson(res, 404, { message: 'Not found.' });

  const method = (req.method || 'GET').toUpperCase();
  const lower = path.toLowerCase();
  let bodyText = '';

  if (method === 'GET' && lower === 'user') {
    // Read the token owner. No extra checks needed here.
  } else if (method === 'POST' && lower === 'user/repos') {
    bodyText = await readTextBody(req);
    let parsed;
    try {
      parsed = JSON.parse(bodyText || '{}');
    } catch {
      return sendJson(res, 400, { message: 'The body is not valid JSON.' });
    }
    if (String(parsed.name || '') !== repo) {
      return sendJson(res, 403, { message: 'Only the configured repository can be created.' });
    }
  } else {
    const owner = await ensureOwner(project);
    if (!owner) return sendJson(res, 502, { message: 'GitHub refused the configured token.' });

    const repoPath = `repos/${owner}/${repo}`.toLowerCase();
    const allowed = lower.startsWith(`${repoPath}/`) || (method === 'GET' && lower === repoPath);
    if (!allowed) {
      return sendJson(res, 403, { message: 'Only the configured repository is allowed.' });
    }
  }

  const headers = githubHeaders(token);
  const init = { method, headers };
  if (method !== 'GET' && method !== 'HEAD') {
    if (!bodyText) bodyText = await readTextBody(req);
    init.body = bodyText;
    if (bodyText) headers['content-type'] = 'application/json';
  }

  const upstream = await fetch(`${GITHUB_API}/${path}${url.search}`, init);
  const text = await upstream.text();
  return sendText(res, upstream.status, text,
    upstream.headers.get('content-type') || 'application/json; charset=utf-8');
}
