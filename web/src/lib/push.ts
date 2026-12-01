import { ref, remove, set, type Database } from 'firebase/database';

/**
 * Web Push for the dashboard (phase 2). A browser subscribes directly with the VAPID public key; the
 * subscription is stored under the signed-in account and the `notifyCommandResult` Cloud Function
 * sends one notification per finished command. No Firebase Messaging SDK is involved, so the strict
 * CSP keeps working and the existing service worker can show the notification itself.
 *
 * The endpoint is a capability URL: anyone holding it can push to that browser. It lives in the
 * owner-only account subtree and never in a URL, log or the page itself.
 */

export interface PushSubscriptionRow {
  endpoint: string;
  p256dh: string;
  auth: string;
  ua: string;
  at: number;
}

export function pushIsSupported(): boolean {
  return (
    typeof window !== 'undefined' &&
    'Notification' in window &&
    'serviceWorker' in navigator &&
    'PushManager' in window
  );
}

/** The public VAPID key is public by design; an empty value hides the feature instead of failing. */
export function readPushPublicKey(): string {
  return (import.meta.env.VITE_WEB_PUSH_PUBLIC_KEY ?? '').trim();
}

/** base64url → bytes for `applicationServerKey`. Exported so the encoding is testable. */
export function applicationServerKey(key: string): Uint8Array {
  const normalized = key.trim().replace(/-/g, '+').replace(/_/g, '/');
  const padded = normalized.padEnd(normalized.length + ((4 - (normalized.length % 4)) % 4), '=');
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);

  for (let index = 0; index < binary.length; index += 1) {
    bytes[index] = binary.charCodeAt(index);
  }

  return bytes;
}

/** Stable row id, so re-subscribing the same browser replaces its row instead of piling up. */
export async function pushSubscriptionId(endpoint: string): Promise<string> {
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(endpoint));
  return Array.from(new Uint8Array(digest).slice(0, 12), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

/** Validates what the browser handed us before it reaches the database rules. */
export function subscriptionRecord(subscription: PushSubscription, ua = navigator.userAgent): PushSubscriptionRow | null {
  const json = subscription.toJSON();
  const endpoint = json.endpoint ?? subscription.endpoint;
  const p256dh = json.keys?.p256dh ?? '';
  const auth = json.keys?.auth ?? '';

  if (!/^https:/i.test(endpoint) || endpoint.length > 1000) return null;
  if (p256dh.length < 20 || p256dh.length > 200) return null;
  if (auth.length < 10 || auth.length > 100) return null;

  return {
    endpoint,
    p256dh,
    auth,
    ua: ua.slice(0, 200),
    at: Date.now(),
  };
}

/**
 * The service worker that shows notifications. `ready` never rejects and never settles when no worker
 * is registered (dev builds, or a blocked worker), so it is raced with a short timeout instead of
 * leaving a button stuck or a sign-out hanging.
 */
async function activeRegistration(): Promise<ServiceWorkerRegistration | null> {
  if (!('serviceWorker' in navigator)) return null;

  return Promise.race([
    navigator.serviceWorker.ready,
    new Promise<null>((resolve) => setTimeout(() => resolve(null), 3000)),
  ]);
}

/** Asks for permission and returns the browser's subscription. Must run from a click. */
export async function enablePushAlerts(key: string): Promise<PushSubscription> {
  if (!pushIsSupported()) throw new Error('This browser does not support Web Push.');

  if (Notification.permission === 'denied') {
    throw new Error('Notifications are blocked for this site. Allow them in the browser settings, then try again.');
  }

  const permission = await Notification.requestPermission();
  if (permission !== 'granted') {
    throw new Error('Notifications were not allowed, so no alert can be shown.');
  }

  const registration = await activeRegistration();
  if (!registration) {
    throw new Error('The dashboard service worker is not active in this build. Reload the page and try again.');
  }

  const existing = await registration.pushManager.getSubscription();
  if (existing) return existing;

  return registration.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: applicationServerKey(key) as BufferSource,
  });
}

export async function currentPushSubscription(): Promise<PushSubscription | null> {
  if (!pushIsSupported()) return null;

  const registration = await activeRegistration();
  if (!registration) return null;

  return registration.pushManager.getSubscription();
}

export async function savePushSubscription(
  db: Database,
  uid: string,
  subscription: PushSubscription,
): Promise<void> {
  const record = subscriptionRecord(subscription);
  if (!record) throw new Error('The browser returned an unusable push subscription.');

  await set(ref(db, `users/${uid}/pushSubscriptions/${await pushSubscriptionId(record.endpoint)}`), record);
}

/** Removes the row first, then unsubscribes, so a half-finished call cannot leave a live push. */
export async function removePushSubscription(db: Database, uid: string): Promise<void> {
  if (!pushIsSupported()) return;

  const registration = await activeRegistration();
  if (!registration) return;

  const subscription = await registration.pushManager.getSubscription();
  if (!subscription) return;

  try {
    await remove(ref(db, `users/${uid}/pushSubscriptions/${await pushSubscriptionId(subscription.endpoint)}`));
  } catch {
    // Offline or refused; the unsubscribe below still stops the alerts.
  }

  await subscription.unsubscribe().catch(() => {});
}
