// GET /api/iplocate
// Reads the full IP details of the calling PC from iplocate.io with the server-side key.

import { requireUser, sendJson, sendText, clientIp, env } from '../lib/backend.js';

export default async function handler(req, res) {
  if (req.method !== 'GET') return sendJson(res, 405, { message: 'Use GET.' });

  const user = await requireUser(req, res);
  if (!user) return;

  const token = env('IPLOCATE_TOKEN');
  if (!token) return sendJson(res, 500, { message: 'The backend has no IPLOCATE_TOKEN set.' });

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
