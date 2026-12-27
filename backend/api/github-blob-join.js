// POST /api/github-blob-join  { "parts": ["<sha>", ...] }
// Joins the GitHub blobs of a large file and creates the final blob for the selected
// project's repository. Used only when a file is too large for one Vercel request.

import { requireUser, getProject, sendJson, sendText, readTextBody } from '../lib/backend.js';
import { GITHUB_API, createBlob, ensureOwner, githubHeaders } from '../lib/github.js';

const MAX_PARTS = 20;
const MAX_TOTAL_BYTES = 50 * 1024 * 1024;
const SHA_PATTERN = /^[0-9a-f]{40,64}$/i;

export default async function handler(req, res) {
  if (req.method !== 'POST') return sendJson(res, 405, { message: 'Use POST.' });

  const project = getProject(req, res);
  if (!project) return;

  const user = await requireUser(req, res, project);
  if (!user) return;

  const token = project.githubToken;
  const repo = project.githubRepo;
  if (!token || !repo) {
    return sendJson(res, 500, { message: 'The project has no githubToken or githubRepo set.' });
  }

  let payload;
  try {
    payload = JSON.parse((await readTextBody(req)) || '{}');
  } catch {
    return sendJson(res, 400, { message: 'The body is not valid JSON.' });
  }

  const parts = Array.isArray(payload.parts) ? payload.parts : [];
  if (parts.length === 0 || parts.length > MAX_PARTS) {
    return sendJson(res, 400, { message: 'Send between 1 and 20 parts.' });
  }
  if (!parts.every((sha) => typeof sha === 'string' && SHA_PATTERN.test(sha))) {
    return sendJson(res, 400, { message: 'A part SHA is not valid.' });
  }

  const owner = await ensureOwner(project);
  if (!owner) return sendJson(res, 502, { message: 'GitHub refused the configured token.' });

  const buffers = [];
  let total = 0;
  for (const sha of parts) {
    const response = await fetch(
      `${GITHUB_API}/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/git/blobs/${sha}`,
      { headers: githubHeaders(token) },
    );
    if (!response.ok) {
      return sendJson(res, 502, { message: `A file part could not be read from GitHub (HTTP ${response.status}).` });
    }

    const data = await response.json().catch(() => ({}));
    const bytes = Buffer.from(typeof data.content === 'string' ? data.content : '', 'base64');
    total += bytes.length;
    if (total > MAX_TOTAL_BYTES) {
      return sendJson(res, 413, { message: 'The joined file is larger than 50 MB.' });
    }
    buffers.push(bytes);
  }

  const result = await createBlob(owner, repo, token, Buffer.concat(buffers));
  return sendText(res, result.status, result.text, 'application/json; charset=utf-8');
}
