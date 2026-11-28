using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AppLock.Services.RingLight;

/// <summary>
/// Event-driven microphone (WASAPI capture-session) usage monitor matching CamUsageWin.cpp
/// MicWorkerProc design:
/// <list type="bullet">
///   <item><b>LIVE (WASAPI)</b>: Enumerates all active capture endpoints via
///   IMMDeviceEnumerator, registers IAudioSessionNotification per device and
///   IAudioSessionEvents per session, plus IMMNotificationClient for device
///   hot-plug. Any state change wakes a dedicated MTA worker thread that re-scans all
///   AudioSessionStateActive sessions and resolves their PID to executable name
///   (including WebView2 host-process chain walk with PID-reuse protection).</item>
///   <item><b>Debounce</b>: Bursts are coalesced with a 150 ms trailing-edge debounce,
///   plus a 10 s safety timer, mirroring CamUsageWin.cpp exactly.</item>
/// </list>
/// </summary>
public sealed class MicrophoneUsageMonitor : IDisposable
{
    // ── Constants ──────────────────────────────────────────────────────────────
    private const int DebounceMs       = 150;
    private const int SafetyMs         = 10_000;
    private const int IgnoreWindowMs   = 400;   // suppress callbacks while (re)registering

    // ── State ─────────────────────────────────────────────────────────────────
    private readonly object _lock    = new();
    private readonly object _liveLock = new();

    private bool _isMonitoring;
    private bool _disposed;

    private Thread?               _workerThread;
    private ManualResetEventSlim? _stopEvent;
    private AutoResetEvent?       _wakeEvent;
    private Timer?                _safetyTimer;
    private long                  _ignoreUntilTick;

    private List<LiveMic> _live = new();   // guarded by _liveLock

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Raised on the thread pool when the set of active microphone apps changes.
    /// </summary>
    public event EventHandler<(bool InUse, IReadOnlyList<string> ActiveApps)>? MicrophoneUsageChanged;

    public bool IsMonitoring { get { lock (_lock) return _isMonitoring; } }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed || _isMonitoring) return;
            _isMonitoring = true;
            _stopEvent    = new ManualResetEventSlim(false);
            _wakeEvent    = new AutoResetEvent(false);
            _safetyTimer  = new Timer(_ => WakeMic(), null, SafetyMs, SafetyMs);

            var stopEvt = _stopEvent;
            var wakeEvt = _wakeEvent;
            _workerThread = new Thread(() => WorkerLoop(stopEvt, wakeEvt))
            {
                IsBackground = true,
                Name         = "MicWasapiWorker"
            };
            _workerThread.Start();
        }
    }

    public void Stop()
    {
        ManualResetEventSlim? stopEvt;
        Thread? thread;
        Timer? safety;
        AutoResetEvent? wakeEvt;

        lock (_lock)
        {
            if (!_isMonitoring) return;
            _isMonitoring = false;
            stopEvt  = _stopEvent;
            thread   = _workerThread;
            safety   = _safetyTimer;
            wakeEvt  = _wakeEvent;
            _stopEvent    = null;
            _workerThread = null;
            _safetyTimer  = null;
            _wakeEvent    = null;
        }

        try { safety?.Dispose();  } catch { }
        try { stopEvt?.Set();     } catch { }
        try { thread?.Join(500);  } catch { }
        try { stopEvt?.Dispose(); } catch { }
        try { wakeEvt?.Dispose(); } catch { }

        lock (_liveLock) _live.Clear();
    }

    /// <summary>Snapshot of currently active microphone app names (thread-safe).</summary>
    public IReadOnlyList<string> GetActiveApps()
    {
        List<LiveMic> snap;
        lock (_liveLock) snap = new List<LiveMic>(_live);
        return BuildAppNames(snap);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    // ── Wake helper (matches CamUsageWin.cpp WakeMic) ─────────────────────────

    private void WakeMic()
    {
        if (Environment.TickCount64 < Volatile.Read(ref _ignoreUntilTick)) return;
        AutoResetEvent? ev;
        lock (_lock) ev = _wakeEvent;
        ev?.Set();
    }

    // ── Worker thread (MTA COM) — mirrors CamUsageWin.cpp MicWorkerProc ───────

    private void WorkerLoop(ManualResetEventSlim stopEvt, AutoResetEvent wakeEvt)
    {
        // Mirror CamUsageWin.cpp: MTA COM init
        int hrCom = NativeMethods.CoInitializeEx(nint.Zero, 0 /* COINIT_MULTITHREADED */);

        nint      enumerator = nint.Zero;
        nint      devNotifyPtr = nint.Zero;
        DeviceNotifyCallback? devNotifyCb = null;
        var       devices  = new List<DeviceEntry>();
        var       sessions = new List<SessionEntry>();
        var       lastLive = new List<LiveMic>();
        WaitHandle[] waits = { stopEvt.WaitHandle, wakeEvt };

        try
        {
            for (;;)
            {
                // (Re)create enumerator if audio service wasn't reachable
                if (enumerator == nint.Zero)
                {
                    enumerator = CreateMmDeviceEnumerator();
                    if (enumerator != nint.Zero && devNotifyCb == null)
                    {
                        devNotifyCb  = new DeviceNotifyCallback(this);
                        devNotifyPtr = Marshal.GetComInterfaceForObject(devNotifyCb, typeof(IMMNotificationClient));
                        NativeMethods.RegisterEndpointNotificationCallback(enumerator, devNotifyPtr);
                    }
                }

                var nowLive = new List<LiveMic>();

                if (enumerator != nint.Zero)
                {
                    TeardownSessions(sessions);
                    TeardownDevices(devices);

                    // Ignore-window: suppress WakeMic callbacks fired during registration
                    wakeEvt.Reset();
                    Volatile.Write(ref _ignoreUntilTick, Environment.TickCount64 + IgnoreWindowMs);

                    RegisterAllDevices(enumerator, devices, sessions);

                    // Let the ignore window pass (interruptible by stop)
                    long until = Volatile.Read(ref _ignoreUntilTick);
                    long now   = Environment.TickCount64;
                    if (until > now && stopEvt.Wait((int)(until - now))) break;

                    CollectLive(devices, nowLive);
                }

                bool changed = !ListEquals(nowLive, lastLive);
                if (changed)
                {
                    lastLive = nowLive;
                    lock (_liveLock) _live = new List<LiveMic>(nowLive);
                    NotifyChanged(nowLive);
                }

                // Wait: stop-event (idx 0) or wake-event (idx 1), with safety timeout
                int idx = WaitHandle.WaitAny(waits, enumerator != nint.Zero ? SafetyMs : 5000);
                if (idx == 0) break;  // stop requested

                // idx == 1 (burst): coalesce with debounce — matches CamUsageWin.cpp 150 ms settle
                if (idx == 1 && stopEvt.Wait(DebounceMs)) break;
            }
        }
        catch { /* worker must never throw out */ }
        finally
        {
            TeardownSessions(sessions);
            TeardownDevices(devices);

            if (devNotifyPtr != nint.Zero && enumerator != nint.Zero)
                NativeMethods.UnregisterEndpointNotificationCallback(enumerator, devNotifyPtr);
            if (devNotifyPtr != nint.Zero)
                Marshal.Release(devNotifyPtr);
            if (enumerator != nint.Zero)
                Marshal.Release(enumerator);

            // 0x80010106 = RPC_E_CHANGED_MODE (COM already initialized differently — harmless)
            if ((uint)hrCom != 0x80010106u)
                NativeMethods.CoUninitialize();
        }
    }

    // ── Notification ──────────────────────────────────────────────────────────

    private void NotifyChanged(List<LiveMic> live)
    {
        var names = BuildAppNames(live);
        bool inUse = names.Count > 0;
        try { MicrophoneUsageChanged?.Invoke(this, (inUse, names)); } catch { }
    }

    private static IReadOnlyList<string> BuildAppNames(List<LiveMic> live)
    {
        var names = new List<string>();
        var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var procs = SnapshotProcesses();

        foreach (var m in live)
        {
            uint host = ResolveHostPid(m.Pid, procs);
            string exe = PidToExePath(host);
            if (string.IsNullOrEmpty(exe) && procs.TryGetValue(host, out var pi))
                exe = pi.Exe;

            // Use CameraUsageMonitor's FriendlyAppName which handles package/desktop naming
            bool nonPackaged = string.IsNullOrEmpty(exe) ||
                               !exe.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase);
            string key = string.IsNullOrEmpty(exe) ? $"pid:{host}" : exe;
            string friendly = CameraUsageMonitor.FriendlyAppName(key, nonPackaged);

            if (string.IsNullOrWhiteSpace(friendly) ||
                friendly.Contains("AppLock", StringComparison.OrdinalIgnoreCase))
                continue;

            if (seen.Add(friendly)) names.Add(friendly);
        }
        return names;
    }

    // ── WASAPI device/session helpers ─────────────────────────────────────────

    private struct DeviceEntry
    {
        public nint  Mgr;        // IAudioSessionManager2 (AddRef held)
        public nint  NotifyPtr;  // IAudioSessionNotification COM ptr (AddRef held)
        public string Name;
    }

    private struct SessionEntry
    {
        public nint Ctl;    // IAudioSessionControl (AddRef held)
        public nint EvPtr;  // IAudioSessionEvents COM ptr (AddRef held)
    }

    private static void TeardownSessions(List<SessionEntry> sessions)
    {
        foreach (var s in sessions)
        {
            try { NativeMethods.UnregisterAudioSessionNotification(s.Ctl, s.EvPtr); } catch { }
            try { Marshal.Release(s.EvPtr); } catch { }
            try { Marshal.Release(s.Ctl);   } catch { }
        }
        sessions.Clear();
    }

    private static void TeardownDevices(List<DeviceEntry> devices)
    {
        foreach (var d in devices)
        {
            try { NativeMethods.UnregisterSessionNotification(d.Mgr, d.NotifyPtr); } catch { }
            try { Marshal.Release(d.NotifyPtr); } catch { }
            try { Marshal.Release(d.Mgr);       } catch { }
        }
        devices.Clear();
    }

    private void RegisterAllDevices(nint enumerator, List<DeviceEntry> devices, List<SessionEntry> sessions)
    {
        try
        {
            nint col = NativeMethods.EnumAudioEndpoints(enumerator, 1 /*eCapture*/, 1 /*ACTIVE*/);
            if (col == nint.Zero) return;
            try
            {
                int count = NativeMethods.CollectionGetCount(col);
                for (int i = 0; i < count; i++)
                {
                    nint dev = NativeMethods.CollectionGetItem(col, i);
                    if (dev == nint.Zero) continue;
                    try
                    {
                        string devName = NativeMethods.GetDeviceFriendlyName(dev);
                        nint mgr = NativeMethods.ActivateSessionManager2(dev);
                        if (mgr == nint.Zero) continue;

                        // Register for new sessions on this device
                        var notifyCb  = new SessionNotifyCallback(this);
                        nint notifyPtr = Marshal.GetComInterfaceForObject(notifyCb, typeof(IAudioSessionNotification));
                        bool reg = NativeMethods.RegisterSessionNotification(mgr, notifyPtr) == 0;

                        // Register for state changes on each existing session
                        nint se = NativeMethods.GetSessionEnumerator(mgr);
                        if (se != nint.Zero)
                        {
                            try
                            {
                                int cnt = NativeMethods.SessionEnumGetCount(se);
                                for (int j = 0; j < cnt; j++)
                                {
                                    nint ctl = NativeMethods.SessionEnumGetSession(se, j);
                                    if (ctl == nint.Zero) continue;

                                    var evCb  = new SessionEventsCallback(this);
                                    nint evPtr = Marshal.GetComInterfaceForObject(evCb, typeof(IAudioSessionEvents));
                                    if (NativeMethods.RegisterAudioSessionNotification(ctl, evPtr) == 0)
                                    {
                                        sessions.Add(new SessionEntry { Ctl = ctl, EvPtr = evPtr });
                                    }
                                    else
                                    {
                                        Marshal.Release(evPtr);
                                        Marshal.Release(ctl);
                                    }
                                }
                            }
                            finally { Marshal.Release(se); }
                        }

                        if (reg)
                            devices.Add(new DeviceEntry { Mgr = mgr, NotifyPtr = notifyPtr, Name = devName });
                        else
                        {
                            Marshal.Release(notifyPtr);
                            Marshal.Release(mgr);
                        }
                    }
                    finally { Marshal.Release(dev); }
                }
            }
            finally { Marshal.Release(col); }
        }
        catch { }
    }

    private static void CollectLive(List<DeviceEntry> devices, List<LiveMic> output)
    {
        foreach (var d in devices)
        {
            try
            {
                nint se = NativeMethods.GetSessionEnumerator(d.Mgr);
                if (se == nint.Zero) continue;
                try
                {
                    int cnt = NativeMethods.SessionEnumGetCount(se);
                    for (int j = 0; j < cnt; j++)
                    {
                        nint ctl = NativeMethods.SessionEnumGetSession(se, j);
                        if (ctl == nint.Zero) continue;
                        try
                        {
                            int state = NativeMethods.GetSessionState(ctl);
                            if (state != 1 /*AudioSessionStateActive*/) continue;

                            uint pid = NativeMethods.GetSessionProcessId(ctl);
                            if (pid == 0) continue;

                            if (NativeMethods.IsSystemSoundsSession(ctl) == 0) continue; // S_OK (0) = IS system sounds → skip it

                            output.Add(new LiveMic(pid, d.Name));
                        }
                        finally { Marshal.Release(ctl); }
                    }
                }
                finally { Marshal.Release(se); }
            }
            catch { }
        }

        // De-duplicate (same pid+device) — matches CamUsageWin.cpp BuildLiveRows
        output.Sort((a, b) => a.Pid != b.Pid ? (int)((long)a.Pid - b.Pid) : string.CompareOrdinal(a.DeviceName, b.DeviceName));
        for (int i = output.Count - 1; i > 0; i--)
            if (output[i].Pid == output[i - 1].Pid && output[i].DeviceName == output[i - 1].DeviceName)
                output.RemoveAt(i);
    }

    // ── COM callbacks (all private inner classes) ─────────────────────────────

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class SessionNotifyCallback : IAudioSessionNotification
    {
        private readonly MicrophoneUsageMonitor _owner;
        public SessionNotifyCallback(MicrophoneUsageMonitor owner) => _owner = owner;
        public int OnSessionCreated(nint newSession) { _owner.WakeMic(); return 0; }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class SessionEventsCallback : IAudioSessionEvents
    {
        private readonly MicrophoneUsageMonitor _owner;
        public SessionEventsCallback(MicrophoneUsageMonitor owner) => _owner = owner;
        public int OnDisplayNameChanged(string displayName, ref Guid eventContext) => 0;
        public int OnIconPathChanged(string iconPath, ref Guid eventContext) => 0;
        public int OnSimpleVolumeChanged(float newVolume, bool newMute, ref Guid eventContext) => 0;
        public int OnChannelVolumeChanged(uint channelCount, nint newVolumes, uint changedChannel, ref Guid eventContext) => 0;
        public int OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext) => 0;
        public int OnStateChanged(int newState) { _owner.WakeMic(); return 0; }
        public int OnSessionDisconnected(int disconnectReason) { _owner.WakeMic(); return 0; }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceNotifyCallback : IMMNotificationClient
    {
        private readonly MicrophoneUsageMonitor _owner;
        public DeviceNotifyCallback(MicrophoneUsageMonitor owner) => _owner = owner;
        public int OnDeviceStateChanged(string deviceId, uint newState) { _owner.WakeMic(); return 0; }
        public int OnDeviceAdded(string pwstrDeviceId) { _owner.WakeMic(); return 0; }
        public int OnDeviceRemoved(string pwstrDeviceId) { _owner.WakeMic(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId) { _owner.WakeMic(); return 0; }
        public int OnPropertyValueChanged(string pwstrDeviceId, long key) => 0; // too chatty
    }

    // ── COM interfaces (all private — only used by inner classes) ─────────────

    // IMMNotificationClient {7991EEC9-7E89-4D85-8390-6C703CEC60C0}
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int dataFlow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, long key);
    }

    // IAudioSessionEvents {24918ACC-64B3-37C1-8CA9-74A66E9957A8}
    [ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEvents
    {
        [PreserveSig] int OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string NewDisplayName, ref Guid EventContext);
        [PreserveSig] int OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string NewIconPath, ref Guid EventContext);
        [PreserveSig] int OnSimpleVolumeChanged(float NewVolume, [MarshalAs(UnmanagedType.Bool)] bool NewMute, ref Guid EventContext);
        [PreserveSig] int OnChannelVolumeChanged(uint ChannelCount, nint NewChannelVolumeArray, uint ChangedChannel, ref Guid EventContext);
        [PreserveSig] int OnGroupingParamChanged(ref Guid NewGroupingParam, ref Guid EventContext);
        [PreserveSig] int OnStateChanged(int NewState);
        [PreserveSig] int OnSessionDisconnected(int DisconnectReason);
    }

    // IAudioSessionNotification {641DD20B-4D41-49CC-ABA3-174B9477BB08}
    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(nint NewSession);
    }

    // ── Process helpers (identical to CamUsageWin.cpp / CameraUsageMonitor) ───

    private readonly record struct ProcInfo(uint ParentPid, string Exe);
    private readonly record struct LiveMic(uint Pid, string DeviceName);

    private static Dictionary<uint, ProcInfo> SnapshotProcesses()
    {
        var map  = new Dictionary<uint, ProcInfo>(256);
        nint snap = NativeMethods.CreateToolhelp32Snapshot(2 /*TH32CS_SNAPPROCESS*/, 0);
        if (snap == new nint(-1)) return map;
        try
        {
            var e = new NativeMethods.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>() };
            if (NativeMethods.Process32FirstW(snap, ref e))
                do { map[e.th32ProcessID] = new ProcInfo(e.th32ParentProcessID, e.szExeFile ?? string.Empty); }
                while (NativeMethods.Process32NextW(snap, ref e));
        }
        finally { NativeMethods.CloseHandle(snap); }
        return map;
    }

    private static uint ResolveHostPid(uint pid, Dictionary<uint, ProcInfo> procs)
    {
        uint cur = pid;
        for (int hop = 0; hop < 7; hop++)
        {
            if (!procs.TryGetValue(cur, out var info)) return pid;
            if (!string.Equals(info.Exe, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return cur;
            uint parent = info.ParentPid;
            if (parent == 0 || parent == cur) return pid;
            if (TryGetCreateTime(cur, out ulong tc) && TryGetCreateTime(parent, out ulong tp) && tp > tc)
                return pid;  // PID reuse guard: parent cannot be younger than child
            cur = parent;
        }
        return pid;
    }

    private static bool TryGetCreateTime(uint pid, out ulong t)
    {
        t = 0;
        nint h = NativeMethods.OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
        if (h == nint.Zero) return false;
        try
        {
            if (NativeMethods.GetProcessTimes(h, out long c, out _, out _, out _))
            { t = (ulong)c; return true; }
            return false;
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    private static string PidToExePath(uint pid)
    {
        nint h = NativeMethods.OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
        if (h == nint.Zero) return string.Empty;
        try
        {
            var sb  = new StringBuilder(512);
            int cap = sb.Capacity;
            if (NativeMethods.QueryFullProcessImageNameW(h, 0, sb, ref cap) && cap > 0)
                return sb.ToString(0, cap);
        }
        catch { }
        finally { NativeMethods.CloseHandle(h); }
        return string.Empty;
    }

    private static bool ListEquals(List<LiveMic> a, List<LiveMic> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    // ── WASAPI vtable dispatch helpers ────────────────────────────────────────
    // All COM calls go through vtable pointers (not COM import attributes) so we
    // can target raw nint objects without casting to a managed COM interface type.

    private static nint CreateMmDeviceEnumerator()
    {
        try
        {
            var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
            var iid   = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
            int hr    = NativeMethods.CoCreateInstance(ref clsid, nint.Zero, 23 /*CLSCTX_ALL*/, ref iid, out nint p);
            return hr >= 0 ? p : nint.Zero;
        }
        catch { return nint.Zero; }
    }

    private static class NativeMethods
    {
        // ── Vtable slot delegates ──────────────────────────────────────────────
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DEnumAudioEndpoints(nint @this, int dataFlow, uint stateMask, out nint col);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DRegisterNotify(nint @this, nint cb);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetCount(nint @this, out int count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetItem(nint @this, int index, out nint item);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DOpenPropertyStore(nint @this, uint stgm, out nint store);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DActivate(nint @this, ref Guid riid, uint clsCtx, nint pParams, out nint iface);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetValue(nint @this, ref PropertyKey key, out PropVariant pv);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetSessionEnum(nint @this, out nint se);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetSession(nint @this, int i, out nint session);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetState(nint @this, out int state);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DGetPid(nint @this, out uint pid);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DIsSystem(nint @this);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DRegisterSessionNotify(nint @this, nint notify);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int DRegisterSessionEv(nint @this, nint ev);

        [StructLayout(LayoutKind.Sequential)]
        public struct PropertyKey { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PropVariant { public ushort vt; public ushort r1, r2, r3; public nint pszVal; }

        public static T GetVtable<T>(nint comObj, int slot) where T : Delegate
        {
            nint vtbl = Marshal.ReadIntPtr(comObj);
            nint fn   = Marshal.ReadIntPtr(vtbl, slot * nint.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fn);
        }

        // IMMDeviceEnumerator vtable (after IUnknown 0,1,2):
        //   3: EnumAudioEndpoints  4: GetDefaultAudioEndpoint  5: GetDevice
        //   6: RegisterEndpointNotificationCallback  7: UnregisterEndpointNotificationCallback
        public static nint EnumAudioEndpoints(nint e, int flow, uint mask)
        {
            GetVtable<DEnumAudioEndpoints>(e, 3)(e, flow, mask, out nint col);
            return col;
        }
        public static void RegisterEndpointNotificationCallback(nint e, nint cb)
            => GetVtable<DRegisterNotify>(e, 6)(e, cb);
        public static void UnregisterEndpointNotificationCallback(nint e, nint cb)
            => GetVtable<DRegisterNotify>(e, 7)(e, cb);

        // IMMDeviceCollection vtable (after IUnknown):
        //   3: GetCount  4: Item
        public static int CollectionGetCount(nint col)
        { GetVtable<DGetCount>(col, 3)(col, out int n); return n; }
        public static nint CollectionGetItem(nint col, int i)
        { GetVtable<DGetItem>(col, 4)(col, i, out nint dev); return dev; }

        // IMMDevice vtable (after IUnknown):
        //   3: Activate  4: OpenPropertyStore  5: GetId  6: GetState
        public static nint ActivateSessionManager2(nint dev)
        {
            var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"); // IAudioSessionManager2
            GetVtable<DActivate>(dev, 3)(dev, ref iid, 23 /*CLSCTX_ALL*/, nint.Zero, out nint mgr);
            return mgr;
        }
        public static string GetDeviceFriendlyName(nint dev)
        {
            GetVtable<DOpenPropertyStore>(dev, 4)(dev, 0 /*STGM_READ*/, out nint store);
            if (store == nint.Zero) return string.Empty;
            try
            {
                var key = new PropertyKey { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };
                GetVtable<DGetValue>(store, 5)(store, ref key, out PropVariant pv);
                try { return pv.vt == 31 /*VT_LPWSTR*/ && pv.pszVal != nint.Zero ? Marshal.PtrToStringUni(pv.pszVal) ?? string.Empty : string.Empty; }
                finally { PropVariantClear(ref pv); }
            }
            finally { Marshal.Release(store); }
        }

        // IAudioSessionManager2 vtable (inherits IAudioSessionManager, which inherits IUnknown):
        //   IUnknown:              0=QueryInterface  1=AddRef  2=Release
        //   IAudioSessionManager:  3=GetAudioSessionControl  4=GetSimpleAudioVolume
        //   IAudioSessionManager2: 5=GetSessionEnumerator  6=RegisterSessionNotification
        //                          7=UnregisterSessionNotification  8=RegisterDuckNotification
        public static nint GetSessionEnumerator(nint mgr)
        { GetVtable<DGetSessionEnum>(mgr, 5)(mgr, out nint se); return se; }
        public static int RegisterSessionNotification(nint mgr, nint notify)
            => GetVtable<DRegisterSessionNotify>(mgr, 6)(mgr, notify);   // ← was 7 (bug)
        public static void UnregisterSessionNotification(nint mgr, nint notify)
            => GetVtable<DRegisterSessionNotify>(mgr, 7)(mgr, notify);   // ← was 8 (bug)

        // IAudioSessionEnumerator vtable (after IUnknown):
        //   3: GetCount  4: GetSession
        public static int SessionEnumGetCount(nint se)
        { GetVtable<DGetCount>(se, 3)(se, out int n); return n; }
        public static nint SessionEnumGetSession(nint se, int i)
        { GetVtable<DGetSession>(se, 4)(se, i, out nint ctl); return ctl; }

        // IAudioSessionControl vtable (after IUnknown):
        //   3: GetState  4: GetDisplayName  5: SetDisplayName  6: GetIconPath  7: SetIconPath
        //   8: GetGroupingParam  9: SetGroupingParam  10: RegisterAudioSessionNotification  11: Unregister
        public static int GetSessionState(nint ctl)
        { GetVtable<DGetState>(ctl, 3)(ctl, out int s); return s; }
        public static int RegisterAudioSessionNotification(nint ctl, nint ev)
            => GetVtable<DRegisterSessionEv>(ctl, 10)(ctl, ev);
        public static void UnregisterAudioSessionNotification(nint ctl, nint ev)
            => GetVtable<DRegisterSessionEv>(ctl, 11)(ctl, ev);

        // IAudioSessionControl2 (QI from IAudioSessionControl) vtable:
        //   Extends IAudioSessionControl (12 methods), then:
        //   12: GetSessionIdentifier  13: GetSessionInstanceIdentifier  14: GetProcessId
        //   15: IsSystemSoundsSession  16: SetDuckingPreference
        public static uint GetSessionProcessId(nint ctl)
        {
            // QI to IAudioSessionControl2
            var iid2 = new Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d");
            int hr = Marshal.QueryInterface(ctl, ref iid2, out nint ctl2);
            if (hr != 0 || ctl2 == nint.Zero) return 0;
            try { GetVtable<DGetPid>(ctl2, 14)(ctl2, out uint pid); return pid; }
            finally { Marshal.Release(ctl2); }
        }
        public static int IsSystemSoundsSession(nint ctl)
        {
            var iid2 = new Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d");
            int hr = Marshal.QueryInterface(ctl, ref iid2, out nint ctl2);
            if (hr != 0 || ctl2 == nint.Zero) return -1;
            try { return GetVtable<DIsSystem>(ctl2, 15)(ctl2); }
            finally { Marshal.Release(ctl2); }
        }

        // ── P/Invokes ──────────────────────────────────────────────────────────
        [DllImport("ole32.dll")] public static extern int    CoInitializeEx(nint pvReserved, uint dwCoInit);
        [DllImport("ole32.dll")] public static extern void   CoUninitialize();
        [DllImport("ole32.dll")] public static extern int    CoCreateInstance(ref Guid rclsid, nint pUnkOuter, uint dwClsContext, ref Guid riid, out nint ppv);
        [DllImport("ole32.dll")] public static extern int    PropVariantClear(ref PropVariant pvar);

        [DllImport("kernel32.dll", SetLastError = true)] public static extern nint  CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool Process32FirstW(nint hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool Process32NextW(nint hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern nint  OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool  GetProcessTimes(nint hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool  CloseHandle(nint hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32W
        {
            public uint  dwSize;
            public uint  cntUsage;
            public uint  th32ProcessID;
            public nuint th32DefaultHeapID;
            public uint  th32ModuleID;
            public uint  cntThreads;
            public uint  th32ParentProcessID;
            public int   pcPriClassBase;
            public uint  dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }
    }
}
