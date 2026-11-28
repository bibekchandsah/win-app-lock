<script lang="ts">
  import { onMount } from 'svelte';
  import { firebaseConfigState } from './lib/firebase';
  import { getFirebase } from './lib/firebase-app';
  import {
    describeAuthError,
    refreshUser,
    resendVerification,
    sendReset,
    signInEmail,
    signInGoogle,
    signOutNow,
    signUpEmail,
    watchAuth,
    type SessionUser,
  } from './lib/auth';
  import { subscribeDevices, toDeviceSummaries, type DeviceRecord } from './lib/devices';
  import {
    applyTheme,
    readStoredTheme,
    storeTheme,
    themeLabel,
    watchSystemTheme,
    type ThemeMode,
  } from './lib/theme';

  const modes: readonly ThemeMode[] = ['system', 'light', 'dark'];
  const config = firebaseConfigState();
  const firebase = getFirebase();

  let mode = $state<ThemeMode>(readStoredTheme());
  let user = $state<SessionUser | null>(null);
  let ready = $state(firebase === null);
  let email = $state('');
  let password = $state('');
  let busy = $state(false);
  let error = $state('');
  let message = $state('');
  let devices = $state<Record<string, DeviceRecord>>({});
  let now = $state(Date.now());

  const summaries = $derived(toDeviceSummaries(devices, now));
  const onlineCount = $derived(summaries.filter((device) => device.online).length);

  $effect(() => {
    applyTheme(mode);
    storeTheme(mode);
    return watchSystemTheme(() => applyTheme(mode));
  });

  onMount(() => {
    if (!firebase) return;

    const stopAuth = watchAuth(firebase.auth, (next) => {
      user = next;
      ready = true;
      if (!next) devices = {};
    });

    const tick = window.setInterval(() => (now = Date.now()), 1_000);

    return () => {
      stopAuth();
      window.clearInterval(tick);
    };
  });

  // The device list follows the signed-in account; signing out unsubscribes immediately.
  $effect(() => {
    if (!firebase || !user) {
      devices = {};
      return;
    }

    return subscribeDevices(
      firebase.db,
      user.uid,
      (records) => (devices = records),
      (reason) => (error = `Could not read your PCs: ${reason}`),
    );
  });

  function services() {
    if (!firebase) throw new Error('Firebase is not configured.');
    return firebase;
  }

  async function run(action: () => Promise<unknown>, success = ''): Promise<boolean> {
    if (busy) return false;

    busy = true;
    error = '';
    message = '';

    try {
      await action();
      if (success) message = success;
      return true;
    } catch (failure) {
      error = describeAuthError(failure);
      return false;
    } finally {
      busy = false;
    }
  }

  async function signIn(): Promise<void> {
    const done = await run(async () => {
      await signInEmail(services().auth, email, password);
      password = '';
    });
    if (done) message = 'Signed in.';
  }

  async function createAccount(): Promise<void> {
    const done = await run(async () => {
      await signUpEmail(services().auth, email, password);
      password = '';
    });
    if (done) message = 'Account created. Open the verification email before linking this PC.';
  }

  async function googleSignIn(): Promise<void> {
    const done = await run(() => signInGoogle(services().auth));
    if (done) message = 'Signed in with Google.';
  }

  async function forgotPassword(): Promise<void> {
    const done = await run(() => sendReset(services().auth, email));
    if (done) message = 'Password reset email sent.';
  }

  async function checkVerification(): Promise<void> {
    const refreshed = await run(async () => {
      user = await refreshUser(services().auth);
    }, 'Email check done.');
    if (refreshed && user && !user.emailVerified) {
      message = '';
      error = 'Still not verified. Open the link in the email, then check again.';
    }
  }

  async function resend(): Promise<void> {
    await run(() => resendVerification(services().auth), 'Verification email sent.');
  }

  async function leave(): Promise<void> {
    await run(() => signOutNow(services().auth));
  }
</script>

<div class="shell">
  <header class="topbar">
    <div class="brand">
      <span class="brand-dot" aria-hidden="true"></span>
      <span class="brand-name">AppLock Sync</span>
      <span class="brand-tag">dashboard</span>
    </div>

    <div class="topbar-right">
      {#if user}
        <span class="account" title={user.email}>{user.email}</span>
        <button type="button" class="ghost" onclick={() => void leave()} disabled={busy}>Sign out</button>
      {/if}

      <div class="theme-switch" role="group" aria-label="Theme">
        {#each modes as option (option)}
          <button
            type="button"
            class="theme-option"
            class:active={mode === option}
            aria-pressed={mode === option}
            title={themeLabel(option)}
            onclick={() => (mode = option)}
          >
            {themeLabel(option)}
          </button>
        {/each}
      </div>
    </div>
  </header>

  <main>
    {#if !config.configured}
      <section class="card">
        <h1>Your PCs, one account</h1>
        <p class="lede">
          This dashboard shows the PCs linked to your AppLock account and whether they are online.
          Point it at a Firebase project first.
        </p>
        <p class="notice">
          Copy <code>.env.example</code> to <code>.env.local</code> and fill in the public Firebase
          web config (project id, API key, database URL, app id), then rebuild.
        </p>
      </section>
    {:else if !ready}
      <section class="card">
        <p class="muted">Connecting to Firebase…</p>
      </section>
    {:else if !user}
      <section class="card auth">
        <h1>Sign in to see your PCs</h1>
        <p class="lede">
          Use the same account as the desktop app. Only the email and a short-lived session live in
          this tab; your Sync passphrase and keys never do.
        </p>

        <form class="auth-form" onsubmit={(event) => { event.preventDefault(); void signIn(); }}>
          <label class="field" for="email">Email</label>
          <input id="email" type="email" autocomplete="email" bind:value={email} required />

          <label class="field" for="password">Password</label>
          <input
            id="password"
            type="password"
            autocomplete="current-password"
            bind:value={password}
            minlength="8"
            required
          />

          <div class="actions">
            <button type="submit" class="primary" disabled={busy}>Sign in</button>
            <button type="button" class="ghost" disabled={busy} onclick={() => void createAccount()}>
              Create account
            </button>
            <button
              type="button"
              class="link"
              disabled={busy || email.trim() === ''}
              onclick={() => void forgotPassword()}
            >
              Forgot password
            </button>
          </div>
        </form>

        <div class="divider"><span>or</span></div>

        <button type="button" class="ghost wide" disabled={busy} onclick={() => void googleSignIn()}>
          Continue with Google
        </button>
      </section>
    {:else}
      {#if !user.emailVerified}
        <section class="card verify">
          <h2>Verify your email</h2>
          <p class="lede">
            Firebase only lets a verified account read or write Sync data. Open the link in the
            verification email, then check again.
          </p>
          <div class="actions">
            <button type="button" class="primary" disabled={busy} onclick={() => void checkVerification()}>
              Check again
            </button>
            <button type="button" class="ghost" disabled={busy} onclick={() => void resend()}>
              Resend email
            </button>
          </div>
        </section>
      {/if}

      <section class="card">
        <div class="section-head">
          <h2>Your PCs</h2>
          <span class="count">
            {summaries.length} linked · {onlineCount} online
          </span>
        </div>

        {#if summaries.length === 0}
          <p class="lede">
            No PC is linked yet. Open AppLock on the PC, go to Settings → Sync, sign in and press
            “Link this PC”.
          </p>
        {:else}
          <ul class="devices">
            {#each summaries as device (device.id)}
              <li class="device">
                <span class:online={device.online} class="dot" aria-hidden="true"></span>
                <div class="device-body">
                  <div class="device-title">
                    <span class="device-name">{device.name}</span>
                    {#if device.nameEncrypted}
                      <span class="pill">name encrypted</span>
                    {/if}
                  </div>
                  <span class="device-meta">
                    {[device.os, device.app && `AppLock ${device.app}`].filter(Boolean).join(' · ') || 'metadata pending'}
                  </span>
                </div>
                <span class="presence">{device.presenceLabel}</span>
              </li>
            {/each}
          </ul>
        {/if}

        <p class="limits">
          A PC counts as online while it sends a heartbeat every minute. The desktop app still
          decides what this page may do; commands arrive with the next milestone. Device names are
          encrypted on the PC and become readable here once the passphrase milestone lands.
        </p>
      </section>
    {/if}

    {#if error}
      <p class="banner error" role="alert">{error}</p>
    {/if}
    {#if message}
      <p class="banner ok" role="status">{message}</p>
    {/if}
  </main>

  <footer class="foot">
    <span>AppLock Sync · no analytics, no third-party scripts</span>
    <span>Owner-only database rules · email verified · AES-256-GCM content</span>
  </footer>
</div>

<style>
  .shell {
    min-height: 100dvh;
    display: flex;
    flex-direction: column;
    gap: 24px;
    padding: 20px clamp(16px, 4vw, 48px) 32px;
    max-width: 1120px;
    margin: 0 auto;
  }

  .topbar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    flex-wrap: wrap;
  }

  .topbar-right {
    display: flex;
    align-items: center;
    gap: 12px;
    flex-wrap: wrap;
  }

  .brand {
    display: flex;
    align-items: center;
    gap: 10px;
    font-weight: 600;
  }

  .brand-dot {
    width: 12px;
    height: 12px;
    border-radius: 999px;
    background: var(--accent);
    box-shadow: 0 0 0 4px color-mix(in srgb, var(--accent) 22%, transparent);
  }

  .brand-name {
    font-size: 15px;
    letter-spacing: 0.2px;
  }

  .brand-tag {
    font-size: 11px;
    text-transform: uppercase;
    letter-spacing: 0.12em;
    color: var(--text-muted);
  }

  .account {
    max-width: 240px;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-size: 12.5px;
    color: var(--text-muted);
  }

  .theme-switch {
    display: inline-flex;
    padding: 3px;
    gap: 2px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface-2);
  }

  .theme-option {
    border: 0;
    background: transparent;
    color: var(--text-muted);
    font: inherit;
    font-size: 12px;
    padding: 6px 12px;
    border-radius: 999px;
    cursor: pointer;
  }

  .theme-option:hover {
    color: var(--text);
    background: var(--surface-hover);
  }

  .theme-option.active {
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  main {
    display: flex;
    flex-direction: column;
    gap: 18px;
  }

  .card {
    border: 1px solid var(--border);
    background: var(--surface);
    border-radius: 16px;
    padding: clamp(16px, 2.4vw, 26px);
  }

  h1 {
    margin: 0 0 10px;
    font-size: clamp(22px, 3.2vw, 30px);
    line-height: 1.2;
    letter-spacing: -0.01em;
  }

  h2 {
    margin: 0;
    font-size: 15px;
    font-weight: 600;
  }

  .lede {
    margin: 0;
    max-width: 68ch;
    color: var(--text-muted);
    line-height: 1.6;
  }

  .muted {
    margin: 0;
    color: var(--text-muted);
  }

  .notice {
    margin: 16px 0 0;
    font-size: 13px;
    line-height: 1.55;
    color: var(--text);
    background: var(--accent-soft);
    border-radius: 10px;
    padding: 10px 12px;
  }

  .auth-form {
    display: flex;
    flex-direction: column;
    gap: 6px;
    margin-top: 18px;
    max-width: 380px;
  }

  .field {
    font-size: 12px;
    text-transform: uppercase;
    letter-spacing: 0.1em;
    color: var(--text-muted);
    margin-top: 8px;
  }

  input {
    font: inherit;
    font-size: 14px;
    padding: 10px 12px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
  }

  input:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
  }

  .actions {
    display: flex;
    align-items: center;
    gap: 10px;
    flex-wrap: wrap;
    margin-top: 14px;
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

  .link {
    border: 0;
    background: transparent;
    color: var(--accent-strong);
    padding: 9px 4px;
  }

  .wide {
    margin-top: 12px;
  }

  .divider {
    display: flex;
    align-items: center;
    gap: 10px;
    margin: 18px 0 0;
    color: var(--text-muted);
    font-size: 11.5px;
    text-transform: uppercase;
    letter-spacing: 0.12em;
    max-width: 380px;
  }

  .divider::before,
  .divider::after {
    content: '';
    flex: 1;
    height: 1px;
    background: var(--border);
  }

  .verify {
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
  }

  .section-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 12px;
    flex-wrap: wrap;
    margin-bottom: 14px;
  }

  .count {
    font-size: 12px;
    color: var(--text-muted);
  }

  .devices {
    list-style: none;
    margin: 0 0 16px;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 10px;
  }

  .device {
    display: flex;
    align-items: center;
    gap: 12px;
    padding: 12px 14px;
    border-radius: 12px;
    background: var(--surface-2);
    border: 1px solid var(--border);
  }

  .dot {
    width: 9px;
    height: 9px;
    border-radius: 999px;
    background: var(--text-muted);
    flex: none;
  }

  .dot.online {
    background: #2fbf71;
    box-shadow: 0 0 0 4px color-mix(in srgb, #2fbf71 22%, transparent);
  }

  .device-body {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
    flex: 1;
  }

  .device-title {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
  }

  .device-name {
    font-size: 13.5px;
    font-weight: 600;
  }

  .pill {
    font-size: 10.5px;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--text-muted);
    border: 1px solid var(--border);
    border-radius: 999px;
    padding: 2px 8px;
  }

  .device-meta {
    font-size: 12px;
    color: var(--text-muted);
  }

  .presence {
    font-size: 12px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .limits {
    margin: 0;
    font-size: 12.5px;
    color: var(--text-muted);
    line-height: 1.55;
    border-left: 2px solid var(--accent-soft);
    padding-left: 12px;
  }

  .banner {
    margin: 0;
    font-size: 13px;
    line-height: 1.5;
    border-radius: 10px;
    padding: 10px 12px;
  }

  .banner.error {
    background: color-mix(in srgb, #d64545 16%, transparent);
    color: var(--text);
    border: 1px solid color-mix(in srgb, #d64545 40%, var(--border));
  }

  .banner.ok {
    background: var(--accent-soft);
    border: 1px solid var(--border);
  }

  code {
    font-family: var(--mono);
    font-size: 0.92em;
  }

  .foot {
    margin-top: auto;
    display: flex;
    justify-content: space-between;
    gap: 12px;
    flex-wrap: wrap;
    font-size: 11.5px;
    color: var(--text-muted);
  }

  @media (max-width: 520px) {
    .foot {
      flex-direction: column;
    }

    .presence {
      white-space: normal;
    }
  }
</style>
