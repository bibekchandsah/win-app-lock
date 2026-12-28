<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { onValue, ref } from 'firebase/database';
  import { isAdminUser, isValidUid, listUserIds, normalizeAdminUid } from './lib/admin';
  import type { SessionUser } from './lib/auth';
  import { subscribeResults, commandLabel } from './lib/commands';
  import {
    describeDue,
    loadClipboard,
    loadNotes,
    loadReminders,
    type SyncClipboardEntry,
    type SyncNote,
    type SyncReminder,
  } from './lib/content';
  import { ENVELOPE_VERSION, fromUtf8, openEnvelope } from './lib/crypto';
  import {
    deviceNamePath,
    describeIpDetails,
    subscribeDevices,
    toDeviceSummaries,
    type DeviceRecord,
  } from './lib/devices';
  import type { FirebaseServices } from './lib/firebase-app';
  import {
    describeRemaining,
    perfHistory,
    sparklinePath,
    subscribeLive,
    type LiveState,
    type PerfSample,
  } from './lib/live';
  import {
    parseAudioApps,
    parseAudioLists,
    parseMediaSessions,
    type AppVolume,
    type AudioLists,
    type MediaSession,
  } from './lib/lists';
  import {
    describeDuration,
    describeSeen,
    formatBytes,
    parseBandwidth,
    parseBitLockerDrives,
    parseControls,
    parseLanDevices,
    parseNotifications,
    parsePcInfo,
    parsePorts,
    parseProtectedApps,
    parseRunningApps,
    parseSavedWifi,
    parseScreenTime,
    parseUsage,
    parseWebLists,
    type BandwidthMirror,
    type BitLockerDrive,
    type ControlsMirror,
    type LanDevicesMirror,
    type NotificationEntry,
    type PcInfoMirror,
    type PortRow,
    type ProtectedAppsMirror,
    type RunningApp,
    type SavedWifi,
    type ScreenTimeMirror,
    type UsageMirror,
    type WebLists,
  } from './lib/mirrors';
  import type { CommandResult } from './lib/protocol';
  import { noteSummary } from './lib/richtext';
  import {
    describeAuditStatus,
    describeBrowser,
    subscribeAudit,
    subscribeWebSessions,
    type AuditRow,
    type WebSession,
  } from './lib/security';
  import {
    idleExpired,
    loadSlotBundle,
    lockKeys,
    readEncrypted,
    unlockWithPassphrase,
    type SlotBundle,
    type SyncKeys,
  } from './lib/unlock';

  type AdminTab = 'overview' | 'controls' | 'media' | 'content' | 'apps' | 'pcinfo' | 'security';

  const adminTabs: readonly { id: AdminTab; label: string }[] = [
    { id: 'overview', label: 'Overview' },
    { id: 'controls', label: 'Remote control' },
    { id: 'media', label: 'Audio & media' },
    { id: 'content', label: 'Content' },
    { id: 'apps', label: 'Apps & data' },
    { id: 'pcinfo', label: 'PC info' },
    { id: 'security', label: 'Security' },
  ];

  let { firebase, user }: { firebase: FirebaseServices; user: SessionUser } = $props();

  const allowed = $derived(isAdminUser(user));
  let userIds = $state<string[]>([]);
  let usersBusy = $state(false);
  let usersError = $state('');
  let uidInput = $state('');
  let uidError = $state('');
  let targetUid = $state('');
  let devicesLoading = $state(false);
  let devices = $state<Record<string, DeviceRecord>>({});
  let devicesError = $state('');
  let selectedDeviceId = $state<string | null>(null);
  let selectedTab = $state<AdminTab>('overview');
  let live = $state<LiveState>({});
  let liveError = $state('');
  let perf = $state<PerfSample[]>([]);
  let perfSamples: PerfSample[] = [];
  let now = $state(Date.now());
  let decryptedNames = $state<Record<string, string>>({});

  // Keys unlocked for the opened account. They live in memory only and are wiped on lock or switch.
  let targetKeys = $state<SyncKeys | null>(null);
  let targetSlot = $state<SlotBundle | null>(null);
  let slotsChecked = $state(false);
  let passphrase = $state('');
  let unlocking = $state(false);
  let unlockError = $state('');

  // Plaintext security data.
  let results = $state<Record<string, CommandResult>>({});
  let auditRows = $state<AuditRow[]>([]);
  let webSessions = $state<WebSession[]>([]);
  let securityError = $state('');

  // Encrypted mirrors; empty until the account's Sync passphrase is entered.
  let mirrorsError = $state('');
  let audioLists = $state<AudioLists>({ speakers: [], microphones: [] });
  let appVolumes = $state<AppVolume[]>([]);
  let mediaSessions = $state<MediaSession[]>([]);
  let runningApps = $state<RunningApp[]>([]);
  let protectedMirror = $state<ProtectedAppsMirror>({ enabled: null, apps: [] });
  let lanMirror = $state<LanDevicesMirror>({ enabled: null, devices: [] });
  let listeningPorts = $state<PortRow[]>([]);
  let webLists = $state<WebLists>({ enabled: null, allow: [], block: [], categories: [] });
  let screenTime = $state<ScreenTimeMirror>({ enabled: null, from: '', to: '', unlocks: 0, apps: [] });
  let controls = $state<ControlsMirror>({ keyboardEnabled: null, micLocked: null, clipboardItems: null, remoteDnd: null });
  let usage = $state<UsageMirror>({ days: [] });
  let pcInfo = $state<PcInfoMirror>({ collectedAt: 0, sections: [] });
  let bandwidth = $state<BandwidthMirror>({ capturedAt: 0, days: [], apps: [] });
  let notifications = $state<NotificationEntry[]>([]);
  let drives = $state<BitLockerDrive[]>([]);
  let savedWifi = $state<SavedWifi[]>([]);

  // Account-wide encrypted content.
  let notes = $state<SyncNote[]>([]);
  let reminders = $state<SyncReminder[]>([]);
  let clipboardItems = $state<SyncClipboardEntry[]>([]);
  let contentError = $state('');
  let contentBusy = $state(false);

  const deviceSummaries = $derived(toDeviceSummaries(devices, now, decryptedNames));
  const onlineCount = $derived(deviceSummaries.filter((device) => device.online).length);
  const selected = $derived(deviceSummaries.find((device) => device.id === selectedDeviceId) ?? null);
  const selectedRecord = $derived(selected ? devices[selected.id] : undefined);
  const charts = $derived(
    (['cpu', 'ram', 'disk', 'gpu'] as const).map((key) => {
      const values = perf.map((sample) => sample[key] ?? 0);
      return {
        key,
        label: key.toUpperCase(),
        latest: live.perf?.[key],
        path: sparklinePath(values),
      };
    }),
  );
  const resultRows = $derived(
    Object.entries(results)
      .sort((a, b) => b[1].at - a[1].at)
      .slice(0, 20),
  );
  const usageDays = $derived(
    [...usage.days].sort((a, b) => b.day.localeCompare(a.day)).slice(0, 10),
  );
  const bandwidthMax = $derived(Math.max(1, ...bandwidth.days.map((day) => day.down + day.up)));

  onMount(() => {
    const tick = window.setInterval(() => (now = Date.now()), 1_000);
    if (allowed) void loadUsers();
    return () => window.clearInterval(tick);
  });

  async function loadUsers(): Promise<void> {
    if (!allowed || usersBusy) return;
    usersBusy = true;
    usersError = '';
    try {
      const current = firebase.auth.currentUser;
      if (!current) throw new Error('Sign in again to list users.');
      const token = await current.getIdToken();
      userIds = await listUserIds(firebase.db, token);
    } catch (reason) {
      usersError = reason instanceof Error ? reason.message : 'Could not list users.';
    } finally {
      usersBusy = false;
    }
  }

  function openUser(raw: string): void {
    uidError = '';
    const uid = normalizeAdminUid(raw);
    if (uid.length === 0) {
      uidError = 'Enter a user UID.';
      return;
    }
    if (!isValidUid(uid)) {
      uidError = 'A Firebase UID has letters, digits, - and _ only.';
      return;
    }
    uidInput = uid;
    targetUid = uid;
  }

  // Follows the chosen user's device list. The admin read rule allows this for admin accounts.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    devices = {};
    devicesError = '';
    selectedDeviceId = null;
    devicesLoading = allowed && uid.length > 0;
    if (!allowed || uid.length === 0) return;

    return subscribeDevices(
      db,
      uid,
      (records) => {
        devices = records;
        devicesLoading = false;
      },
      (reason) => {
        devicesError = reason;
        devicesLoading = false;
      },
    );
  });

  // Loads the key slots of the opened account; switching user locks the previous account.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;

    const previous = untrack(() => targetKeys);
    if (previous) lockKeys(previous);
    targetKeys = null;
    targetSlot = null;
    slotsChecked = false;
    passphrase = '';
    unlockError = '';
    selectedTab = 'overview';

    if (!allowed || uid.length === 0) {
      slotsChecked = true;
      return;
    }

    let cancelled = false;

    loadSlotBundle(db, uid)
      .then((bundle) => {
        if (cancelled) return;
        targetSlot = bundle;
        slotsChecked = true;
      })
      .catch(() => {
        if (cancelled) return;
        targetSlot = null;
        slotsChecked = true;
      });

    return () => {
      cancelled = true;
    };
  });

  // Decrypts the PC names once the account's key is in memory.
  $effect(() => {
    const keys = targetKeys;
    const uid = targetUid;
    const records = devices;

    if (!keys || !uid) {
      decryptedNames = {};
      return;
    }

    let cancelled = false;

    void (async () => {
      const opened: Record<string, string> = {};

      for (const [id, record] of Object.entries(records)) {
        const sealed = record.meta?.nameEnc;
        if (!sealed) continue;

        try {
          const name = fromUtf8(
            await openEnvelope(keys.dataKey, sealed, deviceNamePath(uid, id), ENVELOPE_VERSION),
          ).trim();
          if (name.length > 0) opened[id] = name.slice(0, 64);
        } catch {
          // A name sealed with another key stays hidden rather than showing a wrong one.
        }
      }

      if (!cancelled) decryptedNames = opened;
    })();

    return () => {
      cancelled = true;
    };
  });

  // Follows the live state of the selected device, with a short performance history.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    const deviceId = selectedDeviceId;

    live = {};
    liveError = '';
    perfSamples = [];
    perf = [];
    if (!allowed || uid.length === 0 || !deviceId) return;

    return subscribeLive(
      db,
      uid,
      deviceId,
      (state) => {
        live = state;
        perfSamples = state.perf ? perfHistory(perfSamples, state.perf) : [];
        perf = perfSamples;
      },
      (reason) => {
        liveError = reason;
      },
    );
  });

  // Command results and the audit trail stay plain in the database.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    const deviceId = selectedDeviceId;

    results = {};
    auditRows = [];
    securityError = '';
    if (!allowed || uid.length === 0 || !deviceId) return;

    const stops = [
      subscribeResults(
        db,
        uid,
        deviceId,
        (next) => (results = next),
        (reason) => (securityError = reason),
      ),
      subscribeAudit(
        db,
        uid,
        deviceId,
        (rows) => (auditRows = rows),
        (reason) => (securityError = reason),
      ),
    ];

    return () => stops.forEach((stop) => stop());
  });

  // Browser sessions of the opened account.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;

    webSessions = [];
    if (!allowed || uid.length === 0) return;

    return subscribeWebSessions(
      db,
      uid,
      (rows) => (webSessions = rows),
      (reason) => (securityError = reason),
    );
  });

  // The encrypted mirrors of the selected device; they need the account's data key.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    const deviceId = selectedDeviceId;
    const keys = targetKeys;

    resetMirrors();
    if (!allowed || uid.length === 0 || !deviceId || !keys) return;

    let cancelled = false;
    const stops: (() => void)[] = [];

    const listen = (relative: string, apply: (json: string | null) => void): void => {
      const path = `users/${uid}/devices/${deviceId}/${relative}`;
      stops.push(
        onValue(
          ref(db, path),
          (snapshot) => {
            void readEncrypted(keys, snapshot.val(), path).then((json) => {
              if (!cancelled) apply(json);
            });
          },
          (error) => {
            if (!cancelled) mirrorsError = error.message;
          },
        ),
      );
    };

    listen('live/audioDevices', (json) => (audioLists = parseAudioLists(json)));
    listen('live/audioApps', (json) => (appVolumes = parseAudioApps(json)));
    listen('live/media', (json) => (mediaSessions = parseMediaSessions(json)));
    listen('data/apps', (json) => (runningApps = parseRunningApps(json)));
    listen('data/protected', (json) => (protectedMirror = parseProtectedApps(json)));
    listen('data/lan', (json) => (lanMirror = parseLanDevices(json)));
    listen('data/ports', (json) => (listeningPorts = parsePorts(json)));
    listen('data/webfilter', (json) => (webLists = parseWebLists(json)));
    listen('data/screentime', (json) => (screenTime = parseScreenTime(json)));
    listen('data/controls', (json) => (controls = parseControls(json)));
    listen('data/pcinfo', (json) => (pcInfo = parsePcInfo(json)));
    listen('data/bandwidth', (json) => (bandwidth = parseBandwidth(json)));
    listen('data/notifications', (json) => (notifications = parseNotifications(json)));
    listen('data/usage', (json) => (usage = parseUsage(json)));
    listen('data/bitlocker', (json) => (drives = parseBitLockerDrives(json)));
    listen('data/wifipasswords', (json) => (savedWifi = parseSavedWifi(json)));

    return () => {
      cancelled = true;
      stops.forEach((stop) => stop());
    };
  });

  // Account-wide encrypted content, loaded once the account's data key is in memory.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    const keys = targetKeys;

    notes = [];
    reminders = [];
    clipboardItems = [];
    contentError = '';
    if (!allowed || uid.length === 0 || !keys) return;

    let cancelled = false;

    void (async () => {
      try {
        const [loadedNotes, loadedReminders, loadedClipboard] = await Promise.all([
          loadNotes(db, uid, keys.dataKey),
          loadReminders(db, uid, keys.dataKey),
          loadClipboard(db, uid, keys.dataKey),
        ]);
        if (cancelled) return;
        notes = loadedNotes;
        reminders = loadedReminders;
        clipboardItems = loadedClipboard;
      } catch {
        if (!cancelled) contentError = 'The encrypted content could not be read with this key.';
      }
    })();

    return () => {
      cancelled = true;
    };
  });

  // The keys drop after 15 idle minutes, like the normal dashboard.
  $effect(() => {
    if (targetKeys && idleExpired(targetKeys, now)) lockTarget();
  });

  function resetMirrors(): void {
    audioLists = { speakers: [], microphones: [] };
    appVolumes = [];
    mediaSessions = [];
    runningApps = [];
    protectedMirror = { enabled: null, apps: [] };
    lanMirror = { enabled: null, devices: [] };
    listeningPorts = [];
    webLists = { enabled: null, allow: [], block: [], categories: [] };
    screenTime = { enabled: null, from: '', to: '', unlocks: 0, apps: [] };
    controls = { keyboardEnabled: null, micLocked: null, clipboardItems: null, remoteDnd: null };
    usage = { days: [] };
    pcInfo = { collectedAt: 0, sections: [] };
    bandwidth = { capturedAt: 0, days: [], apps: [] };
    notifications = [];
    drives = [];
    savedWifi = [];
    mirrorsError = '';
  }

  function lockTarget(): void {
    if (targetKeys) lockKeys(targetKeys);
    targetKeys = null;
    passphrase = '';
    unlockError = '';
  }

  async function unlockTarget(): Promise<void> {
    const uid = targetUid;
    const bundle = targetSlot;
    const phrase = passphrase;
    if (!uid || !bundle || unlocking) return;

    unlocking = true;
    unlockError = '';
    try {
      const unlocked = await unlockWithPassphrase(uid, phrase, bundle);
      if (targetUid !== uid) {
        lockKeys(unlocked);
        return;
      }
      if (targetKeys) lockKeys(targetKeys);
      targetKeys = unlocked;
      passphrase = '';
    } catch (reason) {
      unlockError =
        reason instanceof Error ? reason.message : 'That passphrase did not unlock this account.';
    } finally {
      unlocking = false;
    }
  }

  async function refreshContent(): Promise<void> {
    const db = firebase.db;
    const uid = targetUid;
    const keys = targetKeys;
    if (!allowed || uid.length === 0 || !keys || contentBusy) return;

    contentBusy = true;
    contentError = '';
    try {
      const [loadedNotes, loadedReminders, loadedClipboard] = await Promise.all([
        loadNotes(db, uid, keys.dataKey),
        loadReminders(db, uid, keys.dataKey),
        loadClipboard(db, uid, keys.dataKey),
      ]);
      if (targetUid !== uid || targetKeys !== keys) return;
      notes = loadedNotes;
      reminders = loadedReminders;
      clipboardItems = loadedClipboard;
    } catch {
      if (targetUid === uid && targetKeys === keys) {
        contentError = 'The encrypted content could not be read with this key.';
      }
    } finally {
      contentBusy = false;
    }
  }

  function formatTime(ms: number | null | undefined): string {
    if (typeof ms !== 'number' || !Number.isFinite(ms) || ms <= 0) return 'Not reported';
    return new Date(ms).toLocaleString();
  }

  function onOff(value: boolean | undefined): string {
    return value === undefined ? '—' : value ? 'On' : 'Off';
  }

  function yesNoText(value: boolean | undefined): string {
    return value === undefined ? 'Not reported' : value ? 'Yes' : 'No';
  }

  function stateText(
    value: boolean | null | undefined,
    on: string,
    off: string,
    unknown = 'Not reported',
  ): string {
    if (value === null || value === undefined) return unknown;
    return value ? on : off;
  }
</script>

{#if !allowed}
  <div class="page-head">
    <div>
      <h1>Admin</h1>
      <p class="lede">Only a verified admin Gmail account can use this view.</p>
    </div>
  </div>
{:else}
  <div class="page-head">
    <div>
      <h1>Admin · user data</h1>
      <p class="lede">Read-only view of any user's linked PCs. Only the verified admin Gmail accounts can open it.</p>
    </div>
    <span class="presence-chip">{userIds.length} user{userIds.length === 1 ? '' : 's'} in the database</span>
  </div>

  {#if usersError}
    <p class="notice" role="alert">{usersError}</p>
  {/if}

  <section class="card">
    <div class="section-head">
      <h2>Users</h2>
      <button type="button" class="ghost" disabled={usersBusy} onclick={() => void loadUsers()}>
        {usersBusy ? 'Loading…' : 'Refresh list'}
      </button>
    </div>

    {#if userIds.length === 0}
      <p class="lede">{usersBusy ? 'Reading the user list…' : 'No user account is in the database yet.'}</p>
    {:else}
      <ul class="admin-users">
        {#each userIds as uid (uid)}
          <li>
            <button
              type="button"
              class="admin-user"
              class:selected={targetUid === uid}
              aria-pressed={targetUid === uid}
              onclick={() => openUser(uid)}
            >
              <span class="admin-uid">{uid}</span>
              <span class="admin-open-hint">{targetUid === uid ? 'Open' : 'View'} ›</span>
            </button>
          </li>
        {/each}
      </ul>
    {/if}

    <p class="admin-hint">
      The database stores accounts by UID only. An email address is in Firebase Authentication, not here.
    </p>
  </section>

  <section class="card">
    <div class="section-head">
      <h2>Open a user by UID</h2>
    </div>
    <form
      class="admin-form"
      onsubmit={(event) => {
        event.preventDefault();
        openUser(uidInput);
      }}
    >
      <label class="field" for="admin-uid-input">User UID</label>
      <div class="admin-form-row">
        <input
          id="admin-uid-input"
          type="text"
          bind:value={uidInput}
          placeholder="Firebase user UID"
          autocomplete="off"
          spellcheck="false"
        />
        <button type="submit" class="primary" disabled={uidInput.trim().length === 0}>Open user</button>
      </div>
    </form>
    {#if uidError}
      <p class="notice" role="alert">{uidError}</p>
    {/if}
  </section>

  {#if targetUid.length > 0}
    <div class="page-head admin-target-head">
      <div>
        <h1>User <span class="mono">{targetUid}</span></h1>
        <p class="lede">
          Read-only dashboard for this user's linked PCs. Plain status, network, live state and security
          data are always visible. Encrypted sections need this account's Sync passphrase.
        </p>
      </div>
      <span class="presence-chip">{deviceSummaries.length} linked · {onlineCount} online</span>
    </div>

    <section class="card">
      <div class="section-head">
        <h2>Encrypted data</h2>
        <span class="admin-status" class:online={targetKeys !== null}>
          <span class="dot" class:online={targetKeys !== null} aria-hidden="true"></span>
          {targetKeys
            ? 'Unlocked'
            : !slotsChecked
              ? 'Checking…'
              : targetSlot
                ? 'Locked'
                : 'Not set up'}
        </span>
      </div>

      {#if !slotsChecked}
        <p class="muted">Checking this account's key slots…</p>
      {:else if !targetSlot}
        <p class="muted">
          This account has not set a Sync passphrase. Only plain status, network, live state and security
          data are visible.
        </p>
      {:else if targetKeys}
        <p class="muted">
          Unlocked with this account's Sync passphrase. The keys live in this tab's memory only and drop
          after 15 idle minutes, when you lock, or when you open another user.
        </p>
        <div class="admin-actions">
          <button type="button" onclick={lockTarget}>Lock now</button>
        </div>
      {:else}
        <form
          class="admin-form"
          onsubmit={(event) => {
            event.preventDefault();
            void unlockTarget();
          }}
        >
          <label class="field" for="admin-passphrase">Sync passphrase of this account</label>
          <div class="admin-form-row">
            <input
              id="admin-passphrase"
              type="password"
              bind:value={passphrase}
              autocomplete="off"
              placeholder="Sync passphrase"
            />
            <button type="submit" class="primary" disabled={unlocking || passphrase.length === 0}>
              {unlocking ? 'Deriving the key…' : 'Unlock'}
            </button>
          </div>
        </form>
        {#if unlockError}
          <p class="notice" role="alert">{unlockError}</p>
        {/if}
        <p class="admin-hint">
          Enter the opened account's own Sync passphrase. For your own account, use the same passphrase
          as in the normal dashboard.
        </p>
      {/if}
    </section>

    {#if devicesError}
      <section class="card">
        <p class="notice" role="alert">Could not read this user's PCs: {devicesError}</p>
      </section>
    {:else}
      <section class="card">
        <div class="section-head">
          <h2>Linked computers</h2>
          {#if devicesLoading}<span class="count">Reading…</span>{/if}
        </div>

        {#if deviceSummaries.length === 0}
          <p class="lede">
            {devicesLoading ? 'Looking for linked PCs…' : 'No linked PC was found for this UID.'}
          </p>
        {:else}
          <ul class="admin-devices">
            {#each deviceSummaries as device (device.id)}
              <li>
                <button
                  type="button"
                  class="admin-device"
                  class:selected={selectedDeviceId === device.id}
                  aria-pressed={selectedDeviceId === device.id}
                  onclick={() => (selectedDeviceId = device.id)}
                >
                  <span class="admin-device-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24">
                      <rect x="3" y="4.5" width="18" height="12" rx="2" />
                      <path d="M9 20h6" />
                      <path d="M12 16.5V20" />
                    </svg>
                  </span>

                  <span class="admin-device-body">
                    <span class="admin-device-title">{device.name}</span>
                    <span class="admin-device-meta">
                      {[device.os, device.app && `AppLock ${device.app}`].filter(Boolean).join(' · ') ||
                        'Metadata pending'}
                    </span>
                    {#if device.ipLine}
                      <span class="admin-device-meta">{device.ipLine}</span>
                    {/if}
                  </span>

                  <span class="admin-device-state">
                    {#if device.nameEncrypted && !device.nameReadable}
                      <span class="pill">name encrypted</span>
                    {/if}
                    <span class="admin-status" class:online={device.online}>
                      <span class="dot" class:online={device.online} aria-hidden="true"></span>
                      {device.presenceLabel}
                    </span>
                    <svg class="chevron" viewBox="0 0 24 24" aria-hidden="true">
                      <path d="M9 6l6 6-6 6" />
                    </svg>
                  </span>
                </button>
              </li>
            {/each}
          </ul>
        {/if}
      </section>

      {#if selected}
        <nav class="admin-tabs" aria-label="PC sections">
          {#each adminTabs as item (item.id)}
            <button
              type="button"
              class:active={selectedTab === item.id}
              aria-current={selectedTab === item.id ? 'page' : undefined}
              onclick={() => (selectedTab = item.id)}
            >
              {item.label}
            </button>
          {/each}
        </nav>

        {#if selectedTab === 'overview'}
          <section class="card">
            <div class="section-head">
              <h2>{selected.name} · overview</h2>
              <span class="admin-status" class:online={selected.online}>
                <span class="dot" class:online={selected.online} aria-hidden="true"></span>
                {selected.presenceLabel}
              </span>
            </div>

            {#if !selected.online}
              <p class="notice">This PC is offline. The values below are the last ones it sent.</p>
            {/if}

            <div class="admin-columns">
              <div class="admin-panel">
                <h3>This PC</h3>
                <dl class="admin-rows">
                  <div><dt>Device ID</dt><dd class="mono">{selected.id}</dd></div>
                  <div>
                    <dt>Name</dt>
                    <dd>
                      {selected.nameReadable
                        ? selected.name
                        : selected.nameEncrypted
                          ? targetSlot
                            ? 'Encrypted — unlock to read'
                            : 'Encrypted with the user key'
                          : 'Not set'}
                    </dd>
                  </div>
                  <div><dt>App</dt><dd>{selected.app || 'Not reported'}</dd></div>
                  <div><dt>OS</dt><dd>{selected.os || 'Not reported'}</dd></div>
                  <div><dt>Platform</dt><dd>{selected.platform || 'Not reported'}</dd></div>
                  <div><dt>Registered</dt><dd>{formatTime(selectedRecord?.meta?.createdAt)}</dd></div>
                  <div><dt>Last seen</dt><dd>{formatTime(selected.lastSeen)}</dd></div>
                </dl>
              </div>

              <div class="admin-panel">
                <h3>Battery &amp; radios</h3>
                <dl class="admin-rows">
                  {#if live.battery}
                    <div>
                      <dt>Battery</dt>
                      <dd>
                        {live.battery.percent}% · {live.battery.charging
                          ? 'Charging'
                          : live.battery.pluggedIn
                            ? 'Plugged in'
                            : 'On battery'}{live.battery.saver ? ' · energy saver on' : ''}
                      </dd>
                    </div>
                    {#if live.battery.remainingMinutes !== undefined}
                      <div><dt>Battery time</dt><dd>{describeRemaining(live.battery.remainingMinutes)}</dd></div>
                    {/if}
                  {:else}
                    <div><dt>Battery</dt><dd>No battery state yet</dd></div>
                  {/if}
                  {#if live.radios}
                    <div><dt>Wi-Fi</dt><dd>{onOff(live.radios.wifi)}</dd></div>
                    <div><dt>Bluetooth</dt><dd>{onOff(live.radios.bluetooth)}</dd></div>
                  {:else}
                    <div><dt>Wi-Fi</dt><dd>Not reported</dd></div>
                    <div><dt>Bluetooth</dt><dd>Not reported</dd></div>
                  {/if}
                </dl>
              </div>

              <div class="admin-panel">
                <h3>Display &amp; sound</h3>
                <dl class="admin-rows">
                  <div>
                    <dt>Brightness</dt>
                    <dd>{live.display?.brightness !== undefined ? `${live.display.brightness}%` : 'Not reported'}</dd>
                  </div>
                  <div><dt>Screen blur</dt><dd>{yesNoText(live.display?.blur)}</dd></div>
                  <div>
                    <dt>Volume</dt>
                    <dd>
                      {live.audio
                        ? live.audio.muted
                          ? 'Muted'
                          : `${live.audio.volume}%`
                        : 'Not reported'}
                    </dd>
                  </div>
                </dl>
              </div>
            </div>

            <div class="admin-panel admin-full">
              <h3>Network location (ipinfo.io)</h3>
              {#if selectedRecord?.ip}
                <dl class="admin-rows">
                  <div><dt>IP address</dt><dd class="mono">{selectedRecord.ip.ip}</dd></div>
                  <div>
                    <dt>Place</dt>
                    <dd>
                      {[selectedRecord.ip.city, selectedRecord.ip.region, selectedRecord.ip.country]
                        .filter(Boolean)
                        .join(', ') || 'Not reported'}
                    </dd>
                  </div>
                  <div><dt>Provider</dt><dd>{selectedRecord.ip.org || 'Not reported'}</dd></div>
                  <div><dt>Time zone</dt><dd>{selectedRecord.ip.timezone || 'Not reported'}</dd></div>
                  <div><dt>Coordinates</dt><dd>{selectedRecord.ip.loc || 'Not reported'}</dd></div>
                  <div><dt>Postal code</dt><dd>{selectedRecord.ip.postal || 'Not reported'}</dd></div>
                  <div><dt>Host name</dt><dd>{selectedRecord.ip.hostname || 'Not reported'}</dd></div>
                  <div><dt>Updated</dt><dd>{formatTime(selectedRecord.ip.updatedAt)}</dd></div>
                </dl>
              {:else}
                <p class="muted">This PC has not sent its IP details yet.</p>
              {/if}
            </div>

            <div class="admin-panel admin-full">
              <h3>Full IP details (iplocate.io)</h3>
              {#if selected.ipDetails}
                <dl class="admin-rows">
                  {#each describeIpDetails(selected.ipDetails) as row (row.label)}
                    <div><dt>{row.label}</dt><dd>{row.value}</dd></div>
                  {/each}
                  <div><dt>Updated</dt><dd>{formatTime(selected.ipDetails.updatedAt)}</dd></div>
                </dl>
              {:else}
                <p class="muted">This PC has not sent full IP details yet.</p>
              {/if}
            </div>

            <div class="admin-panel admin-full">
              <h3>Performance <span class="count">{live.perf ? 'live, every 2 s' : 'idle'}</span></h3>
              {#if liveError}
                <p class="muted">Could not read live state: {liveError}</p>
              {:else if perf.length > 0}
                <div class="admin-charts">
                  {#each charts as chart (chart.key)}
                    <div class="admin-chart">
                      <div class="admin-chart-head">
                        <span>{chart.label}</span>
                        <span>{chart.latest !== undefined ? `${chart.latest}%` : '—'}</span>
                      </div>
                      <svg viewBox="0 0 160 40" preserveAspectRatio="none" role="img" aria-label={`${chart.label} history`}>
                        <path
                          d={chart.path}
                          fill="none"
                          stroke="currentColor"
                          stroke-width="1.5"
                          stroke-linecap="round"
                          stroke-linejoin="round"
                        />
                      </svg>
                    </div>
                  {/each}
                </div>
              {:else}
                <p class="muted">
                  Performance is sent every 2 seconds only while this page is open. Charts appear once
                  the first sample arrives.
                </p>
              {/if}
            </div>
          </section>
        {/if}

        {#if selectedTab === 'controls'}
          <section class="card">
            <div class="section-head">
              <h2>Remote control state</h2>
              <span class="pill">read-only</span>
            </div>
            <p class="admin-hint">
              These values come from the last state the PC reported. The admin view never sends a command.
            </p>

            <div class="admin-columns admin-full">
              <div class="admin-panel">
                <h3>Display &amp; volume</h3>
                <dl class="admin-rows">
                  <div>
                    <dt>Brightness</dt>
                    <dd>{live.display?.brightness !== undefined ? `${live.display.brightness}%` : 'Not reported'}</dd>
                  </div>
                  <div><dt>Blur overlay</dt><dd>{yesNoText(live.display?.blur)}</dd></div>
                  <div>
                    <dt>Volume</dt>
                    <dd>
                      {live.audio
                        ? live.audio.muted
                          ? 'Muted'
                          : `${live.audio.volume}%`
                        : 'Not reported'}
                    </dd>
                  </div>
                </dl>
              </div>

              <div class="admin-panel">
                <h3>Power &amp; radios</h3>
                <dl class="admin-rows">
                  <div>
                    <dt>Battery saver</dt>
                    <dd>{stateText(live.battery?.saver, 'On', 'Off')}</dd>
                  </div>
                  <div><dt>Wi-Fi</dt><dd>{onOff(live.radios?.wifi)}</dd></div>
                  <div><dt>Bluetooth</dt><dd>{onOff(live.radios?.bluetooth)}</dd></div>
                </dl>
              </div>

              <div class="admin-panel">
                <h3>PC controls</h3>
                {#if targetKeys}
                  <dl class="admin-rows">
                    <div>
                      <dt>Keyboard</dt>
                      <dd>{stateText(controls.keyboardEnabled, 'Enabled', 'Disabled')}</dd>
                    </div>
                    <div>
                      <dt>Microphone lock</dt>
                      <dd>{stateText(controls.micLocked, 'Locked', 'Unlocked')}</dd>
                    </div>
                    <div>
                      <dt>Remote DND</dt>
                      <dd>{stateText(controls.remoteDnd, 'On', 'Off')}</dd>
                    </div>
                    <div>
                      <dt>Clipboard history</dt>
                      <dd>
                        {controls.clipboardItems !== null ? `${controls.clipboardItems} items` : 'Not reported'}
                      </dd>
                    </div>
                  </dl>
                {:else}
                  <p class="muted">
                    Unlock with this account's Sync passphrase to see keyboard, microphone lock, remote
                    notification DND and clipboard settings.
                  </p>
                {/if}
              </div>
            </div>
          </section>
        {/if}

        {#if selectedTab === 'media'}
          <section class="card">
            <div class="section-head">
              <h2>Audio &amp; media</h2>
              {#if targetKeys}
                <span class="pill">unlocked</span>
              {:else}
                <span class="pill">needs passphrase</span>
              {/if}
            </div>

            <div class="admin-panel">
              <h3>Master volume</h3>
              <dl class="admin-rows">
                <div>
                  <dt>Volume</dt>
                  <dd>
                    {live.audio
                      ? live.audio.muted
                        ? 'Muted'
                        : `${live.audio.volume}%`
                      : 'Not reported'}
                  </dd>
                </div>
              </dl>
            </div>

            {#if !targetKeys}
              <div class="admin-panel admin-full">
                <p class="muted">
                  Unlock with this account's Sync passphrase to read speakers, microphones, the app volume
                  mixer and media sessions.
                </p>
              </div>
            {:else}
              {#if mirrorsError}<p class="notice" role="alert">{mirrorsError}</p>{/if}

              <div class="admin-columns admin-full">
                <div class="admin-panel">
                  <h3>Speakers <span class="count">{audioLists.speakers.length}</span></h3>
                  {#if audioLists.speakers.length === 0}
                    <p class="muted">No speakers reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each audioLists.speakers as device (device.id)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{device.name}</span>
                            <span class="admin-item-meta">
                              {device.muted ? 'Muted' : `${device.volume}%`}
                            </span>
                          </span>
                          {#if device.isDefault}<span class="pill">default</span>{/if}
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Microphones <span class="count">{audioLists.microphones.length}</span></h3>
                  {#if audioLists.microphones.length === 0}
                    <p class="muted">No microphones reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each audioLists.microphones as device (device.id)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{device.name}</span>
                            <span class="admin-item-meta">
                              {device.muted ? 'Muted' : `${device.volume}%`}
                            </span>
                          </span>
                          {#if device.isDefault}<span class="pill">default</span>{/if}
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>

              <div class="admin-panel admin-full">
                <h3>App volume <span class="count">{appVolumes.length}</span></h3>
                {#if appVolumes.length === 0}
                  <p class="muted">No app is playing audio right now.</p>
                {:else}
                  <ul class="admin-list admin-scroll">
                    {#each appVolumes as app (app.id)}
                      <li class="admin-item">
                        <span class="admin-item-title">{app.name}</span>
                        <span class="admin-item-meta">{app.muted ? 'Muted' : `${app.volume}%`}</span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </div>

              <div class="admin-panel admin-full">
                <h3>Now playing <span class="count">{mediaSessions.length}</span></h3>
                {#if mediaSessions.length === 0}
                  <p class="muted">Nothing is playing.</p>
                {:else}
                  <ul class="admin-list">
                    {#each mediaSessions as session (session.id)}
                      <li class="admin-item">
                        <span class="admin-item-body">
                          <span class="admin-item-title">{session.title || 'Nothing playing'}</span>
                          <span class="admin-item-meta">
                            {[session.app, session.artist].filter(Boolean).join(' · ')}
                          </span>
                        </span>
                        <span class="pill">{session.playing ? 'Playing' : 'Paused'}</span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </div>
            {/if}
          </section>
        {/if}

        {#if selectedTab === 'content'}
          <section class="card">
            <div class="section-head">
              <h2>Content</h2>
              {#if targetKeys}
                <button type="button" class="ghost" disabled={contentBusy} onclick={() => void refreshContent()}>
                  {contentBusy ? 'Refreshing…' : 'Refresh content'}
                </button>
              {/if}
            </div>

            {#if !targetKeys}
              <p class="muted">
                Notes, reminders, clipboard history and notifications are encrypted with this account's
                Sync passphrase. Unlock above to read them.
              </p>
            {:else}
              {#if contentError}<p class="notice" role="alert">{contentError}</p>{/if}

              <div class="admin-columns">
                <div class="admin-panel">
                  <h3>Notes <span class="count">{notes.length}</span></h3>
                  {#if notes.length === 0}
                    <p class="muted">No notes yet.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each notes as note (note.id)}
                        <li class="admin-item admin-item-block">
                          <span class="admin-item-title">{note.title || 'Untitled'}</span>
                          {#if noteSummary(note.content, 240)}
                            <span class="admin-item-meta">{noteSummary(note.content, 240)}</span>
                          {/if}
                          <span class="admin-item-meta">Updated {formatTime(note.updatedAt)}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Reminders <span class="count">{reminders.length}</span></h3>
                  {#if reminders.length === 0}
                    <p class="muted">No reminders yet.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each reminders as reminder (reminder.id)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{reminder.title}</span>
                            <span class="admin-item-meta">{describeDue(reminder.dueAt)}</span>
                          </span>
                          <span class="pill">{reminder.completed ? 'Completed' : 'Open'}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>

              <div class="admin-columns admin-full">
                <div class="admin-panel">
                  <h3>Clipboard <span class="count">{clipboardItems.length}</span></h3>
                  {#if clipboardItems.length === 0}
                    <p class="muted">No clipboard history synced yet.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each clipboardItems as item (item.id)}
                        <li class="admin-item admin-item-block">
                          <span class="admin-item-title">
                            {item.text.slice(0, 200)}{item.text.length > 200 ? '…' : ''}
                          </span>
                          <span class="admin-item-meta">
                            {describeDue(item.createdAt)}{item.source ? ` · ${item.source}` : ''}
                          </span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Notifications <span class="count">{notifications.length}</span></h3>
                  {#if notifications.length === 0}
                    <p class="muted">No notifications synced yet.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each notifications as entry (entry.id)}
                        <li class="admin-item admin-item-block">
                          <span class="admin-item-title">
                            {entry.title || entry.app}
                            {#if !entry.read}<span class="pill">unread</span>{/if}
                            {#if entry.pinned}<span class="pill">pinned</span>{/if}
                          </span>
                          {#if entry.detail}
                            <span class="admin-item-meta">{entry.detail}</span>
                          {/if}
                          <span class="admin-item-meta">
                            {entry.app}{entry.ts > 0 ? ` · ${describeSeen(entry.ts, now)}` : ''}
                          </span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>
            {/if}
          </section>
        {/if}

        {#if selectedTab === 'apps'}
          <section class="card">
            <div class="section-head">
              <h2>Apps &amp; data</h2>
              {#if targetKeys}
                <span class="pill">unlocked</span>
              {:else}
                <span class="pill">needs passphrase</span>
              {/if}
            </div>

            {#if !targetKeys}
              <p class="muted">
                Running apps, protected apps, the web filter, network devices, screen time, BitLocker and
                saved Wi-Fi are encrypted with this account's Sync passphrase. Unlock above to read them.
              </p>
            {:else}
              {#if mirrorsError}<p class="notice" role="alert">{mirrorsError}</p>{/if}

              <div class="admin-columns">
                <div class="admin-panel">
                  <h3>Running apps <span class="count">{runningApps.length}</span></h3>
                  {#if runningApps.length === 0}
                    <p class="muted">No running apps reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each runningApps as app, i (`${app.exe}-${i}`)}
                        <li class="admin-item admin-item-block">
                          <span class="admin-item-title">{app.name}</span>
                          <span class="admin-item-meta">{app.exe}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>
                    Protected apps <span class="count">{protectedMirror.apps.length}</span>
                    {#if protectedMirror.enabled !== null}
                      <span class="pill">{protectedMirror.enabled ? 'protection on' : 'protection off'}</span>
                    {/if}
                  </h3>
                  {#if protectedMirror.apps.length === 0}
                    <p class="muted">No protected apps.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each protectedMirror.apps as app (app.id)}
                        <li class="admin-item">
                          <span class="admin-item-title">{app.name}</span>
                          <span class="pill">{app.mode === 'limit' ? 'Limit' : 'Locked'}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>

              <div class="admin-panel admin-full">
                <h3>
                  Web filter
                  <span class="count">{webLists.block.length} blocked · {webLists.allow.length} allowed</span>
                  {#if webLists.enabled !== null}
                    <span class="pill">{webLists.enabled ? 'filter on' : 'filter off'}</span>
                  {/if}
                </h3>
                <div class="admin-columns">
                  <div>
                    <h4>Blocked</h4>
                    {#if webLists.block.length === 0}
                      <p class="muted">Nothing blocked.</p>
                    {:else}
                      <ul class="admin-list admin-scroll">
                        {#each webLists.block as domain, i (`block-${domain}-${i}`)}
                          <li class="admin-item"><span class="admin-item-title">{domain}</span></li>
                        {/each}
                      </ul>
                    {/if}
                  </div>
                  <div>
                    <h4>Allowed</h4>
                    {#if webLists.allow.length === 0}
                      <p class="muted">Nothing allowed.</p>
                    {:else}
                      <ul class="admin-list admin-scroll">
                        {#each webLists.allow as domain, i (`allow-${domain}-${i}`)}
                          <li class="admin-item"><span class="admin-item-title">{domain}</span></li>
                        {/each}
                      </ul>
                    {/if}
                  </div>
                  <div>
                    <h4>Active categories</h4>
                    {#if webLists.categories.length === 0}
                      <p class="muted">No categories active.</p>
                    {:else}
                      <div class="admin-chips">
                        {#each webLists.categories as category, i (`${category}-${i}`)}
                          <span class="pill">{category}</span>
                        {/each}
                      </div>
                    {/if}
                  </div>
                </div>
              </div>

              <div class="admin-columns admin-full">
                <div class="admin-panel">
                  <h3>
                    Network devices <span class="count">{lanMirror.devices.length}</span>
                    {#if lanMirror.enabled !== null}
                      <span class="pill">{lanMirror.enabled ? 'scanner on' : 'scanner off'}</span>
                    {/if}
                  </h3>
                  {#if lanMirror.devices.length === 0}
                    <p class="muted">No network devices reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each lanMirror.devices as device, i (`${device.mac || device.ip}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{device.name.trim() || device.ip}</span>
                            <span class="admin-item-meta">
                              {[device.ip, device.type, `last active ${describeSeen(device.lastSeen, now)}`]
                                .filter(Boolean)
                                .join(' · ')}
                            </span>
                          </span>
                          <span class="pill">{device.online ? 'Online' : 'Offline'}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Listening ports <span class="count">{listeningPorts.length}</span></h3>
                  {#if listeningPorts.length === 0}
                    <p class="muted">No ports reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each listeningPorts as row, i (`${row.proto}-${row.port}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{row.app || 'Unknown app'}</span>
                            <span class="admin-item-meta">
                              {row.proto} {row.port}{row.scope ? ` · ${row.scope}` : ''}
                            </span>
                          </span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>

              <div class="admin-columns admin-full">
                <div class="admin-panel">
                  <h3>
                    Screen time
                    {#if screenTime.enabled !== null}
                      <span class="pill">{screenTime.enabled ? 'tracking on' : 'tracking off'}</span>
                    {/if}
                  </h3>
                  {#if screenTime.apps.length === 0}
                    <p class="muted">Nothing recorded in the last week.</p>
                  {:else}
                    <p class="admin-item-meta">
                      {screenTime.from} – {screenTime.to} · {screenTime.unlocks} unlocks
                    </p>
                    <ul class="admin-list admin-scroll">
                      {#each screenTime.apps as row, i (`${row.app}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-title">{row.app}</span>
                          <span class="admin-item-meta">{describeDuration(row.seconds)}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Daily usage <span class="count">{usageDays.length} days</span></h3>
                  {#if usageDays.length === 0}
                    <p class="muted">No usage data.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each usageDays as row (row.day)}
                        <li class="admin-item">
                          <span class="admin-item-title">{row.day}</span>
                          <span class="admin-item-meta">{describeDuration(row.seconds)}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>
              </div>

              <div class="admin-columns admin-full">
                <div class="admin-panel">
                  <h3>BitLocker drives <span class="count">{drives.length}</span></h3>
                  {#if drives.length === 0}
                    <p class="muted">No drives reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each drives as drive, i (`${drive.letter}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-body">
                            <span class="admin-item-title">{drive.label || 'Volume'}</span>
                            <span class="admin-item-meta">
                              {drive.status} · {drive.protection} · {drive.percent}%
                            </span>
                          </span>
                          <span class="pill">{drive.letter.toUpperCase() || 'Drive'}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                </div>

                <div class="admin-panel">
                  <h3>Saved Wi-Fi <span class="count">{savedWifi.length}</span></h3>
                  {#if savedWifi.length === 0}
                    <p class="muted">No saved Wi-Fi networks reported.</p>
                  {:else}
                    <ul class="admin-list admin-scroll">
                      {#each savedWifi as network, i (`${network.ssid}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-title">{network.ssid}</span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                  <p class="admin-hint">Wi-Fi passwords stay sealed and are never shown in the admin view.</p>
                </div>
              </div>
            {/if}
          </section>
        {/if}

        {#if selectedTab === 'pcinfo'}
          <section class="card">
            <div class="section-head">
              <h2>PC info</h2>
              {#if targetKeys}
                <span class="pill">unlocked</span>
              {:else}
                <span class="pill">needs passphrase</span>
              {/if}
            </div>

            {#if !targetKeys}
              <p class="muted">
                PC info and bandwidth history are encrypted with this account's Sync passphrase. Unlock
                above to read them.
              </p>
            {:else}
              {#if mirrorsError}<p class="notice" role="alert">{mirrorsError}</p>{/if}

              <div class="admin-panel">
                <h3>PC Checker <span class="count">{pcInfo.sections.length} groups</span></h3>
                {#if pcInfo.sections.length === 0}
                  <p class="muted">No PC info has arrived yet.</p>
                {:else}
                  <div class="admin-columns">
                    {#each pcInfo.sections as group (group.id)}
                      <div>
                        <h4>{group.title}</h4>
                        <dl class="admin-rows admin-scroll">
                          {#each group.items as item, i (`${group.id}-${i}`)}
                            <div><dt>{item.label}</dt><dd>{item.value}</dd></div>
                          {/each}
                        </dl>
                      </div>
                    {/each}
                  </div>
                {/if}
              </div>

              <div class="admin-panel admin-full">
                <h3>Bandwidth <span class="count">{bandwidth.days.length} days</span></h3>
                {#if bandwidth.days.length === 0}
                  <p class="muted">No bandwidth history has arrived yet.</p>
                {:else}
                  <div class="admin-bw" aria-label="Bandwidth by day">
                    {#each bandwidth.days as day (day.day)}
                      <div
                        class="admin-bw-col"
                        title={`${day.day}: ${formatBytes(day.down + day.up)}`}
                      >
                        <div
                          class="admin-bw-bar"
                          style={`height:${Math.max(2, Math.round(((day.down + day.up) / bandwidthMax) * 100))}%`}
                        ></div>
                        <span class="admin-bw-label">{day.day.slice(5)}</span>
                      </div>
                    {/each}
                  </div>
                  {#if bandwidth.apps.length > 0}
                    <h4>Today's busiest apps</h4>
                    <ul class="admin-list admin-scroll">
                      {#each bandwidth.apps as app, i (`${app.app}-${i}`)}
                        <li class="admin-item">
                          <span class="admin-item-title">{app.app}</span>
                          <span class="admin-item-meta">
                            {formatBytes(app.down)} down · {formatBytes(app.up)} up
                          </span>
                        </li>
                      {/each}
                    </ul>
                  {/if}
                {/if}
              </div>
            {/if}
          </section>
        {/if}

        {#if selectedTab === 'security'}
          <section class="card">
            <div class="section-head">
              <h2>Security</h2>
              <span class="count">{webSessions.length} browsers · {auditRows.length} audit rows</span>
            </div>

            {#if securityError}<p class="notice" role="alert">{securityError}</p>{/if}

            <div class="admin-columns">
              <div class="admin-panel">
                <h3>Browsers signed in <span class="count">{webSessions.length}</span></h3>
                {#if webSessions.length === 0}
                  <p class="muted">No browser session recorded.</p>
                {:else}
                  <ul class="admin-list admin-scroll">
                    {#each webSessions as session (session.id)}
                      <li class="admin-item">
                        <span class="admin-item-body">
                          <span class="admin-item-title">{describeBrowser(session.ua)}</span>
                          <span class="admin-item-meta">
                            First seen {formatTime(session.createdAt)} · Last seen {formatTime(session.lastSeen)}
                          </span>
                        </span>
                        <span class="pill">{session.revokedAt > 0 ? 'signed out' : 'active'}</span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </div>

              <div class="admin-panel">
                <h3>Command results <span class="count">{resultRows.length}</span></h3>
                {#if resultRows.length === 0}
                  <p class="muted">No command results for this PC.</p>
                {:else}
                  <ul class="admin-list admin-scroll">
                    {#each resultRows as [cmdId, result] (cmdId)}
                      <li class="admin-item admin-item-block">
                        <span class="admin-item-title">{describeAuditStatus(result.status)}</span>
                        {#if result.message}
                          <span class="admin-item-meta">{result.message}</span>
                        {/if}
                        <span class="admin-item-meta">{formatTime(result.at)}</span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </div>
            </div>

            <div class="admin-panel admin-full">
              <h3>Audit trail <span class="count">{auditRows.length}</span></h3>
              {#if auditRows.length === 0}
                <p class="muted">No audit rows for this PC.</p>
              {:else}
                <ul class="admin-list admin-scroll">
                  {#each auditRows.slice(0, 100) as row (row.id)}
                    <li class="admin-item">
                      <span class="admin-item-body">
                        <span class="admin-item-title">{commandLabel(row.type)}</span>
                        <span class="admin-item-meta">
                          Tier {row.tier} · {describeAuditStatus(row.status)}
                        </span>
                      </span>
                      <span class="admin-item-meta">{formatTime(row.at)}</span>
                    </li>
                  {/each}
                </ul>
              {/if}
            </div>
          </section>
        {/if}
      {/if}
    {/if}
  {/if}
{/if}

<style>
  .page-head {
    display: flex;
    align-items: flex-end;
    justify-content: space-between;
    gap: 12px 18px;
    flex-wrap: wrap;
    padding: 2px 2px 0;
  }

  .page-head h1 {
    margin: 0 0 4px;
    font-size: clamp(21px, 2.6vw, 27px);
    line-height: 1.2;
  }

  .lede {
    margin: 0;
    max-width: 70ch;
    font-size: 13px;
    line-height: 1.6;
    color: var(--text-muted);
  }

  .muted {
    margin: 0;
    color: var(--text-muted);
    font-size: 13px;
  }

  .mono {
    font-family: var(--mono);
    font-size: 12.5px;
    word-break: break-all;
  }

  .notice {
    margin: 12px 0 0;
    font-size: 13px;
    line-height: 1.55;
    color: var(--text);
    background: var(--accent-soft);
    border-radius: 10px;
    padding: 10px 12px;
  }

  .presence-chip {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    border: 1px solid var(--border);
    background: var(--surface);
    border-radius: 999px;
    padding: 7px 12px;
    font-size: 12.5px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .card {
    border: 1px solid var(--border);
    background: var(--surface);
    border-radius: 16px;
    padding: clamp(16px, 2.4vw, 26px);
  }

  .section-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 12px;
    flex-wrap: wrap;
    margin-bottom: 14px;
  }

  h2 {
    margin: 0;
    font-size: 15px;
    font-weight: 600;
  }

  h3 {
    margin: 0 0 10px;
    font-size: 13px;
    font-weight: 600;
  }

  h4 {
    margin: 0 0 8px;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .count {
    font-size: 12px;
    font-weight: 400;
    color: var(--text-muted);
  }

  button {
    font: inherit;
    font-size: 13px;
    border-radius: 10px;
    padding: 9px 14px;
    cursor: pointer;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
  }

  button:disabled {
    opacity: 0.55;
    cursor: not-allowed;
  }

  .primary {
    border-color: transparent;
    background: var(--accent);
    color: var(--on-accent, #fff);
    font-weight: 600;
  }

  .ghost:hover:not(:disabled),
  .primary:hover:not(:disabled) {
    filter: brightness(1.05);
  }

  .admin-actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    margin-top: 10px;
  }

  .admin-hint {
    margin: 12px 0 0;
    font-size: 12px;
    color: var(--text-muted);
    line-height: 1.55;
  }

  .admin-users {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
    gap: 8px;
  }

  .admin-user {
    width: 100%;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    text-align: left;
    padding: 10px 12px;
    background: var(--surface-2);
    overflow-wrap: anywhere;
  }

  .admin-user:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .admin-user.selected {
    border-color: var(--accent);
    background: color-mix(in srgb, var(--accent) 7%, var(--surface-2));
  }

  .admin-uid {
    font-family: var(--mono);
    font-size: 12.5px;
    word-break: break-all;
  }

  .admin-open-hint {
    flex: none;
    font-size: 12px;
    color: var(--text-muted);
  }

  .admin-form {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }

  .field {
    font-size: 12px;
    text-transform: uppercase;
    letter-spacing: 0.1em;
    color: var(--text-muted);
  }

  .admin-form-row {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    align-items: stretch;
  }

  input {
    flex: 1 1 260px;
    min-width: 0;
    font: inherit;
    font-size: 14px;
    padding: 10px 12px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
    border-radius: 10px;
  }

  input:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
  }

  .admin-target-head h1 {
    word-break: break-all;
  }

  .admin-devices {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }

  .admin-device {
    display: flex;
    align-items: center;
    gap: 14px;
    width: 100%;
    padding: 14px 16px;
    border-radius: 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    text-align: left;
    cursor: pointer;
    transition: background 120ms ease, border-color 120ms ease;
  }

  .admin-device:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .admin-device.selected {
    border-color: var(--accent);
    background: color-mix(in srgb, var(--accent) 7%, var(--surface-2));
    box-shadow: inset 0 0 0 1px var(--accent);
  }

  .admin-device-icon {
    display: grid;
    place-items: center;
    width: 40px;
    height: 40px;
    flex: none;
    border-radius: 12px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--text-muted);
  }

  .admin-device.selected .admin-device-icon {
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  .admin-device-icon svg {
    width: 20px;
    height: 20px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .admin-device-body {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
    flex: 1 1 auto;
  }

  .admin-device-title {
    font-weight: 600;
    overflow-wrap: anywhere;
  }

  .admin-device-meta {
    font-size: 12px;
    color: var(--text-muted);
    overflow-wrap: anywhere;
  }

  .admin-device-state {
    display: flex;
    align-items: center;
    justify-content: flex-end;
    flex-wrap: wrap;
    gap: 10px;
    margin-left: auto;
  }

  .admin-status {
    display: inline-flex;
    align-items: center;
    gap: 7px;
    padding: 4px 11px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    font-size: 11.5px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .admin-status.online {
    border-color: color-mix(in srgb, #2fbf71 40%, var(--border));
    background: color-mix(in srgb, #2fbf71 10%, var(--surface));
    color: color-mix(in srgb, #2fbf71 60%, var(--text));
  }

  .dot {
    width: 7px;
    height: 7px;
    border-radius: 50%;
    background: var(--text-muted);
    flex: none;
  }

  .dot.online {
    background: #2fbf71;
    box-shadow: 0 0 0 3px color-mix(in srgb, #2fbf71 22%, transparent);
  }

  .pill {
    display: inline-flex;
    align-items: center;
    padding: 3px 9px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    font-size: 11px;
    font-weight: 400;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .chevron {
    width: 16px;
    height: 16px;
    fill: none;
    stroke: var(--text-muted);
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
    flex: none;
  }

  .admin-tabs {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }

  .admin-tabs button {
    border-radius: 999px;
    padding: 8px 14px;
    background: transparent;
    color: var(--text-muted);
  }

  .admin-tabs button:hover {
    background: var(--surface-hover);
    color: var(--text);
  }

  .admin-tabs button.active {
    border-color: var(--accent);
    background: var(--accent-soft);
    color: var(--accent-strong);
    font-weight: 600;
  }

  .admin-columns {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(250px, 1fr));
    gap: 14px;
  }

  .admin-panel {
    border: 1px solid var(--border);
    background: var(--surface-2);
    border-radius: 12px;
    padding: 14px;
    min-width: 0;
  }

  .admin-full {
    margin-top: 14px;
  }

  .admin-rows {
    margin: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
  }

  .admin-rows > div {
    display: grid;
    grid-template-columns: minmax(92px, 0.4fr) minmax(0, 1fr);
    gap: 10px;
    align-items: baseline;
  }

  .admin-rows dt {
    margin: 0;
    font-size: 11.5px;
    text-transform: uppercase;
    letter-spacing: 0.06em;
    color: var(--text-muted);
  }

  .admin-rows dd {
    margin: 0;
    font-size: 13px;
    overflow-wrap: anywhere;
  }

  .admin-charts {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
    gap: 12px;
  }

  .admin-chart {
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface);
    padding: 10px;
    color: var(--accent);
  }

  .admin-chart-head {
    display: flex;
    justify-content: space-between;
    font-size: 12px;
    color: var(--text-muted);
    margin-bottom: 6px;
  }

  .admin-chart svg {
    display: block;
    width: 100%;
    height: 40px;
  }

  .admin-list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
  }

  .admin-scroll {
    max-height: 300px;
    overflow: auto;
    padding-right: 4px;
  }

  .admin-item {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 10px;
    padding: 8px 10px;
    border: 1px solid var(--border);
    border-radius: 9px;
    background: var(--surface);
  }

  .admin-item-block {
    flex-direction: column;
    align-items: flex-start;
    gap: 3px;
  }

  .admin-item-body {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
  }

  .admin-item-title {
    font-size: 13px;
    font-weight: 500;
    overflow-wrap: anywhere;
  }

  .admin-item-meta {
    font-size: 12px;
    color: var(--text-muted);
    overflow-wrap: anywhere;
  }

  .admin-chips {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
  }

  .admin-bw {
    display: flex;
    align-items: flex-end;
    gap: 4px;
    height: 90px;
    margin-bottom: 12px;
  }

  .admin-bw-col {
    flex: 1 1 0;
    height: 100%;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: flex-end;
    gap: 4px;
    min-width: 0;
  }

  .admin-bw-bar {
    width: 100%;
    background: var(--accent);
    border-radius: 3px 3px 0 0;
  }

  .admin-bw-label {
    font-size: 10px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  @media (max-width: 720px) {
    .admin-device {
      flex-wrap: wrap;
    }

    .admin-device-state {
      width: 100%;
      justify-content: flex-start;
      margin-left: 0;
    }
  }
</style>
