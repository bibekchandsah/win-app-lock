import { onDisconnect, ref, remove, set, type Database } from 'firebase/database';

export const HEARTBEAT_MS = 20_000;

/**
 * While a device page is open the dashboard writes `viewers/{sessionId}` every 20 s (sync.md §11.2).
 * The PC treats a heartbeat newer than 45 s as "someone is looking" and switches to the fast
 * cadence. The node is removed when the tab hides or closes, and `onDisconnect` covers a crash.
 */
export function startViewerHeartbeat(
  db: Database,
  uid: string,
  deviceId: string,
  tab = 'overview',
): () => void {
  const viewerRef = ref(db, `users/${uid}/devices/${deviceId}/viewers/${randomSessionId()}`);
  let timer: number | undefined;
  let stopped = false;

  const beat = (): void => {
    if (stopped || document.visibilityState !== 'visible') return;

    void set(viewerRef, {
      ts: Date.now(),
      ua: navigator.userAgent.slice(0, 64),
      tab,
    }).catch(() => {
      // Offline or rules refused: the next beat retries; the page still shows the last data.
    });
  };

  void onDisconnect(viewerRef)
    .remove()
    .catch(() => {
      // Not fatal: the PC falls back to the slow cadence after 45 s anyway.
    });

  beat();
  timer = window.setInterval(beat, HEARTBEAT_MS);

  const onVisibility = (): void => {
    if (document.visibilityState === 'visible') {
      beat();
    } else {
      void remove(viewerRef).catch(() => undefined);
    }
  };

  document.addEventListener('visibilitychange', onVisibility);

  return () => {
    stopped = true;
    if (timer !== undefined) window.clearInterval(timer);
    document.removeEventListener('visibilitychange', onVisibility);
    void remove(viewerRef).catch(() => undefined);
  };
}

function randomSessionId(): string {
  const bytes = new Uint8Array(8);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
}
