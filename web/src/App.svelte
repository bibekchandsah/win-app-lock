<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { firebaseConfigState } from './lib/firebase';
  import { getFirebase } from './lib/firebase-app';
  import {
    deleteAccountNow,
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
  import { onValue, ref } from 'firebase/database';
  import { fromUtf8, openEnvelope, sealString } from './lib/crypto';
  import { subscribeDevices, toDeviceSummaries, type DeviceRecord } from './lib/devices';
  import {
    idleExpired,
    loadSlotBundle,
    lockKeys,
    readEncrypted,
    unlockWithPassphrase,
    type SlotBundle,
    type SyncKeys,
  } from './lib/unlock';
  import {
    deleteContent,
    describeDue,
    loadClipboard,
    loadNotes,
    loadReminders,
    newContentId,
    saveNote,
    saveReminder,
    type SyncClipboardEntry,
    type SyncNote,
    type SyncReminder,
  } from './lib/content';
  import {
    describeDuration,
    describeSeen,
    parseBitLockerDrives,
    parseSavedWifi,
    parseLanDevices,
    parseNetRules,
    parseScreenTime,
    parseUsage,
    parsePorts,
    parseProtectedApps,
    parseRunningApps,
    parseWebLists,
    type BitLockerDrive,
    type LanDevice,
    type NetRule,
    type SavedWifi,
    type PortRow,
    type ScreenTimeMirror,
    type UsageMirror,
    type ProtectedApp,
    type RunningApp,
    type WebLists,
  } from './lib/mirrors';
  import {
    describeSession,
    parseAudioApps,
    parseAudioLists,
    parseMediaSessions,
    type AppVolume,
    type AudioLists,
    type MediaSession,
  } from './lib/lists';
  import {
    describeRemaining,
    perfHistory,
    sparklinePath,
    subscribeLive,
    type LiveState,
    type PerfSample,
  } from './lib/live';
  import { startViewerHeartbeat } from './lib/viewer';
  import {
    currentPushSubscription,
    enablePushAlerts,
    pushIsSupported,
    readPushPublicKey,
    removePushSubscription,
    savePushSubscription,
  } from './lib/push';
  import {
    auditCsv,
    deleteAccountData,
    describeAuditStatus,
    describeBrowser,
    exportAccountSnapshot,
    forgetWebSession,
    isSessionRevoked,
    newWebSessionId,
    revokeOtherBrowsers,
    startWebSession,
    subscribeAudit,
    subscribeWebSessions,
    type AuditRow,
    type WebSession,
  } from './lib/security';
  import {
    commandLabel,
    describeResult,
    requiredTier,
    sendSignedCommand,
    stepUpTimestamp,
    subscribeResults,
    wifiSchedulePayload,
    type CommandPayload,
    type CommandType,
  } from './lib/commands';
  import type { CommandResult } from './lib/protocol';
  import {
    applyTheme,
    readStoredTheme,
    storeTheme,
    themeLabel,
    watchSystemTheme,
    type ThemeMode,
  } from './lib/theme';
  import {
    HIGHLIGHT_COLORS,
    htmlToMarkdown,
    markdownToHtml,
    noteSummary,
    noteToMarkdown,
  } from './lib/richtext';

  const modes: readonly ThemeMode[] = ['system', 'light', 'dark'];

  type Section = 'devices' | 'overview' | 'controls' | 'media' | 'content' | 'apps' | 'account';

  const pcNav: readonly { id: Section; label: string; hint: string }[] = [
    { id: 'overview', label: 'Overview', hint: 'Battery, radios, display and live performance.' },
    {
      id: 'controls',
      label: 'Remote control',
      hint: 'Power, display, radios, keyboard, microphone and the Wi-Fi schedule. The PC enforces its own policy.',
    },
    { id: 'media', label: 'Audio & media', hint: 'Speakers, microphones, the app mixer and the current media sessions.' },
    { id: 'content', label: 'Content', hint: 'Encrypted notes, reminders and clipboard history.' },
    {
      id: 'apps',
      label: 'Apps & data',
      hint: 'Running and protected apps, network devices, websites, usage, BitLocker and saved Wi-Fi.',
    },
  ];

  let section = $state<Section>('devices');
  const activePcSection = $derived(pcNav.find((item) => item.id === section) ?? null);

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
  let accountMenuOpen = $state(false);
  let accountMenuElement = $state<HTMLDivElement | null>(null);
  let devices = $state<Record<string, DeviceRecord>>({});
  let now = $state(Date.now());
  let selectedId = $state<string | null>(null);
  let live = $state<LiveState>({});
  let perf = $state<PerfSample[]>([]);
  let results = $state<Record<string, CommandResult>>({});
  let sentTypes = $state<Record<string, string>>({});
  let brightnessInput = $state(60);
  let volumeInput = $state(40);
  let wifiRestoreInput = $state(10);
  let wifiOffTime = $state('23:00');
  let wifiOnTime = $state('07:00');
  let wifiDays = $state([true, true, true, true, true, false, false]);
  let keyboardMinutesInput = $state(0);
  let cameraInput = $state(50);
  let micVolumeInput = $state(50);

  let keys = $state<SyncKeys | null>(null);
  let slotBundle = $state<SlotBundle | null>(null);
  let slotsChecked = $state(false);
  let passphrase = $state('');
  let unlocking = $state(false);
  let unlockError = $state('');
  let audioLists = $state<AudioLists>({ speakers: [], microphones: [] });
  let appVolumes = $state<AppVolume[]>([]);
  let mediaSessions = $state<MediaSession[]>([]);
  let notes = $state<SyncNote[]>([]);
  let reminders = $state<SyncReminder[]>([]);
  let clipboardItems = $state<SyncClipboardEntry[]>([]);
  let contentError = $state('');
  let selectedNoteId = $state('');
  let noteTitle = $state('');
  let noteBody = $state('');
  let noteHtml = $state('');
  let noteEditor = $state<HTMLDivElement | null>(null);
  let volumeDragging = $state(false);
  let micDragging = $state(false);
  // The PC's own value comes back a few seconds late; a local change has to win until then.
  const LOCAL_ECHO_GRACE_MS = 10_000;
  let volumeSetAt = 0;
  let micSetAt = 0;
  let reminderTitle = $state('');
  let reminderWhen = $state('');
  let runningApps = $state<RunningApp[]>([]);
  let protectedApps = $state<ProtectedApp[]>([]);
  let lanDevices = $state<LanDevice[]>([]);
  let listeningPorts = $state<PortRow[]>([]);
  let webLists = $state<WebLists>({ allow: [], block: [], categories: [] });
  let blockDomainInput = $state('');
  let allowDomainInput = $state('');
  let protectedNameInput = $state('');
  let screenTime = $state<ScreenTimeMirror>({ from: '', to: '', unlocks: 0, apps: [] });
  let usage = $state<UsageMirror>({ days: [] });
  let netRules = $state<NetRule[]>([]);
  let drives = $state<BitLockerDrive[]>([]);
  let savedWifi = $state<SavedWifi[]>([]);
  let unlockDriveLetter = $state('');
  let drivePassword = $state('');
  let revealed = $state<{ ssid: string; password: string; until: number } | null>(null);
  let wifiPending = $state<Record<string, string>>({});
  let stepUpOpen = $state(false);
  let stepUpPassphrase = $state('');
  let stepUpError = $state('');
  let stepUpBusy = $state(false);
  let pendingCommand = $state<{
    type: CommandType;
    payload?: CommandPayload | undefined;
    afterSend?: ((cmdId: string) => void) | undefined;
  } | null>(null);
  let webSessions = $state<WebSession[]>([]);
  let auditRows = $state<AuditRow[]>([]);
  let securityNote = $state('');
  let confirmDeleteData = $state('');
  let confirmDeleteAccount = $state('');

  const dayNames = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

  // Stable id for this tab, so the session list can point at itself and the Cloud Function can
  // leave it alone when the user signs out everywhere else.
  const webSessionId = newWebSessionId();

  // Alerts are opt-in per browser and only shown when this build has a VAPID public key.
  const pushKey = readPushPublicKey();
  const pushSupported = pushIsSupported();
  let pushEnabled = $state(false);
  let pushBusy = $state(false);
  let pushNote = $state('');

  // Plain variable on purpose: appending a sample must not re-run the live subscription effect.
  let perfSamples: PerfSample[] = [];

  const summaries = $derived(toDeviceSummaries(devices, now));
  const onlineCount = $derived(summaries.filter((device) => device.online).length);
  const selected = $derived(summaries.find((device) => device.id === selectedId) ?? null);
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
  const resultEntries = $derived(
    Object.entries(results)
      .sort((a, b) => b[1].at - a[1].at)
      .slice(0, 5),
  );

  $effect(() => {
    applyTheme(mode);
    storeTheme(mode);
    return watchSystemTheme(() => applyTheme(mode));
  });

  // The account card closes on a click anywhere else and on Escape, like a real menu.
  $effect(() => {
    if (!accountMenuOpen) return;

    const closeOnOutside = (event: PointerEvent) => {
      const target = event.target as Node | null;
      if (target && accountMenuElement?.contains(target)) return;
      accountMenuOpen = false;
    };

    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') accountMenuOpen = false;
    };

    document.addEventListener('pointerdown', closeOnOutside);
    document.addEventListener('keydown', closeOnEscape);

    return () => {
      document.removeEventListener('pointerdown', closeOnOutside);
      document.removeEventListener('keydown', closeOnEscape);
    };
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

  // One live subtree for the selected PC, with a short performance history.
  $effect(() => {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;

    if (!services || !account || !deviceId) {
      live = {};
      perfSamples = [];
      perf = [];
      return;
    }

    return subscribeLive(
      services.db,
      account.uid,
      deviceId,
      (state) => {
        live = state;
        perfSamples = state.perf ? perfHistory(perfSamples, state.perf) : [];
        perf = perfSamples;
      },
      (reason) => (error = `Could not read live state: ${reason}`),
    );
  });

  // A viewer heartbeat switches the PC to the fast cadence while this page is open.
  $effect(() => {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;

    if (!services || !account || !deviceId) return;

    return startViewerHeartbeat(services.db, account.uid, deviceId);
  });

  // Results for the selected PC, so every command shows what the PC decided.
  $effect(() => {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;

    if (!services || !account || !deviceId) {
      results = {};
      return;
    }

    return subscribeResults(
      services.db,
      account.uid,
      deviceId,
      (next) => (results = next),
      (reason) => (error = `Could not read command results: ${reason}`),
    );
  });

  // This tab records itself in the account's web session list while it stays open.
  $effect(() => {
    const services = firebase;
    const account = user;

    if (!services || !account) return;

    return startWebSession(services.db, account.uid, webSessionId);
  });

  // Every browser that opened the dashboard, newest heartbeat first.
  $effect(() => {
    const services = firebase;
    const account = user;

    if (!services || !account) {
      webSessions = [];
      return;
    }

    return subscribeWebSessions(
      services.db,
      account.uid,
      (rows) => {
        webSessions = rows;

        const own = rows.find((row) => row.id === webSessionId);
        if (own && isSessionRevoked(own)) {
          securityNote = 'This browser was signed out from another device.';
          void leave();
        }
      },
      (reason) => (securityNote = `Could not read the browser list: ${reason}`),
    );
  });

  // Reflect this browser's real push subscription, not a stored toggle.
  $effect(() => {
    const account = user;

    if (!account || !pushSupported) {
      pushEnabled = false;
      return;
    }

    let cancelled = false;
    void currentPushSubscription()
      .then((subscription) => {
        if (!cancelled) pushEnabled = subscription !== null;
      })
      .catch(() => {});

    return () => {
      cancelled = true;
    };
  });

  // The audit trail of the selected PC; the PC itself keeps the last 200 rows.
  $effect(() => {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;

    if (!services || !account || !deviceId) {
      auditRows = [];
      return;
    }

    return subscribeAudit(
      services.db,
      account.uid,
      deviceId,
      (rows) => (auditRows = rows),
      (reason) => (securityNote = `Could not read the audit trail: ${reason}`),
    );
  });

  // A device that was unlinked while selected simply closes its panel.
  $effect(() => {
    if (selectedId && !summaries.some((device) => device.id === selectedId)) selectedId = null;
    if (!selectedId && pcNav.some((item) => item.id === section)) section = 'devices';
  });

  // Whether the unlock card can be offered at all: the account needs published key slots.
  $effect(() => {
    const services = firebase;
    const account = user;

    if (!services || !account) {
      lockKeys(untrack(() => keys));
      keys = null;
      slotBundle = null;
      slotsChecked = true;
      return;
    }

    let cancelled = false;

    loadSlotBundle(services.db, account.uid)
      .then((bundle) => {
        if (cancelled) return;
        slotBundle = bundle;
        slotsChecked = true;
      })
      .catch(() => {
        if (cancelled) return;
        slotBundle = null;
        slotsChecked = true;
      });

    return () => {
      cancelled = true;
    };
  });

  // The encrypted lists exist only while unlocked; the subscription is rebuilt when the keys change.
  $effect(() => {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;
    const currentKeys = keys;

    if (!services || !account || !deviceId) {
      audioLists = { speakers: [], microphones: [] };
      appVolumes = [];
      mediaSessions = [];
      runningApps = [];
      protectedApps = [];
      lanDevices = [];
      listeningPorts = [];
      webLists = { allow: [], block: [], categories: [] };
      screenTime = { from: '', to: '', unlocks: 0, apps: [] };
      usage = { days: [] };
      netRules = [];
      drives = [];
      savedWifi = [];
      return;
    }

    const stops: (() => void)[] = [];

    const listen = (relative: string, apply: (json: string | null) => void): void => {
      const path = `users/${account.uid}/devices/${deviceId}/${relative}`;

      stops.push(
        onValue(ref(services.db, path), (snapshot) => {
          void readEncrypted(currentKeys, snapshot.val(), path).then(apply);
        }),
      );
    };

    listen('live/audioDevices', (json) => (audioLists = parseAudioLists(json)));
    listen('live/audioApps', (json) => (appVolumes = parseAudioApps(json)));
    listen('live/media', (json) => (mediaSessions = parseMediaSessions(json)));
    listen('data/apps', (json) => (runningApps = parseRunningApps(json)));
    listen('data/protected', (json) => (protectedApps = parseProtectedApps(json)));
    listen('data/lan', (json) => (lanDevices = parseLanDevices(json)));
    listen('data/ports', (json) => (listeningPorts = parsePorts(json)));
    listen('data/webfilter', (json) => (webLists = parseWebLists(json)));
    listen('data/screentime', (json) => (screenTime = parseScreenTime(json)));
    listen('data/usage', (json) => (usage = parseUsage(json)));
    listen('data/netrules', (json) => (netRules = parseNetRules(json)));
    listen('data/bitlocker', (json) => (drives = parseBitLockerDrives(json)));
    listen('data/wifipasswords', (json) => (savedWifi = parseSavedWifi(json)));

    return () => stops.forEach((stop) => stop());
  });

  // Fifteen idle minutes drop the keys, matching the web handling rule in spec section 6.
  $effect(() => {
    if (idleExpired(keys, now)) lockNow();
  });

  // Content only exists while the passphrase is entered; every unlock reloads the three categories.
  $effect(() => {
    void refreshContent();
  });

  function select(id: string): void {
    if (!id) return;
    selectedId = id;

    // Picking a PC from the list or the switcher opens its dashboard; choosing a PC while already on
    // an account page returns to the device view.
    if (!pcNav.some((item) => item.id === section)) section = 'overview';
  }

  function percent(value: number): number {
    if (!Number.isFinite(value)) return 0;
    return Math.min(100, Math.max(0, Math.round(value)));
  }

  /** Clamps a typed number into the range the PC will accept, for values that are not percentages. */
  function whole(value: number, min: number, max: number): number {
    if (!Number.isFinite(value)) return min;
    return Math.min(max, Math.max(min, Math.round(value)));
  }

  async function send(
    type: CommandType,
    payload?: CommandPayload,
    afterSend?: (cmdId: string) => void,
  ): Promise<string | null> {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;

    if (!services || !account || !deviceId) return null;

    if (!selected?.online) {
      error = 'This PC is offline. It must be on, awake and running AppLock to receive a command.';
      return null;
    }

    const tier = requiredTier(type, payload);

    // A T3 command weakens protection, so the passphrase must have been entered in the last five
    // minutes. The PC cannot tell how old the entry really is; this dashboard must be honest about it.
    if (tier === 3) {
      if (!keys) {
        error = 'Enter the Sync passphrase above before sending this command.';
        return null;
      }

      if (stepUpTimestamp(tier, keys.unlockedAt, Date.now()) === null) {
        pendingCommand = { type, payload, afterSend };
        stepUpPassphrase = '';
        stepUpError = '';
        stepUpOpen = true;
        return null;
      }
    }

    let created = '';

    const done = await run(async () => {
      created = await sendSignedCommand(
        services.db,
        account.uid,
        deviceId,
        { type, payload },
        keys?.commandKey,
        Date.now(),
        { stepUpAt: tier === 3 ? (keys?.unlockedAt ?? null) : null },
      );
      sentTypes = { ...sentTypes, [created]: type };
    });

    if (!done) return null;

    afterSend?.(created);
    message = `${commandLabel(type)} sent. The PC decides whether to run it.`;
    return created;
  }

  /** A T3 command waits here while the owner re-enters the passphrase, then it is sent as typed. */
  async function confirmStepUp(): Promise<void> {
    const account = user;
    const pending = pendingCommand;

    if (!account || !slotBundle || !pending || stepUpBusy) return;

    stepUpBusy = true;
    stepUpError = '';

    try {
      keys = await unlockWithPassphrase(account.uid, stepUpPassphrase, slotBundle);
      stepUpOpen = false;
      stepUpPassphrase = '';
      pendingCommand = null;
      await send(pending.type, pending.payload, pending.afterSend);
    } catch (failure) {
      stepUpError = failure instanceof Error ? failure.message : 'That passphrase did not work.';
    } finally {
      stepUpBusy = false;
    }
  }

  function cancelStepUp(): void {
    stepUpOpen = false;
    stepUpPassphrase = '';
    stepUpError = '';
    pendingCommand = null;
  }

  /** Locks one drive; the PC refuses the OS drive itself. */
  async function lockDrive(letter: string): Promise<void> {
    await send('bitlocker.lock', { letter });
  }

  /** Seals the drive password in this browser, so the PC is the only place it is opened. */
  async function unlockDrive(): Promise<void> {
    const letter = unlockDriveLetter.trim().toUpperCase().replace(/:$/, '');
    const password = drivePassword;

    if (!keys) {
      error = 'Enter the Sync passphrase above before unlocking a drive.';
      return;
    }

    if (letter.length !== 1 || password.length === 0) {
      error = 'Type the drive password first.';
      return;
    }

    const sealed = await sealString(keys.dataKey, password, 'bitlocker.unlock', 1);
    drivePassword = '';

    await send('bitlocker.unlock', { letter, passwordEnc: sealed }, () => {
      unlockDriveLetter = '';
    });
  }

  async function requestWifiPassword(ssid: string): Promise<void> {
    await send('wifi.password.get', { ssid }, (cmdId) => {
      wifiPending = { ...wifiPending, [cmdId]: ssid };
    });
  }

  // A Wi-Fi password arrives sealed in the result; it is opened here and shown for 30 s.
  $effect(() => {
    const key = keys?.dataKey;
    if (!key) return;

    for (const [cmdId, ssid] of Object.entries(wifiPending)) {
      const secret = results[cmdId]?.secret;
      if (!secret) continue;

      untrack(() => {
        void (async () => {
          try {
            const plain = fromUtf8(await openEnvelope(key, secret, `wifi.password/${ssid}`, 1));
            revealed = { ssid, password: plain, until: Date.now() + 30_000 };
          } catch {
            error = 'The Wi-Fi password could not be opened in this browser.';
          }

          const next = { ...wifiPending };
          delete next[cmdId];
          wifiPending = next;
        })();
      });
    }
  });

  async function unlock(): Promise<void> {
    if (!user || !slotBundle || !firebase) return;

    unlocking = true;
    unlockError = '';
    busy = true;

    try {
      keys = await unlockWithPassphrase(user.uid, passphrase, slotBundle);
      passphrase = '';
      message = 'Unlocked. Encrypted lists and passphrase commands are available now.';
    } catch (failure) {
      unlockError = failure instanceof Error ? failure.message : 'That passphrase did not work.';
    } finally {
      unlocking = false;
      busy = false;
    }
  }

  async function refreshContent(): Promise<void> {
    const services = firebase;
    const account = user;
    const current = keys;

    if (!services || !account || !current) {
      notes = [];
      reminders = [];
      clipboardItems = [];
      return;
    }

    try {
      const [loadedNotes, loadedReminders, loadedClipboard] = await Promise.all([
        loadNotes(services.db, account.uid, current.dataKey),
        loadReminders(services.db, account.uid, current.dataKey),
        loadClipboard(services.db, account.uid, current.dataKey),
      ]);

      notes = loadedNotes;
      reminders = loadedReminders;
      clipboardItems = loadedClipboard;
      contentError = '';
    } catch {
      contentError = 'The encrypted content could not be read with this key.';
    }
  }

  const defaultMic = $derived(
    audioLists.microphones.find((device) => device.isDefault) ?? audioLists.microphones[0] ?? null,
  );

  // Follow the PC's live volume unless the owner is holding the slider or just moved it: the echo
  // of an older value must never drag the thumb back to where it was.
  $effect(() => {
    const current = live.audio?.volume;
    if (typeof current !== 'number' || volumeDragging) return;
    if (Date.now() - volumeSetAt < LOCAL_ECHO_GRACE_MS) return;
    volumeInput = percent(current);
  });

  $effect(() => {
    const mic = defaultMic;
    if (!mic || micDragging) return;
    if (Date.now() - micSetAt < LOCAL_ECHO_GRACE_MS) return;
    micVolumeInput = mic.volume;
  });

  function editNote(note: SyncNote): void {
    selectedNoteId = note.id;
    noteTitle = note.title;
    noteBody = noteToMarkdown(note.content);
    noteHtml = markdownToHtml(noteBody);
  }

  function newNote(): void {
    selectedNoteId = newContentId();
    noteTitle = 'Note';
    noteBody = '';
    noteHtml = '';
  }

  function syncNoteFromEditor(): void {
    if (noteEditor) noteBody = htmlToMarkdown(noteEditor);
  }

  function formatNote(command: 'bold' | 'italic' | 'underline' | 'strikeThrough' | 'insertUnorderedList' | 'insertOrderedList'): void {
    noteEditor?.focus();
    document.execCommand(command, false);
    syncNoteFromEditor();
  }

  function highlightNote(color: string): void {
    noteEditor?.focus();
    const applied = document.execCommand('hiliteColor', false, color);
    if (!applied) document.execCommand('backColor', false, color);
    syncNoteFromEditor();
  }

  function insertChecklist(): void {
    noteEditor?.focus();
    document.execCommand('insertText', false, '○ ');
    syncNoteFromEditor();
  }

  /** Flips the ○/✔ marker at the start of the current block, the way Ctrl+click does on the PC. */
  function toggleChecklist(): void {
    const editor = noteEditor;
    const selection = window.getSelection();
    if (!editor || !selection || selection.rangeCount === 0) return;

    let block: Node | null = selection.anchorNode;
    while (
      block &&
      block !== editor &&
      (block.nodeType !== 1 || !/^(P|DIV|LI)$/i.test((block as HTMLElement).tagName))
    ) {
      block = block.parentNode;
    }

    if (!block || block === editor) {
      insertChecklist();
      return;
    }

    const first = document.createTreeWalker(block, NodeFilter.SHOW_TEXT).nextNode() as Text | null;
    const text = first?.nodeValue ?? '';
    const match = /^(\s*)([○✔])(\s+)/.exec(text);

    if (!first || !match) {
      insertChecklist();
      return;
    }

    const checked = match[2] === '○';
    first.nodeValue = `${match[1] ?? ''}${checked ? '✔' : '○'}${match[3] ?? ''}${text.slice(match[0].length)}`;
    syncNoteFromEditor();
  }

  function keepEditorSelection(event: MouseEvent): void {
    event.preventDefault();
  }

  async function saveNoteDraft(): Promise<void> {
    const services = firebase;
    const account = user;
    const current = keys;
    const deviceId = selectedId;

    if (!services || !account || !current || !deviceId || !selectedNoteId) return;

    const done = await run(async () => {
      await saveNote(services.db, account.uid, deviceId, current.dataKey, {
        id: selectedNoteId,
        title: noteTitle,
        content: noteBody,
      });
      await refreshContent();
    });

    if (done) message = 'Note saved to the account. Other devices pick it up on their next pass.';
  }

  async function removeNote(id: string): Promise<void> {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;
    if (!services || !account || !deviceId) return;

    const done = await run(async () => {
      await deleteContent(services.db, account.uid, deviceId, 'notes', id);
      await refreshContent();
    });

    if (done) {
      if (selectedNoteId === id) selectedNoteId = '';
      message = 'Note deleted. The tombstone lasts 30 days.';
    }
  }

  async function addReminder(): Promise<void> {
    const services = firebase;
    const account = user;
    const current = keys;
    const deviceId = selectedId;

    if (!services || !account || !current || !deviceId) return;
    if (reminderTitle.trim().length === 0) {
      error = 'Give the reminder a title first.';
      return;
    }

    const dueAt = reminderWhen ? new Date(reminderWhen).getTime() : Date.now() + 10 * 60 * 1000;

    const done = await run(async () => {
      await saveReminder(services.db, account.uid, deviceId, current.dataKey, {
        id: newContentId(),
        title: reminderTitle.trim(),
        dueAt: Number.isFinite(dueAt) ? dueAt : Date.now() + 600_000,
        completed: false,
        createdAt: Date.now(),
      });
      reminderTitle = '';
      reminderWhen = '';
      await refreshContent();
    });

    if (done) message = 'Reminder saved. It fires on the PC from its own copy.';
  }

  async function toggleReminder(reminder: SyncReminder): Promise<void> {
    const services = firebase;
    const account = user;
    const current = keys;
    const deviceId = selectedId;
    if (!services || !account || !current || !deviceId) return;

    const done = await run(async () => {
      await saveReminder(services.db, account.uid, deviceId, current.dataKey, {
        id: reminder.id,
        title: reminder.title,
        dueAt: reminder.dueAt,
        completed: !reminder.completed,
        createdAt: reminder.createdAt,
      });
      await refreshContent();
    });

    if (done) message = reminder.completed ? 'Reminder reopened.' : 'Reminder completed.';
  }

  async function removeReminder(id: string): Promise<void> {
    const services = firebase;
    const account = user;
    const deviceId = selectedId;
    if (!services || !account || !deviceId) return;

    const done = await run(async () => {
      await deleteContent(services.db, account.uid, deviceId, 'reminders', id);
      await refreshContent();
    });

    if (done) message = 'Reminder deleted on every device.';
  }

  async function copyText(text: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(text);
      message = 'Copied to this browser\'s clipboard.';
    } catch {
      error = 'The browser blocked clipboard access for this page.';
    }
  }

  async function sendToPc(text: string): Promise<void> {
    await send('clipboard.set', { text: text.slice(0, 65_000) });
  }

  async function blockDomain(): Promise<void> {
    const domain = blockDomainInput.trim().toLowerCase();
    if (!domain.includes('.')) {
      error = 'Type a host name, for example ads.example.com.';
      return;
    }

    await send('web.block.add', { domain });
    blockDomainInput = '';
  }

  async function allowDomain(): Promise<void> {
    const domain = allowDomainInput.trim().toLowerCase();
    if (!domain.includes('.')) {
      error = 'Type a host name, for example example.com.';
      return;
    }

    await send('web.allow.add', { domain });
    allowDomainInput = '';
  }

  async function addProtectedApp(): Promise<void> {
    const name = protectedNameInput.trim();
    if (name.length === 0) {
      error = 'Type the name of the app to protect.';
      return;
    }

    await send('protected.add', { name });
    protectedNameInput = '';
  }

  function lockNow(): void {
    lockKeys(keys);
    keys = null;
    audioLists = { speakers: [], microphones: [] };
    appVolumes = [];
    mediaSessions = [];
    message = 'Locked. The keys are gone from this tab.';
  }

  function sendWifiSchedule(): void {
    void send(
      'schedule.wifi.set',
      wifiSchedulePayload([{ days: [...wifiDays], offTime: wifiOffTime, onTime: wifiOnTime }]),
    );
  }

  function radioLabel(name: string, value: boolean | undefined): string {
    return value === undefined ? `${name}: unknown` : `${name}: ${value ? 'on' : 'off'}`;
  }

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
    const connection = firebase;
    const account = user;

    // Signing out must also stop alerts on this browser: the row is account-scoped, so leaving it
    // behind would show command metadata to the next person who opens the page signed out.
    if (connection && account && pushEnabled) {
      await removePushSubscription(connection.db, account.uid).catch(() => {});
    }

    await run(() => signOutNow(services().auth));
  }

  async function forgetSession(id: string): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account) return;

    await run(() => forgetWebSession(services.db, account.uid, id));
  }

  async function turnOnAlerts(): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account || pushBusy) return;

    pushBusy = true;
    error = '';
    pushNote = '';

    try {
      const subscription = await enablePushAlerts(pushKey);
      await savePushSubscription(services.db, account.uid, subscription);
      pushEnabled = true;
      pushNote = 'Alerts are on for this browser. The PC still decides what it will run.';
    } catch (failure) {
      error = failure instanceof Error ? failure.message : 'Alerts could not be enabled.';
    } finally {
      pushBusy = false;
    }
  }

  async function turnOffAlerts(): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account || pushBusy) return;

    pushBusy = true;
    error = '';
    pushNote = '';

    try {
      await removePushSubscription(services.db, account.uid);
      pushEnabled = false;
      pushNote = 'Alerts are off for this browser.';
    } catch (failure) {
      error = failure instanceof Error ? failure.message : 'Alerts could not be turned off.';
    } finally {
      pushBusy = false;
    }
  }

  /**
   * Phase 2: revoke the other browsers' refresh tokens. This tab stays signed in until its current
   * ID token expires. When the function is not deployed the error says so instead of pretending.
   */
  async function signOutOtherBrowsers(): Promise<void> {
    if (busy) return;

    busy = true;
    error = '';
    securityNote = '';

    try {
      const revoked = await revokeOtherBrowsers(webSessionId);
      securityNote =
        revoked > 0
          ? `${revoked} other ${revoked === 1 ? 'browser was' : 'browsers were'} signed out. This tab keeps its current token for up to an hour.`
          : 'No other browser session was recorded.';
    } catch (failure) {
      error = 'Signing out other browsers needs the phase-2 Cloud Functions deployed for this project.';
      securityNote = failure instanceof Error ? failure.message : '';
    } finally {
      busy = false;
    }
  }

  /** Saves text as a file through an object URL, then releases it again. */
  function downloadText(name: string, text: string, type: string): void {
    const url = URL.createObjectURL(new Blob([text], { type }));
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    URL.revokeObjectURL(url);
  }

  async function exportData(): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account) return;

    await run(async () => {
      const json = await exportAccountSnapshot(services.db, account.uid);
      downloadText(`applock-sync-${new Date().toISOString().slice(0, 10)}.json`, json, 'application/json');
    }, 'Export downloaded.');
  }

  async function deleteCloudData(): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account || confirmDeleteData !== 'DELETE') return;

    await run(async () => {
      await deleteAccountData(services.db, account.uid);
      confirmDeleteData = '';
      selectedId = null;
      lockNow();
    }, 'Cloud data deleted. The PCs keep their local copies and stop syncing.');
  }

  async function deleteMyAccount(): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account || confirmDeleteAccount !== 'DELETE') return;

    await run(async () => {
      await deleteAccountData(services.db, account.uid);
      confirmDeleteAccount = '';
      lockNow();
      await deleteAccountNow(services.auth);
    }, 'Account deleted. Nothing of it is left in the cloud.');
  }
</script>

<div class="shell" class:with-nav={Boolean(user && user.emailVerified && config.configured && ready)}>
  <header class="topbar">
    <div class="brand">
      <span class="brand-dot" aria-hidden="true"></span>
      <span class="brand-name">AppLock Sync</span>
      <span class="brand-tag">dashboard</span>
    </div>

    <div class="topbar-right">
      {#if user}
        <div class="account-menu" bind:this={accountMenuElement}>
          <button
            type="button"
            class="account-pill"
            aria-haspopup="menu"
            aria-expanded={accountMenuOpen}
            aria-label={`Account menu for ${user.email}`}
            onclick={() => (accountMenuOpen = !accountMenuOpen)}
          >
            <span class="account-avatar" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <circle cx="12" cy="8.7" r="3.5" />
                <path d="M4.9 19.8c.9-3.4 3.7-5.3 7.1-5.3s6.2 1.9 7.1 5.3" />
              </svg>
            </span>
            <svg class="account-caret" viewBox="0 0 24 24" aria-hidden="true">
              <path d="M6 9.5l6 6 6-6" />
            </svg>
          </button>

          {#if accountMenuOpen}
            <div class="account-card">
              <p class="account-email" title={user.email}>{user.email}</p>
              <button
                type="button"
                class="danger-button account-signout"
                disabled={busy}
                onclick={() => {
                  accountMenuOpen = false;
                  void leave();
                }}
              >
                Sign out
              </button>
            </div>
          {/if}
        </div>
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

  {#if user && user.emailVerified && config.configured && ready}
    <aside class="sidenav">
      <div class="device-picker">
        <label class="nav-title" for="pc-picker">Linked PC</label>
        <select
          id="pc-picker"
          value={selectedId ?? ''}
          onchange={(event) => select((event.currentTarget as HTMLSelectElement).value)}
        >
          <option value="">Choose a PC…</option>
          {#each summaries as device (device.id)}
            <option value={device.id}>{device.name}{device.online ? ' · online' : ''}</option>
          {/each}
        </select>
        {#if selected}<span class="presence">{selected.presenceLabel}</span>{/if}
      </div>

      <nav class="nav-group" aria-label="This PC">
        <span class="nav-title">This PC</span>
        {#each pcNav as item (item.id)}
          <button
            type="button"
            class:active={section === item.id}
            aria-current={section === item.id ? 'page' : undefined}
            disabled={!selected}
            onclick={() => (section = item.id)}
          >
            {item.label}
          </button>
        {/each}
      </nav>

      <nav class="nav-group" aria-label="Account">
        <span class="nav-title">Account</span>
        <button
          type="button"
          class:active={section === 'devices'}
          aria-current={section === 'devices' ? 'page' : undefined}
          onclick={() => (section = 'devices')}
        >
          My PCs <span class="nav-count">{summaries.length}</span>
        </button>
        <button
          type="button"
          class:active={section === 'account'}
          aria-current={section === 'account' ? 'page' : undefined}
          onclick={() => (section = 'account')}
        >
          Account &amp; security
        </button>
      </nav>
    </aside>
  {/if}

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
      <section class="auth">
        <div class="auth-brief">
          <span class="auth-mark" aria-hidden="true">
            <svg viewBox="0 0 24 24">
              <rect x="5" y="10.6" width="14" height="9" rx="2.4" />
              <path d="M8.4 10.6V8a3.6 3.6 0 0 1 7.2 0v2.6" />
            </svg>
          </span>
          <h1>Your PCs, one account</h1>
          <p class="lede">
            AppLock Sync is the window into the desktop app: presence, remote controls and the
            encrypted lists, under the account you already use on the PC.
          </p>
          <ul class="auth-points">
            <li>Only the email and a short-lived session live in this browser tab.</li>
            <li>Your Sync passphrase and its keys never leave the PC.</li>
            <li>Owner-only database rules, a verified email and AES-256-GCM content.</li>
          </ul>
          <p class="auth-foot">No analytics · no third-party scripts</p>
        </div>

        <div class="auth-panel">
          <div class="auth-title">
            <h2>Sign in</h2>
            <p class="muted">Use the same account as the desktop app, or create one below.</p>
          </div>

          <form class="auth-form" onsubmit={(event) => { event.preventDefault(); void signIn(); }}>
            <label class="field" for="email">Email</label>
            <input
              id="email"
              type="email"
              autocomplete="email"
              placeholder="you@example.com"
              bind:value={email}
              required
            />

            <label class="field" for="password">Password</label>
            <input
              id="password"
              type="password"
              autocomplete="current-password"
              placeholder="At least 8 characters"
              bind:value={password}
              minlength="8"
              required
            />

            <button type="submit" class="primary auth-submit" disabled={busy}>Sign in</button>
          </form>

          <div class="auth-links">
            <button type="button" class="link" disabled={busy} onclick={() => void createAccount()}>
              Create account
            </button>
            <span class="auth-sep" aria-hidden="true">·</span>
            <button
              type="button"
              class="link"
              disabled={busy || email.trim() === ''}
              onclick={() => void forgotPassword()}
            >
              Forgot password
            </button>
          </div>

          <div class="divider"><span>or</span></div>

          <button type="button" class="ghost auth-google" disabled={busy} onclick={() => void googleSignIn()}>
            <svg class="google-icon" viewBox="0 0 18 18" aria-hidden="true">
              <path fill="#4285F4" d="M17.64 9.2c0-.64-.06-1.25-.16-1.84H9v3.48h4.84a4.14 4.14 0 0 1-1.8 2.72v2.26h2.91c1.7-1.57 2.69-3.88 2.69-6.62z" />
              <path fill="#34A853" d="M9 18c2.43 0 4.47-.8 5.96-2.18l-2.91-2.26c-.81.54-1.84.86-3.05.86-2.34 0-4.33-1.58-5.04-3.71H.96v2.33A9 9 0 0 0 9 18z" />
              <path fill="#FBBC05" d="M3.96 10.71a5.4 5.4 0 0 1 0-3.42V4.96H.96a9 9 0 0 0 0 8.08l3-2.33z" />
              <path fill="#EA4335" d="M9 3.58c1.32 0 2.5.45 3.44 1.35l2.58-2.58A9 9 0 0 0 .96 4.96l3 2.33C4.67 5.16 6.66 3.58 9 3.58z" />
            </svg>
            <span>Continue with Google</span>
          </button>
        </div>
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

      {#if section === 'devices'}
      <div class="page-head">
        <div>
          <h1>My PCs</h1>
          <p class="lede">Every computer linked to this account. Pick one to open its dashboard.</p>
        </div>
        <span class="presence-chip">{summaries.length} linked · {onlineCount} online</span>
      </div>
      <section class="card">
        <div class="section-head">
          <h2>Linked computers</h2>
          <span class="count">presence updates every minute</span>
        </div>

        {#if summaries.length === 0}
          <p class="lede">
            No PC is linked yet. Open AppLock on the PC, go to Settings → Sync, sign in and press
            “Link this PC”.
          </p>
        {:else}
          <ul class="devices">
            {#each summaries as device (device.id)}
              <li>
                <button
                  type="button"
                  class="device"
                  class:selected={selectedId === device.id}
                  aria-pressed={selectedId === device.id}
                  onclick={() => select(device.id)}
                >
                  <span class="device-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24">
                      <rect x="3" y="4.5" width="18" height="12" rx="2" />
                      <path d="M9 20h6" />
                      <path d="M12 16.5V20" />
                    </svg>
                  </span>

                  <span class="device-body">
                    <span class="device-title">
                      <span class="device-name">{device.name}</span>
                      {#if device.nameEncrypted}
                        <span class="pill">name encrypted</span>
                      {/if}
                    </span>
                    <span class="device-meta">
                      {[device.os, device.app && `AppLock ${device.app}`].filter(Boolean).join(' · ') || 'metadata pending'}
                    </span>
                  </span>

                  <span class="device-state">
                    <span class:online={device.online} class="device-status">
                      <span class:online={device.online} class="dot" aria-hidden="true"></span>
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

        <ul class="device-notes">
          <li>A PC counts as online while it sends a heartbeat every minute.</li>
          <li>
            Commands are written here, but this PC still decides what may run: its master switch,
            Pause button, per-class policy, tiers and rate limits all live on the PC, never here.
          </li>
          <li>
            Device names are encrypted on the PC and become readable here once the passphrase
            milestone lands.
          </li>
        </ul>
      </section>
      {/if}

      {#if section !== 'devices' && section !== 'account'}
        {#if !selected}
          <section class="card empty">
            <h2>No PC selected</h2>
            <p class="lede">
              Pick a linked PC from My PCs, or choose one in the sidebar, to open its dashboard.
            </p>
            <div class="actions">
              <button type="button" class="primary" onclick={() => (section = 'devices')}>Choose a PC</button>
            </div>
          </section>
        {:else}
          <div class="page-head">
            <div>
              <h1>{activePcSection?.label ?? 'Overview'}</h1>
              <p class="lede">{activePcSection?.hint ?? ''}</p>
            </div>
            <span class="presence-chip">
              <span class:online={selected.online} class="dot" aria-hidden="true"></span>
              {selected.name} · {selected.presenceLabel}
            </span>
          </div>

          {#if section === 'overview'}
        <section class="card overview">
          <div class="section-head">
            <h2>Status</h2>
            <span class="count">{selected.name}</span>
          </div>

          {#if !selected.online}
            <p class="notice">This PC is offline. The values below are the last ones it sent.</p>
          {/if}

          {#if live.battery}
            <div class="battery">
              <span class="stat-label">Battery</span>
              <div class="battery-head">
                <span class="stat-value">{live.battery.percent}<span class="stat-unit">%</span></span>
                <span class:on={live.battery.charging || live.battery.pluggedIn} class="state-chip">
                  {live.battery.charging ? 'Charging' : live.battery.pluggedIn ? 'Plugged in' : 'On battery'}
                </span>
              </div>
              <span class="device-meta">
                {describeRemaining(live.battery.remainingMinutes)}{live.battery.saver ? ' · energy saver on' : ''}
              </span>
              <div class="meter" aria-hidden="true">
                <span style={`width:${live.battery.percent}%`}></span>
              </div>
            </div>
          {:else}
            <p class="muted">No battery state yet. A PC without a battery never sends one.</p>
          {/if}

          <div class="panels">
            <div class="panel">
              <h3>
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M3.5 9.4a13 13 0 0 1 17 0" />
                  <path d="M6.8 13a8.4 8.4 0 0 1 10.4 0" />
                  <path d="M10 16.4a3.7 3.7 0 0 1 4 0" />
                  <path d="M12 19.6v.1" />
                </svg>
                Radios
              </h3>
              {#if live.radios}
                <div class="switch-rows">
                  <p class="switch-row">
                    <span class:online={live.radios.wifi === true} class="dot" aria-hidden="true"></span>
                    {radioLabel('Wi-Fi', live.radios.wifi)}
                  </p>
                  <p class="switch-row">
                    <span class:online={live.radios.bluetooth === true} class="dot" aria-hidden="true"></span>
                    {radioLabel('Bluetooth', live.radios.bluetooth)}
                  </p>
                </div>
              {:else}
                <p class="muted">Not reported by this PC.</p>
              {/if}
            </div>

            <div class="panel">
              <h3>
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 15.5h16" />
                  <path d="M7 15.5a5 5 0 0 1 10 0" />
                  <path d="M12 6v1.6" />
                  <path d="M5.7 8.6l1.1 1.1" />
                  <path d="M18.3 8.6l-1.1 1.1" />
                </svg>
                Display &amp; sound
              </h3>
              <div class="switch-rows">
                <p class="switch-row">
                  <span class="switch-name">Brightness</span>
                  <span class="switch-value">
                    {live.display?.brightness !== undefined ? `${live.display.brightness}%` : '—'}
                  </span>
                </p>
                <p class="switch-row">
                  <span class="switch-name">Volume</span>
                  <span class="switch-value">
                    {live.audio?.muted ? 'Muted' : live.audio?.volume !== undefined ? `${live.audio.volume}%` : '—'}
                  </span>
                </p>
              </div>
            </div>
          </div>

          <div class="panel unlock">
            <div class="unlock-head">
              <span class="unlock-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24">
                  <rect x="5" y="10.6" width="14" height="9" rx="2.4" />
                  <path d="M8.4 10.6V8a3.6 3.6 0 0 1 7.2 0v2.6" />
                </svg>
              </span>
              <div class="unlock-title">
                <h3>Encrypted data</h3>
                <p class="muted">Names, notes and lists stay sealed until you unlock them in this tab.</p>
              </div>
              <span class:on={Boolean(keys)} class="state-chip">
                {keys ? 'Unlocked' : slotBundle ? 'Locked' : 'Not set up'}
              </span>
            </div>

            {#if keys}
              <p class="muted">
                Unlocked with your Sync passphrase. The keys live in this tab's memory only and are dropped
                after 15 idle minutes or when you sign out.
              </p>
              <div class="actions">
                <button type="button" onclick={lockNow}>Lock now</button>
              </div>
            {:else if !slotsChecked}
              <p class="muted">Checking this account's key slots…</p>
            {:else if !slotBundle}
              <p class="muted">
                Set the Sync passphrase once in AppLock › Settings › Sync on the PC. Until then this page can
                only show plain status, and passphrase-protected commands are refused by the PC.
              </p>
            {:else}
              <div class="unlock-form">
                <label class="field" for="sync-passphrase">Sync passphrase</label>
                <input id="sync-passphrase" type="password" bind:value={passphrase} autocomplete="off" />
                <button
                  type="button"
                  class="primary"
                  disabled={unlocking || passphrase.length === 0}
                  onclick={() => void unlock()}
                >
                  Unlock
                </button>
                {#if unlocking}<span class="muted">Deriving the key…</span>{/if}
              </div>
              {#if unlockError}<p class="notice">{unlockError}</p>{/if}
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'controls'}
        <section class="card remote-page">
          <div class="remote-head">
            <div>
              <p class="muted">Sent now · the PC enforces its own policy.</p>
            </div>
            <span class:online={selected.online} class="device-status">
              <span class:online={selected.online} class="dot" aria-hidden="true"></span>
              {selected.online ? 'Ready for commands' : 'Offline'}
            </span>
          </div>

          {#if !selected.online}
            <p class="notice">
              Offline PCs cannot receive commands, and a command expires after 60 seconds.
            </p>
          {/if}

          <div class="control-groups">
            <section class="control-group wide">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <circle cx="12" cy="13" r="7" />
                  <path d="M12 6v4" />
                </svg>
                Power
              </h3>
              <div class="actions">
                <button
                  type="button"
                  class="primary"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.lock')}
                >
                  Lock
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.sleep')}
                >
                  Sleep
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.restart')}
                >
                  Restart
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.shutdown')}
                >
                  Shut down
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.cancel')}
                >
                  Cancel restart
                </button>
              </div>
              <p class="muted">
                Restart and shut down wait out the delay shown on the PC and never touch apps by force. Like
                the radio, keyboard and default-device buttons below, they are passphrase-protected on the PC.
              </p>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="3" y="5" width="18" height="12" rx="2" />
                  <path d="M9 21h6M12 17v4" />
                </svg>
                Display
              </h3>
              <div class="remote-row">
                <label class="field" for="remote-brightness">Brightness %</label>
                <input
                  id="remote-brightness"
                  type="number"
                  min="0"
                  max="100"
                  step="5"
                  bind:value={brightnessInput}
                />
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('display.brightness.set', { value: percent(brightnessInput) })}
                >
                  Set brightness
                </button>
              </div>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="3" y="7" width="15" height="10" rx="2" />
                  <path d="M18 10h2v4h-2" />
                  <path d="M7 10v4M10 10v4" />
                </svg>
                Battery saver
              </h3>
              <div class="actions">
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.batterySaver.set', { on: true })}
                >
                  Turn on
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('power.batterySaver.set', { on: false })}
                >
                  Turn off
                </button>
              </div>
            </section>

            <section class="control-group wide">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 10v4h3l4 4V6L7 10H4z" />
                  <path d="M16 8a4 4 0 0 1 0 8" />
                </svg>
                Volume
              </h3>
              <div class="remote-row volume-row">
                <label class="field" for="remote-volume">Volume</label>
                <input
                  id="remote-volume"
                  class="slider"
                  type="range"
                  min="0"
                  max="100"
                  step="1"
                  bind:value={volumeInput}
                  onpointerdown={() => (volumeDragging = true)}
                  onpointercancel={() => (volumeDragging = false)}
                  onblur={() => (volumeDragging = false)}
                  onchange={(event) => {
                    // Read the value from the input itself: reactive state can already be reset by the
                    // echo effect, which would send the PC's old volume back to it.
                    const value = percent(Number(event.currentTarget.value));
                    volumeInput = value;
                    volumeDragging = false;
                    volumeSetAt = Date.now();
                    void send('audio.render.setVolume', { value });
                  }}
                />
                <span class="muted reading">{live.audio?.muted ? 'Muted' : `${volumeInput}%`}</span>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() =>
                    void send('audio.render.mute', { muted: !(live.audio?.muted ?? false) })}
                >
                  {live.audio?.muted ? 'Unmute' : 'Mute'}
                </button>
              </div>
            </section>

            <section class="control-group wide">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M3.5 9.4a13 13 0 0 1 17 0" />
                  <path d="M6.8 13a8.4 8.4 0 0 1 10.4 0" />
                  <path d="M10 16.4a3.7 3.7 0 0 1 4 0" />
                  <path d="M12 19.6v.1" />
                </svg>
                Wi-Fi
              </h3>
              <div class="remote-row">
                <label class="field" for="remote-wifi-restore">Comes back in (min)</label>
                <input
                  id="remote-wifi-restore"
                  type="number"
                  min="1"
                  max="720"
                  step="5"
                  bind:value={wifiRestoreInput}
                />
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() =>
                    void send('radio.wifi.set', { on: false, restoreMinutes: whole(wifiRestoreInput, 1, 720) })}
                >
                  Wi-Fi off
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('radio.wifi.set', { on: true })}
                >
                  Wi-Fi on
                </button>
              </div>

              <div class="remote-row">
                <label class="field" for="remote-wifi-off">Off at</label>
                <input id="remote-wifi-off" type="time" bind:value={wifiOffTime} />
                <label class="field" for="remote-wifi-on">On at</label>
                <input id="remote-wifi-on" type="time" bind:value={wifiOnTime} />
                <button type="button" disabled={!selected.online || busy} onclick={sendWifiSchedule}>
                  Set window
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('schedule.wifi.set', { blocks: [] })}
                >
                  Clear schedule
                </button>
              </div>

              <div class="actions days">
                {#each dayNames as day, index (day)}
                  <label class="field">
                    <input type="checkbox" bind:checked={wifiDays[index]} />
                    {day}
                  </label>
                {/each}
              </div>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M9 5l7 7-4 3 4 3-7 7V5l4 3-4 3" />
                </svg>
                Bluetooth
              </h3>
              <div class="actions">
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('radio.bluetooth.set', { on: false })}
                >
                  Turn off
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('radio.bluetooth.set', { on: true })}
                >
                  Turn on
                </button>
              </div>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="3" y="6" width="18" height="12" rx="2" />
                  <path d="M7 10h.01M11 10h.01M15 10h.01M19 10h.01M7 14h10" />
                </svg>
                Keyboard
              </h3>
              <div class="remote-row">
                <label class="field" for="remote-keyboard">Auto re-enable (min, 0 = never)</label>
                <input
                  id="remote-keyboard"
                  type="number"
                  min="0"
                  max="1440"
                  step="5"
                  bind:value={keyboardMinutesInput}
                />
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() =>
                    void send('input.keyboard.set', {
                      enabled: false,
                      autoEnableMinutes: whole(keyboardMinutesInput, 0, 1440),
                    })}
                >
                  Disable
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('input.keyboard.set', { enabled: true })}
                >
                  Enable
                </button>
              </div>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="9" y="3" width="6" height="11" rx="3" />
                  <path d="M5 11a7 7 0 0 0 14 0M12 18v3" />
                </svg>
                Microphone
              </h3>
              <div class="actions">
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('audio.capture.mute', { muted: true })}
                >
                  Mute mic
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('audio.capture.mute', { muted: false })}
                >
                  Unmute mic
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('audio.capture.lock', { locked: true })}
                >
                  Lock mic
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('audio.capture.lock', { locked: false })}
                >
                  Unlock mic
                </button>
              </div>
            </section>

            <section class="control-group">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 7h3l2-2h6l2 2h3v11H4z" />
                  <circle cx="12" cy="12.5" r="3" />
                </svg>
                Camera
              </h3>
              <div class="remote-row">
                <label class="field" for="remote-camera">Brightness %</label>
                <input
                  id="remote-camera"
                  type="number"
                  min="0"
                  max="100"
                  step="5"
                  bind:value={cameraInput}
                />
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('camera.brightness.set', { value: percent(cameraInput) })}
                >
                  Set brightness
                </button>
              </div>
            </section>
          </div>

          <p class="muted">
            The PC enforces its own policy for every one of these, and the schedule runs on the PC, so it
            still turns Wi-Fi back on when this page is closed.
          </p>

          {#if resultEntries.length > 0}
            <ul class="results">
              {#each resultEntries as [cmdId, result] (cmdId)}
                <li>
                  <span class="pill">{commandLabel(sentTypes[cmdId] ?? 'command')}</span>
                  <span>{describeResult(result)}</span>
                </li>
              {/each}
            </ul>
          {/if}
        </section>
          {/if}

          {#if section === 'media'}
        <section class="card stack">
          <div class="panel audio-lists">
            <h3>
              Speakers &amp; microphones
              <span class="count">{keys ? 'live · encrypted' : 'needs the passphrase'}</span>
            </h3>

            {#if !keys}
              <p class="muted">Unlock above to read the device lists. Their names never travel in clear.</p>
            {:else}
              <p class="muted"><strong>Speakers</strong></p>
              {#each audioLists.speakers as device (device.id)}
                <div class="remote-row">
                  <span class="field">{device.name}{device.isDefault ? ' · default' : ''}</span>
                  <span class="muted">{device.muted ? 'muted' : `${device.volume}%`}</span>
                </div>
              {:else}
                <p class="muted">No speakers reported.</p>
              {/each}

              <p class="muted"><strong>Microphones</strong></p>
              {#each audioLists.microphones as device (device.id)}
                <div class="remote-row">
                  <span class="field">{device.name}{device.isDefault ? ' · default' : ''}</span>
                  <span class="muted">{device.muted ? 'muted' : `${device.volume}%`}</span>
                </div>
              {:else}
                <p class="muted">No microphones reported.</p>
              {/each}

              {#if defaultMic}
                <div class="remote-row volume-row">
                  <label class="field" for="remote-mic-volume">Microphone volume</label>
                  <input
                    id="remote-mic-volume"
                    class="slider"
                    type="range"
                    min="0"
                    max="100"
                    step="1"
                    bind:value={micVolumeInput}
                    onpointerdown={() => (micDragging = true)}
                    onpointercancel={() => (micDragging = false)}
                    onblur={() => (micDragging = false)}
                    onchange={(event) => {
                      const value = percent(Number(event.currentTarget.value));
                      micVolumeInput = value;
                      micDragging = false;
                      micSetAt = Date.now();
                      void send('audio.capture.setVolume', { value });
                    }}
                  />
                  <span class="muted reading">{defaultMic.muted ? 'Muted' : `${micVolumeInput}%`}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() =>
                      void send('audio.capture.mute', { muted: !defaultMic.muted })}
                  >
                    {defaultMic.muted ? 'Unmute' : 'Mute'}
                  </button>
                </div>
              {:else}
                <p class="muted">No microphone reported. The volume slider appears when one is connected.</p>
              {/if}
            {/if}
          </div>

          <div class="panel mixer">
            <h3>App volume <span class="count">{appVolumes.length} apps · mixer</span></h3>

            {#if !keys}
              <p class="muted">Unlock above to see which apps are playing audio and change their volume.</p>
            {:else}
              {#each appVolumes as app (app.id)}
                <div class="remote-row volume-row">
                  <span class="field">{app.name}</span>
                  <input
                    class="slider"
                    type="range"
                    min="0"
                    max="100"
                    step="1"
                    value={app.volume}
                    aria-label={`${app.name} volume`}
                    oninput={(event) => {
                      const value = Number(event.currentTarget.value);
                      appVolumes = appVolumes.map((item) =>
                        item.id === app.id ? { ...item, volume: value } : item,
                      );
                    }}
                    onchange={(event) =>
                      void send('audio.app.setVolume', {
                        id: app.id,
                        value: percent(Number(event.currentTarget.value)),
                      })}
                  />
                  <span class="muted reading">{app.muted ? 'Muted' : `${app.volume}%`}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void send('audio.app.mute', { id: app.id, muted: !app.muted })}
                  >
                    {app.muted ? 'Unmute' : 'Mute'}
                  </button>
                </div>
              {:else}
                <p class="muted">No app is playing audio right now.</p>
              {/each}
            {/if}
          </div>

          <div class="panel media">
            <h3>Media <span class="count">{mediaSessions.length} sessions</span></h3>

            {#if !keys}
              <p class="muted">Unlock above to see what this PC is playing.</p>
            {:else}
              {#each mediaSessions as session (session.id)}
                <div class="remote-row">
                  <span class="field">{describeSession(session)}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy || !session.canPrev}
                    onclick={() => void send('media.prev', { sessionId: session.id })}
                  >
                    Previous
                  </button>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() =>
                      void send(session.playing ? 'media.pause' : 'media.play', { sessionId: session.id })}
                  >
                    {session.playing ? 'Pause' : 'Play'}
                  </button>
                  <button
                    type="button"
                    disabled={!selected.online || busy || !session.canNext}
                    onclick={() => void send('media.next', { sessionId: session.id })}
                  >
                    Next
                  </button>
                </div>
              {:else}
                <p class="muted">Nothing is playing.</p>
              {/each}
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'content'}
        <section class="card stack">
          <div class="panel content-panel">
            <h3>
              Content
              <span class="count">{keys ? 'encrypted · notes, reminders, clipboard' : 'needs the passphrase'}</span>
            </h3>

            {#if !keys}
              <p class="muted">Unlock above to read and edit notes, reminders and clipboard history.</p>
            {:else}
              {#if contentError}<p class="notice">{contentError}</p>{/if}

              <div class="actions">
                <button type="button" onclick={() => void refreshContent()}>Refresh</button>
                <button type="button" onclick={newNote}>New note</button>
              </div>

              <p class="muted"><strong>Notes</strong></p>
              {#each notes as note (note.id)}
                <div class="remote-row">
                  <button type="button" onclick={() => editNote(note)}>{note.title}</button>
                  <span class="muted">{noteSummary(note.content, 60)}</span>
                  <button type="button" onclick={() => void removeNote(note.id)}>Delete</button>
                </div>
              {:else}
                <p class="muted">No notes synced yet.</p>
              {/each}

              {#if selectedNoteId}
                <div class="remote-row">
                  <label class="field" for="note-title">Title</label>
                  <input id="note-title" bind:value={noteTitle} maxlength="200" />
                </div>
                <div class="note-toolbar" role="toolbar" aria-label="Note formatting">
                  <button type="button" title="Bold" onmousedown={keepEditorSelection} onclick={() => formatNote('bold')}>
                    <strong>B</strong>
                  </button>
                  <button type="button" title="Italic" onmousedown={keepEditorSelection} onclick={() => formatNote('italic')}>
                    <em>I</em>
                  </button>
                  <button type="button" title="Underline" onmousedown={keepEditorSelection} onclick={() => formatNote('underline')}>
                    <u>U</u>
                  </button>
                  <button type="button" title="Strike-through" onmousedown={keepEditorSelection} onclick={() => formatNote('strikeThrough')}>
                    <s>S</s>
                  </button>
                  {#each HIGHLIGHT_COLORS as color (color.hex)}
                    <button
                      type="button"
                      class="swatch"
                      style={`background:${color.hex}`}
                      title={`Highlight ${color.name}`}
                      aria-label={`Highlight ${color.name}`}
                      onmousedown={keepEditorSelection}
                      onclick={() => highlightNote(color.hex)}
                    ></button>
                  {/each}
                  <button type="button" title="Bullet list" onmousedown={keepEditorSelection} onclick={() => formatNote('insertUnorderedList')}>• List</button>
                  <button type="button" title="Numbered list" onmousedown={keepEditorSelection} onclick={() => formatNote('insertOrderedList')}>1. List</button>
                  <button type="button" title="Checklist item" onmousedown={keepEditorSelection} onclick={insertChecklist}>☐ Check</button>
                  <button type="button" title="Toggle the current checklist item" onmousedown={keepEditorSelection} onclick={toggleChecklist}>Toggle check</button>
                </div>
                {#key selectedNoteId}
                  <div
                    class="note-editor"
                    bind:this={noteEditor}
                    contenteditable="true"
                    role="textbox"
                    aria-multiline="true"
                    aria-label="Note text"
                    tabindex="0"
                    oninput={syncNoteFromEditor}
                  >{@html noteHtml}</div>
                {/key}
                <div class="actions">
                  <button type="button" class="primary" onclick={() => void saveNoteDraft()}>
                    Save note
                  </button>
                </div>
              {/if}

              <p class="muted"><strong>Reminders</strong></p>
              <div class="remote-row">
                <input placeholder="Reminder" bind:value={reminderTitle} maxlength="200" aria-label="Reminder title" />
                <input type="datetime-local" bind:value={reminderWhen} aria-label="Reminder time" />
                <button type="button" onclick={() => void addReminder()}>Add reminder</button>
              </div>

              {#each reminders as reminder (reminder.id)}
                <div class="remote-row">
                  <span class="field">{reminder.title}</span>
                  <span class="muted">{describeDue(reminder.dueAt)}{reminder.completed ? ' · done' : ''}</span>
                  <button type="button" onclick={() => void toggleReminder(reminder)}>
                    {reminder.completed ? 'Reopen' : 'Complete'}
                  </button>
                  <button type="button" onclick={() => void removeReminder(reminder.id)}>Delete</button>
                </div>
              {:else}
                <p class="muted">No reminders.</p>
              {/each}

              <p class="muted"><strong>Clipboard</strong></p>
              {#each clipboardItems as item (item.id)}
                <div class="remote-row">
                  <span class="field">{item.text.slice(0, 80)}</span>
                  <span class="muted">{describeDue(item.createdAt)}{item.source ? ` · ${item.source}` : ''}</span>
                  <button type="button" onclick={() => void copyText(item.text)}>Copy</button>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void sendToPc(item.text)}
                  >
                    Send to PC
                  </button>
                </div>
              {:else}
                <p class="muted">Nothing synced yet. Clipboard rows appear here while clipboard sync is on.</p>
              {/each}
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'apps'}
        <section class="card stack">
          <div class="panel mirrors">
            <h3>
              Mirrors
              <span class="count">{keys ? 'read-only · encrypted' : 'needs the passphrase'}</span>
            </h3>

            {#if !keys}
              <p class="muted">Unlock above to read the app, device, port and website mirrors.</p>
            {:else}
              <p class="muted"><strong>Running apps</strong> · {runningApps.length}</p>
              {#each runningApps.slice(0, 12) as app, index (`${app.exe}-${index}`)}
                <div class="remote-row">
                  <span class="field">{app.name}</span>
                  <span class="muted">{app.exe}</span>
                </div>
              {:else}
                <p class="muted">This PC has not uploaded its app list yet.</p>
              {/each}

              <p class="muted"><strong>Protected apps</strong> · {protectedApps.length}</p>
              {#each protectedApps.slice(0, 12) as app, index (`${app.id}-${index}`)}
                <div class="remote-row">
                  <span class="field">{app.name}</span>
                  <span class="muted">{app.mode === 'limit' ? 'limit only' : 'locked'}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy || app.mode !== 'limit'}
                    onclick={() => void send('protected.lock', { id: app.id })}
                  >
                    Lock
                  </button>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void send('protected.remove', { id: app.id })}
                  >
                    Unprotect
                  </button>
                </div>
              {:else}
                <p class="muted">No protected apps.</p>
              {/each}
              <div class="remote-row">
                <input placeholder="App name to protect" bind:value={protectedNameInput} maxlength="120" />
                <button type="button" disabled={!selected.online || busy} onclick={() => void addProtectedApp()}>
                  Protect app
                </button>
              </div>

              <p class="muted"><strong>Devices on the network</strong> · {lanDevices.length}</p>
              {#each lanDevices.slice(0, 12) as device, index (`${device.mac || device.ip}-${index}`)}
                <div class="remote-row">
                  <span class="field">{device.name}</span>
                  <span class="muted">{device.ip} · {device.type} · seen {describeSeen(device.lastSeen)}</span>
                </div>
              {:else}
                <p class="muted">No scan yet.</p>
              {/each}

              <p class="muted"><strong>Listening ports</strong> · {listeningPorts.length}</p>
              {#each listeningPorts.slice(0, 12) as row, index (`${row.proto}-${row.port}-${row.app}-${index}`)}
                <div class="remote-row">
                  <span class="field">{row.proto} {row.port}</span>
                  <span class="muted">{row.app}{row.scope ? ` · ${row.scope}` : ''}</span>
                </div>
              {:else}
                <p class="muted">No listening ports reported.</p>
              {/each}

              <p class="muted">
                <strong>Website lists</strong>
                · {webLists.block.length} blocked · {webLists.allow.length} allowed
                · {webLists.categories.length} categories on
              </p>
              <div class="remote-row">
                <input placeholder="Domain to block" bind:value={blockDomainInput} maxlength="253" />
                <button type="button" disabled={!selected.online || busy} onclick={() => void blockDomain()}>
                  Block
                </button>
              </div>
              {#each webLists.block.slice(0, 8) as domain, index (`${domain}-${index}`)}
                <div class="remote-row">
                  <span class="field">block · {domain}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void send('web.block.remove', { domain })}
                  >
                    Unblock
                  </button>
                </div>
              {:else}
                <p class="muted">Nothing on the block list.</p>
              {/each}

              <div class="remote-row">
                <input placeholder="Domain to always allow" bind:value={allowDomainInput} maxlength="253" />
                <button type="button" disabled={!selected.online || busy} onclick={() => void allowDomain()}>
                  Allow
                </button>
              </div>
              {#each webLists.allow.slice(0, 8) as domain, index (`${domain}-${index}`)}
                <p class="muted">allow · {domain}</p>
              {:else}
                <p class="muted">Nothing on the allow list.</p>
              {/each}

              {#if webLists.categories.length > 0}
                <p class="muted"><strong>Categories on</strong> · turning one off costs a step-up</p>
                {#each webLists.categories.slice(0, 10) as category, index (`${category}-${index}`)}
                  <div class="remote-row">
                    <span class="field">{category}</span>
                    <button
                      type="button"
                      disabled={!selected.online || busy}
                      onclick={() => void send('web.category.set', { id: category, on: false })}
                    >
                      Turn off
                    </button>
                  </div>
                {/each}
              {/if}

              <p class="muted">
                <strong>Screen time</strong>
                {#if screenTime.apps.length > 0}
                  · {screenTime.from} to {screenTime.to} · {screenTime.unlocks} unlocks
                {:else}
                  · nothing recorded in the last week
                {/if}
              </p>
              {#each screenTime.apps.slice(0, 8) as row, index (`${row.app}-${index}`)}
                <div class="remote-row">
                  <span class="field">{row.app}</span>
                  <span class="muted">{describeDuration(row.seconds)}</span>
                </div>
              {/each}

              <p class="muted"><strong>Daily usage</strong> · last {usage.days.length} days</p>
              {#each usage.days.slice(-7) as row, index (`${row.day}-${index}`)}
                <div class="remote-row">
                  <span class="field">{row.day}</span>
                  <span class="muted">{describeDuration(row.seconds)}</span>
                </div>
              {:else}
                <p class="muted">No usage totals yet.</p>
              {/each}

              <p class="muted"><strong>Internet block list</strong> · {netRules.length}</p>
              {#each netRules.slice(0, 10) as rule, index (`${rule.id}-${index}`)}
                <div class="remote-row">
                  <span class="field">{rule.app}</span>
                  <span class="muted">{rule.blocked ? 'blocked' : 'allowed'}</span>
                </div>
              {:else}
                <p class="muted">Nothing blocked by the connection firewall.</p>
              {/each}

              <p class="muted"><strong>BitLocker drives</strong> · {drives.length}</p>
              {#each drives as drive, index (`${drive.letter}-${index}`)}
                <div class="remote-row">
                  <span class="field">{drive.letter} {drive.label}</span>
                  <span class="muted">{drive.status} · {drive.protection} · {drive.percent}%</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void lockDrive(drive.letter)}
                  >
                    Lock
                  </button>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => (unlockDriveLetter = drive.letter)}
                  >
                    Unlock…
                  </button>
                </div>
              {:else}
                <p class="muted">No BitLocker drives reported.</p>
              {/each}

              {#if unlockDriveLetter}
                <div class="remote-row">
                  <span class="field">Drive {unlockDriveLetter} password</span>
                  <input type="password" bind:value={drivePassword} autocomplete="off" maxlength="256" />
                  <button type="button" disabled={!selected.online || busy} onclick={() => void unlockDrive()}>
                    Unlock
                  </button>
                  <button
                    type="button"
                    onclick={() => {
                      unlockDriveLetter = '';
                      drivePassword = '';
                    }}
                  >
                    Cancel
                  </button>
                </div>
                <p class="muted">
                  The password is sealed in this browser; only your PC opens it, then the command is deleted.
                </p>
              {/if}

              <p class="muted"><strong>Saved Wi-Fi</strong> · {savedWifi.length}</p>
              {#each savedWifi as network, index (`${network.ssid}-${index}`)}
                <div class="remote-row">
                  <span class="field">{network.ssid}</span>
                  <button
                    type="button"
                    disabled={!selected.online || busy || !keys}
                    onclick={() => void requestWifiPassword(network.ssid)}
                  >
                    Show password
                  </button>
                </div>
              {:else}
                <p class="muted">No saved Wi-Fi profiles are shared (off by default on the PC).</p>
              {/each}

              {#if revealed && revealed.until > now}
                <div class="remote-row">
                  <span class="field">{revealed.ssid}: {revealed.password}</span>
                  <button
                    type="button"
                    onclick={() => void navigator.clipboard.writeText(revealed?.password ?? '')}
                  >
                    Copy
                  </button>
                </div>
                <p class="muted">
                  Hidden again in {Math.max(0, Math.ceil((revealed.until - now) / 1000))} s.
                </p>
              {/if}
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'overview'}
        <section class="card stack">
          <div class="panel perf">
            <h3>Performance <span class="count">{live.perf ? 'live, every 2 s' : 'idle'}</span></h3>

            {#if perf.length > 0}
              <div class="charts">
                {#each charts as chart (chart.key)}
                  <div class="chart">
                    <div class="chart-head">
                      <span class="chart-label">{chart.label}</span>
                      <span class="chart-value">{chart.latest !== undefined ? `${chart.latest}%` : '—'}</span>
                    </div>
                    <svg viewBox="0 0 160 40" preserveAspectRatio="none" role="img" aria-label={`${chart.label} history`}>
                      <path d={chart.path} fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" />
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
        {/if}
      {/if}

      {#if section === 'account'}
      <div class="page-head">
        <div>
          <h1>Account &amp; security</h1>
          <p class="lede">Browsers that opened this dashboard, the command audit and your cloud data.</p>
        </div>
      </div>
      <section class="card security">
        <div class="section-head">
          <h2>Web sessions &amp; data</h2>
          <span class="count">{webSessions.length} browsers · {auditRows.length} audit rows</span>
        </div>

        {#if securityNote}<p class="notice">{securityNote}</p>{/if}

        <div class="panel">
          <h3>Browsers that opened this dashboard <span class="count">{webSessions.length}</span></h3>
          <p class="muted">
            Each tab adds itself once and refreshes while it stays open. <strong>Sign out other browsers</strong>
            revokes their refresh tokens through Cloud Functions and marks their rows; this tab keeps its
            token for up to an hour. Removing a row only tidies the list, so change the account password if a
            browser is not yours.
          </p>
          {#each webSessions as session (session.id)}
            <div class="remote-row">
              <span class="field">
                {describeBrowser(session.ua)}
                {#if session.id === webSessionId}<span class="pill">this browser</span>{/if}
              </span>
              <span class="muted">
                {session.id.slice(0, 8)} · seen {describeSeen(session.lastSeen)}{isSessionRevoked(session)
                  ? ' · revoked'
                  : ''}
              </span>
              <button type="button" disabled={busy} onclick={() => void forgetSession(session.id)}>
                Forget
              </button>
            </div>
          {:else}
            <p class="muted">No browser has recorded itself yet.</p>
          {/each}
          <div class="actions">
            <button
              type="button"
              disabled={busy || webSessions.filter((session) => session.id !== webSessionId).length === 0}
              onclick={() => void signOutOtherBrowsers()}
            >
              Sign out other browsers
            </button>
          </div>
        </div>

        <div class="panel">
          <h3>Alerts in this browser <span class="count">{pushEnabled ? 'on' : 'off'}</span></h3>
          <p class="muted">
            One notification per finished command, sent by the <code>notifyCommandResult</code> Cloud
            Function while no dashboard tab is watching. The subscription is stored under this account,
            signs out with this browser, and can be removed here at any time.
          </p>
          {#if !pushKey}
            <p class="muted">
              This build has no <code>VITE_WEB_PUSH_PUBLIC_KEY</code>. Set it and the matching VAPID
              secrets for Cloud Functions to turn alerts on.
            </p>
          {:else if !pushSupported}
            <p class="muted">This browser does not support Web Push.</p>
          {:else}
            <div class="actions">
              {#if pushEnabled}
                <button type="button" disabled={pushBusy} onclick={() => void turnOffAlerts()}>
                  Turn off alerts
                </button>
              {:else}
                <button type="button" class="primary" disabled={pushBusy} onclick={() => void turnOnAlerts()}>
                  Enable alerts
                </button>
              {/if}
            </div>
            {#if pushNote}<p class="muted">{pushNote}</p>{/if}
          {/if}
        </div>

        <div class="panel audit">
          <h3>
            Command audit
            <span class="count">{selected ? `${selected.name} · newest first` : 'pick a PC'}</span>
          </h3>
          {#if !selected}
            <p class="muted">Select a PC above to read the commands it accepted, refused or let expire.</p>
          {:else}
            <p class="muted">
              Metadata only: the time, command, tier, result and web session. Payloads and content are never
              part of the trail.
            </p>
            {#each auditRows.slice(0, 20) as row (row.id)}
              <div class="remote-row">
                <span class="pill">{row.type}</span>
                <span class="field">T{row.tier}</span>
                <span class="muted">{describeAuditStatus(row.status)} · {describeSeen(row.at)}</span>
              </div>
            {:else}
              <p class="muted">No command has been recorded on this PC yet.</p>
            {/each}
            {#if auditRows.length > 0}
              <div class="actions">
                <button
                  type="button"
                  onclick={() =>
                    downloadText(`applock-audit-${new Date().toISOString().slice(0, 10)}.csv`, auditCsv(auditRows), 'text/csv')}
                >
                  Export CSV
                </button>
              </div>
            {/if}
          {/if}
        </div>

        <div class="panel danger">
          <h3>Your cloud data</h3>
          <p class="muted">
            Export downloads the account subtree as JSON. Encrypted values stay encrypted; only the Sync
            passphrase on a linked PC opens them.
          </p>
          <div class="actions">
            <button type="button" disabled={busy} onclick={() => void exportData()}>Export my data</button>
          </div>

          <p class="muted">
            Delete cloud data removes every linked PC, mirror, note, reminder, clipboard row, audit row and
            key slot from this account. The PCs keep their local data and stop syncing.
          </p>
          <div class="remote-row">
            <input
              bind:value={confirmDeleteData}
              placeholder="Type DELETE"
              aria-label="Type DELETE to delete cloud data"
            />
            <button
              type="button"
              class="danger-button"
              disabled={busy || confirmDeleteData !== 'DELETE'}
              onclick={() => void deleteCloudData()}
            >
              Delete cloud data
            </button>
          </div>

          <p class="muted">
            Delete account also removes the sign-in itself. Firebase needs a recent sign-in for that; sign
            in again and retry if it refuses.
          </p>
          <div class="remote-row">
            <input
              bind:value={confirmDeleteAccount}
              placeholder="Type DELETE"
              aria-label="Type DELETE to delete the account"
            />
            <button
              type="button"
              class="danger-button"
              disabled={busy || confirmDeleteAccount !== 'DELETE'}
              onclick={() => void deleteMyAccount()}
            >
              Delete account
            </button>
          </div>
        </div>
      </section>
      {/if}
    {/if}

    {#if error}
      <p class="banner error" role="alert">
        <svg class="banner-icon" viewBox="0 0 20 20" aria-hidden="true">
          <circle cx="10" cy="10" r="8" />
          <path d="M10 5.8v4.6" />
          <path d="M10 13.6v.1" />
        </svg>
        <span>{error}</span>
      </p>
    {/if}
    {#if message}
      <p class="banner ok" role="status">
        <svg class="banner-icon" viewBox="0 0 20 20" aria-hidden="true">
          <circle cx="10" cy="10" r="8" />
          <path d="M6.4 10.4l2.4 2.4 4.8-5" />
        </svg>
        <span>{message}</span>
      </p>
    {/if}
  </main>

  <footer class="foot">
    <span>AppLock Sync · no analytics, no third-party scripts</span>
    <span>Owner-only database rules · email verified · AES-256-GCM content</span>
  </footer>

  {#if stepUpOpen}
    <div class="modal-backdrop" role="presentation">
      <div class="modal" role="dialog" aria-modal="true" aria-labelledby="step-up-title">
        <h2 id="step-up-title">Confirm with your Sync passphrase</h2>
        <p class="muted">
          This command can weaken protection. Enter the passphrase again so the PC has an entry from the
          last five minutes.
        </p>
        <form
          class="modal-form"
          onsubmit={(event) => {
            event.preventDefault();
            void confirmStepUp();
          }}
        >
          <label for="step-up-passphrase">Sync passphrase</label>
          <input
            id="step-up-passphrase"
            type="password"
            autocomplete="off"
            bind:value={stepUpPassphrase}
          />
          {#if stepUpError}
            <p class="notice" role="alert">{stepUpError}</p>
          {/if}
          <div class="modal-actions">
            <button type="submit" class="primary" disabled={stepUpBusy || stepUpPassphrase.length === 0}>
              {stepUpBusy ? 'Checking…' : 'Confirm and send'}
            </button>
            <button type="button" class="ghost" disabled={stepUpBusy} onclick={cancelStepUp}>Cancel</button>
          </div>
        </form>
      </div>
    </div>
  {/if}
</div>

<style>
  .shell {
    min-height: 100dvh;
    display: flex;
    flex-direction: column;
    gap: 24px;
    padding: 20px clamp(16px, 3vw, 40px) 32px;
    max-width: 1280px;
    margin: 0 auto;
  }

  .shell.with-nav {
    display: grid;
    grid-template-columns: 232px minmax(0, 1fr);
    grid-template-rows: auto 1fr auto;
    grid-template-areas:
      'header header'
      'nav main'
      'footer footer';
    column-gap: 24px;
    row-gap: 18px;
  }

  .shell.with-nav .topbar {
    grid-area: header;
  }

  .shell.with-nav main {
    grid-area: main;
  }

  .shell.with-nav .foot {
    grid-area: footer;
  }

  .sidenav {
    grid-area: nav;
    align-self: start;
    position: sticky;
    top: 16px;
    display: flex;
    flex-direction: column;
    gap: 16px;
    padding: 12px;
    border: 1px solid var(--border);
    border-radius: 16px;
    background: var(--surface);
  }

  .nav-group,
  .device-picker {
    display: flex;
    flex-direction: column;
    gap: 2px;
  }

  .nav-title {
    padding: 2px 8px 6px;
    font-size: 10.5px;
    text-transform: uppercase;
    letter-spacing: 0.12em;
    color: var(--text-muted);
  }

  .device-picker select {
    font: inherit;
    font-size: 13px;
    max-width: 100%;
    padding: 8px 10px;
    border-radius: 9px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
  }

  .device-picker .presence {
    padding: 4px 8px 0;
  }

  .nav-group button {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    width: 100%;
    border: 0;
    background: transparent;
    color: var(--text-muted);
    font-size: 13px;
    text-align: left;
    padding: 8px 10px;
    border-radius: 9px;
    cursor: pointer;
  }

  .nav-group button:hover:not(:disabled) {
    background: var(--surface-hover);
    color: var(--text);
  }

  .nav-group button.active {
    background: var(--accent-soft);
    color: var(--accent-strong);
    font-weight: 600;
  }

  .nav-group button:disabled {
    opacity: 0.45;
    cursor: default;
  }

  .nav-count {
    font-size: 11px;
    color: var(--text-muted);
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

  .account-menu {
    position: relative;
  }

  .account-pill {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 3px 8px 3px 3px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--text);
    cursor: pointer;
  }

  .account-pill:hover,
  .account-pill[aria-expanded='true'] {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .account-avatar {
    display: grid;
    place-items: center;
    width: 28px;
    height: 28px;
    flex: none;
    border-radius: 999px;
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  .account-avatar svg {
    width: 17px;
    height: 17px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.7;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .account-caret {
    width: 12px;
    height: 12px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--text-muted);
    transition: transform 140ms ease;
  }

  .account-pill[aria-expanded='true'] .account-caret {
    transform: rotate(180deg);
  }

  .account-card {
    position: absolute;
    top: calc(100% + 8px);
    right: 0;
    z-index: 40;
    display: flex;
    flex-direction: column;
    gap: 10px;
    width: max-content;
    min-width: 220px;
    max-width: min(280px, calc(100vw - 24px));
    padding: 12px;
    border: 1px solid var(--border);
    border-radius: 14px;
    background: var(--surface);
    box-shadow: 0 18px 44px rgb(0 0 0 / 18%);
  }

  .account-email {
    margin: 0;
    padding: 2px 4px 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-size: 12.5px;
    color: var(--text-muted);
  }

  .account-signout {
    width: 100%;
    transition: background 120ms ease, border-color 120ms ease, color 120ms ease;
  }

  .account-signout:hover:not(:disabled) {
    background: color-mix(in srgb, #d1435b 14%, var(--surface));
    border-color: #d1435b;
    color: #d1435b;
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
  }

  .page-head .lede {
    max-width: 70ch;
    font-size: 13px;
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

  /* Sign in / create account: two panels on a wide screen, one column on a narrow one. */
  .auth {
    display: grid;
    grid-template-columns: minmax(0, 1.05fr) minmax(0, 400px);
    width: 100%;
    max-width: 980px;
    margin: clamp(6px, 5vh, 52px) auto;
    border: 1px solid var(--border);
    border-radius: 20px;
    background: var(--surface);
    box-shadow: 0 24px 70px rgb(0 0 0 / 12%);
    overflow: hidden;
  }

  .auth-brief {
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 14px;
    padding: clamp(24px, 4vw, 44px);
    border-right: 1px solid var(--border);
    background:
      radial-gradient(120% 90% at 0% 0%, color-mix(in srgb, var(--accent) 20%, transparent), transparent 62%),
      var(--surface-2);
  }

  .auth-mark {
    display: grid;
    place-items: center;
    width: 38px;
    height: 38px;
    border-radius: 12px;
    color: #fff;
    background: linear-gradient(145deg, var(--accent), color-mix(in srgb, var(--accent) 52%, #5b3172));
    box-shadow: 0 10px 24px color-mix(in srgb, var(--accent) 32%, transparent);
  }

  .auth-mark svg {
    width: 19px;
    height: 19px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.7;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .auth-brief h1 {
    margin: 2px 0 0;
    font-size: clamp(23px, 2.7vw, 30px);
  }

  .auth-brief .lede {
    font-size: 13.5px;
  }

  .auth-points {
    display: grid;
    gap: 10px;
    margin: 2px 0 0;
    padding: 0;
    list-style: none;
    font-size: 13px;
    line-height: 1.5;
    color: var(--text-muted);
  }

  .auth-points li {
    position: relative;
    padding-left: 22px;
  }

  .auth-points li::before {
    content: '';
    position: absolute;
    left: 3px;
    top: 0.5em;
    width: 7px;
    height: 7px;
    border-radius: 999px;
    background: var(--accent);
    box-shadow: 0 0 0 3px color-mix(in srgb, var(--accent) 18%, transparent);
  }

  .auth-foot {
    margin: 6px 0 0;
    padding-top: 10px;
    font-size: 11.5px;
    letter-spacing: 0.04em;
    color: var(--text-muted);
  }

  .auth-panel {
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 14px;
    padding: clamp(24px, 4vw, 40px);
  }

  .auth-title h2 {
    font-size: 19px;
  }

  .auth-title .muted {
    margin-top: 6px;
    font-size: 13px;
  }

  .auth-form {
    display: flex;
    flex-direction: column;
    gap: 6px;
    max-width: none;
    margin: 4px 0 0;
  }

  .auth-form input {
    width: 100%;
  }

  .auth-submit {
    margin-top: 16px;
    padding: 11px 16px;
    font-size: 14px;
  }

  .auth-links {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
  }

  .auth-links .link {
    padding: 4px 0;
    font-size: 12.5px;
  }

  .auth-sep {
    color: var(--text-muted);
  }

  .auth-panel .divider {
    max-width: none;
    margin: 2px 0;
  }

  .auth-google {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    gap: 10px;
    padding: 11px 16px;
    font-size: 13.5px;
  }

  .auth-google .google-icon {
    width: 17px;
    height: 17px;
    flex: none;
  }

  @media (max-width: 860px) {
    .auth {
      grid-template-columns: minmax(0, 1fr);
      max-width: 520px;
      margin-top: 8px;
    }

    .auth-brief {
      border-right: 0;
      border-bottom: 1px solid var(--border);
      gap: 10px;
      padding: 22px;
    }

    .auth-points,
    .auth-foot {
      display: none;
    }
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

  .volume-row .slider {
    flex: 1 1 160px;
    min-width: 120px;
    accent-color: var(--accent);
  }

  .reading {
    min-width: 52px;
    text-align: right;
    font-variant-numeric: tabular-nums;
  }

  .note-toolbar {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
    margin: 10px 0;
  }

  .note-toolbar button {
    min-width: 34px;
    padding: 6px 9px;
  }

  .note-toolbar .swatch {
    width: 28px;
    min-width: 28px;
    height: 28px;
    padding: 0;
    border: 1px solid var(--border);
    border-radius: 6px;
  }

  .note-editor {
    width: 100%;
    min-height: 150px;
    padding: 10px 12px;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: var(--surface-2);
    font: inherit;
    line-height: 1.55;
    overflow: auto;
  }

  .note-editor:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
  }

  .note-editor :global(p) {
    margin: 0 0 6px;
  }

  .note-editor :global(ul),
  .note-editor :global(ol) {
    margin: 0 0 6px;
    padding-left: 24px;
  }

  .note-editor :global(.check) {
    display: flex;
    gap: 7px;
    margin: 0 0 4px;
  }

  .note-editor :global(.check.done) {
    opacity: 0.7;
    text-decoration: line-through;
  }

  .note-editor :global(mark) {
    color: #111;
    border-radius: 2px;
  }

  .modal-backdrop {
    position: fixed;
    inset: 0;
    z-index: 50;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 16px;
    background: rgb(0 0 0 / 45%);
  }

  .modal {
    width: min(420px, 100%);
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 20px;
    border: 1px solid var(--border);
    border-radius: 16px;
    background: var(--surface);
    box-shadow: 0 20px 60px rgb(0 0 0 / 30%);
  }

  .modal h2 {
    margin: 0;
    font-size: 16px;
  }

  .modal-form {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }

  .modal-actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    margin-top: 12px;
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
    margin: 0 0 4px;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }

  .devices li {
    list-style: none;
  }

  .device {
    display: flex;
    align-items: center;
    gap: 14px;
    width: 100%;
    padding: 14px 16px;
    border-radius: 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    font: inherit;
    color: inherit;
    text-align: left;
    cursor: pointer;
    transition: background 120ms ease, border-color 120ms ease, box-shadow 120ms ease;
  }

  .device:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .device.selected {
    border-color: var(--accent);
    background: color-mix(in srgb, var(--accent) 7%, var(--surface-2));
    box-shadow: inset 0 0 0 1px var(--accent), 0 8px 22px color-mix(in srgb, var(--accent) 16%, transparent);
  }

  .device-icon {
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

  .device-icon svg {
    width: 20px;
    height: 20px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .device:hover .device-icon {
    color: var(--text);
  }

  .device.selected .device-icon {
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  .device-state {
    display: flex;
    align-items: center;
    gap: 10px;
    flex: none;
    margin-left: auto;
  }

  .device-status {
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

  .device-status.online {
    border-color: color-mix(in srgb, #2fbf71 40%, var(--border));
    background: color-mix(in srgb, #2fbf71 10%, var(--surface));
    color: color-mix(in srgb, #2fbf71 60%, var(--text));
  }

  .device-status .dot {
    width: 7px;
    height: 7px;
  }

  .device-status.online .dot {
    background: #2fbf71;
    box-shadow: 0 0 0 3px color-mix(in srgb, #2fbf71 22%, transparent);
  }

  .chevron {
    width: 16px;
    height: 16px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--text-muted);
    opacity: 0.5;
  }

  .device:hover .chevron,
  .device.selected .chevron {
    opacity: 1;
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

  .overview {
    display: flex;
    flex-direction: column;
    gap: 14px;
  }

  .battery {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }

  .battery-head {
    display: flex;
    align-items: baseline;
    gap: 12px;
    flex-wrap: wrap;
  }

  .stat-unit {
    margin-left: 2px;
    font-size: 17px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .state-chip {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 3px 10px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    font-size: 11.5px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .state-chip.on {
    border-color: color-mix(in srgb, #2fbf71 40%, var(--border));
    background: color-mix(in srgb, #2fbf71 10%, var(--surface));
    color: color-mix(in srgb, #2fbf71 60%, var(--text));
  }

  .stat-label {
    font-size: 11px;
    text-transform: uppercase;
    letter-spacing: 0.1em;
    color: var(--text-muted);
  }

  .stat-value {
    font-size: 30px;
    font-weight: 600;
    letter-spacing: -0.02em;
  }

  .meter {
    width: 100%;
    height: 8px;
    border-radius: 999px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    overflow: hidden;
  }

  .meter span {
    display: block;
    height: 100%;
    border-radius: 999px;
    background: linear-gradient(
      90deg,
      color-mix(in srgb, var(--accent) 68%, var(--surface)),
      var(--accent)
    );
    transition: width 240ms ease;
  }

  .panels {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
    gap: 12px;
  }

  .panel {
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 12px 14px;
    background: var(--surface-2);
  }

  .panel h3 {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0 0 8px;
    font-size: 12.5px;
    font-weight: 600;
  }

  .panel-icon {
    width: 15px;
    height: 15px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--accent-strong);
  }

  .switch-rows {
    display: grid;
    gap: 6px;
  }

  .switch-row {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 13px;
  }

  .switch-row .dot {
    width: 7px;
    height: 7px;
    flex: none;
  }

  .switch-name {
    flex: 1;
  }

  .switch-value {
    font-weight: 600;
    color: var(--text);
    font-variant-numeric: tabular-nums;
  }

  .unlock-head {
    display: flex;
    align-items: flex-start;
    gap: 12px;
    margin-bottom: 12px;
  }

  .unlock-icon {
    display: grid;
    place-items: center;
    width: 34px;
    height: 34px;
    flex: none;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--accent-strong);
  }

  .unlock-icon svg {
    width: 17px;
    height: 17px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.7;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .unlock-title {
    flex: 1;
    min-width: 0;
  }

  .unlock-title h3 {
    margin-bottom: 2px;
  }

  .unlock-title p {
    font-size: 12.5px;
  }

  .unlock-form {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
  }

  .unlock-form .field {
    margin: 0;
  }

  .unlock-form input {
    flex: 1 1 200px;
    max-width: 340px;
    min-width: 0;
  }

  .unlock-form button {
    flex: none;
  }

  .stack {
    display: flex;
    flex-direction: column;
    gap: 18px;
  }

  .stack .panel {
    border: 0;
    background: transparent;
    padding: 0;
  }

  .stack .panel + .panel {
    border-top: 1px solid var(--border);
    padding-top: 18px;
  }

  .stack .panel h3 {
    font-size: 14px;
  }

  .panel p {
    margin: 0;
    font-size: 13px;
    color: var(--text-muted);
  }

  .charts {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
    gap: 12px;
  }

  .chart {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 12px 14px;
    border: 1px solid var(--border);
    border-radius: 12px;
    background: var(--surface-2);
    color: var(--accent-strong);
  }

  .chart-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 8px;
  }

  .chart-label {
    font-size: 11px;
    font-weight: 600;
    letter-spacing: 0.1em;
    text-transform: uppercase;
    color: var(--text-muted);
  }

  .chart-value {
    font-size: 16px;
    font-weight: 600;
    color: var(--text);
    font-variant-numeric: tabular-nums;
  }

  .chart svg {
    width: 100%;
    height: 46px;
    display: block;
  }

  .perf {
    grid-column: 1 / -1;
  }

  .remote-page {
    display: flex;
    flex-direction: column;
    gap: 16px;
  }

  .remote-head {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: 12px;
  }

  .remote-head p {
    margin: 0;
  }

  .control-groups {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(300px, 1fr));
    gap: 14px;
  }

  .control-group {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px 16px;
    border: 1px solid var(--border);
    border-radius: 14px;
    background: var(--surface-2);
  }

  .control-group.wide {
    grid-column: 1 / -1;
  }

  .control-group h3 {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0;
    font-size: 12.5px;
    font-weight: 600;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--text-muted);
  }

  .group-icon {
    width: 15px;
    height: 15px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--accent-strong);
  }

  .control-group .actions {
    margin-top: 2px;
  }

  .remote-row {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
    margin-top: 8px;
  }

  .remote-row .field {
    margin-top: 0;
  }

  .remote-row input {
    width: 88px;
  }

  .results {
    list-style: none;
    margin: 12px 0 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
  }

  .results li {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 12.5px;
    color: var(--text-muted);
  }

  .control-group .days label {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    margin: 0;
    text-transform: none;
    letter-spacing: 0;
    color: var(--text);
  }

  .control-group .days input {
    width: 14px;
    height: 14px;
    accent-color: var(--accent);
  }

  .device-notes {
    display: grid;
    gap: 8px;
    margin: 18px 0 0;
    padding: 16px 0 0;
    border-top: 1px solid var(--border);
    list-style: none;
    font-size: 12.5px;
    line-height: 1.55;
    color: var(--text-muted);
  }

  .device-notes li {
    position: relative;
    padding-left: 18px;
  }

  .device-notes li::before {
    content: '';
    position: absolute;
    left: 2px;
    top: 0.6em;
    width: 6px;
    height: 6px;
    border-radius: 999px;
    background: color-mix(in srgb, var(--accent) 70%, var(--border));
  }

  .banner {
    display: flex;
    align-items: flex-start;
    gap: 10px;
    width: 100%;
    max-width: 980px;
    margin: 0 auto;
    font-size: 13px;
    line-height: 1.5;
    border-radius: 12px;
    padding: 12px 14px;
    border: 1px solid transparent;
  }

  .banner-icon {
    width: 18px;
    height: 18px;
    flex: none;
    margin-top: 1px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .banner.error {
    background: color-mix(in srgb, #d64545 10%, var(--surface));
    border-color: color-mix(in srgb, #d64545 38%, var(--border));
    color: color-mix(in srgb, #d64545 55%, var(--text));
  }

  .banner.ok {
    background: color-mix(in srgb, var(--accent) 12%, var(--surface));
    border-color: color-mix(in srgb, var(--accent) 38%, var(--border));
    color: var(--text);
  }

  .banner.ok .banner-icon {
    color: var(--accent-strong);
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

  .security .panel {
    margin-top: 14px;
  }

  .security .remote-row input {
    width: auto;
    flex: 1 1 160px;
  }

  .danger-button {
    border-color: color-mix(in srgb, #d1435b 45%, var(--border));
    color: #d1435b;
  }

  @media (max-width: 960px) {
    .shell.with-nav {
      display: flex;
      flex-direction: column;
      gap: 16px;
    }

    .sidenav {
      position: static;
      flex-direction: row;
      align-items: center;
      gap: 6px;
      padding: 8px;
      /* Big enough to scroll inside itself, never wide enough to scroll the page sideways. */
      min-width: 0;
      max-width: 100%;
      overflow-x: auto;
      scrollbar-width: none;
    }

    .sidenav::-webkit-scrollbar {
      display: none;
    }

    .device-picker {
      flex-direction: row;
      align-items: center;
      gap: 8px;
      flex: none;
    }

    .device-picker .nav-title,
    .device-picker .presence {
      display: none;
    }

    .device-picker select {
      width: auto;
      max-width: 170px;
    }

    .nav-group {
      flex-direction: row;
      align-items: center;
      gap: 2px;
      flex: none;
    }

    .nav-group .nav-title {
      display: none;
    }

    .nav-group button {
      width: auto;
      white-space: nowrap;
      padding: 8px 12px;
    }

    .nav-count {
      display: none;
    }
  }

  @media (max-width: 640px) {
    .shell {
      padding: 14px 12px 24px;
      gap: 16px;
    }

    .topbar {
      align-items: flex-start;
    }

    .device {
      flex-wrap: wrap;
      row-gap: 10px;
    }

    .device-state {
      width: calc(100% - 54px);
      margin-left: 54px;
      justify-content: space-between;
    }

    .actions button,
    .remote-row button {
      flex: 1 1 140px;
    }

    .remote-row input {
      flex: 1 1 100%;
      width: auto;
    }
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
