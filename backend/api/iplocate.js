// GET /api/iplocate
// Reads the full IP details of the calling PC from iplocate.io with the project's key.

import { requireUser, getProject, sendJson, sendText, clientIp } from '../lib/backend.js';

export default async function handler(req, res) {
  if (req.method !== 'GET') return sendJson(res, 405, { message: 'Use GET.' });

  const project = getProject(req, res);
  if (!project) return;

  const user = await requireUser(req, res, project);
  if (!user) return;

  const token = project.iplocateToken;
  if (!token) return sendJson(res, 500, { message: 'The project has no iplocateToken set.' });

  const ip = clientIp(req);
  if (!ip) return sendJson(res, 400, { message: 'The client IP address is missing.' });

  const upstream = await fetch(
    `https://iplocate.io/api/lookup/${encodeURIComponent(ip)}?apikey=${encodeURIComponent(token)}`,
    { headers: { accept: 'application/json' } },
  );
  const body = await upstream.text();
  return sendText(res, upstream.status, body,
    upstream.headers.get('content-type') || 'application/json; charset=utf-8');
}
