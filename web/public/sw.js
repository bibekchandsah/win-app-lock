/*
 * AppLock Sync service worker (sync.md §11.1).
 *
 * The dashboard is a static SPA, so the offline story is simple: keep the shell and the built
 * assets, and never cache anything that carries account data. Firebase traffic (Auth, RTDB) is
 * cross-origin or a WebSocket and is left untouched, so a cached page can never serve stale
 * data as if it were live.
 */

const VERSION = 'applock-sync-v2';
const SHELL = ['/', '/index.html', '/manifest.webmanifest', '/favicon.svg'];

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches
      .open(VERSION)
      .then((cache) => cache.addAll(SHELL))
      .then(() => self.skipWaiting()),
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) => Promise.all(keys.filter((key) => key !== VERSION).map((key) => caches.delete(key))))
      .then(() => self.clients.claim()),
  );
});

self.addEventListener('fetch', (event) => {
  const request = event.request;

  if (request.method !== 'GET') return;

  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;

  // Navigations: try the network so a deploy is picked up immediately, and fall back to the
  // cached shell when the device is offline.
  if (request.mode === 'navigate') {
    event.respondWith(
      fetch(request)
        .then((response) => {
          const copy = response.clone();
          void caches.open(VERSION).then((cache) => cache.put('/index.html', copy));
          return response;
        })
        .catch(() => caches.match('/index.html').then((cached) => cached ?? Response.error())),
    );
    return;
  }

  // Built assets are content-hashed, so a cached copy is always the right copy.
  if (url.pathname.startsWith('/assets/') || url.pathname === '/favicon.svg') {
    event.respondWith(
      caches.match(request).then(
        (cached) =>
          cached ??
          fetch(request).then((response) => {
            if (response.ok) {
              const copy = response.clone();
              void caches.open(VERSION).then((cache) => cache.put(request, copy));
            }
            return response;
          }),
      ),
    );
    return;
  }

  // Everything else (Firebase SDK chunks, the manifest) comes from the network first.
  event.respondWith(
    fetch(request).catch(() => caches.match(request).then((cached) => cached ?? Response.error())),
  );
});

// ---------------------------------------------------------------- phase-2 alerts
//
// Standard Web Push: the Cloud Function sends a small JSON payload and this worker shows it. Text
// from the server is treated as data: lengths are clamped and it is never inserted into HTML.

function alertText(value, max) {
  return typeof value === 'string' ? value.slice(0, max) : '';
}

self.addEventListener('push', (event) => {
  if (!event.data) return;

  let payload = {};
  try {
    payload = event.data.json();
  } catch {
    payload = {};
  }

  const title = alertText(payload.title, 80) || 'AppLock';
  const body = alertText(payload.body, 200);
  const tag = alertText(payload.tag, 64) || 'applock';
  const url = alertText(payload.url, 300) || '/';

  event.waitUntil(
    self.registration.showNotification(title, {
      body,
      tag,
      icon: '/icon-192.png',
      badge: '/icon-192.png',
      data: { url },
    }),
  );
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();

  const target = new URL(event.notification.data?.url || '/', self.location.origin).href;

  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
      for (const client of clients) {
        if (client.url === target && 'focus' in client) return client.focus();
      }

      return self.clients.openWindow(target);
    }),
  );
});
