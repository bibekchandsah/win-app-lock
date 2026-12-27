// POST /api/github-blob
// Receives raw file bytes (one file or one part of a large file) and creates a GitHub blob
// in the selected project's repository. The Vercel request body limit is 4.5 MB, so the
// client sends at most 3 MB per call.

import { requireUser, getProject, sendJson, sendText, readRawBody } from '../lib/backend.js';
import { createBlob, ensureOwner } from '../lib/github.js';

const MAX_RAW_BYTES = 4 * 1024 * 1024;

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

  const owner = await ensureOwner(project);
  if (!owner) return sendJson(res, 502, { message: 'GitHub refused the configured token.' });

  const bytes = await readRawBody(req);
  if (!bytes || bytes.length === 0) return sendJson(res, 400, { message: 'The file part is empty.' });
  if (bytes.length > MAX_RAW_BYTES) {
    return sendJson(res, 413, { message: 'The file part is too large. Split it into smaller parts.' });
  }

  const result = await createBlob(owner, repo, token, bytes);
  return sendText(res, result.status, result.text, 'application/json; charset=utf-8');
}
