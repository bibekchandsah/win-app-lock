/**
 * Payload construction for the phase-2 command alerts. Kept pure so the text, truncation and
 * validation rules can be tested without a push service.
 *
 * A notification carries metadata only: the command type and the result status. The result message
 * is included only when the PC did not attach a sealed secret to the result (Wi-Fi passwords and
 * BitLocker passwords must never travel through a push service).
 */

export interface PushRow {
  id: string;
  endpoint: string;
  p256dh: string;
  auth: string;
}

export interface PushPayload {
  title: string;
  body: string;
  tag: string;
  url: string;
}

const LABELS: Record<string, string> = {
  'power.lock': 'Lock',
  'power.sleep': 'Sleep',
  'power.restart': 'Restart',
  'power.shutdown': 'Shut down',
  'power.cancel': 'Cancel power action',
  'power.batterySaver.set': 'Battery saver',
  'display.brightness.set': 'Brightness',
  'audio.render.setVolume': 'Volume',
  'audio.capture.mute': 'Microphone mute',
  'audio.capture.lock': 'Microphone lock',
  'audio.capture.setVolume': 'Microphone volume',
  'audio.app.setVolume': 'App volume',
  'audio.app.mute': 'App mute',
  'radio.wifi.set': 'Wi-Fi',
  'radio.bluetooth.set': 'Bluetooth',
  'input.keyboard.set': 'Keyboard',
  'media.play': 'Play',
  'media.pause': 'Pause',
  'media.next': 'Next track',
  'media.prev': 'Previous track',
  'camera.brightness.set': 'Camera brightness',
  'schedule.wifi.set': 'Wi-Fi schedule',
  'protected.lock': 'Protect app',
  'protected.remove': 'Unprotect app',
  'web.block.add': 'Block website',
  'web.block.remove': 'Unblock website',
  'web.allow.add': 'Allow website',
  'web.category.set': 'Website category',
  'net.rule.block': 'Block connection',
  'net.rule.allow': 'Allow connection',
  'bitlocker.lock': 'Lock drive',
  'bitlocker.unlock': 'Unlock drive',
  'wifi.password.get': 'Wi-Fi password',
};

const STATUS: Record<string, string> = {
  ok: 'Done',
  failed: 'Failed',
  rejected: 'Refused by the PC',
  expired: 'Expired before it ran',
  needs_elevation: 'Needs administrator rights on the PC',
  needs_local_approval: 'Waiting for approval on the PC',
  cancelled: 'Cancelled',
};

export function commandLabel(type: string): string {
  const known = LABELS[type];
  if (known) return known;

  const humanized = type
    .split('.')
    .filter(Boolean)
    .join(' ')
    .replace(/\b[a-z]/g, (letter) => letter.toUpperCase());

  return humanized.length > 0 ? humanized : 'Remote command';
}

export function describeStatus(status: string): string {
  return STATUS[status] ?? 'Finished';
}

export function commandNotification(input: {
  type: string;
  status: string;
  message?: string;
  cmdId: string;
}): PushPayload {
  const title = `AppLock · ${commandLabel(input.type)}`.slice(0, 80);
  const message = (input.message ?? '').trim();
  const body = `${describeStatus(input.status)}${message.length > 0 ? ` — ${message}` : ''}`.slice(0, 200);

  return {
    title,
    body,
    tag: input.cmdId.slice(0, 64) || 'applock',
    url: '/',
  };
}

/** Keeps only rows the browser-side validator would also accept. */
export function parsePushRows(value: unknown, limit = 20): PushRow[] {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return [];

  const rows: PushRow[] = [];

  for (const [id, raw] of Object.entries(value as Record<string, unknown>)) {
    if (rows.length >= limit) break;
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) continue;

    const node = raw as Record<string, unknown>;
    const endpoint = typeof node['endpoint'] === 'string' ? node['endpoint'] : '';
    const p256dh = typeof node['p256dh'] === 'string' ? node['p256dh'] : '';
    const auth = typeof node['auth'] === 'string' ? node['auth'] : '';

    if (!/^https:/i.test(endpoint) || endpoint.length > 1000) continue;
    if (p256dh.length < 20 || p256dh.length > 200) continue;
    if (auth.length < 10 || auth.length > 100) continue;

    rows.push({ id, endpoint, p256dh, auth });
  }

  return rows;
}
