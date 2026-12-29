<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { firebaseConfigState } from './lib/firebase';
  import { getFirebase } from './lib/firebase-app';
  import { isAdminUser, isValidUid, listUserIds, normalizeAdminUid } from './lib/admin';
  import {
    adminPrivatePath,
    enrollAdminSlot,
    importAdminPrivateKey,
    parseAdminPrivateKey,
    unlockWithAdminKey,
    type AdminPrivateRecord,
  } from './lib/adminEscrow';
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
  import { get, onValue, ref, remove } from 'firebase/database';
  import { ENVELOPE_VERSION, fromUtf8, openEnvelope, sealString } from './lib/crypto';
  import {
    describeIpDetails,
    deviceNamePath,
    requestIpDetails,
    subscribeDevices,
    toDeviceSummaries,
    type DeviceRecord,
    type DeviceSummary,
  } from './lib/devices';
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
    parseControls,
    parseBitLockerDrives,
    parseSavedWifi,
    parseLanDevices,
    parseBandwidth,
    parseNotifications,
    parsePcInfo,
    formatBytes,
    parseNetRules,
    parseScreenTime,
    parseUsage,
    parsePorts,
    parseProtectedApps,
    parseRunningApps,
    parseWebLists,
    type BitLockerDrive,
    type ControlsMirror,
    type LanDevicesMirror,
    type NetRule,
    type SavedWifi,
    type PortRow,
    type ScreenTimeMirror,
    type UsageMirror,
    type ProtectedAppsMirror,
    type RunningApp,
    type WebLists,
    type BandwidthMirror,
    type NotificationEntry,
    type PcInfoMirror,
  } from './lib/mirrors';
  import {
    parseAudioApps,
    parseAudioLists,
    parseCameraCapture,
    parseMediaSessions,
    type AppVolume,
    type AudioDevice,
    type AudioLists,
    type CameraCapture,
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
    markOtherSessionsRevoked,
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

  const themeIcons: Record<ThemeMode, string> = {
    system: '◐',
    light: '☀',
    dark: '☾'
  };

  let themeExpanded = $state(false);
  let themeClickTimeout: number | null = null;
  let themeTouchElement = $state<HTMLDivElement | null>(null);
  let themeFirstInteraction = $state(true);

  function handleThemeClick(event: MouseEvent) {
    event.stopPropagation();
    themeFirstInteraction = false;
    
    // Toggle expansion on click/tap
    themeExpanded = !themeExpanded;
    
    // Auto-collapse after 4 seconds if expanded
    if (themeExpanded) {
      if (themeClickTimeout) clearTimeout(themeClickTimeout);
      themeClickTimeout = window.setTimeout(() => {
        themeExpanded = false;
      }, 4000);
    } else {
      if (themeClickTimeout) clearTimeout(themeClickTimeout);
    }
  }

  function handleThemeOptionClick(option: ThemeMode, event: MouseEvent) {
    event.stopPropagation();
    themeFirstInteraction = false;
    mode = option;
    
    // Collapse after a brief delay
    if (themeClickTimeout) clearTimeout(themeClickTimeout);
    themeClickTimeout = window.setTimeout(() => {
      themeExpanded = false;
    }, 300);
  }

  function handleThemeFocus() {
    themeFirstInteraction = false;
    themeExpanded = true;
  }

  function handleThemeBlur(event: FocusEvent) {
    // Keep expanded if focus moved to another theme button
    const relatedTarget = event.relatedTarget as HTMLElement | null;
    if (!relatedTarget || !relatedTarget.closest('.theme-switch')) {
      themeExpanded = false;
    }
  }

  // Close theme switcher when clicking outside
  $effect(() => {
    if (!themeExpanded) return;

    const handleClickOutside = (event: MouseEvent) => {
      const target = event.target as Node | null;
      if (target && themeTouchElement && !themeTouchElement.contains(target)) {
        themeExpanded = false;
        if (themeClickTimeout) clearTimeout(themeClickTimeout);
      }
    };

    // Small delay to prevent immediate close when opening
    const timer = setTimeout(() => {
      document.addEventListener('click', handleClickOutside);
      document.addEventListener('touchstart', handleClickOutside);
    }, 100);

    return () => {
      clearTimeout(timer);
      document.removeEventListener('click', handleClickOutside);
      document.removeEventListener('touchstart', handleClickOutside);
    };
  });

  type Section = 'devices' | 'overview' | 'controls' | 'media' | 'content' | 'apps' | 'pcinfo' | 'account';
  type AudioKind = 'speakers' | 'microphones';

  const pcNav: readonly { id: Section; label: string; hint: string }[] = [
    { id: 'overview', label: 'Overview', hint: 'Battery, radios, display and live performance.' },
    {
      id: 'controls',
      label: 'Remote control',
      hint: 'Power, display, radios, keyboard, microphone and the Wi-Fi schedule. The PC enforces its own policy.',
    },
    { id: 'media', label: 'Audio & media', hint: 'Speakers, microphones, the app mixer and the current media sessions.' },
    {
      id: 'content',
      label: 'Content',
      hint: 'Encrypted notes, reminders, clipboard history, notifications and saved Wi-Fi keys.',
    },
    {
      id: 'apps',
      label: 'Apps & data',
      hint: 'Running and protected apps, the web filter, network devices, screen time, BitLocker and saved Wi-Fi.',
    },
    {
      id: 'pcinfo',
      label: 'PC info',
      hint: 'Hardware and system values from PC Checker, plus the app bandwidth history.',
    },
  ];

  let section = $state<Section>('devices');
  const activePcSection = $derived(pcNav.find((item) => item.id === section) ?? null);

  const config = firebaseConfigState();
  const firebase = getFirebase();

  let mode = $state<ThemeMode>(readStoredTheme());
  let user = $state<SessionUser | null>(null);
  const admin = $derived(isAdminUser(user));
  let adminUserIds = $state<string[]>([]);
  let adminUsersBusy = $state(false);
  let adminUsersError = $state('');
  let adminUidInput = $state('');
  let adminUidError = $state('');
  let adminTargetUid = $state<string | null>(null);
  let adminEscrowState = $state<'idle' | 'loading' | 'unlocked' | 'not-enrolled' | 'no-admin-key' | 'error'>(
    'idle',
  );
  let adminEscrowError = $state('');
  let adminKeyPromise: Promise<{ record: AdminPrivateRecord; key: CryptoKey } | null> | null = null;
  const viewingOther = $derived(Boolean(admin && user && adminTargetUid));
  const accountUid = $derived(viewingOther ? (adminTargetUid ?? '') : (user?.uid ?? ''));
  let ready = $state(firebase === null);
  let email = $state('');
  let password = $state('');
  let busy = $state(false);
  let error = $state('');
  let message = $state('');
  let showPassword = $state(false);
  let isSignUp = $state(false);
  let rememberMe = $state(false);
  let emailTouched = $state(false);
  let passwordTouched = $state(false);
  let socialLoginBusy = $state<string | null>(null);

  // Email validation
  const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
  const isEmailValid = $derived(emailRegex.test(email));
  const showEmailError = $derived(emailTouched && email.length > 0 && !isEmailValid);

  // Password strength calculation
  const passwordStrength = $derived.by(() => {
    if (password.length === 0) return { score: 0, label: '', color: '' };
    
    let score = 0;
    
    // Length check
    if (password.length >= 8) score++;
    if (password.length >= 12) score++;
    
    // Complexity checks
    if (/[a-z]/.test(password)) score++; // lowercase
    if (/[A-Z]/.test(password)) score++; // uppercase
    if (/[0-9]/.test(password)) score++; // numbers
    if (/[^A-Za-z0-9]/.test(password)) score++; // special chars
    
    // Return strength level
    if (score <= 2) return { score: 1, label: 'Weak', color: '#d64545' };
    if (score <= 4) return { score: 2, label: 'Fair', color: '#f59e0b' };
    if (score <= 5) return { score: 3, label: 'Good', color: '#10b981' };
    return { score: 4, label: 'Strong', color: '#2fbf71' };
  });

  const showPasswordStrength = $derived(isSignUp && password.length > 0 && passwordTouched);
  const isAnyBusy = $derived(busy || socialLoginBusy !== null);
  let accountMenuOpen = $state(false);
  let accountMenuElement = $state<HTMLDivElement | null>(null);
  let navSections = $state({ pc: true, account: true });
  let scrolledDown = $state(false);
  let devices = $state<Record<string, DeviceRecord>>({});
  let now = $state(Date.now());
  let selectedId = $state<string | null>(null);
  let ipDetailsBusy = $state(false);
  let ipDetailsNote = $state('');
  let lastIpDetailsAt = $state(0);
  // The PC whose Delete button was pressed once; the row then shows the confirmation.
  let pendingRemoveId = $state<string | null>(null);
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
  let cameraCapture = $state<CameraCapture | null>(null);
  let micVolumeInput = $state(50);

  let keys = $state<SyncKeys | null>(null);
  let slotBundle = $state<SlotBundle | null>(null);
  let slotsChecked = $state(false);
  let passphrase = $state('');
  let showPassphrase = $state(false);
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
  let noteFormat = $state({
    bold: false,
    italic: false,
    underline: false,
    strikeThrough: false,
    checklist: false,
  });
  let volumeDragging = $state(false);
  let micDragging = $state(false);
  let brightnessDragging = $state(false);
  // The PC's own value comes back a few seconds late; a local change has to win until then.
  const LOCAL_ECHO_GRACE_MS = 10_000;
  let volumeSetAt = 0;
  let micSetAt = 0;
  let brightnessSetAt = 0;
  let reminderTitle = $state('');
  let reminderWhen = $state('');
  let noteSearch = $state('');
  let reminderSearch = $state('');
  let clipboardSearch = $state('');

  const filteredNotes = $derived(
    noteSearch.trim()
      ? notes.filter(n =>
          n.title.toLowerCase().includes(noteSearch.toLowerCase()) ||
          noteSummary(n.content, 200).toLowerCase().includes(noteSearch.toLowerCase())
        )
      : notes
  );

  const filteredReminders = $derived(
    reminderSearch.trim()
      ? reminders.filter(r => r.title.toLowerCase().includes(reminderSearch.toLowerCase()))
      : reminders
  );

  /** Unchecked reminders come first; checked ones settle underneath, newest date first. */
  const orderedReminders = $derived([
    ...filteredReminders.filter(r => !r.completed),
    ...filteredReminders.filter(r => r.completed).sort((a, b) => b.dueAt - a.dueAt),
  ]);

  const remainingReminders = $derived(filteredReminders.filter(r => !r.completed).length);

  const filteredClipboard = $derived(
    clipboardSearch.trim()
      ? clipboardItems.filter(c => c.text.toLowerCase().includes(clipboardSearch.toLowerCase()))
      : clipboardItems
  );
  let runningApps = $state<RunningApp[]>([]);
  // The rules and the PC's protection switch travel together, so the page can say if a new rule acts.
  let protectedMirror = $state<ProtectedAppsMirror>({ enabled: null, apps: [] });
  const protectedApps = $derived(protectedMirror.apps);
  let lanMirror = $state<LanDevicesMirror>({ enabled: null, devices: [] });
  const lanDevices = $derived(lanMirror.devices);
  const lanOnlineCount = $derived(lanDevices.filter((device) => device.online).length);
  const lanOfflineCount = $derived(lanDevices.length - lanOnlineCount);
  let pcInfo = $state<PcInfoMirror>({ collectedAt: 0, sections: [] });
  let bandwidth = $state<BandwidthMirror>({ capturedAt: 0, days: [], apps: [] });
  let notifications = $state<NotificationEntry[]>([]);
  let notifSearch = $state('');
  let notifFilter = $state<'all' | 'unread' | 'pinned'>('all');
  const filteredNotifications = $derived.by(() => {
    const q = notifSearch.trim().toLowerCase();
    return notifications.filter((n) => {
      if (notifFilter === 'unread' && n.read) return false;
      if (notifFilter === 'pinned' && !n.pinned) return false;
      if (!q) return true;
      return (
        n.app.toLowerCase().includes(q) ||
        n.title.toLowerCase().includes(q) ||
        n.detail.toLowerCase().includes(q)
      );
    });
  });
  let clipLimitInput = $state(50);
  let clipLimitSetAt = 0;
  let blurEcho = $state<{ on: boolean; at: number } | null>(null);
  const windowActions = [
    { id: 'focus', label: 'Focus' },
    { id: 'maximize', label: 'Maximize' },
    { id: 'minimize', label: 'Minimize' },
    { id: 'close', label: 'Close' },
  ] as const;
  let listeningPorts = $state<PortRow[]>([]);
  let webLists = $state<WebLists>({ enabled: null, allow: [], block: [], categories: [] });
  let blockDomainInput = $state('');
  let allowDomainInput = $state('');
  let protectedNameInput = $state('');
  
  // Search state for Apps & Data
  let runningAppsSearch = $state('');
  let protectedAppsSearch = $state('');
  let webBlockSearch = $state('');
  let webAllowSearch = $state('');
  let lanDevicesSearch = $state('');
  let listeningPortsSearch = $state('');
  let screenTimeSearch = $state('');
  let drivesSearch = $state('');
  let savedWifiSearch = $state('');
  
  // Sorting state
  let runningAppsSort = $state<'name' | 'exe'>('name');
  let protectedAppsSort = $state<'name' | 'mode'>('name');
  let lanDevicesSort = $state<'name' | 'ip' | 'lastSeen'>('name');
  let screenTimeSort = $state<'app' | 'duration'>('duration');
  let screenTime = $state<ScreenTimeMirror>({ enabled: null, from: '', to: '', unlocks: 0, apps: [] });
  let controls = $state<ControlsMirror>({ keyboardEnabled: null, micLocked: null, clipboardItems: null, remoteDnd: null });
  // A command's own answer wins for a moment, so a single button never flips back to the old state
  // while the PC's next control-state mirror is still on its way.
  const CONTROL_ECHO_GRACE_MS = 20_000;
  let controlEcho = $state<{ keyboardEnabled?: boolean; micLocked?: boolean; remoteDnd?: boolean; at: number } | null>(null);
  const keyboardEnabled = $derived(
    controlEcho?.keyboardEnabled !== undefined && now - controlEcho.at < CONTROL_ECHO_GRACE_MS
      ? controlEcho.keyboardEnabled
      : (controls.keyboardEnabled ?? true),
  );
  const micLocked = $derived(
    controlEcho?.micLocked !== undefined && now - controlEcho.at < CONTROL_ECHO_GRACE_MS
      ? controlEcho.micLocked
      : (controls.micLocked ?? false),
  );
  const remoteDnd = $derived(
    controlEcho?.remoteDnd !== undefined && now - controlEcho.at < CONTROL_ECHO_GRACE_MS
      ? controlEcho.remoteDnd
      : (controls.remoteDnd ?? false),
  );
  const blurOn = $derived(
    blurEcho !== null && now - blurEcho.at < CONTROL_ECHO_GRACE_MS
      ? blurEcho.on
      : (live.display?.blur ?? false),
  );
  const bandwidthMax = $derived(Math.max(1, ...bandwidth.days.map((day) => day.down + day.up)));
  let usage = $state<UsageMirror>({ days: [] });
  // @ts-expect-error - netRules loaded but not yet displayed in UI
  let netRules = $state<NetRule[]>([]);
  let drives = $state<BitLockerDrive[]>([]);
  let savedWifi = $state<SavedWifi[]>([]);
  let unlockDriveLetter = $state('');
  let drivePassword = $state('');
  let revealed = $state<{ ssid: string; password: string; until: number } | null>(null);
  let wifiPending = $state<Record<string, string>>({});
  let wifiReadError = $state<{ ssid: string; message: string } | null>(null);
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

  // Revoked rows are kept as history for a week (the cleanup function removes them); they are not
  // browsers that are still signed in, so the list shows only the live ones.
  const activeWebSessions = $derived(webSessions.filter((session) => !isSessionRevoked(session)));
  let auditRows = $state<AuditRow[]>([]);
  let securityNote = $state('');
  let confirmDeleteData = $state('');
  let confirmDeleteAccount = $state('');

  const dayNames = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

  // Filtered and sorted Apps & Data (derived state must come after all base state)
  const filteredRunningApps = $derived(
    (() => {
      let filtered = runningAppsSearch.trim()
        ? runningApps.filter(a =>
            a.name.toLowerCase().includes(runningAppsSearch.toLowerCase()) ||
            a.exe.toLowerCase().includes(runningAppsSearch.toLowerCase())
          )
        : runningApps;
      
      // Create a copy before sorting to avoid mutating state
      return [...filtered].sort((a, b) => {
        if (runningAppsSort === 'name') return a.name.localeCompare(b.name);
        return a.exe.localeCompare(b.exe);
      });
    })()
  );

  const filteredProtectedApps = $derived(
    (() => {
      let filtered = protectedAppsSearch.trim()
        ? protectedApps.filter(a => a.name.toLowerCase().includes(protectedAppsSearch.toLowerCase()))
        : protectedApps;
      
      // Create a copy before sorting to avoid mutating state
      return [...filtered].sort((a, b) => {
        if (protectedAppsSort === 'name') return a.name.localeCompare(b.name);
        return a.mode.localeCompare(b.mode);
      });
    })()
  );

  const filteredWebBlock = $derived(
    webBlockSearch.trim()
      ? webLists.block.filter(d => d.toLowerCase().includes(webBlockSearch.toLowerCase()))
      : webLists.block
  );

  const filteredWebAllow = $derived(
    webAllowSearch.trim()
      ? webLists.allow.filter(d => d.toLowerCase().includes(webAllowSearch.toLowerCase()))
      : webLists.allow
  );

  const filteredLanDevices = $derived(
    (() => {
      let filtered = lanDevicesSearch.trim()
        ? lanDevices.filter(d =>
            (d.name || d.ip).toLowerCase().includes(lanDevicesSearch.toLowerCase()) ||
            d.ip.toLowerCase().includes(lanDevicesSearch.toLowerCase()) ||
            d.type.toLowerCase().includes(lanDevicesSearch.toLowerCase())
          )
        : lanDevices;
      
      // Create a copy before sorting to avoid mutating state
      return [...filtered].sort((a, b) => {
        if (a.online !== b.online) return a.online ? -1 : 1;
        if (lanDevicesSort === 'name') return (a.name || a.ip).localeCompare(b.name || b.ip);
        if (lanDevicesSort === 'ip') return a.ip.localeCompare(b.ip);
        return b.lastSeen - a.lastSeen;
      });
    })()
  );

  const filteredListeningPorts = $derived(
    listeningPortsSearch.trim()
      ? listeningPorts.filter(p =>
          p.app.toLowerCase().includes(listeningPortsSearch.toLowerCase()) ||
          p.proto.toLowerCase().includes(listeningPortsSearch.toLowerCase()) ||
          p.port.toString().includes(listeningPortsSearch)
        )
      : listeningPorts
  );

  // Newest day first, so today's usage heads the list.
  const recentUsageDays = $derived(
    [...usage.days].sort((a, b) => b.day.localeCompare(a.day)).slice(0, 10)
  );

  const filteredScreenTime = $derived(
    (() => {
      let filtered = screenTimeSearch.trim()
        ? screenTime.apps.filter(a => a.app.toLowerCase().includes(screenTimeSearch.toLowerCase()))
        : screenTime.apps;
      
      // Create a copy before sorting to avoid mutating state
      return [...filtered].sort((a, b) => {
        if (screenTimeSort === 'app') return a.app.localeCompare(b.app);
        return b.seconds - a.seconds;
      });
    })()
  );

  const filteredDrives = $derived(
    drivesSearch.trim()
      ? drives.filter(d =>
          d.letter.toLowerCase().includes(drivesSearch.toLowerCase()) ||
          d.label.toLowerCase().includes(drivesSearch.toLowerCase()) ||
          d.status.toLowerCase().includes(drivesSearch.toLowerCase())
        )
      : drives
  );

  const filteredSavedWifi = $derived(
    savedWifiSearch.trim()
      ? savedWifi.filter(w => w.ssid.toLowerCase().includes(savedWifiSearch.toLowerCase()))
      : savedWifi
  );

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

  // Names the PC sealed with the data key, opened while the passphrase is entered.
  let decryptedNames = $state<Record<string, string>>({});

  $effect(() => {
    const dataKey = keys?.dataKey ?? null;
    const uid = accountUid;
    const records = devices;

    if (!dataKey || !uid) {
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
            await openEnvelope(dataKey, sealed, deviceNamePath(uid, id), ENVELOPE_VERSION),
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

  const summaries = $derived(toDeviceSummaries(devices, now, decryptedNames));
  const onlineCount = $derived(summaries.filter((device) => device.online).length);
  const selected = $derived(summaries.find((device) => device.id === selectedId) ?? null);

  // The PC answers the "More details" request by writing ipDetails; a new time clears the wait.
  $effect(() => {
    const at = selected?.ipDetails?.updatedAt ?? 0;
    if (at > 0 && at !== lastIpDetailsAt) {
      lastIpDetailsAt = at;
      ipDetailsBusy = false;
      ipDetailsNote = '';
    }
  });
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

  // The PC's answer to a command this tab sent, shown wherever the user is: sending a command is a
  // request, and only this closes the loop with what the PC actually did.
  interface Acknowledgement {
    id: string;
    kind: 'ok' | 'error';
    title: string;
    text: string;
  }

  let acknowledgements = $state<Acknowledgement[]>([]);
  const announcedResults = new Set<string>();

  function announceResult(cmdId: string, result: CommandResult): void {
    const type = sentTypes[cmdId];
    if (!type) return;

    const ack: Acknowledgement = {
      id: cmdId,
      kind: result.status === 'ok' ? 'ok' : 'error',
      title: `${selected?.name ?? 'PC'} · ${commandLabel(type)}`,
      text: describeResult(result),
    };

    acknowledgements = [ack, ...acknowledgements].slice(0, 3);
    setTimeout(() => {
      acknowledgements = acknowledgements.filter((item) => item.id !== cmdId);
    }, 10_000);
  }

  $effect(() => {
    for (const [cmdId, result] of Object.entries(results)) {
      if (announcedResults.has(cmdId)) continue;
      announcedResults.add(cmdId);
      announceResult(cmdId, result);
    }
  });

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
    const onSelectionChange = () => refreshNoteFormats();
    document.addEventListener('selectionchange', onSelectionChange);

    // Load remembered email
    try {
      const rememberedEmail = localStorage.getItem('applock_remember_email');
      if (rememberedEmail) {
        email = rememberedEmail;
        rememberMe = true;
      }
    } catch {
      // Ignore localStorage errors
    }

    return () => document.removeEventListener('selectionchange', onSelectionChange);
  });

  onMount(() => {
    if (!firebase) return;

    const stopAuth = watchAuth(firebase.auth, (next) => {
      user = next;
      ready = true;
      if (!next) {
        devices = {};
        adminTargetUid = null;
      }
    });

    const tick = window.setInterval(() => (now = Date.now()), 1_000);

    return () => {
      stopAuth();
      window.clearInterval(tick);
    };
  });

  // The device list follows the signed-in account; signing out unsubscribes immediately.
  $effect(() => {
    const uid = accountUid;
    if (!firebase || !uid) {
      devices = {};
      return;
    }

    return subscribeDevices(
      firebase.db,
      uid,
      (records) => (devices = records),
      (reason) => (error = `Could not read the linked PCs: ${reason}`),
    );
  });

  // One live subtree for the selected PC, with a short performance history.
  $effect(() => {
    const services = firebase;
    const uid = accountUid;
    const deviceId = selectedId;

    if (!services || !uid || !deviceId) {
      live = {};
      perfSamples = [];
      perf = [];
      return;
    }

    return subscribeLive(
      services.db,
      uid,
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
    const uid = viewingOther ? '' : accountUid;
    const deviceId = selectedId;

    if (!services || !uid || !deviceId) return;

    return startViewerHeartbeat(services.db, uid, deviceId);
  });

  // Results for the selected PC, so every command shows what the PC decided.
  $effect(() => {
    const services = firebase;
    const uid = accountUid;
    const deviceId = selectedId;

    if (!services || !uid || !deviceId) {
      results = {};
      return;
    }

    return subscribeResults(
      services.db,
      uid,
      deviceId,
      (next) => (results = next),
      (reason) => (error = `Could not read command results: ${reason}`),
    );
  });

  // This tab records itself in the account's web session list while it stays open.
  $effect(() => {
    const services = firebase;
    const uid = viewingOther ? '' : accountUid;

    if (!services || !uid) return;

    return startWebSession(services.db, uid, webSessionId);
  });

  // Every browser that opened the dashboard, newest heartbeat first.
  $effect(() => {
    const services = firebase;
    const uid = accountUid;
    const other = viewingOther;

    if (!services || !uid) {
      webSessions = [];
      return;
    }

    return subscribeWebSessions(
      services.db,
      uid,
      (rows) => {
        webSessions = rows;

        if (!other) {
          const own = rows.find((row) => row.id === webSessionId);
          if (own && isSessionRevoked(own)) {
            securityNote = 'This browser was signed out from another device.';
            void leave();
          }
        }
      },
      (reason) => (securityNote = `Could not read the browser list: ${reason}`),
    );
  });

  // Reflect this browser's real push subscription, not a stored toggle.
  $effect(() => {
    const account = viewingOther ? null : user;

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
    const uid = accountUid;
    const deviceId = selectedId;

    if (!services || !uid || !deviceId) {
      auditRows = [];
      return;
    }

    return subscribeAudit(
      services.db,
      uid,
      deviceId,
      (rows) => (auditRows = rows),
      (reason) => (securityNote = `Could not read the audit trail: ${reason}`),
    );
  });

  // The topbar shows the selected PC status once the page head has scrolled away.
  $effect(() => {
    const onScroll = () => (scrolledDown = window.scrollY > 120);
    onScroll();
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  });

  // Success notes are toasts: they clear themselves, and a new one restarts the clock.
  $effect(() => {
    if (!message) return;
    const timer = setTimeout(() => (message = ''), 5000);
    return () => clearTimeout(timer);
  });

  // Error notes use the same toast stack and clear themselves after a little longer.
  $effect(() => {
    if (!error) return;
    const timer = setTimeout(() => (error = ''), 8000);
    return () => clearTimeout(timer);
  });

  // A device that was unlinked while selected simply closes its panel.
  $effect(() => {
    if (selectedId && !summaries.some((device) => device.id === selectedId)) selectedId = null;
    if (pendingRemoveId && !summaries.some((device) => device.id === pendingRemoveId)) pendingRemoveId = null;
    if (!selectedId && pcNav.some((item) => item.id === section)) section = 'devices';
  });

  // Whether the unlock card can be offered at all: the account needs published key slots.
  $effect(() => {
    const services = firebase;
    const account = user;
    const other = viewingOther;

    // An admin viewing another account opens it with the admin key; see below.
    if (other) return;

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

  // Admin accounts get the user list in the profile menu.
  $effect(() => {
    if (!admin) {
      adminUserIds = [];
      adminUsersError = '';
      adminTargetUid = null;
      return;
    }
    untrack(() => void loadAdminUsers());
  });

  // Admin viewing another account: open it read-only with the admin escrow key.
  $effect(() => {
    const services = firebase;
    const target = viewingOther ? adminTargetUid : '';

    const previous = untrack(() => keys);
    if (previous) lockKeys(previous);
    keys = null;
    adminEscrowError = '';

    if (!services || !target) {
      adminEscrowState = 'idle';
      return;
    }

    let cancelled = false;
    adminEscrowState = 'loading';

    void (async () => {
      try {
        if (!adminKeyPromise) {
          adminKeyPromise = (async () => {
            const snapshot = await get(ref(services.db, adminPrivatePath()));
            const record = parseAdminPrivateKey(snapshot.val());
            if (!record) return null;
            const key = await importAdminPrivateKey(record);
            return { record, key };
          })().catch(() => {
            adminKeyPromise = null;
            return null;
          });
        }

        const adminKey = await adminKeyPromise;
        if (cancelled) return;
        if (!adminKey) {
          adminEscrowState = 'no-admin-key';
          return;
        }

        const opened = await unlockWithAdminKey(services.db, target, adminKey.record, adminKey.key);
        if (cancelled) {
          if (opened) lockKeys(opened);
          return;
        }
        if (!opened) {
          adminEscrowState = 'not-enrolled';
          return;
        }

        keys = opened;
        adminEscrowState = 'unlocked';
      } catch (reason) {
        if (cancelled) return;
        adminEscrowState = 'error';
        adminEscrowError =
          reason instanceof Error ? reason.message : 'Could not open this account with the admin key.';
      }
    })();

    return () => {
      cancelled = true;
    };
  });

  // The encrypted lists exist only while unlocked; the subscription is rebuilt when the keys change.
  $effect(() => {
    const services = firebase;
    const uid = accountUid;
    const deviceId = selectedId;
    const currentKeys = keys;

    if (!services || !uid || !deviceId) {
      audioLists = { speakers: [], microphones: [] };
      appVolumes = [];
      mediaSessions = [];
      cameraCapture = null;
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
      netRules = [];
      drives = [];
      savedWifi = [];
      return;
    }

    const stops: (() => void)[] = [];

    const listen = (relative: string, apply: (json: string | null) => void): void => {
      const path = `users/${uid}/devices/${deviceId}/${relative}`;

      stops.push(
        onValue(ref(services.db, path), (snapshot) => {
          void readEncrypted(currentKeys, snapshot.val(), path).then(apply);
        }),
      );
    };

    listen('live/audioDevices', (json) => (audioLists = parseAudioLists(json)));
    listen('live/audioApps', (json) => (appVolumes = parseAudioApps(json)));
    listen('live/media', (json) => (mediaSessions = parseMediaSessions(json)));
    listen('live/cameraCapture', (json) => (cameraCapture = parseCameraCapture(json)));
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

  /**
   * Unlinks a PC by removing its device entry from this account. Its dashboard, presence and sealed
   * name go with it; a PC that is still signed in to Sync writes its entry back on the next sync.
   */
  /** Writes the request node; the PC answers with one iplocate.io lookup into ipDetails. */
  async function askIpDetails(device: DeviceSummary): Promise<void> {
    if (!firebase || !user || viewingOther) return;

    ipDetailsBusy = true;
    ipDetailsNote = '';
    const asked = Date.now();

    try {
      await requestIpDetails(firebase.db, user.uid, device.id);
    } catch {
      ipDetailsBusy = false;
      ipDetailsNote = 'Could not ask the PC for details. Check your connection.';
      return;
    }

    window.setTimeout(() => {
      if (ipDetailsBusy && (selected?.ipDetails?.updatedAt ?? 0) <= asked) {
        ipDetailsBusy = false;
        ipDetailsNote = 'No answer from the PC yet. Make sure AppLock is running and online.';
      }
    }, 20000);
  }

  async function removeDevice(device: DeviceSummary): Promise<void> {
    const services = firebase;
    const account = user;
    if (!services || !account) return;

    pendingRemoveId = null;
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot unlink another user\'s PC.';
      return;
    }
    busy = true;

    try {
      await remove(ref(services.db, `users/${account.uid}/devices/${device.id}`));
      message = `${device.name} was removed from this account.`;
    } catch (failure) {
      error = failure instanceof Error ? failure.message : 'That PC could not be removed.';
    } finally {
      busy = false;
    }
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
    const uid = accountUid;
    const deviceId = selectedId;

    if (!services || !uid || !deviceId) return null;

    if (viewingOther) {
      error = 'Admin view is read-only. Commands are sent only from your own account.';
      return null;
    }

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
        uid,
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
    message = `${commandLabel(type)} sent. The PC's answer appears here when it replies.`;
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
      if (firebase) {
        void enrollAdminSlot(firebase.db, account.uid, keys.masterKey.slice()).catch(() => {
          // Admin enrollment is best effort.
        });
      }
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

  /** Locks or releases the microphone; the one button reads this state to pick its label. */
  async function setMicLock(locked: boolean): Promise<void> {
    const cmdId = await send('audio.capture.lock', { locked });
    if (cmdId) controlEcho = { ...controlEcho, micLocked: locked, at: Date.now() };
  }

  /** Silences or allows Window Island notification cards triggered by remote commands. */
  async function setRemoteDnd(enabled: boolean): Promise<void> {
    const cmdId = await send('remote.dnd.set', { enabled });
    if (cmdId) controlEcho = { ...controlEcho, remoteDnd: enabled, at: Date.now() };
  }

  /** Disables or enables the keyboard; the auto re-enable minutes only matter when disabling. */
  async function setKeyboardEnabled(enabled: boolean): Promise<void> {
    const cmdId = enabled
      ? await send('input.keyboard.set', { enabled: true })
      : await send('input.keyboard.set', {
          enabled: false,
          autoEnableMinutes: whole(keyboardMinutesInput, 0, 1440),
        });

    if (cmdId) controlEcho = { ...controlEcho, keyboardEnabled: enabled, at: Date.now() };
  }

  /** Shows or hides the brightness page's blur overlay; the switch echoes until the PC reports back. */
  async function setBlurOverlay(on: boolean): Promise<void> {
    const cmdId = await send('display.blur.set', { on });
    if (cmdId) blurEcho = { on, at: Date.now() };
  }

  /** Changes how many clipboard rows the PC keeps and uploads. */
  async function applyClipboardLimit(): Promise<void> {
    const count = whole(clipLimitInput, 1, 200);
    clipLimitInput = count;
    clipLimitSetAt = Date.now();
    await send('clipboard.items.set', { count });
  }

  /** Focus, maximize, minimize or close one app window, matching the protection page's menu. */
  async function windowAction(
    app: RunningApp,
    action: (typeof windowActions)[number]['id'],
  ): Promise<void> {
    const process = (app.process || app.exe || app.name).trim();
    if (!process) return;

    const type: CommandType =
      action === 'focus'
        ? 'window.focus'
        : action === 'maximize'
          ? 'window.maximize'
          : action === 'minimize'
            ? 'window.minimize'
            : 'window.close';

    await send(type, { process });
  }

  // The row's three-dot menu. It is positioned next to its button in viewport coordinates, because
  // the running-apps list scrolls and an absolutely placed menu would be clipped by it.
  let appMenu = $state<{ app: RunningApp; top: number; left: number } | null>(null);
  const APP_MENU_WIDTH = 168;
  const APP_MENU_HEIGHT = 170;

  function openAppMenu(event: MouseEvent, app: RunningApp): void {
    const rect = (event.currentTarget as HTMLElement).getBoundingClientRect();
    const left = Math.max(
      8,
      Math.min(rect.right - APP_MENU_WIDTH, window.innerWidth - APP_MENU_WIDTH - 8),
    );
    const top =
      rect.bottom + 4 + APP_MENU_HEIGHT > window.innerHeight
        ? Math.max(8, rect.top - APP_MENU_HEIGHT - 4)
        : rect.bottom + 4;

    appMenu = { app, top, left };
  }

  function runWindowAction(
    app: RunningApp | null,
    action: (typeof windowActions)[number]['id'],
  ): void {
    appMenu = null;
    if (app) void windowAction(app, action);
  }

  /** The PC reports a port's reach as "AllInterfaces" or "LocalNetwork"; show it as words. */
  function describeScope(scope: string): string {
    const words = scope
      .replace(/([a-z])([A-Z])/g, '$1 $2')
      .split(/\s+/)
      .filter(Boolean);

    if (words.length === 0) return scope;
    return [words[0], ...words.slice(1).map((word) => word.toLowerCase())].join(' ');
  }

  /** "C:" for the drive badge, whether or not the PC sent the colon. */
  function driveLetter(drive: BitLockerDrive): string {
    const letter = drive.letter.trim().toUpperCase().replace(/:$/, '');
    return letter ? `${letter}:` : '';
  }

  /** The volume name, without the letter the badge already shows ("C: (Local Disk)" -> "Local Disk"). */
  function driveName(drive: BitLockerDrive): string {
    const label = drive.label.trim();
    if (!label) return 'Volume';

    const letter = driveLetter(drive);
    let name = letter && label.toUpperCase().startsWith(letter) ? label.slice(letter.length) : label;

    name = name.trim().replace(/^[-–—:]+/, '').trim();
    if (name.startsWith('(') && name.endsWith(')')) name = name.slice(1, -1).trim();
    return name || 'Volume';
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
    wifiReadError = null;

    await send('wifi.password.get', { ssid }, (cmdId) => {
      wifiPending = { ...wifiPending, [cmdId]: ssid };
    });
  }

  /** True while this network's request is still waiting for the PC's answer. */
  function isWifiReading(ssid: string): boolean {
    return Object.values(wifiPending).includes(ssid);
  }

  // A Wi-Fi password arrives sealed in the result; it is opened here and shown for 30 s. A refusal
  // ends the wait and leaves the PC's own reason under the list instead of a password.
  $effect(() => {
    const key = keys?.dataKey;

    for (const [cmdId, ssid] of Object.entries(wifiPending)) {
      const result = results[cmdId];
      if (!result) continue;

      const secret = result.secret;
      if (!secret) {
        untrack(() => {
          wifiReadError = { ssid, message: describeResult(result) };

          const next = { ...wifiPending };
          delete next[cmdId];
          wifiPending = next;
        });
        continue;
      }

      if (!key) continue;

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
    if (!user || !slotBundle || !firebase || viewingOther) return;

    unlocking = true;
    unlockError = '';
    busy = true;

    try {
      keys = await unlockWithPassphrase(user.uid, passphrase, slotBundle);
      passphrase = '';
      void enrollAdminSlot(firebase.db, user.uid, keys.masterKey.slice()).catch(() => {
        // Admin enrollment is best effort; the unlock still works if it fails.
      });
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
    const uid = accountUid;
    const current = keys;

    if (!services || !uid || !current) {
      notes = [];
      reminders = [];
      clipboardItems = [];
      return;
    }

    try {
      const [loadedNotes, loadedReminders, loadedClipboard] = await Promise.all([
        loadNotes(services.db, uid, current.dataKey),
        loadReminders(services.db, uid, current.dataKey),
        loadClipboard(services.db, uid, current.dataKey),
      ]);

      notes = loadedNotes;
      reminders = loadedReminders;
      clipboardItems = loadedClipboard;
      contentError = '';
    } catch {
      contentError = 'The encrypted content could not be read with this key.';
    }
  }

  // The PC refreshes its device snapshot every few seconds, so a default picked just now has to win
  // until the next list arrives carrying the PC's own answer.
  const DEFAULT_ECHO_GRACE_MS = 20_000;
  let defaultChoice = $state<Partial<Record<AudioKind, { id: string; at: number }>>>({});

  function isDefaultDevice(kind: AudioKind, device: AudioDevice): boolean {
    const choice = defaultChoice[kind];
    if (choice && now - choice.at < DEFAULT_ECHO_GRACE_MS) return choice.id === device.id;
    return device.isDefault;
  }

  /** Makes this device the Windows default for its kind on the PC; the new lists come back live. */
  async function setDefaultDevice(kind: AudioKind, device: AudioDevice): Promise<void> {
    const type = kind === 'speakers' ? 'audio.render.setDefault' : 'audio.capture.setDefault';
    const cmdId = await send(type, { deviceId: device.id });

    if (cmdId) defaultChoice = { ...defaultChoice, [kind]: { id: device.id, at: Date.now() } };
  }

  const defaultMic = $derived(
    audioLists.microphones.find((device) => isDefaultDevice('microphones', device)) ??
      audioLists.microphones[0] ??
      null,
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
    const current = live.display?.brightness;
    if (typeof current !== 'number' || brightnessDragging) return;
    if (Date.now() - brightnessSetAt < LOCAL_ECHO_GRACE_MS) return;
    brightnessInput = percent(current);
  });

  $effect(() => {
    const reported = controls.clipboardItems;
    if (typeof reported !== 'number') return;
    if (Date.now() - clipLimitSetAt < CONTROL_ECHO_GRACE_MS) return;
    clipLimitInput = reported;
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

  /** Mirrors the formatting at the caret or selection onto the toolbar buttons. */
  function refreshNoteFormats(): void {
    const editor = noteEditor;
    const anchor = window.getSelection()?.anchorNode ?? null;

    if (!editor || !anchor || !editor.contains(anchor)) {
      noteFormat = {
        bold: false,
        italic: false,
        underline: false,
        strikeThrough: false,
        checklist: false,
      };
      return;
    }

    const block = noteBlockAt(anchor, editor);
    const next = {
      bold: document.queryCommandState('bold'),
      italic: document.queryCommandState('italic'),
      underline: document.queryCommandState('underline'),
      strikeThrough: document.queryCommandState('strikeThrough'),
      checklist: !!block && isCheckBlock(block),
    };

    noteFormat =
      next.bold === noteFormat.bold &&
      next.italic === noteFormat.italic &&
      next.underline === noteFormat.underline &&
      next.strikeThrough === noteFormat.strikeThrough &&
      next.checklist === noteFormat.checklist
        ? noteFormat
        : next;
  }

  function formatNote(command: 'bold' | 'italic' | 'underline' | 'strikeThrough' | 'insertUnorderedList' | 'insertOrderedList'): void {
    noteEditor?.focus();
    document.execCommand(command, false);
    syncNoteFromEditor();
    refreshNoteFormats();
  }

  function highlightNote(color: string): void {
    noteEditor?.focus();
    const applied = document.execCommand('hiliteColor', false, color);
    if (!applied) document.execCommand('backColor', false, color);
    syncNoteFromEditor();
    refreshNoteFormats();
  }

  /** Clicking a task's marker ticks it, the way Ctrl+click does on the PC. */
  function toggleChecklistAt(event: MouseEvent): void {
    const mark = (event.target as HTMLElement | null)?.closest?.('.check-mark');
    if (!mark) return;

    event.preventDefault();
    const next = mark.textContent === '○' ? '✔' : '○';
    mark.textContent = next;
    mark.parentElement?.classList.toggle('done', next === '✔');
    syncNoteFromEditor();
  }

  /** Puts the caret at the end of a block after it was inserted. */
  function caretInto(element: HTMLElement): void {
    const range = document.createRange();
    range.selectNodeContents(element);
    range.collapse(false);
    const selection = window.getSelection();
    selection?.removeAllRanges();
    selection?.addRange(range);
  }

  /** Enter starts the next task in a checklist; Enter on an empty one leaves the list. */
  function continueChecklist(event: KeyboardEvent): void {
    if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;

    const editor = noteEditor;
    const selection = window.getSelection();
    if (!editor || !selection || selection.rangeCount === 0 || !selection.isCollapsed) return;

    let block: Node | null = selection.anchorNode;
    while (block && block !== editor) {
      if (block.nodeType === 1 && (block as HTMLElement).classList.contains('check')) break;
      block = block.parentNode;
    }

    if (!block || block === editor) return;

    const row = block as HTMLElement;
    const empty = (row.textContent ?? '').replace(/^[○✔●☑☐]\s?/, '').trim().length === 0;

    event.preventDefault();

    if (empty) {
      const paragraph = document.createElement('p');
      paragraph.appendChild(document.createElement('br'));
      row.after(paragraph);
      caretInto(paragraph);
    } else {
      const next = document.createElement('div');
      next.className = 'check';
      const mark = document.createElement('span');
      mark.className = 'check-mark';
      mark.textContent = '○';
      next.append(mark, document.createTextNode(' '));
      row.after(next);
      caretInto(next);
    }

    syncNoteFromEditor();
  }

  /** Removes inline formatting and any list style from the current selection. */
  function clearNoteFormat(): void {
    const editor = noteEditor;
    if (!editor) return;

    editor.focus();

    const anchor = window.getSelection()?.anchorNode ?? null;
    const element = anchor?.nodeType === 1 ? (anchor as HTMLElement) : (anchor?.parentElement ?? null);
    const list = element?.closest('ul, ol') ?? null;

    document.execCommand('removeFormat', false);

    if (list) {
      document.execCommand(list.tagName === 'UL' ? 'insertUnorderedList' : 'insertOrderedList', false);
    }

    syncNoteFromEditor();
    refreshNoteFormats();
  }

  const NOTE_BLOCK_TAGS = /^(P|DIV|LI|H1|H2|H3|H4|H5|H6|BLOCKQUOTE|PRE)$/;
  const CHECK_MARKERS = '○✔●☑☐';
  const CHECKED_MARKERS = '✔●☑';

  /** The nearest paragraph-like block around a node, inside the note editor. */
  function noteBlockAt(node: Node | null, editor: HTMLElement): HTMLElement | null {
    let current: Node | null = node;
    while (current && current !== editor) {
      if (current.nodeType === 1 && NOTE_BLOCK_TAGS.test((current as HTMLElement).tagName)) {
        return current as HTMLElement;
      }
      current = current.parentNode;
    }
    return null;
  }

  function isLineEnd(node: Node): boolean {
    return node.nodeType === 1 && (node as HTMLElement).tagName === 'BR';
  }

  /** Wraps loose editor content (a line typed before the first Enter) in a paragraph. */
  function ensureNoteBlock(editor: HTMLElement, node: Node | null): HTMLElement | null {
    const existing = noteBlockAt(node, editor);
    if (existing || !node) return existing;

    let top: Node = node;
    while (top.parentNode && top.parentNode !== editor) top = top.parentNode;
    if (top.parentNode !== editor) return null;
    if (top.nodeType === 1 && (isLineEnd(top) || NOTE_BLOCK_TAGS.test((top as HTMLElement).tagName))) {
      return null;
    }

    let first: Node = top;
    while (first.previousSibling && !isLineEnd(first.previousSibling)) first = first.previousSibling;
    let last: Node = top;
    while (last.nextSibling && !isLineEnd(last.nextSibling)) last = last.nextSibling;

    const block = document.createElement('p');
    editor.insertBefore(block, first);

    let current: Node | null = first;
    while (current) {
      const next: Node | null = current === last ? null : current.nextSibling;
      block.appendChild(current);
      current = next;
    }

    return block;
  }

  function checkMarkOf(block: HTMLElement): HTMLElement | undefined {
    return Array.from(block.children).find((child) =>
      child.classList.contains('check-mark'),
    ) as HTMLElement | undefined;
  }

  function isCheckBlock(block: HTMLElement): boolean {
    return block.classList.contains('check') || !!checkMarkOf(block);
  }

  /** Turns a block into an open task without replacing or re-marking its text. */
  function applyCheckBlock(block: HTMLElement): void {
    let mark = checkMarkOf(block);

    if (!mark) {
      // An older note can hold a plain "○ " prefix; that prefix becomes a real marker.
      const first = document.createTreeWalker(block, NodeFilter.SHOW_TEXT).nextNode() as Text | null;
      const prefix = first ? new RegExp(`^\\s*([${CHECK_MARKERS}])\\s?`).exec(first.nodeValue ?? '') : null;

      if (first && prefix) first.nodeValue = (first.nodeValue ?? '').slice(prefix[0].length);

      mark = document.createElement('span');
      mark.className = 'check-mark';
      mark.textContent = prefix && CHECKED_MARKERS.includes(prefix[1] ?? '') ? '✔' : '○';
      block.prepend(mark, document.createTextNode(' '));
    }

    block.classList.add('check');
    block.classList.toggle('done', mark.textContent === '✔');
  }

  /** Takes the marker and row styling back out, leaving the text as a plain line. */
  function removeCheckBlock(block: HTMLElement): void {
    checkMarkOf(block)?.remove();
    block.classList.remove('check', 'done');

    const first = block.firstChild;
    if (first && first.nodeType === Node.TEXT_NODE && (first.nodeValue ?? '').startsWith(' ')) {
      first.nodeValue = (first.nodeValue ?? '').slice(1);
    }

    if (!(block.textContent ?? '').trim() && !block.querySelector('br')) {
      block.appendChild(document.createElement('br'));
    }
  }

  /** Ticks or unticks every line the selection touches, or starts a task on an empty line. */
  function toggleChecklist(): void {
    const editor = noteEditor;
    if (!editor) return;

    editor.focus();

    const selection = window.getSelection();
    if (!selection || selection.rangeCount === 0) return;

    const range = selection.getRangeAt(0);
    let blocks: HTMLElement[];

    if (range.collapsed) {
      const block = ensureNoteBlock(editor, range.startContainer);
      blocks = block ? [block] : [];
    } else {
      const candidates = Array.from(
        editor.querySelectorAll<HTMLElement>('p,div,li,h1,h2,h3,h4,h5,h6,blockquote,pre'),
      ).filter((element) => range.intersectsNode(element));

      blocks = candidates.filter(
        (element) => !candidates.some((other) => other !== element && element.contains(other)),
      );

      if (blocks.length === 0) {
        const block = ensureNoteBlock(editor, range.startContainer);
        if (block) blocks = [block];
      }
    }

    if (blocks.length === 0) {
      const row = document.createElement('div');
      row.className = 'check';
      const mark = document.createElement('span');
      mark.className = 'check-mark';
      mark.textContent = '○';
      row.append(mark, document.createTextNode(' '));
      editor.appendChild(row);
      caretInto(row);
      syncNoteFromEditor();
      refreshNoteFormats();
      return;
    }

    // Acting like a format toggle: a fully ticked selection loses its tasks,
    // otherwise only the plain lines gain one.
    const allTasks = blocks.every(isCheckBlock);

    for (const block of blocks) {
      if (allTasks) removeCheckBlock(block);
      else if (!isCheckBlock(block)) applyCheckBlock(block);
    }

    syncNoteFromEditor();
    refreshNoteFormats();
  }

  function keepEditorSelection(event: MouseEvent): void {
    event.preventDefault();
  }

  async function saveNoteDraft(): Promise<void> {
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot change another user\'s notes.';
      return;
    }
    const services = firebase;
    const uid = accountUid;
    const current = keys;
    const deviceId = selectedId;

    if (!services || !uid || !current || !deviceId || !selectedNoteId) return;

    const done = await run(async () => {
      await saveNote(services.db, uid, deviceId, current.dataKey, {
        id: selectedNoteId,
        title: noteTitle,
        content: noteBody,
      });
      await refreshContent();
    });

    if (done) message = 'Note saved to the account. Other devices pick it up on their next pass.';
  }

  async function removeNote(id: string): Promise<void> {
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot change another user\'s notes.';
      return;
    }
    const services = firebase;
    const uid = accountUid;
    const deviceId = selectedId;
    if (!services || !uid || !deviceId) return;

    const done = await run(async () => {
      await deleteContent(services.db, uid, deviceId, 'notes', id);
      await refreshContent();
    });

    if (done) {
      if (selectedNoteId === id) selectedNoteId = '';
      message = 'Note deleted. The tombstone lasts 30 days.';
    }
  }

  async function addReminder(): Promise<void> {
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot change another user\'s reminders.';
      return;
    }
    const services = firebase;
    const uid = accountUid;
    const current = keys;
    const deviceId = selectedId;

    if (!services || !uid || !current || !deviceId) return;
    if (reminderTitle.trim().length === 0) {
      error = 'Give the reminder a title first.';
      return;
    }

    const dueAt = reminderWhen ? new Date(reminderWhen).getTime() : Date.now() + 10 * 60 * 1000;

    const done = await run(async () => {
      await saveReminder(services.db, uid, deviceId, current.dataKey, {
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
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot change another user\'s reminders.';
      return;
    }
    const services = firebase;
    const uid = accountUid;
    const current = keys;
    const deviceId = selectedId;
    if (!services || !uid || !current || !deviceId) return;

    const done = await run(async () => {
      await saveReminder(services.db, uid, deviceId, current.dataKey, {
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
    if (viewingOther) {
      error = 'Admin view is read-only. You cannot change another user\'s reminders.';
      return;
    }
    const services = firebase;
    const uid = accountUid;
    const deviceId = selectedId;
    if (!services || !uid || !deviceId) return;

    const done = await run(async () => {
      await deleteContent(services.db, uid, deviceId, 'reminders', id);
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
    if (viewingOther) {
      closeAdminUser();
      return;
    }
    lockKeys(keys);
    keys = null;
    audioLists = { speakers: [], microphones: [] };
    controls = { keyboardEnabled: null, micLocked: null, clipboardItems: null, remoteDnd: null };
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

  async function loadAdminUsers(): Promise<void> {
    const services = firebase;
    if (!admin || adminUsersBusy || !services) return;
    adminUsersBusy = true;
    adminUsersError = '';
    try {
      const current = services.auth.currentUser;
      if (!current) throw new Error('Sign in again to list users.');
      const token = await current.getIdToken();
      adminUserIds = await listUserIds(services.db, token);
    } catch (reason) {
      adminUsersError = reason instanceof Error ? reason.message : 'Could not list users.';
    } finally {
      adminUsersBusy = false;
    }
  }

  function openAdminUser(raw: string): void {
    adminUidError = '';
    const uid = normalizeAdminUid(raw);
    if (uid.length === 0) {
      adminUidError = 'Enter a user UID.';
      return;
    }
    if (!isValidUid(uid)) {
      adminUidError = 'A Firebase UID has letters, digits, - and _ only.';
      return;
    }
    if (!admin || !user) return;
    adminUidInput = uid;
    accountMenuOpen = false;
    error = '';
    message = '';
    adminTargetUid = uid;
    selectedId = null;
    section = 'devices';
  }

  function closeAdminUser(): void {
    accountMenuOpen = false;
    adminTargetUid = null;
    selectedId = null;
    section = 'devices';
    error = '';
    message = '';
  }

  async function signIn(): Promise<void> {
    const done = await run(async () => {
      await signInEmail(services().auth, email, password);
      
      // Store email if "Remember Me" is checked
      if (rememberMe) {
        try {
          localStorage.setItem('applock_remember_email', email);
        } catch {
          // Ignore localStorage errors
        }
      } else {
        try {
          localStorage.removeItem('applock_remember_email');
        } catch {
          // Ignore localStorage errors
        }
      }
      
      password = '';
    });
    if (done) message = 'Signed in.';
  }

  async function createAccount(): Promise<void> {
    const done = await run(async () => {
      await signUpEmail(services().auth, email, password);
      password = '';
    });
    if (done) {
      message = 'Account created. Open the verification email before linking this PC.';
      isSignUp = false;
    }
  }

  async function googleSignIn(): Promise<void> {
    socialLoginBusy = 'google';
    const done = await run(() => signInGoogle(services().auth));
    socialLoginBusy = null;
    if (done) message = 'Signed in with Google.';
  }

  async function githubSignIn(): Promise<void> {
    socialLoginBusy = 'github';
    // Placeholder for GitHub sign-in
    await new Promise(resolve => setTimeout(resolve, 500)); // Simulate API call
    socialLoginBusy = null;
    error = 'GitHub sign-in is not configured yet. Add GitHub provider to Firebase Authentication.';
  }

  async function microsoftSignIn(): Promise<void> {
    socialLoginBusy = 'microsoft';
    // Placeholder for Microsoft sign-in
    await new Promise(resolve => setTimeout(resolve, 500)); // Simulate API call
    socialLoginBusy = null;
    error = 'Microsoft sign-in is not configured yet. Add Microsoft provider to Firebase Authentication.';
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
   * Signs out the other browsers. The phase-2 function revokes their refresh tokens; when the
   * project has no functions deployed the session rows are marked here instead, which makes those
   * tabs sign themselves out on their next read. This tab stays signed in either way.
   */
  async function signOutOtherBrowsers(): Promise<void> {
    if (busy) return;

    const services = firebase;
    const account = user;
    if (!services || !account) return;

    busy = true;
    error = '';
    securityNote = '';

    try {
      try {
        const revoked = await revokeOtherBrowsers(webSessionId);
        securityNote =
          revoked > 0
            ? `${revoked} other ${revoked === 1 ? 'browser was' : 'browsers were'} signed out and their refresh tokens revoked. This tab keeps its current token for up to an hour.`
            : 'No other browser session was recorded.';
      } catch {
        // No Cloud Functions on this project: mark the rows so those tabs still sign out, and be
        // explicit that a revoked refresh token needs the deployed function.
        const revoked = await markOtherSessionsRevoked(services.db, account.uid, webSessionId);
        securityNote =
          revoked > 0
            ? `${revoked} other ${revoked === 1 ? 'browser was' : 'browsers were'} signed out. Their refresh tokens are revoked only once the phase-2 function is deployed; change the account password if a browser was not yours.`
            : 'No other browser session was recorded.';
      }
    } catch (failure) {
      error = failure instanceof Error ? failure.message : 'The other browsers could not be signed out.';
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

<header class="topbar-sticky">
  <div class="topbar">
    <div class="brand">
      <span class="brand-dot" aria-hidden="true"></span>
      <span class="brand-name">AppLock Sync</span>
      <span class="brand-tag">dashboard</span>
    </div>

    <div class="topbar-right">
      {#if user && selected && scrolledDown && section !== 'devices' && section !== 'account'}
        <span class="topbar-status" class:online={selected.online} role="status">
          <span class="dot" class:online={selected.online} aria-hidden="true"></span>
          <span class="topbar-status-name">{selected.name}</span>
          <span class="topbar-status-label">{selected.online ? 'Online' : 'Offline'}</span>
        </span>
      {/if}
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
            <div class="account-card" class:admin-card={admin}>
              <p class="account-email" title={user.email}>{user.email}</p>

              <div class="account-unlock">
                {#if viewingOther}
                  <p class="account-unlock-state">
                    {#if keys}
                      Unlocked with the admin key. This view is read only.
                    {:else if adminEscrowState === 'loading'}
                      Opening this account with the admin key…
                    {:else if adminEscrowState === 'not-enrolled'}
                      This account has no admin key slot yet. Its PC adds it when Sync encryption is set up or on the next signed-in start.
                    {:else if adminEscrowState === 'no-admin-key'}
                      The admin key is not set up in the database yet.
                    {:else if adminEscrowState === 'error'}
                      {adminEscrowError}
                    {:else}
                      Encrypted data is not open.
                    {/if}
                  </p>
                  <button type="button" class="ghost" onclick={closeAdminUser}>Back to my account</button>
                {:else if keys}
                  <p class="account-unlock-state">Encrypted names, notes and lists are unlocked in this tab.</p>
                  <button type="button" class="ghost" onclick={lockNow}>Lock now</button>
                {:else if !slotsChecked}
                  <p class="account-unlock-state">Checking this account's key slots…</p>
                {:else if !slotBundle}
                  <p class="account-unlock-state">
                    Set the Sync passphrase in AppLock › Settings › Sync on the PC to unlock encrypted data
                    here.
                  </p>
                {:else}
                  <label class="field" for="profile-passphrase">Sync passphrase</label>
                  <div class="password-input-wrapper">
                    <input
                      id="profile-passphrase"
                      type={showPassphrase ? 'text' : 'password'}
                      bind:value={passphrase}
                      autocomplete="off"
                      enterkeyhint="go"
                      onkeydown={(event) => {
                        if (event.key !== 'Enter' || unlocking || passphrase.length === 0) return;
                        event.preventDefault();
                        void unlock();
                      }}
                    />
                    <button
                      type="button"
                      class="password-toggle"
                      aria-label={showPassphrase ? 'Hide passphrase' : 'Show passphrase'}
                      onclick={() => (showPassphrase = !showPassphrase)}
                    >
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        {#if showPassphrase}
                          <!-- Eye slash (hide) -->
                          <path d="M3 3l18 18" />
                          <path d="M10.5 10.7a2.5 2.5 0 0 0 3.5 3.5" />
                          <path d="M17.9 17.5A10 10 0 0 1 12 19c-7 0-10-7-10-7a16 16 0 0 1 5.3-5.3" />
                          <path d="M14 14.3A10 10 0 0 0 22 12s-3-7-10-7c-1 0-2 .2-2.9.5" />
                        {:else}
                          <!-- Eye (show) -->
                          <path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7z" />
                          <circle cx="12" cy="12" r="3" />
                        {/if}
                      </svg>
                    </button>
                  </div>
                  <button
                    type="button"
                    class="primary"
                    disabled={unlocking || passphrase.length === 0}
                    onclick={() => void unlock()}
                  >
                    Unlock
                  </button>
                  {#if unlocking}<p class="account-unlock-state">Deriving the key…</p>{/if}
                  {#if unlockError}<p class="notice">{unlockError}</p>{/if}
                {/if}
              </div>

              {#if admin}
                <div class="account-admin">
                  <p class="account-admin-title">User data</p>
                  {#if viewingOther}
                    <p class="account-unlock-state">
                      Viewing <span class="admin-uid">{adminTargetUid}</span> read only.
                    </p>
                  {:else}
                    <form
                      class="admin-open-form"
                      onsubmit={(event) => {
                        event.preventDefault();
                        openAdminUser(adminUidInput);
                      }}
                    >
                      <label class="field" for="profile-admin-uid">Open a user by UID</label>
                      <div class="admin-open-row">
                        <input
                          id="profile-admin-uid"
                          type="text"
                          bind:value={adminUidInput}
                          placeholder="Firebase user UID"
                          autocomplete="off"
                          spellcheck="false"
                        />
                        <button type="submit" class="primary" disabled={adminUidInput.trim().length === 0}>Open user</button>
                      </div>
                    </form>
                    {#if adminUidError}<p class="notice" role="alert">{adminUidError}</p>{/if}

                    <div class="admin-user-head">
                      <span>Users ({adminUserIds.length})</span>
                      <button type="button" class="ghost" disabled={adminUsersBusy} onclick={() => void loadAdminUsers()}>
                        {adminUsersBusy ? 'Loading…' : 'Refresh'}
                      </button>
                    </div>
                    {#if adminUsersError}<p class="notice" role="alert">{adminUsersError}</p>{/if}
                    {#if adminUserIds.length === 0}
                      <p class="account-unlock-state">
                        {adminUsersBusy ? 'Reading the user list…' : 'No user account is in the database yet.'}
                      </p>
                    {:else}
                      <ul class="admin-user-list">
                        {#each adminUserIds as uid (uid)}
                          <li>
                            <button type="button" class="admin-user-btn" onclick={() => openAdminUser(uid)}>
                              <span class="admin-uid">{uid}</span>
                              <span class="admin-view-label">{uid === adminTargetUid ? 'Open' : 'View'} ›</span>
                            </button>
                          </li>
                        {/each}
                      </ul>
                    {/if}
                  {/if}
                </div>
              {/if}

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

      <div 
        bind:this={themeTouchElement}
        class="theme-switch" 
        class:expanded={themeExpanded}
        role="group" 
        aria-label="Theme"
        onmouseenter={() => {
          if (!('ontouchstart' in window)) themeExpanded = true;
        }}
        onmouseleave={() => {
          if (!('ontouchstart' in window)) themeExpanded = false;
        }}
      >
        {#if themeExpanded}
          {#each modes as option (option)}
            <button
              type="button"
              class="theme-option"
              class:active={mode === option}
              aria-pressed={mode === option}
              onclick={(e) => handleThemeOptionClick(option, e)}
              onfocus={handleThemeFocus}
              onblur={handleThemeBlur}
            >
              <span class="theme-icon">{themeIcons[option]}</span>
              <span class="theme-label">{themeLabel(option)}</span>
            </button>
          {/each}
        {:else}
          <button
            type="button"
            class="theme-compact"
            aria-label={`Theme: ${themeLabel(mode)}`}
            onclick={handleThemeClick}
            onfocus={handleThemeFocus}
          >
            <span class="theme-icon">{themeIcons[mode]}</span>
          </button>
        {/if}
      </div>
    </div>
  </div>
</header>

<div class="shell" class:with-nav={Boolean(user && user.emailVerified && config.configured && ready)}>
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
            <option value={device.id}>{device.name}</option>
          {/each}
        </select>
        {#if selected}<span class="presence">{selected.presenceLabel}</span>{/if}
      </div>

      <nav class="nav-group" aria-label="This PC">
        <button
          type="button"
          class="nav-title nav-toggle"
          aria-expanded={navSections.pc}
          onclick={() => (navSections.pc = !navSections.pc)}
        >
          <span>This PC</span>
          <svg class="nav-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9.5l6 6 6-6"/></svg>
        </button>
        {#if navSections.pc}
          {#each pcNav as item (item.id)}
            <button
              type="button"
              class="nav-item"
              class:active={section === item.id}
              aria-current={section === item.id ? 'page' : undefined}
              disabled={!selected}
              onclick={() => (section = item.id)}
            >
              {item.label}
            </button>
          {/each}
        {/if}
      </nav>

      <nav class="nav-group" aria-label="Account">
        <button
          type="button"
          class="nav-title nav-toggle"
          aria-expanded={navSections.account}
          onclick={() => (navSections.account = !navSections.account)}
        >
          <span>Account</span>
          <svg class="nav-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9.5l6 6 6-6"/></svg>
        </button>
        {#if navSections.account}
          <button
            type="button"
            class="nav-item"
            class:active={section === 'devices'}
            aria-current={section === 'devices' ? 'page' : undefined}
            onclick={() => (section = 'devices')}
          >
            My PCs <span class="nav-count">{summaries.length}</span>
          </button>
          <button
            type="button"
            class="nav-item"
            class:active={section === 'account'}
            aria-current={section === 'account' ? 'page' : undefined}
            onclick={() => (section = 'account')}
          >
            Account &amp; security
          </button>
        {/if}
      </nav>

    </aside>
  {/if}

  <main>
    {#if viewingOther}
      <div class="admin-view-banner" role="status">
        <span>Admin view · read only · user <span class="admin-uid">{adminTargetUid}</span></span>
        <button type="button" class="ghost" onclick={closeAdminUser}>Back to my account</button>
      </div>
    {/if}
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
            <h2>{isSignUp ? 'Create Account' : 'Sign in'}</h2>
            <p class="muted">
              {isSignUp 
                ? 'Create your account to sync across devices'
                : 'Use the same account as the desktop app, or create one below.'}
            </p>
          </div>

          {#if error}
            <div class="auth-error" role="alert">
              <svg viewBox="0 0 20 20" aria-hidden="true">
                <circle cx="10" cy="10" r="8" />
                <path d="M10 5.8v4.6" />
                <path d="M10 13.6v.1" />
              </svg>
              <span>{error}</span>
            </div>
          {/if}

          {#if message}
            <div class="auth-success" role="status">
              <svg viewBox="0 0 20 20" aria-hidden="true">
                <circle cx="10" cy="10" r="8" />
                <path d="M6.4 10.4l2.4 2.4 4.8-5" />
              </svg>
              <span>{message}</span>
            </div>
          {/if}

          <form class="auth-form" onsubmit={(event) => { 
            event.preventDefault(); 
            isSignUp ? void createAccount() : void signIn(); 
          }}>
            <div class="form-field">
              <label class="field" for="email">Email</label>
              <input
                id="email"
                type="email"
                autocomplete="email"
                placeholder="you@example.com"
                bind:value={email}
                onblur={() => (emailTouched = true)}
                required
                disabled={isAnyBusy}
                class:input-error={showEmailError}
              />
              {#if showEmailError}
                <span class="field-error">Please enter a valid email address</span>
              {/if}
            </div>

            <div class="form-field">
              <label class="field" for="password">Password</label>
              <div class="password-input-wrapper">
                <input
                  id="password"
                  type={showPassword ? 'text' : 'password'}
                  autocomplete={isSignUp ? 'new-password' : 'current-password'}
                  placeholder="At least 8 characters"
                  bind:value={password}
                  onblur={() => (passwordTouched = true)}
                  oninput={() => (passwordTouched = true)}
                  minlength="8"
                  required
                  disabled={isAnyBusy}
                />
                <button
                  type="button"
                  class="password-toggle"
                  onclick={() => (showPassword = !showPassword)}
                  aria-label={showPassword ? 'Hide password' : 'Show password'}
                  tabindex="-1"
                  disabled={isAnyBusy}
                >
                  {#if showPassword}
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                      <path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"/>
                      <line x1="1" y1="1" x2="23" y2="23"/>
                    </svg>
                  {:else}
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                      <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/>
                      <circle cx="12" cy="12" r="3"/>
                    </svg>
                  {/if}
                </button>
              </div>
              
              {#if showPasswordStrength}
                <div class="password-strength">
                  <div class="strength-bars">
                    {#each Array(4) as _, i}
                      <div 
                        class="strength-bar" 
                        class:active={i < passwordStrength.score}
                        style="background-color: {i < passwordStrength.score ? passwordStrength.color : 'var(--border)'}"
                      ></div>
                    {/each}
                  </div>
                  <span class="strength-label" style="color: {passwordStrength.color}">
                    {passwordStrength.label}
                  </span>
                </div>
                <div class="password-requirements">
                  <span class:met={password.length >= 8}>✓ At least 8 characters</span>
                  <span class:met={/[A-Z]/.test(password)}>✓ Uppercase letter</span>
                  <span class:met={/[a-z]/.test(password)}>✓ Lowercase letter</span>
                  <span class:met={/[0-9]/.test(password)}>✓ Number</span>
                  <span class:met={/[^A-Za-z0-9]/.test(password)}>✓ Special character</span>
                </div>
              {/if}
            </div>

            {#if !isSignUp}
              <label class="remember-me">
                <input type="checkbox" bind:checked={rememberMe} disabled={isAnyBusy} />
                <span>Remember me</span>
              </label>
            {/if}

            <button type="submit" class="primary auth-submit" disabled={isAnyBusy || (isSignUp && !isEmailValid)}>
              {#if busy}
                <span class="spinner"></span>
                {isSignUp ? 'Creating account...' : 'Signing in...'}
              {:else}
                {isSignUp ? 'Create Account' : 'Sign in'}
              {/if}
            </button>
          </form>

          <div class="auth-links">
            <button type="button" class="link" disabled={isAnyBusy} onclick={() => {
              isSignUp = !isSignUp;
              error = '';
              message = '';
              emailTouched = false;
              passwordTouched = false;
              password = '';
            }}>
              {isSignUp ? 'Already have an account? Sign in' : 'Create account'}
            </button>
            {#if !isSignUp}
              <span class="auth-sep" aria-hidden="true">·</span>
              <button
                type="button"
                class="link"
                disabled={isAnyBusy || email.trim() === ''}
                onclick={() => void forgotPassword()}
              >
                Forgot password
              </button>
            {/if}
          </div>

          <div class="divider"><span>or</span></div>

          <div class="social-login">
            <button type="button" class="social-btn google-btn" disabled={isAnyBusy} onclick={() => void googleSignIn()}>
              {#if socialLoginBusy === 'google'}
                <span class="spinner-social"></span>
              {:else}
                <svg class="social-icon" viewBox="0 0 18 18" aria-hidden="true">
                  <path fill="#4285F4" d="M17.64 9.2c0-.64-.06-1.25-.16-1.84H9v3.48h4.84a4.14 4.14 0 0 1-1.8 2.72v2.26h2.91c1.7-1.57 2.69-3.88 2.69-6.62z" />
                  <path fill="#34A853" d="M9 18c2.43 0 4.47-.8 5.96-2.18l-2.91-2.26c-.81.54-1.84.86-3.05.86-2.34 0-4.33-1.58-5.04-3.71H.96v2.33A9 9 0 0 0 9 18z" />
                  <path fill="#FBBC05" d="M3.96 10.71a5.4 5.4 0 0 1 0-3.42V4.96H.96a9 9 0 0 0 0 8.08l3-2.33z" />
                  <path fill="#EA4335" d="M9 3.58c1.32 0 2.5.45 3.44 1.35l2.58-2.58A9 9 0 0 0 .96 4.96l3 2.33C4.67 5.16 6.66 3.58 9 3.58z" />
                </svg>
              {/if}
              <span>Continue with Google</span>
            </button>

            <button type="button" class="social-btn github-btn" disabled={isAnyBusy} onclick={() => void githubSignIn()}>
              {#if socialLoginBusy === 'github'}
                <span class="spinner-social"></span>
              {:else}
                <svg class="social-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path fill="currentColor" d="M12 2C6.477 2 2 6.477 2 12c0 4.42 2.865 8.17 6.839 9.49.5.092.682-.217.682-.482 0-.237-.008-.866-.013-1.7-2.782.603-3.369-1.34-3.369-1.34-.454-1.156-1.11-1.463-1.11-1.463-.908-.62.069-.608.069-.608 1.003.07 1.531 1.03 1.531 1.03.892 1.529 2.341 1.087 2.91.831.092-.646.35-1.086.636-1.336-2.22-.253-4.555-1.11-4.555-4.943 0-1.091.39-1.984 1.029-2.683-.103-.253-.446-1.27.098-2.647 0 0 .84-.269 2.75 1.025A9.578 9.578 0 0112 6.836c.85.004 1.705.114 2.504.336 1.909-1.294 2.747-1.025 2.747-1.025.546 1.377.203 2.394.1 2.647.64.699 1.028 1.592 1.028 2.683 0 3.842-2.339 4.687-4.566 4.935.359.309.678.919.678 1.852 0 1.336-.012 2.415-.012 2.743 0 .267.18.578.688.48C19.138 20.167 22 16.418 22 12c0-5.523-4.477-10-10-10z"/>
                </svg>
              {/if}
              <span>Continue with GitHub</span>
            </button>

            <button type="button" class="social-btn microsoft-btn" disabled={isAnyBusy} onclick={() => void microsoftSignIn()}>
              {#if socialLoginBusy === 'microsoft'}
                <span class="spinner-social"></span>
              {:else}
                <svg class="social-icon" viewBox="0 0 23 23" aria-hidden="true">
                  <path fill="#f25022" d="M0 0h11v11H0z"/>
                  <path fill="#00a4ef" d="M12 0h11v11H12z"/>
                  <path fill="#7fba00" d="M0 12h11v11H0z"/>
                  <path fill="#ffb900" d="M12 12h11v11H12z"/>
                </svg>
              {/if}
              <span>Continue with Microsoft</span>
            </button>
          </div>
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
          <h1>{viewingOther ? 'Linked PCs' : 'My PCs'}</h1>
          <p class="lede">
            {viewingOther
              ? 'Every computer linked to this user account. Pick one to open its dashboard.'
              : 'Every computer linked to this account. Pick one to open its dashboard.'}
          </p>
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
              <li class="device-line">
                <button
                  type="button"
                  class="device"
                  class:selected={selectedId === device.id}
                  onclick={() => select(device.id)}
                >
                  <span class="device-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">
                      <rect x="3" y="4.5" width="18" height="12" rx="2" />
                      <path d="M9 20h6" />
                      <path d="M12 16.5V20" />
                    </svg>
                  </span>

                  <span class="device-body">
                    <span class="device-title">
                      <span class="device-name">{device.name}</span>
                    </span>
                    <span class="device-meta">
                      {[device.os, device.app && `AppLock ${device.app}`].filter(Boolean).join(' · ') || 'metadata pending'}
                    </span>
                    {#if device.ipLine}
                      <span class="device-meta">{device.ipLine}</span>
                    {/if}
                  </span>

                  <span class="device-state">
                    {#if device.nameEncrypted && !device.nameReadable}
                      <span class="pill">name encrypted</span>
                    {:else if device.nameReadable}
                      <span class="pill unlocked">unlocked name</span>
                    {/if}
                    <span class:online={device.online} class="device-status">
                      <span class:online={device.online} class="dot" aria-hidden="true"></span>
                      {device.presenceLabel}
                    </span>
                    <svg class="chevron" viewBox="0 0 24 24" aria-hidden="true">
                      <path d="M9 6l6 6-6 6" />
                    </svg>
                  </span>
                </button>

                {#if !viewingOther && pendingRemoveId === device.id}
                  <div class="device-confirm">
                    <span class="device-confirm-text">Remove this PC?</span>
                    <div class="device-confirm-actions">
                      <button
                        type="button"
                        class="danger-button"
                        disabled={busy}
                        onclick={() => void removeDevice(device)}
                      >
                        Remove
                      </button>
                      <button type="button" class="ghost" onclick={() => (pendingRemoveId = null)}>
                        Cancel
                      </button>
                    </div>
                  </div>
                {:else if !viewingOther}
                  <button
                    type="button"
                    class="device-delete"
                    disabled={busy}
                    aria-label={`Delete ${device.name}`}
                    onclick={() => (pendingRemoveId = device.id)}
                  >
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                      <polyline points="3 6 5 6 21 6"/>
                      <path d="M19 6l-1 14H6L5 6"/>
                      <path d="M10 11v6M14 11v6"/>
                      <path d="M9 6V4h6v2"/>
                    </svg>
                  </button>
                {/if}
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
            Device names are sealed on the PC with the Sync data key, so they appear here once you
            unlock with the Sync passphrase. Until then each PC shows as its short id.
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
            <div class="page-head-meta">
              {#if section === 'apps' && keys}
                <span class="presence-chip">
                  {runningApps.length} running · {protectedApps.length} protected
                </span>
              {/if}
              <span class="presence-chip">
                <span class:online={selected.online} class="dot" aria-hidden="true"></span>
                {selected.name} · {selected.presenceLabel}
              </span>
            </div>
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
                <span
                  class="battery-glyph"
                  class:plugged={live.battery.charging || live.battery.pluggedIn}
                  class:low={live.battery.percent <= 15 && !live.battery.charging && !live.battery.pluggedIn}
                  aria-hidden="true"
                >
                  <svg viewBox="0 0 34 20">
                    <rect class="battery-shell" x="1.5" y="1.5" width="28" height="17" rx="4" />
                    <rect class="battery-tip" x="31" y="6.5" width="2.5" height="7" rx="1" />
                    {#if live.battery.percent > 0}
                      <rect
                        class="battery-fill"
                        x="4"
                        y="4"
                        width={Math.max(1, (Math.min(100, Math.max(0, live.battery.percent)) / 100) * 23)}
                        height="12"
                        rx="2"
                      />
                    {/if}
                    {#if live.battery.charging || live.battery.pluggedIn}
                      <path class="battery-bolt" d="M17.5 4.4l-4.4 6.2h3.1l-1.1 5 4.5-6.5h-3.1z" />
                    {/if}
                  </svg>
                </span>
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

          <div class="panels panels-compact">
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

          <div class="panel panel-network">
            <div class="panel-network-header">
              <h3>
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M12 21s7-5.6 7-11a7 7 0 1 0-14 0c0 5.4 7 11 7 11z" />
                  <circle cx="12" cy="10" r="2.5" />
                </svg>
                Network location
              </h3>
              {#if selected.ip}
                <button
                  type="button"
                  class="compact-button"
                  disabled={ipDetailsBusy}
                  onclick={() => void askIpDetails(selected)}
                >
                  {ipDetailsBusy ? 'Loading…' : selected.ipDetails ? 'Refresh details' : 'More details'}
                </button>
              {/if}
            </div>
            
            {#if selected.ip}
              <div class="network-basic">
                <div class="network-stats">
                  <div class="network-stat">
                    <span class="network-stat-label">Public IP</span>
                    <span class="network-stat-value mono-value">{selected.ip}</span>
                  </div>
                  <div class="network-stat">
                    <span class="network-stat-label">Place</span>
                    <span class="network-stat-value">{selected.ipLocation || '—'}</span>
                  </div>
                  <div class="network-stat">
                    <span class="network-stat-label">Provider</span>
                    <span class="network-stat-value">{selected.ipOrg || '—'}</span>
                  </div>
                  <div class="network-stat">
                    <span class="network-stat-label">Time zone</span>
                    <span class="network-stat-value">{selected.ipTimezone || '—'}</span>
                  </div>
                </div>
              </div>
              
              {#if selected.ipDetails}
                <details class="network-details-collapsible">
                  <summary class="network-details-toggle">
                    <span class="network-details-title">Full IP details</span>
                    <svg class="toggle-icon" viewBox="0 0 24 24" aria-hidden="true">
                      <path d="M6 9l6 6 6-6" />
                    </svg>
                  </summary>
                  <div class="network-details-content">
                    <div class="network-details-grid">
                      {#each describeIpDetails(selected.ipDetails) as row}
                        <div class="network-detail" class:wide={row.value.length > 42}>
                          <span class="network-detail-label">{row.label}</span>
                          <span class="network-detail-value">{row.value}</span>
                        </div>
                      {/each}
                    </div>
                  </div>
                </details>
              {/if}
              
              {#if ipDetailsNote}
                <p class="muted ip-details-note">{ipDetailsNote}</p>
              {/if}
            {:else}
              <p class="muted">This PC has not sent its IP details yet.</p>
            {/if}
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
                {keys
                  ? 'Unlocked'
                  : viewingOther
                    ? adminEscrowState === 'loading'
                      ? 'Opening…'
                      : 'Locked'
                    : slotBundle
                      ? 'Locked'
                      : 'Not set up'}
              </span>
            </div>

            {#if viewingOther}
              <p class="muted">
                {#if keys}
                  Unlocked with the admin key. This view is read-only; commands and edits are off.
                {:else if adminEscrowState === 'loading'}
                  Opening this account with the admin key…
                {:else if adminEscrowState === 'not-enrolled'}
                  This account has no admin key slot yet. The linked PC adds it when Sync encryption is set up or on the next signed-in start.
                {:else if adminEscrowState === 'no-admin-key'}
                  The admin key is not set up in the database yet.
                {:else if adminEscrowState === 'error'}
                  {adminEscrowError}
                {:else}
                  Encrypted data is not open.
                {/if}
              </p>
            {:else if keys}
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
                <div class="password-input-wrapper">
                  <input
                    id="sync-passphrase"
                    type={showPassphrase ? 'text' : 'password'}
                    bind:value={passphrase}
                    autocomplete="off"
                    enterkeyhint="go"
                    onkeydown={(event) => {
                      if (event.key !== 'Enter' || unlocking || passphrase.length === 0) return;
                      event.preventDefault();
                      void unlock();
                    }}
                  />
                  <button
                    type="button"
                    class="password-toggle"
                    aria-label={showPassphrase ? 'Hide passphrase' : 'Show passphrase'}
                    onclick={() => (showPassphrase = !showPassphrase)}
                  >
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                      {#if showPassphrase}
                        <!-- Eye slash (hide) -->
                        <path d="M3 3l18 18" />
                        <path d="M10.5 10.7a2.5 2.5 0 0 0 3.5 3.5" />
                        <path d="M17.9 17.5A10 10 0 0 1 12 19c-7 0-10-7-10-7a16 16 0 0 1 5.3-5.3" />
                        <path d="M14 14.3A10 10 0 0 0 22 12s-3-7-10-7c-1 0-2 .2-2.9.5" />
                      {:else}
                        <!-- Eye (show) -->
                        <path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7z" />
                        <circle cx="12" cy="12" r="3" />
                      {/if}
                    </svg>
                  </button>
                </div>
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

          <!-- Performance charts -->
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
                  <rect x="3" y="5" width="18" height="12" rx="2" />
                  <path d="M9 21h6M12 17v4" />
                </svg>
                Display
              </h3>
              <div class="remote-row volume-row">
                <label class="field" for="remote-brightness">Brightness</label>
                <input
                  id="remote-brightness"
                  class="slider"
                  style="--p:{brightnessInput}%"
                  type="range"
                  min="0"
                  max="100"
                  step="5"
                  bind:value={brightnessInput}
                  onpointerdown={() => (brightnessDragging = true)}
                  onpointercancel={() => (brightnessDragging = false)}
                  onblur={() => (brightnessDragging = false)}
                  onchange={(event) => {
                    const value = percent(Number(event.currentTarget.value));
                    brightnessInput = value;
                    brightnessDragging = false;
                    brightnessSetAt = Date.now();
                    void send('display.brightness.set', { value });
                  }}
                />
                <span class="muted reading">{brightnessInput}%</span>
              </div>
              <div class="remote-row">
                <span class="field">Blur overlay</span>
                <button
                  type="button"
                  class="toggle-switch"
                  class:on={blurOn}
                  role="switch"
                  aria-checked={blurOn}
                  aria-label="Blur overlay"
                  title={blurOn ? 'Turn the blur overlay off' : 'Turn the blur overlay on'}
                  disabled={!selected.online || busy}
                  onclick={() => void setBlurOverlay(!blurOn)}
                >
                  <span class="toggle-knob" aria-hidden="true"></span>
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
                  style="--p:{volumeInput}%"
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
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('audio.ring')}
                >
                  Ring PC
                </button>
              </div>
              <p class="muted">
                Ring PC plays a ring on the PC's internal speaker at 100% for 5 seconds. Your chosen speaker,
                volume and mute come back afterwards. It asks for your Sync passphrase.
              </p>
            </section>

            <section class="control-group compact">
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
                  onclick={() => void send('power.batterySaver.set', { on: !(live.battery?.saver ?? false) })}
                >
                  {live.battery?.saver ? 'Turn off' : 'Turn on'}
                </button>
              </div>
            </section>

            <section class="control-group compact">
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
                  onclick={() => void send('radio.bluetooth.set', { on: !(live.radios?.bluetooth ?? false) })}
                >
                  {live.radios?.bluetooth ? 'Turn off' : 'Turn on'}
                </button>
              </div>
            </section>

            <section class="control-group microphone">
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
                  onclick={() => void send('audio.capture.mute', { muted: !(defaultMic?.muted ?? false) })}
                >
                  {defaultMic?.muted ? 'Unmute mic' : 'Mute mic'}
                </button>
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void setMicLock(!micLocked)}
                >
                  {micLocked ? 'Unlock mic' : 'Lock mic'}
                </button>
              </div>
            </section>

            <section class="control-group notifications">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9" />
                  <path d="M13.73 21a2 2 0 0 1-3.46 0" />
                </svg>
                Remote notifications
              </h3>
              <div class="radio-row">
                <span class="radio-state">
                  <span class:online={!remoteDnd} class="dot" aria-hidden="true"></span>
                  {remoteDnd
                    ? 'DND is on — the PC will not show Island notification cards for remote commands.'
                    : 'DND is off — remote commands show a brief Island card on the PC.'}
                </span>
                <button
                  type="button"
                  class:primary={remoteDnd}
                  disabled={!selected.online || busy}
                  onclick={() => void setRemoteDnd(!remoteDnd)}
                >
                  {remoteDnd ? 'Turn DND off' : 'Turn DND on'}
                </button>
              </div>
            </section>

            <section class="control-group keyboard">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <rect x="3" y="6" width="18" height="12" rx="2" />
                  <path d="M7 10h.01M11 10h.01M15 10h.01M19 10h.01M7 14h10" />
                </svg>
                Keyboard
              </h3>

              <div class="radio-row">
                <span class="radio-state">
                  <span class:online={keyboardEnabled} class="dot" aria-hidden="true"></span>
                  {keyboardEnabled ? 'Keyboard is enabled' : 'Keyboard is disabled'}
                </span>
                <button
                  type="button"
                  class:primary={keyboardEnabled}
                  disabled={!selected.online || busy}
                  onclick={() => void setKeyboardEnabled(!keyboardEnabled)}
                >
                  {keyboardEnabled ? 'Disable' : 'Enable'}
                </button>
              </div>

              <div class="remote-row">
                <label class="field" for="remote-keyboard">Auto re-enable after (minutes, 0 = never)</label>
                <input
                  id="remote-keyboard"
                  type="number"
                  min="0"
                  max="1440"
                  step="5"
                  bind:value={keyboardMinutesInput}
                />
              </div>
            </section>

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
                  onclick={() => void send('power.unlock')}
                >
                  Unlock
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
                Unlock uses the saved Face Unlock sign-in on the PC. It works only at the Windows lock screen,
                when Face Unlock is turned on and Remote unlock is turned on in AppLock's Sync page. It asks
                for your Sync passphrase again. Restart and shut down
                wait out the delay shown on the PC and never touch apps by force. Like the radio, keyboard and
                default-device buttons below, they are passphrase-protected on the PC.
              </p>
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
              
              <div class="radio-row">
                <span class="radio-state">
                  <span class:online={live.radios?.wifi} class="dot" aria-hidden="true"></span>
                  {live.radios?.wifi ? 'Wi-Fi is on' : 'Wi-Fi is off'}
                </span>
                <button
                  type="button"
                  class={live.radios?.wifi ? '' : 'primary'}
                  disabled={!selected.online || busy}
                  onclick={() => {
                    const isOn = live.radios?.wifi ?? false;
                    if (isOn) {
                      void send('radio.wifi.set', { on: false, restoreMinutes: whole(wifiRestoreInput, 1, 720) });
                    } else {
                      void send('radio.wifi.set', { on: true });
                    }
                  }}
                >
                  {live.radios?.wifi ? 'Turn off' : 'Turn on'}
                </button>
              </div>

              <div class="remote-row">
                <label class="field" for="remote-wifi-restore">Auto re-enable after (minutes)</label>
                <input
                  id="remote-wifi-restore"
                  type="number"
                  min="1"
                  max="720"
                  step="5"
                  bind:value={wifiRestoreInput}
                />
              </div>

              <div class="schedule-block">
                <div class="schedule-head">
                  <span class="schedule-title">Schedule</span>
                  <span class="hint">
                    The PC turns Wi-Fi off and back on at these times on the ticked days.
                  </span>
                </div>

                <div class="schedule-times">
                  <div class="time-field">
                    <label class="field" for="remote-wifi-off">Off at</label>
                    <input id="remote-wifi-off" type="time" bind:value={wifiOffTime} />
                  </div>
                  <div class="time-field">
                    <label class="field" for="remote-wifi-on">On at</label>
                    <input id="remote-wifi-on" type="time" bind:value={wifiOnTime} />
                  </div>
                </div>

                <div class="day-chips">
                  {#each dayNames as day, index (day)}
                    <label class="day-chip">
                      <input type="checkbox" bind:checked={wifiDays[index]} />
                      {day}
                    </label>
                  {/each}
                </div>

                <div class="schedule-actions">
                  <button type="button" disabled={!selected.online || busy} onclick={sendWifiSchedule}>
                    Set schedule
                  </button>
                  <button
                    type="button"
                    disabled={!selected.online || busy}
                    onclick={() => void send('schedule.wifi.set', { blocks: [] })}
                  >
                    Clear schedule
                  </button>
                </div>
              </div>
            </section>

            <section class="control-group wide">
              <h3>
                <svg class="group-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 7h3l2-2h6l2 2h3v11H4z" />
                  <circle cx="12" cy="12.5" r="3" />
                </svg>
                Camera
              </h3>
              <div class="remote-row volume-row">
                <label class="field" for="remote-camera">Brightness</label>
                <input
                  id="remote-camera"
                  class="slider"
                  style="--p:{cameraInput}%"
                  type="range"
                  min="0"
                  max="100"
                  step="5"
                  bind:value={cameraInput}
                  onchange={(event) => {
                    const value = percent(Number(event.currentTarget.value));
                    cameraInput = value;
                    void send('camera.brightness.set', { value });
                  }}
                />
                <span class="muted reading">{cameraInput}%</span>
              </div>
              <div class="actions">
                <button
                  type="button"
                  disabled={!selected.online || busy}
                  onclick={() => void send('camera.capture')}
                >
                  Capture photo
                </button>
              </div>
              <p class="muted">
                Capture photo takes one photo from the PC camera and shows it here only. The photo is
                encrypted in the cloud. The PC must be unlocked, the camera must be on, and Remote camera
                capture must be turned on in AppLock's Sync page. It asks for your Sync passphrase.
              </p>
              {#if cameraCapture}
                <figure class="camera-preview">
                  <img src={cameraCapture.url} alt="Last photo captured from the PC camera" />
                  <figcaption class="muted">
                    Captured {new Date(cameraCapture.at).toLocaleString()} · encrypted in the cloud
                  </figcaption>
                </figure>
              {/if}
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
          <div class="audio-section">
            <div class="section-header">
              <h3>
                <svg class="section-head-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M11 5L6 9H2v6h4l5 4V5z"/>
                  <path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>
                  <path d="M19.07 4.93a10 10 0 0 1 0 14.14"/>
                </svg>
                Master volume
              </h3>
              <span class="status-badge">{keys ? 'live · encrypted' : 'needs passphrase'}</span>
            </div>

            {#if !keys}
              <p class="muted audio-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to control the system volume.
              </p>
            {:else}
              <div class="volume-control-modern">
                <div class="volume-label-row">
                  <svg class="volume-icon" viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M11 5L6 9H2v6h4l5 4V5zM15.54 8.46a5 5 0 0 1 0 7.07M19.07 4.93a10 10 0 0 1 0 14.14" />
                  </svg>
                  <label for="media-master-volume">System Volume</label>
                  <span class="volume-percentage">{live.audio?.muted ? 'Muted' : `${volumeInput}%`}</span>
                </div>
                <div class="volume-slider-row">
                  <input
                    id="media-master-volume"
                    class="slider"
                    style="--p:{volumeInput}%"
                    type="range"
                    min="0"
                    max="100"
                    step="1"
                    bind:value={volumeInput}
                    onpointerdown={() => (volumeDragging = true)}
                    onpointercancel={() => (volumeDragging = false)}
                    onblur={() => (volumeDragging = false)}
                    onchange={(event) => {
                      const value = percent(Number(event.currentTarget.value));
                      volumeInput = value;
                      volumeDragging = false;
                      volumeSetAt = Date.now();
                      void send('audio.render.setVolume', { value });
                    }}
                  />
                  <button
                    type="button"
                    class="mute-toggle"
                    disabled={!selected.online || busy}
                    onclick={() =>
                      void send('audio.render.mute', { muted: !(live.audio?.muted ?? false) })}
                  >
                    {#if live.audio?.muted}
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M11 5L6 9H2v6h4l5 4V5zM23 9l-6 6M17 9l6 6" />
                      </svg>
                    {:else}
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M11 5L6 9H2v6h4l5 4V5zM15.54 8.46a5 5 0 0 1 0 7.07M19.07 4.93a10 10 0 0 1 0 14.14" />
                      </svg>
                    {/if}
                  </button>
                </div>
              </div>
            {/if}
          </div>

          <div class="audio-section">
            <div class="section-header">
              <h3>
                <svg class="section-head-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M4 14v-2a8 8 0 0 1 16 0v2"/>
                  <rect x="2" y="14" width="4" height="6" rx="1.5"/>
                  <rect x="18" y="14" width="4" height="6" rx="1.5"/>
                </svg>
                Audio devices
              </h3>
              <span class="status-badge">{keys ? 'live · encrypted' : 'needs passphrase'}</span>
            </div>

            {#if !keys}
              <p class="muted audio-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to read the device lists. Their names never travel in clear.
              </p>
            {:else}
              <div class="device-category">
                <h4>Speakers</h4>
                <div class="device-list">
                  {#each audioLists.speakers as device (device.id)}
                    <div class="device-item">
                      <svg class="audio-device-icon" viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M11 5L6 9H2v6h4l5 4V5zM15.54 8.46a5 5 0 0 1 0 7.07" />
                      </svg>
                      <span class="device-name">{device.name}</span>
                      {#if isDefaultDevice('speakers', device)}
                        <span class="default-badge">default</span>
                      {:else if audioLists.speakers.length > 1}
                        <button
                          type="button"
                          class="device-default"
                          disabled={!selected.online || busy}
                          onclick={() => void setDefaultDevice('speakers', device)}
                        >
                          Use as default
                        </button>
                      {/if}
                      <span class="device-status">{device.muted ? 'muted' : `${device.volume}%`}</span>
                    </div>
                  {:else}
                    <p class="empty-state">No speakers reported.</p>
                  {/each}
                </div>
              </div>

              <div class="device-category">
                <h4>Microphones</h4>
                <div class="device-list">
                  {#each audioLists.microphones as device (device.id)}
                    <div class="device-item">
                      <svg class="audio-device-icon" viewBox="0 0 24 24" aria-hidden="true">
                        <rect x="9" y="2" width="6" height="12" rx="3" />
                        <path d="M5 10v2a7 7 0 0 0 14 0v-2M12 19v4M8 23h8" />
                      </svg>
                      <span class="device-name">{device.name}</span>
                      {#if isDefaultDevice('microphones', device)}
                        <span class="default-badge">default</span>
                      {:else if audioLists.microphones.length > 1}
                        <button
                          type="button"
                          class="device-default"
                          disabled={!selected.online || busy}
                          onclick={() => void setDefaultDevice('microphones', device)}
                        >
                          Use as default
                        </button>
                      {/if}
                      <span class="device-status">{device.muted ? 'muted' : `${device.volume}%`}</span>
                    </div>
                  {:else}
                    <p class="empty-state">No microphones reported.</p>
                  {/each}
                </div>
              </div>

              {#if defaultMic}
                <div class="volume-control-modern">
                  <div class="volume-label-row">
                    <svg class="volume-icon" viewBox="0 0 24 24" aria-hidden="true">
                      <rect x="9" y="2" width="6" height="12" rx="3" />
                      <path d="M5 10v2a7 7 0 0 0 14 0v-2M12 19v4" />
                    </svg>
                    <label for="remote-mic-volume">Microphone Volume</label>
                    <span class="volume-percentage">{defaultMic.muted ? 'Muted' : `${micVolumeInput}%`}</span>
                  </div>
                  <div class="volume-slider-row">
                    <input
                      id="remote-mic-volume"
                      class="slider"
                      style="--p:{micVolumeInput}%"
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
                    <button
                      type="button"
                      class="mute-toggle"
                      disabled={!selected.online || busy}
                      onclick={() =>
                        void send('audio.capture.mute', { muted: !defaultMic.muted })}
                    >
                      {#if defaultMic.muted}
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                          <path d="M2 2l20 20M15 9.34V5a3 3 0 0 0-5.68-1.33M9 9v3a3 3 0 0 0 5.12 2.12M17 16.95A7 7 0 0 1 5 12v-2" />
                        </svg>
                      {:else}
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                          <rect x="9" y="2" width="6" height="12" rx="3" />
                          <path d="M5 10v2a7 7 0 0 0 14 0v-2" />
                        </svg>
                      {/if}
                    </button>
                  </div>
                </div>
              {:else}
                <p class="muted">No microphone reported. The volume slider appears when one is connected.</p>
              {/if}
            {/if}
          </div>

          <div class="audio-section">
            <div class="section-header">
              <h3>
                <svg class="section-head-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <line x1="4" y1="21" x2="4" y2="14"/>
                  <line x1="4" y1="10" x2="4" y2="3"/>
                  <line x1="12" y1="21" x2="12" y2="12"/>
                  <line x1="12" y1="8" x2="12" y2="3"/>
                  <line x1="20" y1="21" x2="20" y2="16"/>
                  <line x1="20" y1="12" x2="20" y2="3"/>
                  <line x1="2" y1="14" x2="6" y2="14"/>
                  <line x1="10" y1="8" x2="14" y2="8"/>
                  <line x1="18" y1="16" x2="22" y2="16"/>
                </svg>
                App volume
              </h3>
              <span class="status-badge">{appVolumes.length} apps · mixer</span>
            </div>

            {#if !keys}
              <p class="muted audio-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to see which apps are playing audio and change their volume.
              </p>
            {:else}
              {#each appVolumes as app (app.id)}
                <div class="app-volume-item">
                  <div class="app-info">
                    <span class="app-name">{app.name}</span>
                    <span class="app-volume-value">{app.muted ? 'Muted' : `${app.volume}%`}</span>
                  </div>
                  <div class="volume-slider-row">
                    <input
                      class="slider"
                      type="range"
                      min="0"
                      max="100"
                      step="1"
                      value={app.volume}
                      style="--p:{app.volume}%"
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
                    <button
                      type="button"
                      class="mute-toggle small"
                      disabled={!selected.online || busy}
                      onclick={() => void send('audio.app.mute', { id: app.id, muted: !app.muted })}
                    >
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M11 5L6 9H2v6h4l5 4V5z" />
                        {#if app.muted}
                          <path d="M16 9l6 6M22 9l-6 6" />
                        {:else if app.volume > 0}
                          <path d="M15.5 9a4.5 4.5 0 0 1 0 6" />
                          {#if app.volume > 50}
                            <path d="M18.5 6.5a8.5 8.5 0 0 1 0 11" />
                          {/if}
                        {/if}
                      </svg>
                    </button>
                  </div>
                </div>
              {:else}
                <p class="empty-state">No app is playing audio right now.</p>
              {/each}
            {/if}
          </div>

          <div class="audio-section">
            <div class="section-header">
              <h3>
                <svg class="section-head-icon" viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M9 18V5l12-2v13"/>
                  <circle cx="6" cy="18" r="3"/>
                  <circle cx="18" cy="16" r="3"/>
                </svg>
                Now playing
              </h3>
              <span class="status-badge">{mediaSessions.length} sessions</span>
            </div>

            {#if !keys}
              <p class="muted audio-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to see what this PC is playing.
              </p>
            {:else}
              {#each mediaSessions as session (session.id)}
                <div class="media-card">
                  <div class="media-info">
                    <div class="media-app">{session.app}</div>
                    <div class="media-title">{session.title || 'Nothing playing'}</div>
                    {#if session.artist}
                      <div class="media-artist">{session.artist}</div>
                    {/if}
                  </div>
                  <div class="media-controls">
                    <button
                      type="button"
                      class="media-button"
                      disabled={!selected.online || busy || !session.canPrev}
                      onclick={() => void send('media.prev', { sessionId: session.id })}
                      aria-label="Previous"
                    >
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M6 6v12M18 6l-10 6 10 6z" />
                      </svg>
                    </button>
                    <button
                      type="button"
                      class="media-button primary-media"
                      disabled={!selected.online || busy}
                      onclick={() =>
                        void send(session.playing ? 'media.pause' : 'media.play', { sessionId: session.id })}
                      aria-label={session.playing ? 'Pause' : 'Play'}
                    >
                      {#if session.playing}
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                          <rect x="6" y="5" width="4" height="14" rx="1" />
                          <rect x="14" y="5" width="4" height="14" rx="1" />
                        </svg>
                      {:else}
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                          <path d="M8 5v14l11-7z" />
                        </svg>
                      {/if}
                    </button>
                    <button
                      type="button"
                      class="media-button"
                      disabled={!selected.online || busy || !session.canNext}
                      onclick={() => void send('media.next', { sessionId: session.id })}
                      aria-label="Next"
                    >
                      <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M6 6l10 6-10 6zM18 6v12" />
                      </svg>
                    </button>
                  </div>
                </div>
              {:else}
                <p class="muted">Nothing is playing.</p>
              {/each}
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'content'}
        <section class="card content-grid">

          <!-- ── Notes ── -->
          <div class="content-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/>
                  <polyline points="14 2 14 8 20 8"/>
                  <line x1="16" y1="13" x2="8" y2="13"/>
                  <line x1="16" y1="17" x2="8" y2="17"/>
                  <polyline points="10 9 9 9 8 9"/>
                </svg>
                <h3>Notes</h3>
                <span class="content-count">{notes.length}</span>
              </div>
              <div class="content-section-actions">
                {#if !selectedNoteId && keys}
                  <div class="content-search">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                    <input type="search" spellcheck="false" autocomplete="off" placeholder="Search notes…" bind:value={noteSearch} />
                  </div>
                {/if}
                <button type="button" class="icon-btn" title="Refresh" onclick={() => void refreshContent()}>
                  <svg viewBox="0 0 24 24" aria-hidden="true">
                    <polyline points="23 4 23 10 17 10"/>
                    <path d="M20.49 15a9 9 0 1 1-2.12-9.36L23 10"/>
                  </svg>
                </button>
                <button type="button" class="primary" onclick={newNote}>
                  <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>
                  New note
                </button>
              </div>
            </div>

            {#if !keys}
              <p class="content-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to read and edit notes.
              </p>
            {:else}
              {#if contentError}<p class="notice">{contentError}</p>{/if}

              {#if selectedNoteId}
                <!-- Note editor -->
                <div class="note-edit-panel">
                  <input
                    id="note-title"
                    class="note-title-input"
                    bind:value={noteTitle}
                    maxlength="200"
                    placeholder="Note title…"
                  />
                  <div class="note-toolbar" role="toolbar" aria-label="Note formatting">
                    <div class="toolbar-group">
                      <button type="button" class:active={noteFormat.bold} aria-pressed={noteFormat.bold} title="Bold" onmousedown={keepEditorSelection} onclick={() => formatNote('bold')}><strong>B</strong></button>
                      <button type="button" class:active={noteFormat.italic} aria-pressed={noteFormat.italic} title="Italic" onmousedown={keepEditorSelection} onclick={() => formatNote('italic')}><em>I</em></button>
                      <button type="button" class:active={noteFormat.underline} aria-pressed={noteFormat.underline} title="Underline" onmousedown={keepEditorSelection} onclick={() => formatNote('underline')}><u>U</u></button>
                      <button type="button" class:active={noteFormat.strikeThrough} aria-pressed={noteFormat.strikeThrough} title="Strike-through" onmousedown={keepEditorSelection} onclick={() => formatNote('strikeThrough')}><s>S</s></button>
                    </div>
                    <div class="toolbar-group">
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
                    </div>
                    <div class="toolbar-group">
                      <button type="button" title="Clear formatting" onmousedown={keepEditorSelection} onclick={clearNoteFormat}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 20h16"/><path d="M8.4 16.6 3.9 12a1.6 1.6 0 0 1 0-2.2l7.2-7.2a1.6 1.6 0 0 1 2.2 0l4.4 4.4a1.6 1.6 0 0 1 0 2.2l-7 7z"/><path d="m5.6 10.4 7.9 7.9"/></svg>
                      </button>
                    </div>
                    <div class="toolbar-group">
                      <button type="button" title="Bullet list" onmousedown={keepEditorSelection} onclick={() => formatNote('insertUnorderedList')}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="9" y1="6" x2="20" y2="6"/><line x1="9" y1="12" x2="20" y2="12"/><line x1="9" y1="18" x2="20" y2="18"/><circle cx="4" cy="6" r="1.5"/><circle cx="4" cy="12" r="1.5"/><circle cx="4" cy="18" r="1.5"/></svg>
                      </button>
                      <button type="button" title="Numbered list" onmousedown={keepEditorSelection} onclick={() => formatNote('insertOrderedList')}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="10" y1="6" x2="21" y2="6"/><line x1="10" y1="12" x2="21" y2="12"/><line x1="10" y1="18" x2="21" y2="18"/><path d="M4 6h1v4"/><path d="M4 10h2"/><path d="M6 18H4c0-1 2-2 2-3s-1-1.5-2-1.5"/></svg>
                      </button>
                      <button type="button" class:active={noteFormat.checklist} aria-pressed={noteFormat.checklist} title="Checklist — apply or remove on the current line" onmousedown={keepEditorSelection} onclick={toggleChecklist}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><polyline points="9 11 12 14 22 4"/><path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"/></svg>
                      </button>
                    </div>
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
                      onclick={toggleChecklistAt}
                      onkeydown={continueChecklist}
                    >{@html noteHtml}</div>
                  {/key}
                  <div class="note-edit-footer">
                    <button type="button" class="footer-btn" onclick={() => { selectedNoteId = ''; }}>
                      <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
                      Close
                    </button>
                    <button type="button" class="footer-btn primary" onclick={() => void saveNoteDraft()}>
                      <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z"/><polyline points="17 21 17 13 7 13 7 21"/><polyline points="7 3 7 8 15 8"/></svg>
                      Save
                    </button>
                  </div>
                </div>
              {:else}
                <div class="note-list scrollable-list">
                  {#each filteredNotes as note (note.id)}
                    <div class="note-card">
                      <button class="note-card-body" type="button" onclick={() => editNote(note)}>
                        <span class="note-card-title">{note.title || 'Untitled'}</span>
                        <span class="note-card-preview">{noteSummary(note.content, 80)}</span>
                      </button>
                      <button class="icon-btn danger" type="button" title="Delete" onclick={() => void removeNote(note.id)}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14H6L5 6"/><path d="M10 11v6"/><path d="M14 11v6"/><path d="M9 6V4h6v2"/></svg>
                      </button>
                    </div>
                  {:else}
                    <p class="content-empty">
                      <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/></svg>
                      {noteSearch ? 'No notes match your search.' : 'No notes yet — click New note to create one.'}
                    </p>
                  {/each}
                </div>
              {/if}
            {/if}
          </div>

          <!-- ── Reminders ── -->
          <div class="content-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/>
                  <path d="M13.73 21a2 2 0 0 1-3.46 0"/>
                </svg>
                <h3>Reminders</h3>
                <span class="content-count" title={`${reminders.length} in total`}>{remainingReminders} left</span>
              </div>
              {#if keys}
                <div class="content-search">
                  <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                  <input type="search" spellcheck="false" autocomplete="off" placeholder="Search reminders…" bind:value={reminderSearch} />
                </div>
              {/if}
            </div>

            {#if !keys}
              <p class="content-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to read reminders.
              </p>
            {:else}
              <div class="reminder-add-row">
                <input
                  class="reminder-input"
                  placeholder="New reminder…"
                  bind:value={reminderTitle}
                  maxlength="200"
                  aria-label="Reminder title"
                />
                <input
                  class="reminder-when"
                  type="datetime-local"
                  bind:value={reminderWhen}
                  aria-label="Reminder time"
                />
                <button type="button" class="primary" onclick={() => void addReminder()}>Add</button>
              </div>

              <div class="reminder-list scrollable-list">
                {#each orderedReminders as reminder (reminder.id)}
                  <div class="reminder-item" class:reminder-done={reminder.completed}>
                    <button
                      type="button"
                      class="reminder-check"
                      title={reminder.completed ? 'Reopen' : 'Mark complete'}
                      onclick={() => void toggleReminder(reminder)}
                    >
                      {#if reminder.completed}
                        <svg viewBox="0 0 24 24" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>
                      {:else}
                        <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/></svg>
                      {/if}
                    </button>
                    <div class="reminder-body">
                      <span class="reminder-title">{reminder.title}</span>
                      <span class="reminder-due">{describeDue(reminder.dueAt)}</span>
                    </div>
                    <button class="icon-btn danger" type="button" title="Delete" onclick={() => void removeReminder(reminder.id)}>
                      <svg viewBox="0 0 24 24" aria-hidden="true"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14H6L5 6"/><path d="M10 11v6"/><path d="M14 11v6"/><path d="M9 6V4h6v2"/></svg>
                    </button>
                  </div>
                {:else}
                  <p class="content-empty">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>
                    {reminderSearch ? 'No reminders match your search.' : 'No reminders yet.'}
                  </p>
                {/each}
              </div>
            {/if}
          </div>

          <!-- ── Clipboard ── -->
          <div class="content-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true">
                  <path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/>
                  <rect x="8" y="2" width="8" height="4" rx="1"/>
                </svg>
                <h3>Clipboard</h3>
                <span class="content-count">{clipboardItems.length}</span>
              </div>
              {#if keys}
                <div class="content-section-controls">
                  <div class="content-search">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                    <input type="search" spellcheck="false" autocomplete="off" placeholder="Search clipboard…" bind:value={clipboardSearch} />
                  </div>
                  <label class="keep-control" for="clipboard-limit">
                    <span class="keep-label">Keep</span>
                    <input
                      id="clipboard-limit"
                      class="limit-input"
                      type="number"
                      min="1"
                      max="200"
                      step="1"
                      bind:value={clipLimitInput}
                      aria-label="Clipboard history size"
                    />
                  </label>
                  <button type="button" class="primary" disabled={!selected.online || busy} onclick={() => void applyClipboardLimit()}>
                    Apply
                  </button>
                </div>
              {/if}
            </div>

            {#if !keys}
              <p class="content-locked">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
                Unlock above to read clipboard history.
              </p>
            {:else}
              <div class="clipboard-list scrollable-list">
                {#each filteredClipboard as item (item.id)}
                  <div class="clipboard-item">
                    <div class="clipboard-body">
                      <span class="clipboard-text">{item.text.slice(0, 100)}{item.text.length > 100 ? '…' : ''}</span>
                      <span class="clipboard-meta">{describeDue(item.createdAt)}{item.source ? ` · ${item.source}` : ''}</span>
                    </div>
                    <div class="clipboard-actions">
                      <button type="button" class="icon-btn" title="Copy to browser clipboard" onclick={() => void copyText(item.text)}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
                      </button>
                      <button type="button" class="icon-btn" title="Send to PC" disabled={!selected.online || busy} onclick={() => void sendToPc(item.text)}>
                        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
                      </button>
                    </div>
                  </div>
                {:else}
                  <p class="content-empty">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>
                    {clipboardSearch ? 'No clipboard entries match your search.' : 'Nothing synced yet — clipboard rows appear while sync is on.'}
                  </p>
                {/each}
              </div>
            {/if}
          </div>

          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>
                <h3>Notifications</h3>
                <span class="content-count">{filteredNotifications.length}</span>
              </div>
              {#if keys}
                <div class="notif-controls">
                  <div class="notif-filters" role="group" aria-label="Filter notifications">
                    <button type="button" class="pill-btn" class:active={notifFilter === 'all'} onclick={() => (notifFilter = 'all')}>All</button>
                    <button type="button" class="pill-btn" class:active={notifFilter === 'unread'} onclick={() => (notifFilter = 'unread')}>Unread</button>
                    <button type="button" class="pill-btn" class:active={notifFilter === 'pinned'} onclick={() => (notifFilter = 'pinned')}>Pinned</button>
                  </div>
                  <input
                    type="search" spellcheck="false" autocomplete="off"
                    class="content-search"
                    placeholder="Search notifications…"
                    bind:value={notifSearch}
                    aria-label="Search notifications"
                  />
                </div>
              {/if}
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to read synced notifications.</p>
            {:else if filteredNotifications.length === 0}
              <p class="content-empty">
                <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>
                {notifSearch || notifFilter !== 'all' ? 'No notifications match this filter.' : 'No notifications synced yet. Turn on Notifications under Read-only mirrors on the PC.'}
              </p>
            {:else}
              <div class="clipboard-list scrollable-list">
                {#each filteredNotifications as n (n.id)}
                  <div class="clipboard-item notif-row" class:unread={!n.read}>
                    <div class="clipboard-body">
                      <div class="notif-head">
                        {#if !n.read}<span class="notif-dot" title="Unread"></span>{/if}
                        <span class="notif-title">{n.title || n.app}</span>
                        {#if n.pinned}<span class="notif-pin" title="Pinned">Pinned</span>{/if}
                        <span class="clipboard-meta">{n.app}{n.ts > 0 ? ` · ${describeSeen(n.ts, now)}` : ''}</span>
                      </div>
                      {#if n.detail}
                        <span class="notif-detail">{n.detail}</span>
                      {/if}
                    </div>
                    <div class="clipboard-actions">
                      <button
                        type="button"
                        class="icon-btn"
                        title="Copy notification text"
                        onclick={() => void copyText(n.detail ? `${n.title}\n${n.detail}` : n.title)}
                      >
                        <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
                      </button>
                    </div>
                  </div>
                {/each}
              </div>
            {/if}
          </div>

        </section>
          {/if}

          {#if section === 'pcinfo'}
        <section class="card content-grid">
          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
                <h3>PC info</h3>
                <span class="content-count">{pcInfo.sections.length} groups</span>
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock above to read PC info.</p>
            {:else if pcInfo.sections.length === 0}
              <p class="content-empty"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="3" width="20" height="14" rx="2"/></svg>No PC info has arrived yet. Turn on the PC Checker summary mirror on the PC.</p>
            {:else}
              <div class="pcinfo-grid">
                {#each pcInfo.sections as group (group.id)}
                  <div class="pcinfo-group">
                    <h4>{group.title}</h4>
                    <div class="pcinfo-rows scrollable-list">
                      {#each group.items as item, i (`${group.id}-${i}`)}
                        <div class="pcinfo-row"><span>{item.label}</span><span>{item.value}</span></div>
                      {/each}
                    </div>
                  </div>
                {/each}
              </div>
            {/if}
          </div>

          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 12h4l2-6 4 12 2-6h6"/></svg>
                <h3>Bandwidth</h3>
                <span class="content-count">{bandwidth.days.length} days</span>
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to read the bandwidth history.</p>
            {:else if bandwidth.days.length === 0}
              <p class="content-empty"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 12h4l2-6 4 12 2-6h6"/></svg>No bandwidth history has arrived yet. Turn on the app bandwidth mirror on the PC.</p>
            {:else}
              <div class="bandwidth-body scrollable-list">
                <div class="bandwidth-bars">
                  {#each bandwidth.days as day (day.day)}
                    <div class="bw-col" title={`${day.day}: ${formatBytes(day.down + day.up)}`}>
                      <div class="bw-bar" style={`height:${Math.max(2, Math.round(((day.down + day.up) / bandwidthMax) * 100))}%`}></div>
                      <span class="bw-label">{day.day.slice(5)}</span>
                    </div>
                  {/each}
                </div>
                {#if bandwidth.apps.length > 0}
                  <div class="sub-label">Today's busiest apps</div>
                  <div class="apps-list">
                    {#each bandwidth.apps as app, i (`${app.app}-${i}`)}
                      <div class="apps-row">
                        <div class="apps-info">
                          <span class="apps-name">{app.app}</span>
                          <span class="apps-detail">{formatBytes(app.down)} down · {formatBytes(app.up)} up</span>
                        </div>
                      </div>
                    {/each}
                  </div>
                {/if}
              </div>
            {/if}
          </div>
        </section>
          {/if}

          {#if section === 'apps'}
        <section class="card content-grid">

          <!-- Running apps -->
          <div class="content-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
                <h3>Running apps</h3>
                <span class="content-count">{runningApps.length}</span>
              </div>
              {#if keys && runningApps.length > 0}
                <div class="content-section-controls">
                  <div class="content-search">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                    <input type="search" spellcheck="false" autocomplete="off" placeholder="Search apps…" bind:value={runningAppsSearch} maxlength="100" aria-label="Search running apps" />
                  </div>
                  <select class="sort-select" bind:value={runningAppsSort}>
                    <option value="name">Sort by name</option>
                    <option value="exe">Sort by exe</option>
                  </select>
                </div>
              {/if}
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock above to read mirrors.</p>
            {:else}
              {#if filteredRunningApps.length > 50}
                <p class="list-note">Showing 50 of {filteredRunningApps.length} — search to narrow it down.</p>
              {/if}
              <div class="apps-list scrollable-list">
                {#each filteredRunningApps.slice(0, 50) as app, i (`${app.exe}-${i}`)}
                  <div class="apps-row fade-in">
                    <svg class="apps-icon" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/></svg>
                    <div class="apps-info">
                      <span class="apps-name">{app.name}</span>
                      <span class="apps-detail">{app.exe}</span>
                    </div>
                    <div class="window-actions">
                      <button
                        type="button"
                        class="menu-btn"
                        aria-haspopup="menu"
                        aria-expanded={appMenu?.app === app}
                        aria-label={`Window actions for ${app.name}`}
                        title="Window actions"
                        disabled={!selected.online || busy}
                        onclick={(event) => openAppMenu(event, app)}
                      >
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                          <circle cx="12" cy="5" r="1.7" />
                          <circle cx="12" cy="12" r="1.7" />
                          <circle cx="12" cy="19" r="1.7" />
                        </svg>
                      </button>
                    </div>
                  </div>
                {:else}
                  <p class="content-empty"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="3" width="20" height="14" rx="2"/></svg>{runningAppsSearch ? 'No matching apps.' : 'No running apps reported.'}</p>
                {/each}
              </div>
            {/if}

            {#if appMenu}
              <button
                type="button"
                class="menu-backdrop"
                aria-label="Close the window actions menu"
                onclick={() => (appMenu = null)}
              ></button>
              <div
                class="window-menu"
                role="menu"
                style={`top:${appMenu.top}px;left:${appMenu.left}px`}
              >
                <p class="window-menu-title" title={appMenu.app.name}>{appMenu.app.name}</p>
                {#each windowActions as action (action.id)}
                  <button
                    type="button"
                    role="menuitem"
                    class:danger={action.id === 'close'}
                    disabled={!selected.online || busy}
                    onclick={() => runWindowAction(appMenu?.app ?? null, action.id)}
                  >
                    {action.label}
                  </button>
                {/each}
              </div>
            {/if}
          </div>

          <!-- Protected apps -->
          <div class="content-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
                <h3>Protected apps</h3>
                <span class="content-count">{protectedApps.length}</span>
                {#if protectedMirror.enabled !== null}
                  <span class="state-chip" class:on={protectedMirror.enabled}>
                    {protectedMirror.enabled ? 'protection on' : 'protection off'}
                  </span>
                {/if}
              </div>
              {#if keys && protectedApps.length > 0}
                <div class="content-section-controls">
                  <div class="content-search">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                    <input type="search" spellcheck="false" autocomplete="off" placeholder="Search protected apps…" bind:value={protectedAppsSearch} maxlength="100" aria-label="Search protected apps" />
                  </div>
                  <select class="sort-select" bind:value={protectedAppsSort}>
                    <option value="name">Sort by name</option>
                    <option value="mode">Sort by mode</option>
                  </select>
                </div>
              {/if}
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to manage protected apps.</p>
            {:else}
              <div class="apps-add-row">
                <input class="apps-add-input" placeholder="App name to protect…" bind:value={protectedNameInput} maxlength="120" />
                <button type="button" class="footer-btn primary" disabled={!selected.online || busy} onclick={() => void addProtectedApp()}>Protect</button>
              </div>
              {#if protectedMirror.enabled === false}
                <p class="list-note">Protection is off on this PC. An app added here is saved on it, but it locks only once protection is turned on there.</p>
              {/if}
              {#if filteredProtectedApps.length > 50}
                <p class="list-note">Showing 50 of {filteredProtectedApps.length} — search to narrow it down.</p>
              {/if}
              <div class="apps-list scrollable-list">
                {#each filteredProtectedApps.slice(0, 50) as app, i (`${app.id}-${i}`)}
                  <div class="apps-row fade-in">
                    <svg class="apps-icon accent" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
                    <div class="apps-info">
                      <span class="apps-name">{app.name}</span>
                      <span class="apps-badge mode">{app.mode === 'limit' ? 'Limit' : 'Locked'}</span>
                    </div>
                    <div class="apps-actions">
                      <button type="button" class="footer-btn" disabled={!selected.online || busy || app.mode !== 'limit'} onclick={() => void send('protected.lock', { id: app.id })}>Lock</button>
                      <button type="button" class="footer-btn danger-text" disabled={!selected.online || busy} onclick={() => void send('protected.remove', { id: app.id })}>Remove</button>
                    </div>
                  </div>
                {:else}
                  <p class="content-empty"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>{protectedAppsSearch ? 'No matching apps.' : 'No protected apps.'}</p>
                {/each}
              </div>
            {/if}
          </div>

          <!-- Web filter -->
          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/><line x1="2" y1="12" x2="22" y2="12"/><path d="M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/></svg>
                <h3>Web filter</h3>
                <span class="content-count">{webLists.block.length} blocked · {webLists.allow.length} allowed</span>
                {#if webLists.enabled !== null}
                  <span class="state-chip" class:on={webLists.enabled}>
                    {webLists.enabled ? 'filter on' : 'filter off'}
                  </span>
                {/if}
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to manage web filter.</p>
            {:else}
              {#if webLists.enabled === false}
                <p class="list-note">The web filter is off on this PC. Domains added here are saved on it, but nothing is blocked until the filter is turned on there.</p>
              {/if}
              <div class="webfilter-cols">
                <div class="webfilter-col">
                  <div class="webfilter-col-header">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/><line x1="4.93" y1="4.93" x2="19.07" y2="19.07"/></svg>
                    <span>Blocked</span>
                  </div>
                  <div class="apps-add-row">
                    <input class="apps-add-input" placeholder="domain.com" bind:value={blockDomainInput} maxlength="253" />
                    <button type="button" class="footer-btn danger-text" disabled={!selected.online || busy} onclick={() => void blockDomain()}>Block</button>
                  </div>
                  {#if webLists.block.length > 0}
                    <div class="content-search list-search">
                      <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                      <input type="search" spellcheck="false" autocomplete="off" placeholder="Search blocked…" bind:value={webBlockSearch} maxlength="100" aria-label="Search blocked domains" />
                    </div>
                  {/if}
                  <div class="domain-list scrollable-list">
                    {#each filteredWebBlock.slice(0, 50) as domain, i (`block-${domain}-${i}`)}
                      <div class="domain-row fade-in">
                        <span class="domain-name">{domain}</span>
                        <button type="button" class="icon-btn" title="Unblock" disabled={!selected.online || busy} onclick={() => void send('web.block.remove', { domain })}>
                          <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
                        </button>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/></svg>{webBlockSearch ? 'No matching domains.' : 'Nothing blocked.'}</p>
                    {/each}
                  </div>
                  {#if filteredWebBlock.length > 50}
                    <p class="list-note after">Showing 50 of {filteredWebBlock.length} — search to narrow it down.</p>
                  {/if}
                </div>
                <div class="webfilter-col">
                  <div class="webfilter-col-header">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M22 11.08V12a10 10 0 1 1-5.93-9.14"/><polyline points="22 4 12 14.01 9 11.01"/></svg>
                    <span>Allowed</span>
                  </div>
                  <div class="apps-add-row">
                    <input class="apps-add-input" placeholder="domain.com" bind:value={allowDomainInput} maxlength="253" />
                    <button type="button" class="footer-btn primary" disabled={!selected.online || busy} onclick={() => void allowDomain()}>Allow</button>
                  </div>
                  {#if webLists.allow.length > 0}
                    <div class="content-search list-search">
                      <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                      <input type="search" spellcheck="false" autocomplete="off" placeholder="Search allowed…" bind:value={webAllowSearch} maxlength="100" aria-label="Search allowed domains" />
                    </div>
                  {/if}
                  <div class="domain-list scrollable-list">
                    {#each filteredWebAllow.slice(0, 50) as domain, i (`allow-${domain}-${i}`)}
                      <div class="domain-row fade-in">
                        <span class="domain-name">{domain}</span>
                        <button type="button" class="icon-btn" title="Stop allowing" disabled={!selected.online || busy} onclick={() => void send('web.allow.remove', { domain })}>
                          <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
                        </button>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M22 11.08V12a10 10 0 1 1-5.93-9.14"/></svg>{webAllowSearch ? 'No matching domains.' : 'Nothing allowed.'}</p>
                    {/each}
                  </div>
                  {#if filteredWebAllow.length > 50}
                    <p class="list-note after">Showing 50 of {filteredWebAllow.length} — search to narrow it down.</p>
                  {/if}
                </div>
              </div>
              {#if webLists.categories.length > 0}
                <div class="webfilter-categories">
                  <div class="webfilter-col-header">
                    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 6h16M4 12h8m-8 6h16"/></svg>
                    <span>Active categories</span>
                  </div>
                  <div class="category-chips">
                    {#each webLists.categories.slice(0, 20) as cat, i (`${cat}-${i}`)}
                      <div class="category-chip">
                        <span>{cat}</span>
                        <button type="button" class="chip-remove" title="Turn off" disabled={!selected.online || busy} onclick={() => void send('web.category.set', { id: cat, on: false })}>
                          <svg viewBox="0 0 24 24" aria-hidden="true"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
                        </button>
                      </div>
                    {/each}
                  </div>
                </div>
              {/if}
            {/if}
          </div>

          <!-- Network -->
          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="2" width="20" height="8" rx="2"/><rect x="2" y="14" width="20" height="8" rx="2"/><line x1="6" y1="6" x2="6.01" y2="6"/><line x1="6" y1="18" x2="6.01" y2="18"/></svg>
                <h3>Network</h3>
                <span class="content-count">{lanDevices.length} devices · {listeningPorts.length} ports</span>
                {#if lanMirror.enabled !== null}
                  <span class="state-chip" class:on={lanMirror.enabled}>
                    {lanMirror.enabled ? 'scanner on' : 'scanner off'}
                  </span>
                {/if}
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to read network data.</p>
            {:else}
              {#if lanMirror.enabled === false}
                <p class="list-note">The device scanner is off on this PC, so the list only shows devices found earlier. Turn it on there to keep it current.</p>
              {/if}
              <div class="two-col-grid">
                <div>
                  <div class="sub-label">Devices</div>
                  {#if lanDevices.length > 0}
                    <div class="panel-tools">
                      <div class="content-search list-search">
                        <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                        <input type="search" spellcheck="false" autocomplete="off" placeholder="Search devices…" bind:value={lanDevicesSearch} maxlength="100" aria-label="Search LAN devices" />
                      </div>
                      <select class="sort-select-sm" bind:value={lanDevicesSort} aria-label="Sort LAN devices">
                        <option value="name">Name</option>
                        <option value="ip">IP</option>
                        <option value="lastSeen">Recent</option>
                      </select>
                    </div>
                  {/if}
                  <div class="apps-list scrollable-list tall-list">
                    {#each filteredLanDevices.slice(0, 30) as device, i (`${device.mac || device.ip}-${i}`)}
                      <div class="apps-row fade-in device-row">
                        <svg class="apps-icon" viewBox="0 0 24 24" aria-hidden="true">
                          {#if device.type.toLowerCase().includes('phone')}
                            <rect x="7" y="2" width="10" height="20" rx="2"/><line x1="11" y1="18" x2="13" y2="18"/>
                          {:else if device.type.toLowerCase().includes('router')}
                            <rect x="2" y="14" width="20" height="8" rx="2"/><line x1="12" y1="14" x2="12" y2="9"/><path d="M8.5 6.5a5 5 0 0 1 7 0"/><path d="M5.5 3.5a9 9 0 0 1 13 0"/>
                          {:else}
                            <rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/>
                          {/if}
                        </svg>
                        <div class="apps-info">
                          <span class="apps-name">{device.name.trim() || device.ip}</span>
                          <span class="apps-detail device-detail">
                            {#if device.name.trim() && device.name.trim().toLowerCase() !== device.ip.trim().toLowerCase()}
                              <span class="ip-chip">{device.ip}</span>
                            {/if}
                            <span>{device.type}</span>
                            <span class="detail-sep" aria-hidden="true">·</span>
                            <span>last active {describeSeen(device.lastSeen)}</span>
                          </span>
                        </div>
                        <span class="device-status" class:online={device.online}>
                          <span class="dot" class:online={device.online} aria-hidden="true"></span>
                          {device.online ? 'Online' : 'Offline'}
                        </span>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="2" width="20" height="8" rx="2"/></svg>{lanDevicesSearch ? 'No matching devices.' : 'No scan yet.'}</p>
                    {/each}
                  </div>
                  <p class="list-note after device-counts">
                    <span class="count-online">
                      <span class="dot online" aria-hidden="true"></span>{lanOnlineCount} online
                    </span>
                    <span class="count-offline">
                      <span class="dot" aria-hidden="true"></span>{lanOfflineCount} offline
                    </span>
                    {#if filteredLanDevices.length > 30}
                      <span class="count-note">showing 30 of {filteredLanDevices.length}</span>
                    {/if}
                  </p>
                </div>
                <div>
                  <div class="sub-label">Ports</div>
                  {#if listeningPorts.length > 0}
                    <div class="panel-tools">
                      <div class="content-search list-search">
                        <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                        <input type="search" spellcheck="false" autocomplete="off" placeholder="Search ports…" bind:value={listeningPortsSearch} maxlength="100" aria-label="Search listening ports" />
                      </div>
                    </div>
                  {/if}
                  <div class="apps-list scrollable-list tall-list">
                    {#each filteredListeningPorts.slice(0, 30) as row, i (`${row.proto}-${row.port}-${i}`)}
                      <div class="apps-row fade-in port-row">
                        <span class="port-badge">
                          <span class="port-proto">{row.proto}</span>
                          <span class="port-number">{row.port}</span>
                        </span>
                        <div class="apps-info">
                          <span class="apps-name">{row.app}</span>
                          {#if row.scope}<span class="apps-detail">{describeScope(row.scope)}</span>{/if}
                        </div>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h14"/></svg>{listeningPortsSearch ? 'No matching ports.' : 'No ports reported.'}</p>
                    {/each}
                  </div>
                  {#if filteredListeningPorts.length > 30}
                    <p class="list-note after">Showing 30 of {filteredListeningPorts.length} — search to narrow it down.</p>
                  {/if}
                </div>
              </div>
            {/if}
          </div>

          <!-- Screen time -->
          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/></svg>
                <h3>Screen time</h3>
                {#if screenTime.enabled !== null}
                  <span class="state-chip" class:on={screenTime.enabled}>
                    {screenTime.enabled ? 'tracking on' : 'tracking off'}
                  </span>
                {/if}
                {#if screenTime.apps.length > 0}
                  <span class="content-count">{screenTime.from} – {screenTime.to} · {screenTime.unlocks} unlocks</span>
                {/if}
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to read screen time.</p>
            {:else}
              {#if screenTime.enabled === false}
                <p class="list-note">Screen time tracking is off on this PC, so nothing new is recorded. The list shows what was measured before it was turned off.</p>
              {/if}
              <div class="two-col-grid screen-time-cols">
                <div>
                  <div class="sub-label">Apps</div>
                  {#if screenTime.apps.length > 0}
                    <div class="panel-tools">
                      <div class="content-search list-search">
                        <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                        <input type="search" spellcheck="false" autocomplete="off" placeholder="Search apps…" bind:value={screenTimeSearch} maxlength="100" aria-label="Search screen time apps" />
                      </div>
                      <select class="sort-select-sm" bind:value={screenTimeSort} aria-label="Sort by app or duration">
                        <option value="duration">Duration</option>
                        <option value="app">Name</option>
                      </select>
                    </div>
                  {/if}
                  <div class="apps-list scrollable-list">
                    {#each filteredScreenTime.slice(0, 30) as row, i (`${row.app}-${i}`)}
                      <div class="apps-row fade-in">
                        <svg class="apps-icon" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/></svg>
                        <span class="apps-name">{row.app}</span>
                        <span class="apps-badge">{describeDuration(row.seconds)}</span>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/></svg>{screenTimeSearch ? 'No matching apps.' : 'Nothing recorded in the last week.'}</p>
                    {/each}
                  </div>
                  {#if filteredScreenTime.length > 30}
                    <p class="list-note after">Showing 30 of {filteredScreenTime.length} — search to narrow it down.</p>
                  {/if}
                </div>
                <div>
                  <div class="sub-label">Daily usage</div>
                  <div class="apps-list scrollable-list">
                    {#each recentUsageDays as row, i (`${row.day}-${i}`)}
                      <div class="apps-row">
                        <span class="apps-name">{row.day}</span>
                        <span class="apps-badge">{describeDuration(row.seconds)}</span>
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/></svg>No usage data.</p>
                    {/each}
                  </div>
                </div>
              </div>
            {/if}
          </div>

          <!-- Storage & Wi-Fi -->
          <div class="content-section wide-section">
            <div class="content-section-header">
              <div class="content-section-title">
                <svg viewBox="0 0 24 24" aria-hidden="true"><ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M21 12c0 1.66-4 3-9 3s-9-1.34-9-3"/><path d="M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5"/></svg>
                <h3>Storage & Wi-Fi</h3>
                <span class="content-count">{drives.length} drives · {savedWifi.length} networks</span>
              </div>
            </div>
            {#if !keys}
              <p class="content-locked"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>Unlock to read storage and Wi-Fi.</p>
            {:else}
              <div class="two-col-grid">
                <div>
                  <div class="sub-label">BitLocker drives</div>
                  {#if drives.length > 0}
                    <div class="content-search list-search">
                      <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                      <input type="search" spellcheck="false" autocomplete="off" placeholder="Search drives…" bind:value={drivesSearch} maxlength="100" aria-label="Search drives" />
                    </div>
                  {/if}
                  <div class="apps-list scrollable-list">
                    {#each filteredDrives as drive, i (`${drive.letter}-${i}`)}
                      <div class="apps-row vertical fade-in drive-row">
                        <div class="apps-row-inline">
                          <span class="drive-badge" aria-hidden="true">{driveLetter(drive)}</span>
                          <div class="apps-info">
                            <span class="apps-name drive-name">{driveName(drive)}</span>
                            <span class="apps-detail">{drive.status} · {drive.protection} · {drive.percent}%</span>
                          </div>
                          <div class="apps-actions">
                            {#if drive.status.toLowerCase() === 'locked'}
                              <button type="button" class="footer-btn" disabled={!selected.online || busy} onclick={() => (unlockDriveLetter = drive.letter)}>Unlock…</button>
                            {:else}
                              <button type="button" class="footer-btn" disabled={!selected.online || busy} onclick={() => void lockDrive(drive.letter)}>Lock</button>
                            {/if}
                          </div>
                        </div>
                        {#if unlockDriveLetter === drive.letter}
                          <div class="drive-unlock-row">
                            <input type="password" placeholder="Drive password…" bind:value={drivePassword} autocomplete="off" maxlength="256" />
                            <button type="button" class="footer-btn primary" disabled={!selected.online || busy} onclick={() => void unlockDrive()}>Unlock</button>
                            <button type="button" class="footer-btn" onclick={() => { unlockDriveLetter = ''; drivePassword = ''; }}>Cancel</button>
                          </div>
                        {/if}
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2"/></svg>{drivesSearch ? 'No matching drives.' : 'No drives reported.'}</p>
                    {/each}
                  </div>
                </div>
                <div>
                  <div class="sub-label">Saved Wi-Fi</div>
                  {#if savedWifi.length > 0}
                    <div class="content-search list-search">
                      <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                      <input type="search" spellcheck="false" autocomplete="off" placeholder="Search networks…" bind:value={savedWifiSearch} maxlength="100" aria-label="Search saved Wi-Fi networks" />
                    </div>
                  {/if}
                  {#if wifiReadError}
                    <p class="wifi-read-note">{wifiReadError.ssid}: {wifiReadError.message}</p>
                  {/if}
                  <div class="apps-list scrollable-list">
                    {#each filteredSavedWifi as network, i (`${network.ssid}-${i}`)}
                      <div class="apps-row fade-in">
                        <svg class="apps-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12.55a11 11 0 0 1 14.08 0"/><path d="M1.42 9a16 16 0 0 1 21.16 0"/><path d="M8.53 16.11a6 6 0 0 1 6.95 0"/><line x1="12" y1="20" x2="12.01" y2="20"/></svg>
                        <span class="apps-name">{network.ssid}</span>
                        {#if revealed && revealed.ssid === network.ssid && revealed.until > now}
                          <div class="wifi-reveal">
                            <span class="apps-badge mono">{revealed.password}</span>
                            <button type="button" class="footer-btn" onclick={() => void navigator.clipboard.writeText(revealed?.password ?? '')}>Copy</button>
                            <span class="apps-detail">hides in {Math.max(0, Math.ceil((revealed.until - now) / 1000))}s</span>
                          </div>
                        {:else}
                          <button type="button" class="footer-btn wifi-password-btn" disabled={!selected.online || busy || !keys || isWifiReading(network.ssid)} onclick={() => void requestWifiPassword(network.ssid)}>
                            {isWifiReading(network.ssid) ? 'Reading…' : 'Password'}
                          </button>
                        {/if}
                      </div>
                    {:else}
                      <p class="content-empty compact"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12.55a11 11 0 0 1 14.08 0"/></svg>{savedWifiSearch
                        ? 'No matching networks.'
                        : 'No saved Wi-Fi. Turn on Wi-Fi password requests and the Wi-Fi mirror in Sync settings on the PC.'}</p>
                    {/each}
                  </div>
                </div>
              </div>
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
          <p class="lede">
            {viewingOther
              ? 'Browsers that opened this user dashboard and the command audit.'
              : 'Browsers that opened this dashboard, the command audit and your cloud data.'}
          </p>
        </div>
        <div class="page-head-meta">
          <span class="presence-chip">
            {activeWebSessions.length} browsers · {auditRows.length} audit rows
          </span>
        </div>
      </div>
      <section class="card security">
        {#if securityNote}<p class="notice">{securityNote}</p>{/if}

        <div class="account-grid">
          {#if !viewingOther}
          <div class="panel account-panel">
            <div class="account-panel-head">
              <span class="account-panel-title">
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M18 8a6 6 0 1 0-12 0c0 7-3 8-3 8h18s-3-1-3-8"/><path d="M10.3 21a2 2 0 0 0 3.4 0"/></svg>
                Alerts in this browser
              </span>
              <span class="count">{pushEnabled ? 'on' : 'off'}</span>
            </div>
            <p class="hint">
              One notification per finished command, sent by the <code>notifyCommandResult</code> Cloud
              Function while no dashboard tab is watching. The subscription signs out with this browser and
              can be removed here at any time.
            </p>
            {#if !pushKey}
              <p class="hint">
                Alerts are not set up in this build. Add <code>VITE_WEB_PUSH_PUBLIC_KEY</code> to the
                web env file and rebuild.
              </p>
            {:else if !pushSupported}
              <p class="hint">This browser does not support Web Push.</p>
            {:else}
              <div class="panel-actions">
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
              {#if pushNote}<p class="hint">{pushNote}</p>{/if}
            {/if}
          </div>
          {/if}

          <div class="panel account-panel">
            <div class="account-panel-head">
              <span class="account-panel-title">
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="14" rx="2"/><path d="M8 21h8"/><path d="M12 18v3"/></svg>
                Browsers
              </span>
              <span class="count">{activeWebSessions.length}</span>
            </div>
            <p class="hint">
              Each tab adds itself once and refreshes while it stays open. Signing out other browsers marks
              their rows, hides them from this list and revokes their refresh tokens; removing a row only
              tidies the list, so change the account password if a browser is not yours.
            </p>
            <div class="apps-list scrollable-list">
              {#each activeWebSessions as session (session.id)}
                <div class="apps-row fade-in">
                  <div class="apps-info">
                    <span class="apps-name">
                      {describeBrowser(session.ua)}
                      {#if session.id === webSessionId}<span class="pill">this browser</span>{/if}
                    </span>
                    <span class="apps-detail">
                      {session.id.slice(0, 8)} · seen {describeSeen(session.lastSeen)}
                    </span>
                  </div>
                  {#if !viewingOther}
                    <button
                      type="button"
                      class="footer-btn"
                      disabled={busy}
                      onclick={() => void forgetSession(session.id)}
                    >
                      Forget
                    </button>
                  {/if}
                </div>
              {:else}
                <p class="content-empty compact">No browser has recorded itself yet.</p>
              {/each}
            </div>
            {#if webSessions.length > activeWebSessions.length}
              <p class="hint">
                {webSessions.length - activeWebSessions.length} signed-out
                {webSessions.length - activeWebSessions.length === 1 ? 'browser is' : 'browsers are'} kept as
                history and cleaned up after a week.
              </p>
            {/if}
            {#if !viewingOther}
              <div class="panel-actions">
                <button
                  type="button"
                  disabled={busy || activeWebSessions.filter((session) => session.id !== webSessionId).length === 0}
                  onclick={() => void signOutOtherBrowsers()}
                >
                  Sign out other browsers
                </button>
              </div>
            {/if}
          </div>

          <div class="panel account-panel">
            <div class="account-panel-head">
              <span class="account-panel-title">
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M9 5h6M9 12h6M9 19h6"/><path d="M5 3h14v18H5z"/></svg>
                Command audit
              </span>
              <span class="count">{selected ? `${selected.name} · newest first` : 'pick a PC'}</span>
            </div>
            {#if !selected}
              <p class="hint">Select a PC above to read the commands it accepted, refused or let expire.</p>
            {:else}
              <p class="hint">
                Metadata only: the time, command, tier, result and web session. Payloads and content are never
                part of the trail.
              </p>
              <div class="audit-list">
                {#each auditRows.slice(0, 20) as row (row.id)}
                  <div class="audit-row">
                    <span class="pill">{row.type}</span>
                    <span class="field">T{row.tier}</span>
                    <span class="muted">{describeAuditStatus(row.status)}</span>
                    <span class="audit-time">{describeSeen(row.at)}</span>
                  </div>
                {:else}
                  <p class="content-empty compact">No command has been recorded on this PC yet.</p>
                {/each}
              </div>
              {#if auditRows.length > 0}
                <div class="panel-actions">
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

          {#if !viewingOther}
          <div class="panel account-panel">
            <div class="account-panel-head">
              <span class="account-panel-title">
                <svg class="panel-icon" viewBox="0 0 24 24" aria-hidden="true"><ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M21 12c0 1.66-4 3-9 3s-9-1.34-9-3"/><path d="M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5"/></svg>
                Your cloud data
              </span>
              <span class="count">export · delete</span>
            </div>
            <p class="hint">
              Export downloads the account subtree as JSON. Encrypted values stay encrypted; only the Sync
              passphrase on a linked PC opens them.
            </p>
            <div class="panel-actions">
              <button type="button" disabled={busy} onclick={() => void exportData()}>Export my data</button>
            </div>

            <div class="danger-block">
              <span class="danger-title">Delete cloud data</span>
              <p class="hint">
                Removes every linked PC, mirror, note, reminder, clipboard row, audit row and key slot from
                this account. The PCs keep their local data and stop syncing.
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
            </div>

            <div class="danger-block">
              <span class="danger-title">Delete account</span>
              <p class="hint">
                Also removes the sign-in itself. Firebase needs a recent sign-in for that; sign in again and
                retry if it refuses.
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
          </div>
          {/if}
        </div>
      </section>
      {/if}
    {/if}

  </main>

  <footer class="foot">
    <span>AppLock Sync · no analytics, no third-party scripts</span>
    <span>Owner-only database rules · email verified · AES-256-GCM content</span>
  </footer>

  {#if message || error || acknowledgements.length > 0}
    <div class="toast-stack" aria-live="polite">
      {#if error}
        <div class="toast toast-error" role="alert">
          <svg class="toast-icon" viewBox="0 0 20 20" aria-hidden="true">
            <circle cx="10" cy="10" r="8" />
            <path d="M10 5.8v4.6" />
            <path d="M10 13.6v.1" />
          </svg>
          <span>{error}</span>
          <button type="button" class="toast-close" aria-label="Dismiss" onclick={() => (error = '')}>×</button>
        </div>
      {/if}
      {#each acknowledgements as ack (ack.id)}
        <div class="toast" class:toast-error={ack.kind === 'error'} role="status">
          <svg class="toast-icon" viewBox="0 0 20 20" aria-hidden="true">
            <circle cx="10" cy="10" r="8" />
            {#if ack.kind === 'error'}
              <path d="M10 5.8v4.6" />
              <path d="M10 13.6v.1" />
            {:else}
              <path d="M6.4 10.4l2.4 2.4 4.8-5" />
            {/if}
          </svg>
          <span><strong>{ack.title}</strong> — {ack.text}</span>
          <button
            type="button"
            class="toast-close"
            aria-label="Dismiss"
            onclick={() => (acknowledgements = acknowledgements.filter((item) => item.id !== ack.id))}
          >×</button>
        </div>
      {/each}
      {#if message}
        <div class="toast" role="status">
          <svg class="toast-icon" viewBox="0 0 20 20" aria-hidden="true">
            <circle cx="10" cy="10" r="8" />
            <path d="M6.4 10.4l2.4 2.4 4.8-5" />
          </svg>
          <span>{message}</span>
          <button type="button" class="toast-close" aria-label="Dismiss" onclick={() => (message = '')}>×</button>
        </div>
      {/if}
    </div>
  {/if}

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
    grid-template-rows: 1fr auto;
    grid-template-areas:
      'nav main'
      'footer footer';
    column-gap: 24px;
    row-gap: 18px;
  }

  .shell.with-nav main {
    grid-area: main;
  }

  .shell.with-nav .foot {
    grid-area: footer;
  }

  .sidenav {
    grid-area: nav;
    /* Stays in view below the sticky header while the main content scrolls. */
    position: sticky;
    top: 76px;
    align-self: start;
    max-height: calc(100dvh - 96px);
    overflow-y: auto;
    scrollbar-width: thin;
    display: flex;
    flex-direction: column;
    gap: 12px;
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
    display: flex;
    align-items: center;
    gap: 6px;
    width: 100%;
    padding: 2px 8px 6px;
    border: 0;
    border-radius: 8px;
    background: transparent;
    font-family: inherit;
    font-size: 13.5px;
    font-weight: 700;
    text-transform: uppercase;
    letter-spacing: 0.04em;
    color: var(--text);
    text-align: left;
    user-select: none;
  }

  .device-picker + .nav-group,
  .nav-group + .nav-group {
    padding-top: 10px;
    border-top: 1px solid var(--border);
  }

  .nav-toggle {
    cursor: pointer;
    transition: color 0.15s ease;
  }

  .nav-toggle:hover {
    color: var(--text);
  }

  .nav-chevron {
    width: 12px;
    height: 12px;
    margin-left: auto;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
    opacity: 0.7;
    transition: transform 0.15s ease;
  }

  .nav-toggle[aria-expanded='false'] .nav-chevron {
    transform: rotate(-90deg);
  }

  .nav-toggle[aria-expanded='false'] {
    padding-bottom: 2px;
  }

  .device-picker select {
    font: inherit;
    font-size: 13px;
    max-width: 100%;
    padding: 8px 28px 8px 12px;
    border-radius: 9px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
  }

  .device-picker .presence {
    padding: 4px 8px 0;
  }

  .nav-group .nav-item {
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

  .nav-group .nav-item:hover:not(:disabled) {
    background: var(--surface-hover);
    color: var(--text);
  }

  .nav-group .nav-item.active {
    background: var(--accent-soft);
    color: var(--accent-strong);
    font-weight: 600;
  }

  .nav-group .nav-item:disabled {
    opacity: 0.45;
    cursor: default;
  }

  .nav-count {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    min-width: 20px;
    height: 20px;
    padding: 0 6px;
    border-radius: 10px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    font-size: 11px;
    font-weight: 600;
    color: var(--text-muted);
    line-height: 1;
  }

  .nav-group .nav-item.active .nav-count {
    background: color-mix(in srgb, var(--accent) 18%, var(--surface));
    border-color: color-mix(in srgb, var(--accent) 35%, var(--border));
    color: var(--accent-strong);
  }

  .topbar-sticky {
    position: sticky;
    top: 0;
    z-index: 50;
    backdrop-filter: blur(14px);
    -webkit-backdrop-filter: blur(14px);
  }

  .topbar-sticky .topbar {
    max-width: 1280px;
    margin: 0 auto;
    padding: 14px clamp(16px, 3vw, 40px);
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

  .topbar-status {
    display: inline-flex;
    align-items: center;
    gap: 7px;
    min-width: 0;
    max-width: 280px;
    padding: 6px 12px;
    border: 1px solid var(--border);
    border-radius: 999px;
    background: var(--surface);
    font-size: 12px;
    white-space: nowrap;
    animation: fadeIn 0.2s ease;
  }

  .topbar-status .dot {
    width: 7px;
    height: 7px;
  }

  .topbar-status .dot.online {
    box-shadow: 0 0 0 3px color-mix(in srgb, #2fbf71 22%, transparent);
  }

  .topbar-status-name {
    max-width: 130px;
    overflow: hidden;
    text-overflow: ellipsis;
    font-weight: 600;
    color: var(--text);
  }

  .topbar-status-label {
    color: var(--text-muted);
  }

  .topbar-status.online .topbar-status-label {
    color: color-mix(in srgb, #2fbf71 70%, var(--text));
    font-weight: 600;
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

  .account-unlock {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 10px 0;
    border-top: 1px solid var(--border);
    border-bottom: 1px solid var(--border);
  }

  .account-unlock .field {
    margin: 0;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .account-unlock .password-input-wrapper {
    position: relative;
    width: 100%;
  }

  .account-unlock .password-input-wrapper input {
    width: 100%;
    min-width: 0;
    padding: 10px 44px 10px 12px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    font: inherit;
    font-size: 13px;
    color: var(--text);
    transition: border-color 150ms ease, background 150ms ease;
  }

  .account-unlock .password-input-wrapper input:focus {
    outline: none;
    border-color: var(--accent);
    background: var(--surface);
  }

  .account-unlock .password-toggle {
    position: absolute;
    right: 4px;
    top: 50%;
    transform: translateY(-50%);
  }

  .account-unlock .password-toggle svg {
    width: 18px;
    height: 18px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .account-unlock button.primary {
    width: 100%;
  }

  .account-unlock-state {
    margin: 0;
    font-size: 12px;
    line-height: 1.45;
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

  .account-card.admin-card {
    width: min(340px, calc(100vw - 24px));
    max-width: min(360px, calc(100vw - 24px));
  }

  .account-admin {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding-top: 10px;
    border-top: 1px solid var(--border);
  }

  .account-admin-title {
    margin: 0;
    font-size: 10.5px;
    text-transform: uppercase;
    letter-spacing: 0.12em;
    color: var(--text-muted);
  }

  .account-admin .field {
    margin: 0;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .admin-open-form {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }

  .admin-open-row {
    display: flex;
    gap: 6px;
  }

  .admin-open-row input {
    flex: 1;
    min-width: 0;
    padding: 8px 10px;
    border-radius: 9px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
    font: inherit;
    font-size: 12.5px;
  }

  .admin-open-row button {
    flex: none;
  }

  .admin-user-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    font-size: 11.5px;
    color: var(--text-muted);
  }

  .admin-user-list {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 4px;
    max-height: 190px;
    overflow-y: auto;
  }

  .admin-user-btn {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    width: 100%;
    padding: 6px 8px;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: var(--surface-2);
    color: var(--text);
    font-size: 11.5px;
    text-align: left;
    cursor: pointer;
  }

  .admin-user-btn:hover {
    border-color: var(--accent);
    color: var(--accent-strong);
  }

  .admin-uid {
    font-family: var(--mono);
    overflow-wrap: anywhere;
  }

  .admin-view-label {
    flex: none;
    color: var(--text-muted);
  }

  .admin-view-banner {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px 14px;
    flex-wrap: wrap;
    padding: 10px 14px;
    border: 1px solid color-mix(in srgb, var(--accent) 45%, var(--border));
    border-radius: 12px;
    background: var(--accent-soft);
    font-size: 13px;
  }

  .theme-switch {
    display: inline-flex;
    align-items: center;
    padding: 3px;
    gap: 2px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    -webkit-user-select: none;
    user-select: none;
    -webkit-tap-highlight-color: transparent;
    /* Animate the border highlight only; width is natural */
    transition: border-color 0.2s ease;
    /* Clip the fade during swap */
    overflow: hidden;
  }

  .theme-switch.expanded {
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  /* Collapsed: single icon button — same 28px as account avatar */
  .theme-compact {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    padding: 0;
    border: 0;
    background: var(--surface-2);
    color: var(--text-muted);
    border-radius: 999px;
    cursor: pointer;
    transition: background 0.15s ease, color 0.15s ease;
    touch-action: manipulation;
    -webkit-tap-highlight-color: transparent;
    animation: themeFadeIn 0.15s ease both;
  }

  .theme-compact:hover {
    background: var(--surface-hover);
    color: var(--text);
  }

  .theme-compact:active {
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  /* Expanded: each option pill — 28px height to match */
  .theme-option {
    display: flex;
    align-items: center;
    gap: 5px;
    height: 28px;
    padding: 0 11px;
    border: 0;
    background: transparent;
    color: var(--text-muted);
    font: inherit;
    font-size: 12px;
    border-radius: 999px;
    cursor: pointer;
    white-space: nowrap;
    transition: background 0.15s ease, color 0.15s ease;
    touch-action: manipulation;
    -webkit-tap-highlight-color: transparent;
    animation: themeFadeIn 0.15s ease both;
  }

  /* Stagger each option slightly */
  .theme-option:nth-child(2) { animation-delay: 0.03s; }
  .theme-option:nth-child(3) { animation-delay: 0.06s; }

  @keyframes themeFadeIn {
    from { opacity: 0; }
    to   { opacity: 1; }
  }

  .theme-option:hover {
    color: var(--text);
    background: var(--surface-hover);
  }

  .theme-option:active {
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  .theme-option.active {
    background: var(--accent-soft);
    color: var(--accent-strong);
    font-weight: 600;
  }

  .theme-icon {
    font-size: 13px;
    line-height: 1;
    flex-shrink: 0;
  }

  .theme-compact .theme-icon {
    font-size: 14px;
  }

  .theme-label {
    font-size: 12px;
  }

  /* Touch devices: keep same visual height */
  @media (hover: none) and (pointer: coarse) {
    .theme-option {
      padding: 0 13px;
    }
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

  /* Chips that close out a page head keep their own row on the right. */
  .page-head-meta {
    display: flex;
    align-items: center;
    justify-content: flex-end;
    flex-wrap: wrap;
    gap: 8px;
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

  .auth-error,
  .auth-success {
    display: flex;
    align-items: flex-start;
    gap: 10px;
    padding: 12px 14px;
    border-radius: 10px;
    font-size: 13px;
    line-height: 1.5;
    animation: slideDown 0.3s ease;
  }

  .auth-error {
    background: color-mix(in srgb, #d64545 10%, var(--surface));
    border: 1px solid color-mix(in srgb, #d64545 38%, var(--border));
    color: color-mix(in srgb, #d64545 55%, var(--text));
  }

  .auth-success {
    background: color-mix(in srgb, #2fbf71 10%, var(--surface));
    border: 1px solid color-mix(in srgb, #2fbf71 38%, var(--border));
    color: color-mix(in srgb, #2fbf71 60%, var(--text));
  }

  .auth-error svg,
  .auth-success svg {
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

  .form-field {
    display: flex;
    flex-direction: column;
    gap: 6px;
    animation: fadeInUp 0.3s ease;
  }

  @keyframes fadeInUp {
    from {
      opacity: 0;
      transform: translateY(10px);
    }
    to {
      opacity: 1;
      transform: translateY(0);
    }
  }

  .field-error {
    font-size: 11.5px;
    color: #d64545;
    margin-top: -2px;
    padding-left: 2px;
  }

  .input-error {
    border-color: #d64545 !important;
  }

  .input-error:focus-visible {
    outline-color: #d64545 !important;
  }

  .auth-form input {
    width: 100%;
  }

  .auth-form .password-input-wrapper {
    position: relative;
    display: flex;
    align-items: center;
    width: 100%;
  }

  .auth-form .password-input-wrapper input {
    width: 100%;
    padding: 10px 45px 10px 12px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
    transition: border-color 150ms ease, background 150ms ease;
  }

  .auth-form .password-input-wrapper input:focus {
    outline: none;
    border-color: var(--accent);
    background: var(--surface);
  }

  .auth-form .password-toggle {
    position: absolute;
    right: 8px;
    display: flex;
    align-items: center;
    justify-content: center;
    width: 32px;
    height: 32px;
    padding: 0;
    border: none;
    border-radius: 6px;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    transition: background 0.15s ease, color 0.15s ease;
  }

  .auth-form .password-toggle:hover {
    background: var(--surface-hover);
    color: var(--text);
  }

  .auth-form .password-toggle:disabled {
    opacity: 0.5;
    cursor: not-allowed;
  }

  .auth-form .password-toggle:focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 1px;
  }

  .auth-form .password-toggle svg {
    width: 18px;
    height: 18px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .password-strength {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-top: 6px;
  }

  .strength-bars {
    display: flex;
    gap: 4px;
    flex: 1;
  }

  .strength-bar {
    height: 4px;
    flex: 1;
    border-radius: 2px;
    background: var(--border);
    transition: background-color 0.3s ease;
  }

  .strength-bar.active {
    animation: strengthGrow 0.3s ease;
  }

  @keyframes strengthGrow {
    from {
      transform: scaleX(0);
    }
    to {
      transform: scaleX(1);
    }
  }

  .strength-label {
    font-size: 11px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.05em;
    min-width: 50px;
    text-align: right;
  }

  .password-requirements {
    display: flex;
    flex-direction: column;
    gap: 4px;
    margin-top: 8px;
    padding: 10px 12px;
    background: var(--surface-2);
    border-radius: 8px;
    border: 1px solid var(--border);
  }

  .password-requirements span {
    font-size: 11.5px;
    color: var(--text-muted);
    display: flex;
    align-items: center;
    gap: 6px;
    transition: color 0.2s ease;
  }

  .password-requirements span.met {
    color: #2fbf71;
    font-weight: 500;
  }

  .password-requirements span::before {
    content: '';
    display: inline-block;
    width: 4px;
    height: 4px;
    border-radius: 50%;
    background: currentColor;
    flex-shrink: 0;
  }

  .remember-me {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-top: 4px;
    cursor: pointer;
    user-select: none;
  }

  .remember-me input[type="checkbox"] {
    width: 16px;
    height: 16px;
    margin: 0;
    cursor: pointer;
    accent-color: var(--accent);
  }

  .remember-me span {
    font-size: 13px;
    color: var(--text);
  }

  .remember-me input:disabled {
    opacity: 0.5;
    cursor: not-allowed;
  }

  .auth-submit {
    margin-top: 16px;
    padding: 11px 16px;
    font-size: 14px;
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 8px;
  }

  .spinner {
    display: inline-block;
    width: 14px;
    height: 14px;
    border: 2px solid rgba(255, 255, 255, 0.3);
    border-top-color: white;
    border-radius: 50%;
    animation: spin 0.6s linear infinite;
  }

  .spinner-social {
    display: inline-block;
    width: 16px;
    height: 16px;
    border: 2px solid var(--border);
    border-top-color: var(--accent);
    border-radius: 50%;
    animation: spin 0.6s linear infinite;
  }

  @keyframes spin {
    to {
      transform: rotate(360deg);
    }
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
    font-weight: 500;
    white-space: nowrap;
  }

  .auth-links .link:hover:not(:disabled) {
    text-decoration: underline;
  }

  .auth-sep {
    color: var(--text-muted);
  }

  .auth-panel .divider {
    max-width: none;
    margin: 2px 0;
  }

  .social-login {
    display: flex;
    flex-direction: column;
    gap: 10px;
  }

  .social-btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    gap: 10px;
    padding: 11px 16px;
    font-size: 13.5px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
    cursor: pointer;
    transition: all 0.2s ease;
    font-weight: 500;
  }

  .social-btn:hover:not(:disabled) {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
    transform: translateY(-1px);
    box-shadow: 0 4px 12px rgba(0, 0, 0, 0.1);
  }

  .social-btn:active:not(:disabled) {
    transform: translateY(0);
  }

  .social-btn:disabled {
    opacity: 0.6;
    cursor: not-allowed;
  }

  .social-icon {
    width: 18px;
    height: 18px;
    flex: none;
  }

  .google-btn:hover:not(:disabled) {
    border-color: #4285F4;
    box-shadow: 0 4px 12px rgba(66, 133, 244, 0.2);
  }

  .github-btn {
    color: var(--text);
  }

  .github-btn:hover:not(:disabled) {
    border-color: #333;
    box-shadow: 0 4px 12px rgba(51, 51, 51, 0.2);
  }

  .microsoft-btn:hover:not(:disabled) {
    border-color: #00a4ef;
    box-shadow: 0 4px 12px rgba(0, 164, 239, 0.2);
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

  @media (max-width: 520px) {
    .auth-panel {
      padding: 20px 18px;
    }

    .password-requirements {
      padding: 8px 10px;
    }

    .password-requirements span {
      font-size: 10.5px;
    }

    .social-login {
      gap: 8px;
    }

    .social-btn {
      padding: 10px 14px;
      font-size: 13px;
    }

    .strength-label {
      min-width: 45px;
      font-size: 10px;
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

  /* Custom track and thumb: the fill has to end where the thumb is, not before it. */
  .slider {
    -webkit-appearance: none;
    appearance: none;
    height: 20px;
    padding: 0;
    border: 0;
    border-radius: 0;
    background: transparent;
    cursor: pointer;
  }

  .slider::-webkit-slider-runnable-track {
    height: 6px;
    border-radius: 999px;
    background: linear-gradient(
      to right,
      var(--accent) 0 var(--p, 0%),
      var(--border) var(--p, 0%) 100%
    );
  }

  .slider::-webkit-slider-thumb {
    -webkit-appearance: none;
    appearance: none;
    width: 15px;
    height: 15px;
    margin-top: -4.5px;
    border-radius: 50%;
    border: 2px solid var(--surface-2);
    background: var(--accent);
    box-shadow: 0 1px 3px rgba(0, 0, 0, 0.25);
  }

  .slider::-moz-range-track {
    height: 6px;
    border-radius: 999px;
    background: var(--border);
  }

  .slider::-moz-range-progress {
    height: 6px;
    border-radius: 999px;
    background: var(--accent);
  }

  .slider::-moz-range-thumb {
    width: 11px;
    height: 11px;
    border-radius: 50%;
    border: 2px solid var(--surface-2);
    background: var(--accent);
  }

  .volume-row .slider {
    flex: 1 1 160px;
    min-width: 120px;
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
    align-items: flex-start;
    gap: 7px;
    margin: 0 0 4px;
  }

  .note-editor :global(.check-mark) {
    flex: none;
    font-family: inherit;
    font-size: 1em;
    line-height: inherit;
    cursor: pointer;
    user-select: none;
  }

  .note-editor :global(.check.done) {
    opacity: 0.7;
    text-decoration: line-through;
  }

  .note-editor :global(mark) {
    color: #111;
    border-radius: 2px;
  }

  /* ── Content page ── */

  .content-grid {
    display: flex;
    flex-direction: column;
    gap: 16px;
    padding: 20px;
  }

  .content-section {
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 16px;
    overflow: hidden;
  }

  .content-section-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 16px 20px;
    border-bottom: 1px solid var(--border);
    background: var(--surface-2);
  }

  .content-section-title {
    display: flex;
    align-items: center;
    gap: 10px;
  }

  .content-section-title svg {
    width: 18px;
    height: 18px;
    flex: none;
    fill: none;
    stroke: var(--accent-strong);
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .content-section-title h3 {
    margin: 0;
    font-size: 15px;
    font-weight: 650;
    color: var(--text);
    text-transform: none;
    letter-spacing: 0;
  }

  .content-count {
    font-size: 11px;
    font-weight: 600;
    padding: 2px 8px;
    border-radius: 10px;
    background: var(--accent-soft);
    color: var(--accent-strong);
  }

  /* The on/off switch the PC reports, so a list is never mistaken for an enforced setting. */
  .state-chip {
    font-size: 10px;
    font-weight: 700;
    letter-spacing: 0.04em;
    text-transform: uppercase;
    padding: 2px 8px;
    border-radius: 10px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    color: var(--text-muted);
  }

  .state-chip.on {
    background: var(--accent-soft);
    border-color: transparent;
    color: var(--accent-strong);
  }

  .content-section-actions {
    display: flex;
    align-items: center;
    gap: 8px;
    min-width: 0;
  }

  .content-section-actions button {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    height: 34px;
    flex: none;
    white-space: nowrap;
  }

  .icon-btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 34px;
    height: 34px;
    padding: 0;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    transition: all 0.15s ease;
    flex: none;
  }

  .icon-btn:hover:not(:disabled) {
    background: var(--surface-hover);
    color: var(--text);
    border-color: var(--accent);
  }

  .icon-btn:disabled {
    opacity: 0.4;
    cursor: not-allowed;
  }

  .icon-btn.danger:hover:not(:disabled) {
    background: color-mix(in srgb, #d64545 10%, var(--surface));
    border-color: color-mix(in srgb, #d64545 50%, var(--border));
    color: #d64545;
  }

  .icon-btn svg {
    width: 15px;
    height: 15px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  button.primary svg {
    width: 14px;
    height: 14px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2.2;
    stroke-linecap: round;
    stroke-linejoin: round;
    margin-right: 4px;
    vertical-align: -1px;
  }

  .content-locked {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0;
    padding: 20px;
    color: var(--text-muted);
    font-size: 13px;
  }

  .content-locked svg {
    width: 16px;
    height: 16px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .content-empty {
    display: flex;
    align-items: center;
    gap: 10px;
    margin: 0;
    padding: 32px 20px;
    color: var(--text-muted);
    font-size: 13px;
  }

  .content-empty svg {
    width: 18px;
    height: 18px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
    opacity: 0.5;
  }

  /* Notes */

  .note-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px;
    background: transparent;
  }

  .note-card {
    display: flex;
    flex: none;
    align-items: stretch;
    gap: 0;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 12px;
    overflow: hidden;
    transition: background 0.15s ease, border-color 0.15s ease, box-shadow 0.15s ease;
  }

  .note-card:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    box-shadow: 0 2px 10px color-mix(in srgb, var(--accent) 12%, transparent);
  }

  .note-card-body {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: 5px;
    padding: 12px 14px;
    background: transparent;
    border: none;
    cursor: pointer;
    text-align: left;
    color: inherit;
    font-family: inherit;
  }

  .note-card-title {
    font-size: 13.5px;
    font-weight: 650;
    color: var(--text);
    overflow-wrap: anywhere;
  }

  .note-card-preview {
    font-size: 12px;
    color: var(--text-muted);
    line-height: 1.5;
    overflow-wrap: anywhere;
  }

  .note-card .icon-btn {
    width: 32px;
    height: 32px;
    margin: auto 10px;
    opacity: 0.55;
    transition: opacity 0.15s ease;
  }

  .note-card:hover .icon-btn,
  .note-card .icon-btn:focus-visible {
    opacity: 1;
  }

  .note-edit-panel {
    display: flex;
    flex-direction: column;
    gap: 0;
  }

  .note-title-input {
    width: auto;
    min-width: 0;
    margin: 14px 16px 12px;
    padding: 10px 14px;
    font-size: 16px;
    font-weight: 650;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: var(--surface-2);
    color: var(--text);
    font-family: inherit;
    outline: none;
    transition: border-color 0.15s ease, background 0.15s ease;
  }

  .note-title-input::placeholder {
    font-weight: 500;
    color: var(--text-muted);
  }

  .note-title-input:focus {
    border-color: color-mix(in srgb, var(--accent) 60%, transparent);
    background: var(--surface);
  }

  /* The field's own border marks focus; the global ring would hug the card edge. */
  .note-title-input:focus-visible {
    outline: none;
  }

  .note-toolbar {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 4px;
    padding: 10px 16px;
    border-bottom: 1px solid var(--border);
    background: var(--surface-2);
  }

  .toolbar-group {
    display: flex;
    align-items: center;
    gap: 2px;
    padding-right: 8px;
    margin-right: 4px;
    border-right: 1px solid var(--border);
  }

  .toolbar-group:last-child {
    border-right: none;
    padding-right: 0;
    margin-right: 0;
  }

  .note-toolbar button {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    min-width: 30px;
    height: 30px;
    padding: 0 6px;
    border: 1px solid transparent;
    border-radius: 6px;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    font-size: 13px;
    font-family: inherit;
    transition: all 0.15s ease;
  }

  .note-toolbar button:hover {
    background: var(--surface-hover);
    border-color: var(--border);
    color: var(--text);
  }

  .note-toolbar button.active {
    background: var(--accent-soft);
    border-color: color-mix(in srgb, var(--accent) 55%, transparent);
    color: var(--accent-strong);
  }

  .note-toolbar button svg {
    width: 14px;
    height: 14px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .note-toolbar .swatch {
    width: 22px;
    min-width: 22px;
    height: 22px;
    padding: 0;
    border: 2px solid transparent;
    border-radius: 50%;
  }

  .note-toolbar .swatch:hover {
    border-color: var(--text);
    transform: scale(1.15);
  }

  .note-editor {
    width: 100%;
    height: 340px;
    max-height: 340px;
    padding: 16px 20px;
    border: none;
    border-bottom: 1px solid var(--border);
    background: var(--surface);
    line-height: 1.6;
    overflow-y: auto;
    scrollbar-gutter: stable;
    scrollbar-width: thin;
    scrollbar-color: color-mix(in srgb, var(--accent) 65%, var(--text-muted)) transparent;
    font-size: 14px;
    color: var(--text);
    font-family: inherit;
    outline: none;
  }

  .note-editor::-webkit-scrollbar {
    width: 8px;
  }

  .note-editor::-webkit-scrollbar-track {
    background: transparent;
  }

  .note-editor::-webkit-scrollbar-thumb {
    background: color-mix(in srgb, var(--accent) 65%, var(--text-muted));
    border: 2px solid var(--surface);
    border-radius: 999px;
  }

  .note-editor::-webkit-scrollbar-thumb:hover {
    background: var(--accent);
  }

  .note-editor:focus-visible {
    outline: none;
    background: var(--surface-2);
  }

  /* Reminders */

  .reminder-add-row {
    display: flex;
    gap: 8px;
    align-items: center;
    margin: 14px 14px 0;
    padding: 10px;
    border: 1px solid var(--border);
    border-radius: 12px;
    background: var(--surface-2);
    flex-wrap: wrap;
  }

  .reminder-input {
    flex: 1 1 160px;
    min-width: 120px;
  }

  .reminder-when {
    flex: 0 1 auto;
  }

  /* Fields and their button share the rounded edge and the same height. */
  .reminder-add-row input,
  .reminder-add-row button {
    height: 36px;
    padding: 0 12px;
    border-radius: 9px;
    font-size: 13px;
  }

  .reminder-add-row input {
    background: var(--surface);
    transition: border-color 0.15s ease;
  }

  .reminder-add-row input:focus {
    border-color: var(--accent);
    outline: none;
  }

  .reminder-add-row button {
    padding: 0 18px;
    font-weight: 600;
  }

  .reminder-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px;
    background: transparent;
  }

  .reminder-item {
    display: flex;
    flex: none;
    align-items: center;
    gap: 12px;
    padding: 11px 12px 11px 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 12px;
    transition: background 0.15s ease, border-color 0.15s ease, box-shadow 0.15s ease;
  }

  .reminder-item:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    box-shadow: 0 2px 10px color-mix(in srgb, var(--accent) 12%, transparent);
  }

  .reminder-done .reminder-title {
    text-decoration: line-through;
    opacity: 0.5;
  }

  .reminder-check {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 26px;
    height: 26px;
    padding: 0;
    flex: none;
    border: 1.5px solid color-mix(in srgb, var(--text-muted) 55%, transparent);
    border-radius: 50%;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    transition: all 0.15s ease;
  }

  .reminder-check:hover {
    border-color: var(--accent);
    color: var(--accent);
  }

  .reminder-done .reminder-check,
  .reminder-done .reminder-check:hover {
    background: var(--accent);
    border-color: var(--accent);
    color: white;
  }

  .reminder-check svg {
    width: 14px;
    height: 14px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2.2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .reminder-body {
    flex: 1;
    display: flex;
    flex-direction: column;
    gap: 2px;
  }

  .reminder-title {
    font-size: 13.5px;
    font-weight: 500;
    color: var(--text);
  }

  .reminder-due {
    font-size: 12px;
    color: var(--text-muted);
  }

  .reminder-item .icon-btn {
    width: 32px;
    height: 32px;
    opacity: 0.45;
    transition: opacity 0.15s ease;
  }

  .reminder-item:hover .icon-btn,
  .reminder-item .icon-btn:focus-visible {
    opacity: 1;
  }

  /* Clipboard */

  .clipboard-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px;
    background: transparent;
  }

  .clipboard-item {
    display: flex;
    flex: none;
    align-items: center;
    gap: 12px;
    padding: 11px 12px 11px 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 12px;
    transition: background 0.15s ease, border-color 0.15s ease, box-shadow 0.15s ease;
  }

  .clipboard-item:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    box-shadow: 0 2px 10px color-mix(in srgb, var(--accent) 12%, transparent);
  }

  .clipboard-body {
    flex: 1;
    display: flex;
    flex-direction: column;
    gap: 3px;
    min-width: 0;
  }

  .clipboard-text {
    font-size: 13px;
    color: var(--text);
    font-family: var(--mono);
    line-height: 1.5;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  .clipboard-meta {
    font-size: 11.5px;
    color: var(--text-muted);
  }

  .clipboard-actions {
    display: flex;
    gap: 6px;
    flex: none;
    opacity: 0.55;
    transition: opacity 0.15s ease;
  }

  .clipboard-item:hover .clipboard-actions,
  .clipboard-actions:focus-within {
    opacity: 1;
  }

  /* Scrollable list containers */

  .scrollable-list {
    max-height: 320px;
    overflow-x: hidden;
    overflow-y: auto;
  }

  .scrollable-list::-webkit-scrollbar {
    width: 8px;
  }

  .scrollable-list::-webkit-scrollbar-track {
    background: transparent;
  }

  .scrollable-list::-webkit-scrollbar-thumb {
    background: color-mix(in srgb, var(--text-muted) 45%, transparent);
    border: 2px solid transparent;
    background-clip: padding-box;
    border-radius: 999px;
  }

  .scrollable-list::-webkit-scrollbar-thumb:hover {
    background: color-mix(in srgb, var(--accent) 75%, var(--text-muted));
    background-clip: padding-box;
  }

  @supports not selector(::-webkit-scrollbar) {
    .scrollable-list {
      scrollbar-width: thin;
      scrollbar-color: color-mix(in srgb, var(--text-muted) 45%, transparent) transparent;
    }
  }

  /* Search bar */

  .content-search {
    display: flex;
    align-items: center;
    gap: 6px;
    padding: 0 10px;
    height: 34px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface-2);
    min-width: 0;
    width: 180px;
    transition: border-color 0.15s ease;
  }

  .content-search:focus-within {
    border-color: var(--accent);
  }

  .content-search svg {
    width: 14px;
    height: 14px;
    flex: none;
    fill: none;
    stroke: var(--text-muted);
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .content-search input {
    flex: 1;
    border: none;
    background: transparent;
    outline: none;
    font-size: 13px;
    color: var(--text);
    font-family: inherit;
    min-width: 0;
    padding: 0;
    height: auto;
    width: auto;
  }

  .content-search input::placeholder {
    color: var(--text-muted);
  }

  /* A search field that fills its column above a list. */
  .content-search.list-search {
    width: auto;
    margin: 12px 14px;
  }

  /* Note edit footer — close + save side by side */

  .note-edit-footer {
    display: flex;
    align-items: center;
    justify-content: flex-end;
    gap: 6px;
    padding: 10px 14px;
    background: var(--surface-2);
    border-top: 1px solid var(--border);
  }

  .footer-btn {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 6px 14px;
    height: 32px;
    font-size: 13px;
    font-weight: 500;
    border-radius: 8px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--text-muted);
    cursor: pointer;
    transition: background 0.15s, border-color 0.15s, color 0.15s;
    white-space: nowrap;
  }

  .footer-btn:hover:not(:disabled) {
    background: var(--surface-hover);
    color: var(--text);
    border-color: color-mix(in srgb, var(--accent) 40%, var(--border));
  }

  .footer-btn.primary {
    background: var(--accent);
    border-color: transparent;
    color: #fff;
    font-weight: 600;
  }

  .footer-btn.primary:hover:not(:disabled) {
    background: var(--accent-strong);
    color: #fff;
  }

  .footer-btn svg {
    width: 13px;
    height: 13px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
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

  .device-line {
    display: flex;
    align-items: center;
    gap: 8px;
    position: relative;
  }

  .device-line .device {
    flex: 1 1 auto;
    min-width: 0;
  }

  /* Trash icon button — hidden until row is hovered */
  .device-delete {
    flex: none;
    display: flex;
    align-items: center;
    justify-content: center;
    width: 32px;
    height: 32px;
    padding: 0;
    border-radius: 10px;
    border: 1px solid transparent;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    opacity: 0;
    transform: scale(0.85);
    transition:
      opacity 0.18s ease,
      transform 0.18s ease,
      background 0.15s ease,
      border-color 0.15s ease,
      color 0.15s ease;
  }

  .device-delete svg {
    width: 15px;
    height: 15px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
    pointer-events: none;
  }

  /* Reveal on row hover or focus */
  .device-line:hover .device-delete,
  .device-line:focus-within .device-delete {
    opacity: 1;
    transform: scale(1);
  }

  .device-delete:hover:not(:disabled) {
    background: color-mix(in srgb, #d64545 10%, var(--surface));
    border-color: color-mix(in srgb, #d64545 35%, var(--border));
    color: #d64545;
  }

  .device-delete:disabled {
    opacity: 0.4;
    cursor: not-allowed;
  }

  /* Confirm state — inline below the row */
  .device-confirm {
    flex: none;
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 6px 10px;
    border-radius: 12px;
    background: color-mix(in srgb, #d64545 7%, var(--surface));
    border: 1px solid color-mix(in srgb, #d64545 25%, var(--border));
    animation: confirmSlideIn 0.18s ease both;
  }

  @keyframes confirmSlideIn {
    from { opacity: 0; transform: scale(0.96); }
    to   { opacity: 1; transform: scale(1); }
  }

  .device-confirm-text {
    font-size: 12px;
    font-weight: 500;
    color: color-mix(in srgb, #d64545 70%, var(--text));
    white-space: nowrap;
  }

  .device-confirm-actions {
    display: flex;
    gap: 6px;
  }

  .device-confirm .danger-button {
    padding: 5px 12px;
    font-size: 12px;
    border-radius: 8px;
    white-space: nowrap;
  }

  .device-confirm .ghost {
    padding: 5px 12px;
    font-size: 12px;
    border-radius: 8px;
    white-space: nowrap;
  }

  /* Touch screens: always show the trash icon */
  @media (hover: none) {
    .device-delete {
      opacity: 1;
      transform: scale(1);
    }
  }

  @media (prefers-reduced-motion: reduce) {
    .device-delete {
      transition: opacity 0.1s ease;
    }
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
    -webkit-appearance: none;
    -moz-appearance: none;
    appearance: none;
    outline: none;
    position: relative;
    transition: background 120ms ease, border-color 120ms ease, box-shadow 120ms ease;
  }

  .device::before,
  .device::after {
    display: none !important;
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
    width: 44px;
    height: 44px;
    flex: none;
    border-radius: 12px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--text-muted);
    overflow: hidden;
    position: relative;
    pointer-events: none;
  }

  .device-icon::before,
  .device-icon::after {
    display: none !important;
  }

  .device-icon * {
    pointer-events: none;
  }

  .device-icon svg {
    display: block;
    width: 24px;
    height: 24px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
    pointer-events: none;
  }

  .device-icon svg * {
    fill: none !important;
    stroke: currentColor !important;
    pointer-events: none !important;
  }

  .device-icon .icon-path {
    fill: none !important;
    stroke: currentColor !important;
    stroke-width: 1.6 !important;
    stroke-linecap: round !important;
    stroke-linejoin: round !important;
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
    justify-content: flex-end;
    flex-wrap: wrap;
    gap: 10px;
    flex: 0 1 auto;
    min-width: 0;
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

  .device-state .pill.unlocked {
    border-color: color-mix(in srgb, var(--accent) 40%, var(--border));
    background: color-mix(in srgb, var(--accent) 10%, var(--surface));
    color: var(--accent-strong);
  }

  /* Sits beside the presence chip, so it matches that chip's size and surface. */
  .device-state .pill {
    font-size: 11.5px;
    letter-spacing: 0.06em;
    background: var(--surface);
    padding: 4px 11px;
    white-space: nowrap;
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
    gap: 10px;
    padding: 16px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 14px;
  }

  .battery-head {
    display: flex;
    align-items: center;
    gap: 12px;
    flex-wrap: wrap;
  }

  .battery-glyph {
    display: inline-flex;
    width: 36px;
    height: 22px;
    flex: none;
    color: var(--text-muted);
  }

  .battery-glyph svg {
    width: 100%;
    height: 100%;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .battery-glyph .battery-fill {
    fill: var(--accent);
    stroke: none;
    transition: width 0.25s ease, fill 0.2s ease;
  }

  .battery-glyph.plugged .battery-fill {
    fill: #2fbf71;
  }

  .battery-glyph.low .battery-fill {
    fill: #d64545;
  }

  .battery-glyph .battery-tip {
    fill: currentColor;
    stroke: none;
  }

  .battery-glyph .battery-bolt {
    fill: #fff;
    stroke: none;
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
    padding: 5px 12px;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface);
    font-size: 12px;
    font-weight: 500;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .state-chip.on {
    border-color: color-mix(in srgb, #2fbf71 45%, var(--border));
    background: color-mix(in srgb, #2fbf71 12%, var(--surface));
    color: #2fbf71;
    font-weight: 600;
  }

  .stat-label {
    font-size: 11.5px;
    text-transform: uppercase;
    letter-spacing: 0.1em;
    color: var(--text-muted);
    font-weight: 600;
  }

  .stat-value {
    font-size: 32px;
    font-weight: 700;
    letter-spacing: -0.02em;
    color: var(--text);
  }

  .meter {
    width: 100%;
    height: 10px;
    border-radius: 999px;
    background: var(--surface);
    border: 1px solid var(--border);
    overflow: hidden;
    box-shadow: inset 0 1px 3px rgba(0, 0, 0, 0.08);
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
    grid-template-columns: repeat(auto-fit, minmax(240px, 1fr));
    gap: 14px;
    align-items: start;
  }

  .panels-compact {
    grid-template-columns: repeat(2, 1fr);
  }

  .panel-network {
    margin-top: 14px;
  }

  .panel-network-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    margin-bottom: 18px;
  }

  .panel-network-header h3 {
    margin: 0;
  }

  .compact-button {
    font-size: 12.5px;
    padding: 8px 18px;
    white-space: nowrap;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface);
    color: var(--text);
    font-weight: 500;
    cursor: pointer;
    transition: all 150ms ease;
  }

  .compact-button:hover:not(:disabled) {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 35%, var(--border));
    color: var(--accent-strong);
    transform: translateY(-1px);
    box-shadow: 0 2px 8px rgba(0, 0, 0, 0.08);
  }

  .compact-button:disabled {
    opacity: 0.5;
    cursor: not-allowed;
  }

  .network-basic {
    margin-bottom: 0;
  }

  .network-stats {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
    gap: 10px;
  }

  .network-stat {
    display: flex;
    flex-direction: column;
    gap: 4px;
    min-width: 0;
    padding: 10px 12px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface);
  }

  .network-stat-label {
    font-size: 10.5px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--text-muted);
  }

  .network-stat-value {
    font-size: 13px;
    font-weight: 600;
    color: var(--text);
    overflow-wrap: anywhere;
  }

  .network-details-collapsible {
    margin-top: 20px;
    padding-top: 20px;
    border-top: 1px solid var(--border);
  }

  .network-details-toggle {
    cursor: pointer;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
    padding: 10px 0;
    list-style: none;
    user-select: none;
    transition: all 150ms ease;
  }

  .network-details-toggle::-webkit-details-marker {
    display: none;
  }

  .network-details-toggle:hover {
    color: var(--accent-strong);
  }

  .network-details-toggle:hover .toggle-icon {
    color: var(--accent);
  }

  .network-details-title {
    font-size: 12px;
    font-weight: 650;
    color: var(--text);
    text-transform: uppercase;
    letter-spacing: 0.08em;
  }

  .toggle-icon {
    width: 18px;
    height: 18px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--text-muted);
    transition: transform 200ms ease, color 150ms ease;
  }

  .network-details-collapsible[open] .toggle-icon {
    transform: rotate(180deg);
  }

  .network-details-content {
    margin-top: 16px;
    animation: slideDown 200ms ease-out;
  }

  @keyframes slideDown {
    from {
      opacity: 0;
      transform: translateY(-8px);
    }
    to {
      opacity: 1;
      transform: translateY(0);
    }
  }

  .network-details-grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(210px, 1fr));
    gap: 10px;
  }

  .network-detail {
    display: flex;
    flex-direction: column;
    gap: 3px;
    min-width: 0;
    padding: 10px 12px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface);
  }

  .network-detail.wide {
    grid-column: span 2;
  }

  .network-detail-label {
    font-size: 10.5px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.06em;
    color: var(--text-muted);
  }

  .network-detail-value {
    font-size: 12.5px;
    font-weight: 500;
    line-height: 1.5;
    color: var(--text);
    overflow-wrap: anywhere;
  }

  @media (min-width: 1024px) {
    .panels-compact {
      grid-template-columns: repeat(2, 1fr);
    }
  }

  @media (max-width: 768px) {
    .panels-compact {
      grid-template-columns: 1fr;
    }
    
    .network-details-grid {
      grid-template-columns: 1fr;
    }

    .network-detail.wide {
      grid-column: auto;
    }
    
    .compact-button {
      font-size: 12px;
      padding: 7px 14px;
    }
  }

  .panel {
    border: 1px solid var(--border);
    border-radius: 14px;
    padding: 16px;
    background: var(--surface-2);
    transition: border-color 150ms ease, box-shadow 150ms ease;
    display: flex;
    flex-direction: column;
    height: 100%;
  }

  .panel:hover {
    border-color: color-mix(in srgb, var(--accent) 20%, var(--border));
  }

  .panel .switch-rows {
    flex: 1;
  }

  .panel .actions {
    margin-top: 12px;
  }

  .panel .muted {
    margin-top: auto;
  }

  .panel h3 {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0 0 14px;
    font-size: 13.5px;
    font-weight: 650;
    color: var(--text);
  }

  .panel-icon {
    width: 16px;
    height: 16px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
    color: var(--accent-strong);
  }

  .switch-rows {
    display: grid;
    gap: 8px;
  }

  .switch-row {
    display: flex;
    align-items: center;
    gap: 10px;
    font-size: 13px;
    padding: 4px 0;
    color: var(--text-muted);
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
    text-align: right;
  }

  .mono-value {
    font-family: var(--mono);
    font-size: 12px;
  }

  .ip-details-note {
    margin-top: 12px;
    font-size: 12px;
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

  .unlock-form .password-input-wrapper {
    position: relative;
    flex: 1 1 200px;
    max-width: 340px;
    min-width: 0;
  }

  .unlock-form .password-input-wrapper input {
    width: 100%;
    padding: 10px 44px 10px 12px;
    border-radius: 10px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    color: var(--text);
    transition: border-color 150ms ease, background 150ms ease;
  }

  .unlock-form .password-input-wrapper input:focus {
    outline: none;
    border-color: var(--accent);
    background: var(--surface);
  }

  .unlock-form .password-toggle {
    position: absolute;
    right: 2px;
    top: 50%;
    transform: translateY(-50%);
    display: flex;
    align-items: center;
    justify-content: center;
    width: 36px;
    height: 36px;
    border: none;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    border-radius: 8px;
    transition: all 150ms ease;
    padding: 0;
  }

  .unlock-form .password-toggle:hover {
    background: var(--surface-hover);
    color: var(--text);
  }

  .unlock-form .password-toggle svg {
    width: 18px;
    height: 18px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .unlock-form input {
    flex: 1 1 200px;
    max-width: 340px;
    min-width: 0;
    border-radius: 10px;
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

  /* Compact cards with single toggle buttons take less space */
  .control-group.compact {
    grid-column: span 1;
    min-width: 200px;
  }

  /* On larger screens, force compact cards to fit 3 per row */
  @media (min-width: 960px) {
    .control-groups {
      grid-template-columns: repeat(12, 1fr);
    }

    .control-group.wide {
      grid-column: span 12;
    }


    .control-group.compact {
      grid-column: span 3;
    }

    .control-group:not(.wide):not(.compact) {
      grid-column: span 6;
    }
  }

  @media (min-width: 640px) and (max-width: 959px) {
    .control-groups {
      grid-template-columns: repeat(2, 1fr);
    }

    .control-group.wide {
      grid-column: span 2;
    }

    .control-group.compact {
      grid-column: span 1;
    }

    .control-group.microphone {
      grid-column: span 2;
    }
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
    border-radius: 10px;
  }

  /* On/off switch, the same shape Windows uses for a settings toggle. */
  .toggle-switch {
    position: relative;
    width: 40px;
    height: 20px;
    flex: none;
    padding: 0;
    border-radius: 999px;
    border: 1px solid var(--border);
    background: var(--surface-2);
    transition: background 0.15s ease, border-color 0.15s ease;
  }

  .toggle-switch .toggle-knob {
    position: absolute;
    top: 3px;
    left: 3px;
    width: 12px;
    height: 12px;
    border-radius: 50%;
    background: var(--text-muted);
    transition: transform 0.15s ease, background 0.15s ease;
  }

  .toggle-switch.on {
    background: var(--accent);
    border-color: var(--accent);
  }

  .toggle-switch.on .toggle-knob {
    background: #fff;
    transform: translateX(20px);
  }

  .toggle-switch:disabled {
    opacity: 0.55;
    cursor: not-allowed;
  }

  /* Radio state and its switch sit on one line. */
  .radio-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
    flex-wrap: wrap;
  }

  .radio-state {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    font-size: 13px;
    color: var(--text-muted);
  }

  .radio-state .dot {
    width: 8px;
    height: 8px;
  }

  /* The Wi-Fi schedule reads as its own block instead of loose rows. */
  .schedule-block {
    display: flex;
    flex-direction: column;
    gap: 14px;
    margin-top: 4px;
    padding: 14px;
    border: 1px solid var(--border);
    border-radius: 12px;
    background: var(--surface);
  }

  .schedule-head {
    display: flex;
    flex-direction: column;
    gap: 3px;
  }

  .schedule-title {
    font-size: 12px;
    font-weight: 600;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    color: var(--text-muted);
  }

  .schedule-block .hint {
    font-size: 12px;
    color: var(--text-muted);
  }

  .schedule-times {
    display: flex;
    flex-wrap: wrap;
    gap: 14px 28px;
  }

  .time-field {
    display: inline-flex;
    align-items: center;
    gap: 10px;
  }

  .time-field .field {
    margin: 0;
  }

  .time-field input {
    width: 132px;
    border-radius: 10px;
    padding-right: 8px;
  }

  .day-chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }

  .day-chip {
    display: inline-flex;
    align-items: center;
    gap: 7px;
    padding: 7px 11px;
    border: 1px solid var(--border);
    border-radius: 9px;
    background: var(--surface-2);
    font-size: 12.5px;
    color: var(--text);
    cursor: pointer;
    transition: background 0.15s, border-color 0.15s;
  }

  .day-chip:hover {
    border-color: color-mix(in srgb, var(--accent) 40%, var(--border));
  }

  .day-chip:has(input:checked) {
    border-color: color-mix(in srgb, var(--accent) 55%, var(--border));
    background: color-mix(in srgb, var(--accent) 10%, var(--surface-2));
  }

  .day-chip input {
    width: 14px;
    height: 14px;
    margin: 0;
    accent-color: var(--accent);
  }

  .schedule-actions {
    display: flex;
    flex-wrap: wrap;
    gap: 10px;
  }

  .camera-preview {
    margin: 12px 0 0;
    padding: 0;
    max-width: 420px;
  }

  .camera-preview img {
    display: block;
    width: 100%;
    height: auto;
    border-radius: 12px;
    border: 1px solid var(--border);
    /* The PC camera capture is mirrored; flip it so left and right look natural. */
    transform: scaleX(-1);
  }

  .camera-preview figcaption {
    margin-top: 6px;
    font-size: 12px;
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

  .media-card {
    display: flex;
    flex-direction: column;
    gap: 16px;
    padding: 20px;
    margin-top: 12px;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 12px;
    transition: all 0.2s ease;
  }

  .media-card:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .media-info {
    display: flex;
    flex-direction: column;
    gap: 4px;
  }

  .media-app {
    font-size: 11px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.06em;
    color: var(--accent-strong);
  }

  .media-title {
    font-size: 15px;
    font-weight: 600;
    color: var(--text);
    line-height: 1.4;
  }

  .media-artist {
    font-size: 13px;
    color: var(--text-muted);
    line-height: 1.4;
  }

  .media-controls {
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 12px;
  }

  .media-button {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 44px;
    height: 44px;
    padding: 0;
    border: 1px solid var(--border);
    border-radius: 50%;
    background: var(--surface-2);
    color: var(--text);
    cursor: pointer;
    transition: all 0.2s ease;
  }

  .media-button:hover:not(:disabled) {
    background: var(--surface-hover);
    border-color: var(--accent);
    transform: scale(1.05);
  }

  .media-button:active:not(:disabled) {
    transform: scale(0.95);
  }

  .media-button:disabled {
    opacity: 0.4;
    cursor: not-allowed;
  }

  .media-button.primary-media {
    width: 54px;
    height: 54px;
    background: var(--accent);
    border-color: var(--accent);
    color: white;
  }

  .media-button.primary-media:hover:not(:disabled) {
    background: var(--accent-strong);
    border-color: var(--accent-strong);
  }

  .media-button svg {
    width: 20px;
    height: 20px;
    fill: currentColor;
    stroke: none;
  }

  .media-button.primary-media svg {
    width: 24px;
    height: 24px;
  }

  .audio-section {
    padding: 24px;
    margin-bottom: 16px;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 16px;
  }

  .audio-section:last-child {
    margin-bottom: 0;
  }

  .audio-locked {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 13px;
  }

  .audio-locked svg {
    width: 16px;
    height: 16px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .section-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    margin-bottom: 20px;
    padding-bottom: 12px;
    border-bottom: 1px solid var(--border);
  }

  .section-header h3 {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0;
    font-size: 16px;
    font-weight: 650;
    color: var(--text);
    text-transform: none;
    letter-spacing: 0;
  }

  .section-head-icon {
    width: 18px;
    height: 18px;
    flex: none;
    fill: none;
    stroke: var(--accent-strong);
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .status-badge {
    font-size: 11px;
    font-weight: 500;
    padding: 4px 10px;
    border-radius: 12px;
    background: var(--accent-soft);
    color: var(--accent-strong);
    text-transform: lowercase;
  }

  .volume-control-modern {
    display: flex;
    flex-direction: column;
    gap: 12px;
    padding: 16px;
    background: var(--surface-2);
    border-radius: 12px;
    margin-bottom: 16px;
  }

  .volume-control-modern:last-child {
    margin-bottom: 0;
  }

  .volume-label-row {
    display: flex;
    align-items: center;
    gap: 10px;
  }

  .volume-icon {
    width: 20px;
    height: 20px;
    flex: none;
    fill: none;
    stroke: var(--accent-strong);
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .volume-label-row label {
    flex: 1;
    font-size: 14px;
    font-weight: 600;
    color: var(--text);
    margin: 0;
  }

  .volume-percentage {
    font-size: 13px;
    font-weight: 600;
    color: var(--text-muted);
    min-width: 48px;
    text-align: right;
  }

  .volume-slider-row {
    display: flex;
    align-items: center;
    gap: 12px;
  }

  .volume-slider-row .slider {
    flex: 1;
    accent-color: var(--accent);
  }

  .mute-toggle {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 40px;
    height: 40px;
    padding: 0;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface);
    color: var(--text);
    cursor: pointer;
    transition: all 0.2s ease;
    flex: none;
  }

  .mute-toggle:hover:not(:disabled) {
    background: var(--surface-hover);
    border-color: var(--accent);
  }

  .mute-toggle:disabled {
    opacity: 0.4;
    cursor: not-allowed;
  }

  .mute-toggle svg {
    width: 18px;
    height: 18px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .mute-toggle.small {
    width: 36px;
    height: 36px;
  }

  .mute-toggle.small svg {
    width: 16px;
    height: 16px;
  }

  .device-category {
    margin-bottom: 24px;
  }

  .device-category:last-child {
    margin-bottom: 0;
  }

  .device-category h4 {
    font-size: 13px;
    font-weight: 600;
    color: var(--text-muted);
    margin: 0 0 12px 0;
    text-transform: uppercase;
    letter-spacing: 0.05em;
  }

  .device-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }

  .device-item {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 12px 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 10px;
    transition: all 0.2s ease;
  }

  .device-item:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 30%, var(--border));
  }

  .audio-device-icon {
    width: 18px;
    height: 18px;
    flex: none;
    fill: none;
    stroke: var(--accent-strong);
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  /* Audio device rows; scoped so these do not restyle the PCs list. */
  .device-item .device-name {
    flex: 1;
    font-size: 13px;
    font-weight: 500;
    color: var(--text);
  }

  .default-badge {
    font-size: 10px;
    font-weight: 600;
    padding: 3px 8px;
    border-radius: 8px;
    background: var(--accent-soft);
    color: var(--accent-strong);
    text-transform: uppercase;
    letter-spacing: 0.03em;
  }

  .device-default {
    flex: none;
    font-size: 11px;
    font-weight: 600;
    padding: 4px 9px;
    border-radius: 8px;
    border: 1px solid color-mix(in srgb, var(--accent) 35%, var(--border));
    background: transparent;
    color: var(--accent-strong);
    white-space: nowrap;
  }

  .device-default:hover:not(:disabled) {
    background: var(--accent-soft);
  }

  .device-default:disabled {
    opacity: 0.5;
    cursor: not-allowed;
  }

  .device-item .device-status {
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
    min-width: 50px;
    text-align: right;
  }

  .app-volume-item {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px;
    margin-bottom: 10px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 10px;
    transition: all 0.2s ease;
  }

  .app-volume-item:last-child {
    margin-bottom: 0;
  }

  .app-volume-item:hover {
    background: var(--surface-hover);
  }

  .app-info {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
  }

  .app-name {
    font-size: 13px;
    font-weight: 600;
    color: var(--text);
  }

  .app-volume-value {
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .empty-state {
    padding: 32px 20px;
    text-align: center;
    font-size: 13px;
    color: var(--text-muted);
    background: var(--surface-2);
    border-radius: 10px;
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

  /* Success and error notes float as a toast instead of taking a line of the page. */
  .toast-stack {
    position: fixed;
    right: 20px;
    bottom: 20px;
    z-index: 60;
    display: flex;
    flex-direction: column;
    gap: 8px;
    max-width: min(400px, calc(100vw - 32px));
    pointer-events: none;
  }

  .toast {
    display: flex;
    align-items: flex-start;
    gap: 10px;
    padding: 12px 14px;
    border: 1px solid color-mix(in srgb, var(--accent) 38%, var(--border));
    border-radius: 12px;
    background: var(--surface);
    color: var(--text);
    font-size: 13px;
    line-height: 1.5;
    box-shadow: 0 14px 34px rgba(20, 8, 30, 0.28);
    animation: toastIn 0.25s ease;
    pointer-events: auto;
  }

  .toast-icon {
    width: 18px;
    height: 18px;
    flex: none;
    margin-top: 1px;
    fill: none;
    stroke: var(--accent-strong);
    stroke-width: 1.6;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .toast strong {
    font-weight: 600;
  }

  /* The PC refused or failed the command: say so in the same place, in red. */
  .toast.toast-error {
    border-color: color-mix(in srgb, #d64545 42%, var(--border));
    background: color-mix(in srgb, #d64545 9%, var(--surface));
  }

  .toast.toast-error .toast-icon {
    stroke: #d64545;
  }

  .toast-close {
    flex: none;
    margin-left: auto;
    padding: 0 3px;
    border: 0;
    border-radius: 6px;
    background: transparent;
    color: var(--text-muted);
    font-size: 16px;
    line-height: 1.1;
    cursor: pointer;
  }

  .toast-close:hover {
    color: var(--text);
  }

  @keyframes toastIn {
    from {
      opacity: 0;
      transform: translateY(8px);
    }
    to {
      opacity: 1;
      transform: translateY(0);
    }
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

  /* Account & security: same panel language as the rest of the dashboard. */
  .account-grid {
    display: flex;
    flex-direction: column;
    gap: 14px;
    padding: 0;
  }

  .security .account-panel {
    margin-top: 0;
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 14px 16px;
  }

  .account-panel-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
  }

  .account-panel-title {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    font-size: 13px;
    font-weight: 600;
    color: var(--text);
  }

  .account-panel .hint {
    margin: 0;
    font-size: 12.5px;
    line-height: 1.55;
    color: var(--text-muted);
  }

  .account-panel .apps-list {
    max-height: 260px;
  }

  .account-panel .apps-list .apps-row {
    padding: 10px 12px;
    border-radius: 10px;
  }

  .panel-actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }

  .audit-list {
    display: flex;
    flex-direction: column;
    gap: 6px;
    max-height: 280px;
    overflow-y: auto;
    padding-right: 4px;
  }

  .audit-row {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 8px 10px;
    border: 1px solid var(--border);
    border-radius: 9px;
    background: var(--surface);
    font-size: 12.5px;
  }

  .audit-row .audit-time {
    margin-left: auto;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .danger-block {
    display: flex;
    flex-direction: column;
    gap: 10px;
    margin-top: 4px;
    padding: 12px 14px;
    border: 1px solid color-mix(in srgb, #d1435b 28%, var(--border));
    border-radius: 10px;
    background: color-mix(in srgb, #d1435b 5%, var(--surface));
  }

  .danger-block .danger-title {
    font-size: 11.5px;
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.06em;
    color: #d1435b;
  }

  .danger-block .remote-row {
    margin-top: 0;
  }

  .security .remote-row input {
    width: auto;
    flex: 1 1 160px;
    border-radius: 10px;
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
      /* Leave room for the fixed bottom navigation bar. */
      padding-bottom: calc(96px + env(safe-area-inset-bottom));
    }

    /* Floating bottom navigation with horizontally scrolling pills. */
    .sidenav {
      position: fixed;
      top: auto;
      left: 10px;
      right: 10px;
      bottom: calc(10px + env(safe-area-inset-bottom));
      max-height: none;
      z-index: 60;
      flex-direction: row;
      align-items: center;
      gap: 8px;
      width: auto;
      min-width: 0;
      max-width: none;
      padding: 8px;
      scroll-padding-inline: 14px;
      border: 1px solid var(--border);
      border-radius: 28px;
      background: var(--surface);
      box-shadow: 0 10px 30px rgb(0 0 0 / 22%);
      overflow-x: auto;
      overflow-y: hidden;
      scrollbar-width: none;
      -webkit-overflow-scrolling: touch;
      scroll-snap-type: x proximity;
      overscroll-behavior-x: contain;
    }

    .sidenav::-webkit-scrollbar {
      display: none;
    }

    .device-picker {
      flex-direction: row;
      align-items: center;
      gap: 8px;
      flex: none;
      scroll-snap-align: start;
    }

    .device-picker .nav-title,
    .device-picker .presence {
      display: none;
    }

    .device-picker select {
      width: auto;
      min-height: 36px;
      max-width: 170px;
      padding: 0 26px 0 18px;
      border-radius: 999px;
      border-color: color-mix(in srgb, var(--accent) 35%, var(--border));
      background-color: var(--surface-2);
      font-size: 12.5px;
      font-weight: 500;
    }

    .nav-group {
      flex-direction: row;
      align-items: center;
      gap: 6px;
      flex: none;
      scroll-snap-align: start;
    }

    .nav-group .nav-title {
      display: none;
    }

    /* Below the topbar the account card spans the screen, so nothing is cut off at the sides. */
    .account-card,
    .account-card.admin-card {
      position: fixed;
      top: calc(100% + 8px);
      left: 12px;
      right: 12px;
      width: auto;
      min-width: 0;
      max-width: none;
      max-height: calc(100dvh - 88px);
      overflow-y: auto;
    }

    .toast-stack {
      left: 12px;
      right: 12px;
      bottom: calc(84px + env(safe-area-inset-bottom));
      max-width: none;
    }

    .device-picker + .nav-group {
      padding-top: 0;
      border-top: 0;
    }

    .nav-group + .nav-group {
      padding-top: 0;
      padding-left: 8px;
      border-top: 0;
      border-left: 1px solid var(--border);
    }

    .nav-group .nav-item {
      justify-content: center;
      width: auto;
      min-height: 36px;
      padding: 0 14px;
      white-space: nowrap;
      border: 1px solid var(--border);
      border-radius: 999px;
      background: var(--surface-2);
      color: var(--text-muted);
      font-size: 12.5px;
      font-weight: 500;
      text-align: center;
      scroll-snap-align: start;
    }

    .nav-group .nav-item:hover:not(:disabled) {
      background: var(--surface-hover);
      color: var(--text);
    }

    .nav-group .nav-item.active {
      border-color: color-mix(in srgb, var(--accent) 55%, var(--border));
      background: var(--accent-soft);
      color: var(--accent-strong);
      font-weight: 600;
      box-shadow: 0 4px 12px color-mix(in srgb, var(--accent) 22%, transparent);
    }

    .nav-count {
      display: inline-flex;
      margin-left: 4px;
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

    .brand-tag {
      display: none;
    }

    .topbar-right {
      gap: 8px;
    }

    .topbar-status {
      gap: 5px;
      padding: 5px 9px;
      font-size: 11.5px;
    }

    .topbar-status-name {
      display: none;
    }

    .device {
      flex-wrap: wrap;
      row-gap: 10px;
    }

    .device-state {
      width: calc(100% - 54px);
      margin-left: 54px;
      justify-content: flex-end;
    }

    .actions button,
    .remote-row button {
      flex: 1 1 140px;
    }

    .remote-row input {
      flex: 1 1 100%;
      width: auto;
    }

    /* The on/off switch is a button, so the row's "grow to fill" rule would stretch the pill into a
       long bar. Keep it its own size and push it to the right edge, where a settings switch sits. */
    .remote-row .toggle-switch {
      flex: none;
      margin-left: auto;
      width: 44px;
      height: 24px;
    }

    .remote-row .toggle-switch .toggle-knob {
      top: 3px;
      left: 3px;
      width: 16px;
      height: 16px;
    }

    .remote-row .toggle-switch.on .toggle-knob {
      transform: translateX(20px);
    }

    .drive-row .apps-row-inline {
      flex-wrap: wrap;
      row-gap: 8px;
    }

    .drive-row .apps-actions {
      width: 100%;
      justify-content: flex-end;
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

  /* ── Apps & Data page ── */

  .wide-section {
    grid-column: 1 / -1;
  }

  .apps-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
    width: 100%;
    min-width: 0;
    padding: 14px;
    background: transparent;
  }

  .apps-row {
    display: flex;
    flex: none;
    align-items: center;
    gap: 12px;
    min-width: 0;
    padding: 11px 12px 11px 14px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 12px;
    transition: background 0.15s ease, border-color 0.15s ease, box-shadow 0.15s ease;
  }

  .apps-row:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
    box-shadow: 0 2px 10px color-mix(in srgb, var(--accent) 12%, transparent);
  }

  .apps-row.vertical {
    flex-direction: column;
    align-items: stretch;
    gap: 8px;
  }

  .apps-row-inline {
    display: flex;
    align-items: center;
    gap: 10px;
  }

  .apps-icon {
    width: 17px;
    height: 17px;
    flex: none;
    fill: none;
    stroke: var(--text-muted);
    stroke-width: 1.8;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .apps-icon.accent {
    stroke: var(--accent-strong);
  }

  .apps-info {
    flex: 1;
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: 3px;
    min-width: 0;
  }

  .apps-name {
    max-width: 100%;
    font-size: 13.5px;
    font-weight: 600;
    color: var(--text);
    overflow-wrap: anywhere;
  }

  .apps-detail {
    max-width: 100%;
    font-size: 12px;
    line-height: 1.4;
    color: var(--text-muted);
    overflow-wrap: anywhere;
  }

  /* Network devices: name first, the IP as a quiet mono chip, status on the right. */
  .device-row {
    gap: 12px;
    padding: 12px 12px 12px 14px;
  }

  .device-row:hover {
    background: var(--surface-hover);
  }

  .device-detail {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 6px;
  }

  .ip-chip {
    padding: 1px 6px;
    border: 1px solid var(--border);
    border-radius: 6px;
    background: var(--surface-2);
    color: var(--text-muted);
    font-family: var(--mono);
    font-size: 10.5px;
    line-height: 1.5;
  }

  .detail-sep {
    color: color-mix(in srgb, var(--text-muted) 55%, transparent);
  }

  /* A list row reads better as a dot and a word than as a second pill beside the name. */
  .device-row .device-status {
    flex: none;
    padding: 0;
    border: none;
    background: transparent;
    font-size: 11.5px;
    font-weight: 600;
    color: var(--text-muted);
  }

  .device-row .device-status.online {
    border: none;
    background: transparent;
    color: color-mix(in srgb, #2fbf71 70%, var(--text));
  }

  .apps-badge {
    font-size: 11px;
    font-weight: 600;
    padding: 3px 8px;
    border-radius: 8px;
    background: var(--accent-soft);
    color: var(--accent-strong);
    white-space: nowrap;
  }

  .apps-badge.mode {
    align-self: flex-start;
    padding: 2px 7px;
    border-radius: 6px;
    font-size: 10px;
    letter-spacing: 0.05em;
    text-transform: uppercase;
  }

  .apps-badge.mono {
    font-family: var(--mono);
    background: var(--surface-2);
    color: var(--text-muted);
  }

  /* Listening ports: protocol and number as one quiet block, then the process and its reach. */
  .port-row {
    gap: 14px;
    padding: 11px 12px 11px 14px;
  }

  .port-row:hover {
    background: var(--surface-hover);
  }

  .port-badge {
    display: inline-flex;
    align-items: baseline;
    gap: 6px;
    flex: none;
    min-width: 86px;
    font-family: var(--mono);
  }

  .port-proto {
    font-size: 10px;
    font-weight: 700;
    letter-spacing: 0.06em;
    color: var(--accent-strong);
  }

  .port-number {
    font-size: 13px;
    font-weight: 600;
    font-variant-numeric: tabular-nums;
    color: var(--text);
  }

  .apps-actions {
    display: flex;
    gap: 4px;
    flex: none;
  }

  .apps-add-row {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 14px 14px 0;
    padding: 10px;
    border: 1px solid var(--border);
    border-radius: 12px;
    background: var(--surface-2);
  }

  .apps-add-input {
    flex: 1;
    min-width: 120px;
    height: 36px;
    padding: 0 12px;
    border-radius: 9px;
    background: var(--surface);
    font-size: 13px;
    transition: border-color 0.15s ease;
  }

  .apps-add-input:focus {
    border-color: var(--accent);
    outline: none;
  }

  /* The Wi-Fi password button sits at the far end of its row, not next to the name. */
  .wifi-password-btn {
    margin-left: auto;
    flex: none;
  }

  /* The opened password takes the same far end of the row, with copy and the countdown beside it. */
  .wifi-reveal {
    display: flex;
    align-items: center;
    gap: 8px;
    margin-left: auto;
    min-width: 0;
  }

  .wifi-reveal .apps-badge.mono {
    max-width: 260px;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  /* The add button lines up with the field beside it instead of sitting short. */
  .apps-add-row .footer-btn {
    height: 36px;
    flex: none;
    padding: 0 16px;
    border-radius: 9px;
    font-size: 13px;
    font-weight: 600;
  }

  .footer-btn.danger-text {
    color: #d64545;
  }

  .footer-btn.danger-text:hover:not(:disabled) {
    background: color-mix(in srgb, #d64545 10%, var(--surface));
    border-color: #d64545;
  }

  /* Web filter */

  .webfilter-cols {
    display: grid;
    grid-template-columns: 1fr 1fr;
    align-items: start;
    gap: 16px;
    padding: 16px;
  }

  .webfilter-col {
    display: flex;
    flex-direction: column;
    min-width: 0;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 12px;
    overflow: hidden;
  }

  .webfilter-col .apps-add-row {
    margin: 10px 10px 0;
    padding: 8px;
  }

  .webfilter-col .content-search.list-search {
    margin: 10px 10px 0;
  }

  .webfilter-col-header {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 12px 14px;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
    text-transform: uppercase;
    letter-spacing: 0.04em;
    background: var(--surface-2);
    border-bottom: 1px solid var(--border);
  }

  .webfilter-col-header svg {
    width: 14px;
    height: 14px;
    flex: none;
    fill: none;
    stroke: currentColor;
    stroke-width: 2;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .domain-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 12px;
    background: transparent;
  }

  .domain-row {
    display: flex;
    flex: none;
    align-items: center;
    gap: 8px;
    padding: 8px 8px 8px 12px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    border-radius: 10px;
    transition: background 0.15s ease, border-color 0.15s ease;
  }

  .domain-row:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 45%, var(--border));
  }

  .domain-name {
    flex: 1;
    font-size: 12.5px;
    font-family: var(--mono);
    color: var(--text);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  .domain-row .icon-btn {
    width: 30px;
    height: 30px;
    opacity: 0.5;
    transition: opacity 0.15s ease;
  }

  .domain-row:hover .icon-btn,
  .domain-row .icon-btn:focus-visible {
    opacity: 1;
  }

  .webfilter-categories {
    padding: 14px 20px;
    border-top: 1px solid var(--border);
  }

  .category-chips {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
    margin-top: 8px;
  }

  .category-chip {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    padding: 4px 8px;
    border-radius: 12px;
    background: var(--surface-2);
    border: 1px solid var(--border);
    font-size: 11.5px;
    color: var(--text);
    transition: all 0.15s ease;
  }

  .category-chip:hover {
    background: var(--surface-hover);
    border-color: color-mix(in srgb, var(--accent) 40%, var(--border));
  }

  .chip-remove {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 14px;
    height: 14px;
    padding: 0;
    border: none;
    border-radius: 50%;
    background: transparent;
    color: var(--text-muted);
    cursor: pointer;
    transition: all 0.15s ease;
  }

  .chip-remove:hover:not(:disabled) {
    background: color-mix(in srgb, #d64545 15%, transparent);
    color: #d64545;
  }

  .chip-remove svg {
    width: 10px;
    height: 10px;
    fill: none;
    stroke: currentColor;
    stroke-width: 2.4;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  /* Two-column grid */

  .two-col-grid {
    display: grid;
    grid-template-columns: 1fr 1fr;
    align-items: start;
    gap: 16px;
    padding: 16px;
  }

  .two-col-grid > div {
    display: flex;
    flex-direction: column;
    min-width: 0;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 12px;
    overflow: hidden;
  }

  .panel-tools {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 12px 14px;
    border-bottom: 1px solid var(--border);
  }

  .panel-tools .content-search.list-search {
    flex: 1;
    width: auto;
    margin: 0;
  }

  /* Screen time: both panels share a height and scroll their own list inside it. */
  .screen-time-cols > div {
    height: 420px;
  }

  .screen-time-cols .apps-list {
    flex: 1;
    min-height: 0;
    max-height: none;
  }

  @media (max-width: 800px) {
    .screen-time-cols > div {
      height: auto;
    }
  }

  .sub-label {
    padding: 12px 14px;
    font-size: 12px;
    font-weight: 600;
    color: var(--text-muted);
    text-transform: uppercase;
    letter-spacing: 0.04em;
    background: var(--surface-2);
    border-bottom: 1px solid var(--border);
    margin: 0;
  }

  .content-empty.compact {
    padding: 20px;
    font-size: 12px;
  }

  .list-note {
    margin: 0;
    padding: 10px 20px;
    font-size: 11.5px;
    color: var(--text-muted);
    border-bottom: 1px solid var(--border);
  }

  /* A cap note that sits under its list keeps the two columns aligned. */
  .list-note.after {
    border-bottom: none;
    border-top: 1px solid var(--border);
  }

  /* Online/offline tally under the device list. */
  .device-counts {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 4px 14px;
  }

  .device-counts span {
    display: inline-flex;
    align-items: center;
    gap: 6px;
  }

  .device-counts .dot {
    width: 6px;
    height: 6px;
  }

  .device-counts .count-online {
    color: color-mix(in srgb, #2fbf71 70%, var(--text));
    font-weight: 600;
  }

  .device-counts .count-offline {
    color: var(--text-muted);
    font-weight: 600;
  }

  .device-counts .count-note {
    color: var(--text-muted);
    font-weight: 400;
  }

  .apps-list.scrollable-list.tall-list {
    max-height: 460px;
  }

  /* Drive unlock row */

  /* BitLocker drives: letter badge, volume name, state, and the action kept to one line. */
  .drive-row {
    gap: 10px;
    padding: 12px 12px 12px 14px;
  }

  .drive-badge {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    flex: none;
    width: 34px;
    height: 34px;
    border-radius: 9px;
    background: var(--accent-soft);
    color: var(--accent-strong);
    font-family: var(--mono);
    font-size: 12px;
    font-weight: 700;
  }

  .drive-row .apps-row-inline {
    min-width: 0;
  }

  .drive-name {
    overflow-wrap: anywhere;
  }

  .drive-row .apps-actions button {
    white-space: nowrap;
  }

  .drive-unlock-row {
    display: flex;
    gap: 6px;
    padding: 10px;
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 8px;
  }

  .drive-unlock-row input {
    flex: 1;
    min-width: 100px;
  }

  /* A Wi-Fi password the PC would not hand over; the reason stays under the list. */

  .wifi-read-note {
    margin: 8px 0 0;
    font-size: 12px;
    color: #d1435b;
  }

  @media (max-width: 800px) {
    .webfilter-cols,
    .two-col-grid {
      grid-template-columns: 1fr;
    }
  }

  /* Search and sorting controls */
  .content-section-controls {
    display: flex;
    align-items: center;
    gap: 8px;
  }

  .keep-control {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    height: 34px;
    padding: 0 4px 0 12px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface-2);
    transition: border-color 0.15s ease;
  }

  .keep-control:focus-within {
    border-color: var(--accent);
  }

  .keep-label {
    font-size: 12px;
    color: var(--text-muted);
    white-space: nowrap;
  }

  .sort-select {
    padding: 6px 12px;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: var(--surface);
    color: var(--text);
    font-size: 13px;
    font-weight: 500;
    cursor: pointer;
    transition: all 0.2s ease;
  }

  .sort-select:hover {
    border-color: var(--accent);
    background: var(--surface-hover);
  }

  .sort-select:focus {
    outline: none;
    border-color: var(--accent);
    box-shadow: 0 0 0 3px var(--accent-soft);
  }

  .sort-select-sm {
    height: 34px;
    padding: 0 10px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface-2);
    color: var(--text);
    font-size: 12px;
    font-weight: 500;
    cursor: pointer;
    transition: all 0.2s ease;
  }

  .sort-select-sm:hover {
    border-color: var(--accent);
  }

  .sort-select-sm:focus {
    outline: none;
    border-color: var(--accent);
  }

  /* Animations */
  @keyframes fadeIn {
    from {
      opacity: 0;
      transform: translateY(4px);
    }
    to {
      opacity: 1;
      transform: translateY(0);
    }
  }

  @keyframes slideDown {
    from {
      opacity: 0;
      transform: translateY(-8px);
    }
    to {
      opacity: 1;
      transform: translateY(0);
    }
  }

  @keyframes scaleIn {
    from {
      opacity: 0;
      transform: scale(0.95);
    }
    to {
      opacity: 1;
      transform: scale(1);
    }
  }

  .fade-in {
    animation: fadeIn 0.3s ease;
  }

  .content-section {
    animation: slideDown 0.4s ease;
  }

  /* The other pages enter the same way Content and Apps & data do. */
  .page-head,
  .card,
  .control-group,
  .remote-head,
  .device,
  .media-card {
    animation: slideDown 0.4s ease;
  }

  .content-search {
    animation: fadeIn 0.3s ease;
  }

  /* Smooth transitions */
  .apps-row,
  .domain-row,
  .note-row,
  .reminder-row,
  .clipboard-row {
    transition: all 0.2s ease;
  }

  .note-row:hover,
  .reminder-row:hover,
  .clipboard-row:hover {
    background: var(--surface-hover);
    transform: translateX(2px);
  }

  .footer-btn,
  .icon-btn,
  button {
    transition: all 0.2s ease;
  }

  .footer-btn:hover:not(:disabled),
  .icon-btn:hover:not(:disabled) {
    transform: translateY(-1px);
    box-shadow: 0 2px 8px rgba(0, 0, 0, 0.1);
  }

  .footer-btn:active:not(:disabled),
  .icon-btn:active:not(:disabled) {
    transform: translateY(0);
  }

  /* Mobile responsiveness improvements */
  @media (max-width: 960px) {
    .content-grid {
      gap: 16px;
      padding: 0;
      border: none;
      border-radius: 0;
      background: none;
    }

    .content-section-header {
      flex-direction: column;
      align-items: flex-start;
      gap: 10px;
      padding: 14px;
    }

    .content-search,
    .content-section-actions .content-search,
    .content-section-controls .content-search {
      height: 38px;
    }

    .content-search input {
      font-size: 16px;
    }

    .content-section-title {
      flex-wrap: wrap;
      min-width: 0;
    }

    /* The header controls keep their own row: a search field that takes the slack, and the
       buttons beside it on the same line instead of being squeezed into tall blocks. */
    .content-section-actions {
      width: 100%;
      flex-wrap: wrap;
      gap: 8px;
    }

    .content-section-actions .content-search {
      flex: 1 1 160px;
      min-width: 140px;
      width: auto;
    }

    .content-section-actions .primary {
      flex: none;
      white-space: nowrap;
    }

    .content-section-controls {
      width: 100%;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
    }

    .content-section-controls .content-search {
      flex: 1 1 180px;
      width: auto;
    }

    .content-section-controls .field {
      margin-top: 0;
    }

    .content-section-controls .sort-select {
      flex: none;
      width: auto;
    }

    .content-search,
    .sort-select {
      width: 100%;
    }

    .webfilter-cols {
      flex-direction: column;
    }

    .webfilter-col {
      width: 100%;
    }

    .two-col-grid {
      grid-template-columns: 1fr;
      gap: 20px;
    }

    .apps-row {
      flex-wrap: wrap;
      gap: 8px;
    }

    /* Only a row's own actions take the full width; a nested inline row keeps its button beside
       the text instead of pushing it past the card edge. */
    .apps-row > .apps-actions {
      width: 100%;
      justify-content: flex-end;
    }

    .apps-add-row {
      flex-direction: column;
      align-items: stretch;
    }

    .apps-add-input {
      width: 100%;
    }
  }

  @media (max-width: 640px) {
    .content-grid {
      padding: 0;
      gap: 12px;
    }

    .content-section {
      padding: 0;
      border-radius: 14px;
    }

    .content-section-header {
      padding: 12px;
    }

    .content-section-title h3 {
      font-size: 15px;
    }

    .content-count {
      font-size: 11px;
    }

    .scrollable-list {
      max-height: 300px;
    }

    /* One full-width main action is easier to tap than a squeezed row. */
    .content-section-actions .primary {
      flex: 1 1 100%;
      height: 40px;
    }

    .content-section-actions .content-search {
      flex: 1 1 140px;
    }

    .content-section-actions button,
    .content-section-actions .icon-btn {
      height: 40px;
    }

    .content-section-actions .icon-btn {
      width: 40px;
    }

    .content-search {
      height: 40px;
    }

    .content-search input {
      font-size: 16px;
    }

    .content-section-controls .content-search {
      flex: 1 1 100%;
      height: 40px;
    }

    .keep-control {
      flex: 1 1 120px;
      height: 40px;
    }

    .keep-control .limit-input {
      flex: 1;
      width: auto !important;
      height: 32px;
      font-size: 16px;
    }

    .content-section-controls > button {
      height: 40px;
      padding: 0 18px;
    }

    .content-section-controls > .sort-select {
      flex: 1 1 100%;
      width: 100%;
      height: 40px;
      padding: 0 12px;
      font-size: 16px;
    }

    .note-list,
    .reminder-list,
    .clipboard-list {
      padding: 12px;
      gap: 8px;
    }

    .note-card-body {
      padding: 11px 12px;
    }

    .reminder-item,
    .clipboard-item {
      gap: 10px;
      padding: 10px 10px 10px 12px;
    }

    .note-card .icon-btn,
    .reminder-item .icon-btn,
    .clipboard-actions .icon-btn {
      width: 36px;
      height: 36px;
    }

    .content-empty {
      padding: 24px 12px;
    }

    .reminder-add-row {
      gap: 8px;
      margin: 12px 12px 0;
      padding: 8px;
    }

    .reminder-input {
      flex: 1 1 100%;
    }

    .reminder-when {
      flex: 1 1 150px;
      min-width: 0;
    }

    .reminder-add-row input,
    .reminder-add-row button {
      height: 40px;
      font-size: 16px;
    }

    .reminder-add-row button {
      flex: none;
      min-width: 76px;
      padding: 0 14px;
    }

    .apps-list {
      padding: 12px;
      gap: 8px;
    }

    .apps-row {
      padding: 10px 10px 10px 12px;
    }

    .drive-row {
      padding: 10px 10px 10px 12px;
    }

    .apps-list.scrollable-list.tall-list {
      max-height: 320px;
    }

    .domain-list {
      padding: 10px;
      gap: 8px;
    }

    .webfilter-cols,
    .two-col-grid {
      gap: 12px;
      padding: 12px;
    }

    .apps-add-row,
    .webfilter-col .apps-add-row {
      margin: 12px 12px 0;
      padding: 8px;
    }

    .webfilter-col .apps-add-row {
      margin: 10px 10px 0;
    }

    .apps-add-input {
      height: 40px;
      padding: 0 12px;
      font-size: 16px;
    }

    .apps-add-row .footer-btn {
      height: 40px;
      font-size: 14px;
    }

    .content-search.list-search,
    .webfilter-col .content-search.list-search {
      margin: 12px 12px 0;
      height: 40px;
    }

    .webfilter-col .content-search.list-search {
      margin: 10px 10px 0;
    }

    .panel-tools {
      padding: 12px;
    }

    .panel-tools .sort-select-sm {
      height: 40px;
      padding: 0 12px;
    }

    .sub-label {
      padding: 12px;
    }

    .list-note {
      padding: 10px 12px;
    }

    .content-empty.compact {
      padding: 18px 12px;
    }

    .apps-name {
      font-size: 13px;
    }

    .apps-detail {
      font-size: 11px;
    }

    .footer-btn {
      padding: 6px 12px;
      font-size: 12px;
    }
  }

  /* Loading states */
  @keyframes pulse {
    0%, 100% {
      opacity: 1;
    }
    50% {
      opacity: 0.5;
    }
  }

  .loading {
    animation: pulse 2s cubic-bezier(0.4, 0, 0.6, 1) infinite;
  }

  /* Empty state improvements */
  .content-empty {
    animation: fadeIn 0.5s ease;
    padding: 32px 20px;
  }

  .content-empty.compact {
    padding: 24px 16px;
  }

  .content-locked {
    animation: fadeIn 0.5s ease;
  }
  .window-actions {
    position: relative;
    display: flex;
    flex: none;
    justify-content: flex-end;
  }

  .menu-btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    padding: 0;
    border: 1px solid transparent;
    border-radius: 6px;
    background: transparent;
    color: var(--text-muted);
    transition: background 0.15s ease, color 0.15s ease;
  }

  .menu-btn:hover:not(:disabled) {
    background: var(--surface-hover);
    color: var(--text);
  }

  .menu-btn svg {
    width: 18px;
    height: 18px;
    fill: currentColor;
  }

  .menu-btn:disabled {
    opacity: 0.45;
    cursor: not-allowed;
  }

  /* The row menu is drawn fixed, because the scrolling app list would clip an absolute one. */
  .menu-backdrop {
    position: fixed;
    inset: 0;
    z-index: 40;
    padding: 0;
    border: none;
    border-radius: 0;
    background: transparent;
    cursor: default;
  }

  .window-menu {
    position: fixed;
    z-index: 41;
    display: flex;
    flex-direction: column;
    gap: 2px;
    width: 168px;
    padding: 6px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface);
    box-shadow: 0 12px 28px rgb(0 0 0 / 22%);
  }

  .window-menu-title {
    margin: 0 0 2px;
    padding: 4px 8px 6px;
    border-bottom: 1px solid var(--border);
    color: var(--text-muted);
    font-size: 11px;
    font-weight: 650;
    letter-spacing: 0.04em;
    text-transform: uppercase;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  .window-menu button {
    padding: 7px 8px;
    border: none;
    border-radius: 6px;
    background: transparent;
    color: var(--text);
    font-size: 12.5px;
    text-align: left;
  }

  .window-menu button:hover:not(:disabled) {
    background: var(--surface-hover);
  }

  .window-menu button.danger {
    color: #d9534f;
  }

  .window-menu button:disabled {
    opacity: 0.45;
    cursor: not-allowed;
  }

  .keep-control .limit-input {
    width: 48px !important;
    height: 26px;
    padding: 0;
    border: 0;
    border-radius: 7px;
    background: transparent;
    text-align: center;
    font-size: 13px;
    font-weight: 600;
    font-variant-numeric: tabular-nums;
  }

  .keep-control .limit-input:focus-visible {
    outline: none;
  }

  /* The header control row is one height: search field, size box and its Apply button. */
  .content-section-controls > button {
    height: 34px;
    padding: 0 16px;
    border-radius: 10px;
  }

  .content-section-controls > .sort-select {
    height: 34px;
    padding: 0 10px;
    border-radius: 10px;
  }

  /* PC info: one fixed-height card per PC Checker group. A long group scrolls inside its own card,
     so a single card with forty values cannot push the rest of the page down. */
  .pcinfo-grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
    align-items: start;
    gap: 12px;
    padding: 16px;
  }

  .pcinfo-group {
    display: flex;
    flex-direction: column;
    min-width: 0;
    height: 220px;
    border: 1px solid var(--border);
    border-radius: 10px;
    background: var(--surface-2);
    overflow: hidden;
  }

  .pcinfo-group h4 {
    flex: none;
    margin: 0;
    padding: 10px 12px;
    color: var(--text-muted);
    font-size: 12px;
    letter-spacing: 0.04em;
    text-transform: uppercase;
    border-bottom: 1px solid var(--border);
  }

  .pcinfo-rows {
    flex: 1;
    min-height: 0;
  }

  .pcinfo-row {
    display: flex;
    justify-content: space-between;
    gap: 10px;
    padding: 6px 12px;
    border-bottom: 1px solid var(--border);
    font-size: 12px;
  }

  .pcinfo-row:last-child {
    border-bottom: none;
  }

  .pcinfo-row span:first-child {
    min-width: 0;
    color: var(--text-muted);
    overflow-wrap: anywhere;
  }

  .pcinfo-row span:last-child {
    min-width: 0;
    text-align: right;
    font-variant-numeric: tabular-nums;
    overflow-wrap: anywhere;
    word-break: break-word;
  }

  /* Bandwidth: chart plus busiest apps scroll inside the card, under its fixed header, so a long
     history or a long app list cannot stretch the page. */
  .bandwidth-body {
    height: 280px;
    overflow-y: auto;
    scrollbar-gutter: stable;
  }

  .bandwidth-bars {
    display: flex;
    align-items: flex-end;
    gap: 4px;
    height: 120px;
    padding: 20px 20px 8px;
  }

  .bw-col {
    display: flex;
    flex: 1;
    flex-direction: column;
    align-items: center;
    justify-content: flex-end;
    gap: 4px;
    min-width: 0;
    height: 100%;
  }

  .bw-bar {
    width: 100%;
    max-width: 22px;
    min-height: 2px;
    border-radius: 4px 4px 0 0;
    background: var(--accent);
  }

  .bw-label {
    color: var(--text-muted);
    font-size: 9px;
    white-space: nowrap;
  }

  .notif-controls {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 8px;
  }

  .notif-filters {
    display: inline-flex;
    align-items: center;
    gap: 4px;
  }

  .pill-btn {
    border: 1px solid var(--border);
    background: transparent;
    color: var(--text-muted);
    border-radius: 999px;
    padding: 3px 10px;
    font-size: 12px;
    cursor: pointer;
  }

  .pill-btn.active {
    border-color: var(--accent);
    color: var(--accent);
    background: color-mix(in srgb, var(--accent) 12%, transparent);
  }

  .notif-row.unread {
    border-color: color-mix(in srgb, var(--accent) 35%, var(--border));
  }

  .notif-head {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 6px;
  }

  .notif-dot {
    width: 7px;
    height: 7px;
    border-radius: 999px;
    background: var(--accent);
    flex-shrink: 0;
  }

  .notif-title {
    font-weight: 600;
    font-size: 13px;
  }

  .notif-pin {
    font-size: 10px;
    font-weight: 600;
    color: var(--accent);
    border: 1px solid color-mix(in srgb, var(--accent) 45%, transparent);
    border-radius: 999px;
    padding: 0 6px;
  }

  .notif-detail {
    font-size: 12.5px;
    color: var(--text-muted);
    white-space: pre-wrap;
    word-break: break-word;
  }
</style>
