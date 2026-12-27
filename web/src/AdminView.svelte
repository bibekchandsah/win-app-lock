<script lang="ts">
  import { onMount } from 'svelte';
  import { isAdminUser, isValidUid, listUserIds, normalizeAdminUid } from './lib/admin';
  import type { SessionUser } from './lib/auth';
  import {
    describeIpDetails,
    subscribeDevices,
    toDeviceSummaries,
    type DeviceRecord,
  } from './lib/devices';
  import type { FirebaseServices } from './lib/firebase-app';
  import { describeRemaining, subscribeLive, type LiveState } from './lib/live';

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
  let live = $state<LiveState>({});
  let liveError = $state('');
  let now = $state(Date.now());

  const deviceSummaries = $derived(toDeviceSummaries(devices, now));
  const onlineCount = $derived(deviceSummaries.filter((device) => device.online).length);
  const selected = $derived(deviceSummaries.find((device) => device.id === selectedDeviceId) ?? null);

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

  // Follows the live state of the selected device.
  $effect(() => {
    const db = firebase.db;
    const uid = targetUid;
    const deviceId = selectedDeviceId;
    live = {};
    liveError = '';
    if (!allowed || uid.length === 0 || !deviceId) return;

    return subscribeLive(
      db,
      uid,
      deviceId,
      (state) => {
        live = state;
      },
      (reason) => {
        liveError = reason;
      },
    );
  });

  function formatTime(ms: number | null | undefined): string {
    if (typeof ms !== 'number' || !Number.isFinite(ms) || ms <= 0) return 'Not reported';
    return new Date(ms).toLocaleString();
  }

  function percent(value: number | undefined): string {
    return typeof value === 'number' ? `${Math.round(value)}%` : '—';
  }

  function onOff(value: boolean | undefined): string {
    return value === undefined ? '—' : value ? 'On' : 'Off';
  }

  function yesNoText(value: boolean | undefined): string {
    return value === undefined ? 'Not reported' : value ? 'Yes' : 'No';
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
      <p class="lede">Read-only view of any user's linked PCs and device details. Only the verified admin Gmail accounts can open it.</p>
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
          Read-only. Names, notes and other encrypted data stay sealed with this user's Sync passphrase.
        </p>
      </div>
      <span class="presence-chip">{deviceSummaries.length} linked · {onlineCount} online</span>
    </div>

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
                    {#if device.nameEncrypted}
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
        {@const record = devices[selected.id]}
        <section class="card admin-detail">
          <div class="section-head">
            <h2>{selected.name} · details</h2>
            <span class="admin-status" class:online={selected.online}>
              <span class="dot" class:online={selected.online} aria-hidden="true"></span>
              {selected.presenceLabel}
            </span>
          </div>

          <div class="admin-columns">
            <div class="admin-panel">
              <h3>PC</h3>
              <dl class="admin-rows">
                <div><dt>Device ID</dt><dd class="mono">{selected.id}</dd></div>
                <div>
                  <dt>Name</dt>
                  <dd>
                    {selected.nameReadable
                      ? selected.name
                      : selected.nameEncrypted
                        ? 'Encrypted with the user key'
                        : 'Not set'}
                  </dd>
                </div>
                <div><dt>App</dt><dd>{selected.app || 'Not reported'}</dd></div>
                <div><dt>OS</dt><dd>{selected.os || 'Not reported'}</dd></div>
                <div><dt>Platform</dt><dd>{selected.platform || 'Not reported'}</dd></div>
                <div><dt>Registered</dt><dd>{formatTime(record?.meta?.createdAt)}</dd></div>
                <div><dt>Last seen</dt><dd>{formatTime(selected.lastSeen)}</dd></div>
              </dl>
            </div>

            <div class="admin-panel">
              <h3>Network location (ipinfo.io)</h3>
              {#if record?.ip}
                <dl class="admin-rows">
                  <div><dt>IP address</dt><dd class="mono">{record.ip.ip}</dd></div>
                  <div>
                    <dt>Place</dt>
                    <dd>
                      {[record.ip.city, record.ip.region, record.ip.country].filter(Boolean).join(', ') ||
                        'Not reported'}
                    </dd>
                  </div>
                  <div><dt>Provider</dt><dd>{record.ip.org || 'Not reported'}</dd></div>
                  <div><dt>Time zone</dt><dd>{record.ip.timezone || 'Not reported'}</dd></div>
                  <div><dt>Coordinates</dt><dd>{record.ip.loc || 'Not reported'}</dd></div>
                  <div><dt>Postal code</dt><dd>{record.ip.postal || 'Not reported'}</dd></div>
                  <div><dt>Host name</dt><dd>{record.ip.hostname || 'Not reported'}</dd></div>
                  <div><dt>Updated</dt><dd>{formatTime(record.ip.updatedAt)}</dd></div>
                </dl>
              {:else}
                <p class="muted">This PC has not sent its IP details yet.</p>
              {/if}
            </div>

            <div class="admin-panel">
              <h3>Live state</h3>
              {#if liveError}
                <p class="muted">Could not read live state: {liveError}</p>
              {:else if !live.battery && !live.radios && !live.display && !live.audio && !live.perf}
                <p class="muted">No live state yet.</p>
              {:else}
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
                  {/if}
                  {#if live.radios}
                    <div><dt>Wi-Fi</dt><dd>{onOff(live.radios.wifi)}</dd></div>
                    <div><dt>Bluetooth</dt><dd>{onOff(live.radios.bluetooth)}</dd></div>
                  {/if}
                  {#if live.display}
                    <div><dt>Brightness</dt><dd>{percent(live.display.brightness)}</dd></div>
                    <div><dt>Screen blur</dt><dd>{yesNoText(live.display.blur)}</dd></div>
                  {/if}
                  {#if live.audio}
                    <div><dt>Volume</dt><dd>{live.audio.muted ? 'Muted' : percent(live.audio.volume)}</dd></div>
                  {/if}
                  {#if live.perf}
                    <div><dt>CPU</dt><dd>{percent(live.perf.cpu)}</dd></div>
                    <div><dt>RAM</dt><dd>{percent(live.perf.ram)}</dd></div>
                    <div><dt>Disk</dt><dd>{percent(live.perf.disk)}</dd></div>
                    <div><dt>GPU</dt><dd>{percent(live.perf.gpu)}</dd></div>
                  {/if}
                </dl>
              {/if}
            </div>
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

          <p class="admin-hint">
            Encrypted categories such as notes, reminders, clipboard and saved Wi-Fi keys stay sealed with the
            user's passphrase and are not shown here.
          </p>
        </section>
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

  .count {
    font-size: 12px;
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

  .admin-detail {
    display: flex;
    flex-direction: column;
    gap: 4px;
  }

  .admin-columns {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(230px, 1fr));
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
