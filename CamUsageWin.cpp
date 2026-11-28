// CamUsageWin.cpp
// Windows Desktop app (Win32) that shows LIVE and recent CAMERA + MICROPHONE usage.
//
// Sources of information
//   CAMERA     LIVE   : Media Foundation Sensor Activity Monitor (push callback, gives streaming PIDs).
//   MICROPHONE LIVE   : WASAPI audio sessions on every active capture endpoint
//                       (IAudioSessionManager2 -> sessions in state Active -> process ID).
//                       Event driven: new-session / state-change / device-change callbacks.
//   BOTH       HISTORY: HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\
//                       webcam | microphone   (+ \NonPackaged for classic desktop apps).
//
// Design
//   * Event driven, no 1-second polling. A refresh is triggered by
//         - the camera sensor callback, - the audio worker thread, - RegNotifyChangeKeyValue on both
//           registry keys, - a slow 5 s safety timer. Triggers are debounced (150 ms).
//   * The list is rebuilt only when the data actually changed.
//   * Registry rule identical to Island:  in use  <=>  Start != 0 && Stop == 0, both REG_QWORD.
//   * Stale protection for desktop apps, PID-reuse protection when resolving WebView2 -> host app.
//
// Build: Visual Studio 2022 -> Win32 Project (Empty), add this file, Unicode, C++14 or newer,
//        Windows SDK 10.0.18362+ (for the sensor-activity interfaces).
// Original programmer: Bob Paydar

#include <windows.h>
#include <windowsx.h>
#include <commctrl.h>
#include <tlhelp32.h>
#include <mfapi.h>          // MFStartup
#include <mfidl.h>          // IMFSensorActivityMonitor & friends (SDK 10.0.18362+)
#include <mmdeviceapi.h>    // IMMDeviceEnumerator
#include <audiopolicy.h>    // IAudioSessionManager2 / IAudioSessionControl2
#include <propsys.h>        // IPropertyStore (device friendly name)

#include <algorithm>
#include <atomic>
#include <cwctype>
#include <functional>
#include <iterator>
#include <mutex>
#include <new>
#include <set>
#include <string>
#include <unordered_map>
#include <vector>

#pragma comment(lib, "comctl32.lib")
#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "ole32.lib")

// ---------------------- Constants & IDs ----------------------
static const wchar_t kAppClass[] = L"CamUsageWin32App";
static const wchar_t kAppTitle[] = L"Camera & Microphone Usage Viewer (Win32)";

#define IDC_LIST        1001
#define IDC_REFRESH     1002
#define IDC_CURONLY     1003
#define IDC_STATUS      1004

static const UINT     WM_APP_TRIGGER  = WM_APP + 1;   // "something changed, please refresh soon"
static const UINT_PTR TIMER_SLOW      = 1;            // 5 s safety net
static const UINT_PTR TIMER_DEBOUNCE  = 2;            // 150 ms trailing-edge debounce

static const wchar_t* const REG_BASE_PREFIX =
    L"Software\\Microsoft\\Windows\\CurrentVersion\\CapabilityAccessManager\\ConsentStore\\";

// ---------------------- Data Model --------------------------
struct CamRow {
    std::wstring kind;          // "LIVE (sensor)" | "LIVE (audio)" | "Packaged" | "Desktop"
    std::wstring device;        // "Camera" | "Microphone"
    std::wstring app;           // App key or friendly name
    std::wstring exe;           // Full path (Desktop / LIVE rows)
    bool         activeNow{ false };
    bool         stale{ false };// registry says "in use" but the process is gone
    ULONGLONG    startFt{ 0 };  // FILETIME (100 ns since 1601), UTC
    ULONGLONG    stopFt{ 0 };   // FILETIME, 0 = not available / still active
};

// Globals (UI thread unless noted)
static HINSTANCE g_hInst = nullptr;
static HWND g_hList = nullptr, g_hBtnRefresh = nullptr, g_hChkCurrent = nullptr, g_hStatus = nullptr;
static std::atomic<HWND> g_hMain{ nullptr };      // read from other threads to PostMessage
static std::wstring g_lastSig, g_lastStatus;      // change detection for list / status bar
static HANDLE g_hStopEvt = nullptr;               // manual-reset, signals all worker threads to stop

static void PostTrigger() {
    HWND h = g_hMain.load();
    if (h) PostMessageW(h, WM_APP_TRIGGER, 0, 0);
}

// ---------------------- Small helpers -----------------------
static std::wstring ReplaceAll(const std::wstring& s, wchar_t from, wchar_t to) {
    std::wstring r = s;
    std::replace(r.begin(), r.end(), from, to);
    return r;
}

static std::wstring LeafName(const std::wstring& path) {
    size_t pos = path.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? path : path.substr(pos + 1);
}

static std::wstring ToLower(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) { return (wchar_t)std::towlower(c); });
    return s;
}

static ULONGLONG NowFileTime() {
    FILETIME ft{}; GetSystemTimeAsFileTime(&ft);
    return ((ULONGLONG)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
}

static std::wstring FtToLocalString(ULONGLONG ft) {
    if (ft <= 1) return L"";                       // 0 = none
    FILETIME ftUtc{};
    ftUtc.dwLowDateTime  = static_cast<DWORD>(ft & 0xFFFFFFFFULL);
    ftUtc.dwHighDateTime = static_cast<DWORD>(ft >> 32);

    SYSTEMTIME stUtc{};
    if (!FileTimeToSystemTime(&ftUtc, &stUtc)) return L"";

    SYSTEMTIME stLocal{};
    if (!SystemTimeToTzSpecificLocalTime(nullptr, &stUtc, &stLocal)) return L"";

    wchar_t buf[64];
    swprintf_s(buf, L"%04u-%02u-%02u %02u:%02u:%02u",
        stLocal.wYear, stLocal.wMonth, stLocal.wDay,
        stLocal.wHour, stLocal.wMinute, stLocal.wSecond);
    return buf;
}

// ---------------------- Process helpers ---------------------
struct ProcInfo { DWORD parent; std::wstring exe; };
typedef std::unordered_map<DWORD, ProcInfo> ProcMap;

static ProcMap SnapshotProcesses() {
    ProcMap m;
    HANDLE h = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (h == INVALID_HANDLE_VALUE) return m;
    PROCESSENTRY32W e{}; e.dwSize = sizeof(e);
    if (Process32FirstW(h, &e)) {
        do { m[e.th32ProcessID] = ProcInfo{ e.th32ParentProcessID, e.szExeFile }; }
        while (Process32NextW(h, &e));
    }
    CloseHandle(h);
    return m;
}

// Full image path of a process (handles long paths). Empty if we may not open it (e.g. elevated).
static std::wstring PidToExePath(DWORD pid) {
    HANDLE h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!h) return L"";
    std::wstring result;
    std::wstring buf(512, L'\0');
    for (;;) {
        DWORD len = (DWORD)buf.size();
        if (QueryFullProcessImageNameW(h, 0, &buf[0], &len)) { result.assign(buf.c_str(), len); break; }
        if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || buf.size() >= 32768) break;
        buf.resize(buf.size() * 2);
    }
    CloseHandle(h);
    return result;
}

static bool GetCreateTime(DWORD pid, ULONGLONG& t) {
    HANDLE h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!h) return false;
    FILETIME c{}, e{}, k{}, u{};
    BOOL ok = GetProcessTimes(h, &c, &e, &k, &u);
    CloseHandle(h);
    if (!ok) return false;
    t = ((ULONGLONG)c.dwHighDateTime << 32) | c.dwLowDateTime;
    return true;
}

// WebView2 apps (WhatsApp, Teams, ...) use a child "msedgewebview2.exe". Walk up (max 6 hops) to the
// first ancestor that is not msedgewebview2.exe. Falls back to the original PID if the chain is broken
// (parent exited) or looks like a reused PID (a parent can't be younger than its child).
static DWORD ResolveHostPid(DWORD pid, const ProcMap& procs) {
    DWORD cur = pid;
    for (int hop = 0; hop < 7; ++hop) {
        auto it = procs.find(cur);
        if (it == procs.end()) return pid;
        if (_wcsicmp(it->second.exe.c_str(), L"msedgewebview2.exe") != 0) return cur;

        DWORD parent = it->second.parent;
        if (parent == 0 || parent == cur) return pid;
        ULONGLONG tc = 0, tp = 0;
        if (GetCreateTime(cur, tc) && GetCreateTime(parent, tp) && tp > tc) return pid;   // PID reuse
        cur = parent;
    }
    return pid;
}

// Is a process with this image path running? (unreadable paths -> trust the exe name)
static bool IsDesktopAppRunning(const std::wstring& exePath, const ProcMap& procs) {
    const std::wstring leaf = LeafName(exePath);
    for (const auto& kv : procs) {
        if (_wcsicmp(kv.second.exe.c_str(), leaf.c_str()) != 0) continue;
        std::wstring p = PidToExePath(kv.first);
        if (p.empty() || _wcsicmp(p.c_str(), exePath.c_str()) == 0) return true;
    }
    return false;
}

// ---------------------- Registry (history) ------------------
static bool RegGetQword(HKEY hKey, const wchar_t* valueName, ULONGLONG& out) {
    DWORD type = 0;
    ULONGLONG val = 0;
    DWORD cb = sizeof(val);
    LONG r = RegGetValueW(hKey, nullptr, valueName, RRF_RT_QWORD, &type, &val, &cb);
    if (r == ERROR_SUCCESS && cb == sizeof(val)) { out = val; return true; }
    return false;
}

// Enumerate sub-key names. Never loops forever, tolerates unreadable entries.
template <class F>
static void ForEachSubKey(HKEY parent, F&& fn) {
    int errors = 0;
    for (DWORD i = 0;; ++i) {
        wchar_t name[256];                       // registry key names are limited to 255 chars
        DWORD len = (DWORD)_countof(name);
        LONG r = RegEnumKeyExW(parent, i, name, &len, nullptr, nullptr, nullptr, nullptr);
        if (r == ERROR_NO_MORE_ITEMS) break;
        if (r != ERROR_SUCCESS) { if (++errors > 50) break; continue; }
        fn(std::wstring(name, len));
    }
}

// Island's exact rule: failed Start read => 0, failed Stop read => "not zero" (=> not in use).
static void ReadTimes(HKEY hKey, CamRow& row) {
    ULONGLONG start = 0, stop = 0;
    bool okStart = RegGetQword(hKey, L"LastUsedTimeStart", start);
    bool okStop  = RegGetQword(hKey, L"LastUsedTimeStop", stop);
    row.startFt   = okStart ? start : 0;
    row.stopFt    = okStop ? stop : 0;           // display only
    row.activeNow = okStart && okStop && (start != 0) && (stop == 0);
}

// capName: "webcam" | "microphone"      deviceLabel: text for the Device column
static void LoadRegistryRows(const wchar_t* capName, const wchar_t* deviceLabel, std::vector<CamRow>& out) {
    const std::wstring basePath = std::wstring(REG_BASE_PREFIX) + capName;
    HKEY hBase = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, basePath.c_str(), 0, KEY_READ, &hBase) != ERROR_SUCCESS) return;

    ForEachSubKey(hBase, [&](const std::wstring& name) {
        if (_wcsicmp(name.c_str(), L"NonPackaged") == 0) {
            HKEY hNp = nullptr;
            if (RegOpenKeyExW(hBase, L"NonPackaged", 0, KEY_READ, &hNp) != ERROR_SUCCESS) return;
            ForEachSubKey(hNp, [&](const std::wstring& raw) {
                HKEY hItem = nullptr;
                if (RegOpenKeyExW(hNp, raw.c_str(), 0, KEY_READ, &hItem) != ERROR_SUCCESS) return;
                CamRow row;
                row.kind   = L"Desktop";
                row.device = deviceLabel;
                row.exe    = ReplaceAll(raw, L'#', L'\\');
                row.app    = LeafName(row.exe);
                ReadTimes(hItem, row);
                RegCloseKey(hItem);
                out.push_back(std::move(row));
            });
            RegCloseKey(hNp);
        }
        else {
            HKEY hChild = nullptr;
            if (RegOpenKeyExW(hBase, name.c_str(), 0, KEY_READ, &hChild) != ERROR_SUCCESS) return;
            CamRow row;
            row.kind   = L"Packaged";
            row.device = deviceLabel;
            row.app    = name;
            ReadTimes(hChild, row);
            RegCloseKey(hChild);
            out.push_back(std::move(row));
        }
    });
    RegCloseKey(hBase);
}

// Registry watcher thread: wakes the UI whenever anything under the webcam or microphone key changes.
static HANDLE g_hRegThread = nullptr;

static DWORD WINAPI RegWatchProc(LPVOID) {
    const wchar_t* caps[2] = { L"webcam", L"microphone" };
    HKEY   keys[2]  = { nullptr, nullptr };
    HANDLE evt[2]   = { CreateEventW(nullptr, FALSE, FALSE, nullptr), CreateEventW(nullptr, FALSE, FALSE, nullptr) };
    bool   armed[2] = { false, false };

    for (;;) {
        // (Re)arm only the keys whose notification already fired - never arm twice.
        for (int i = 0; i < 2; ++i) {
            if (armed[i] || !evt[i]) continue;
            if (!keys[i]) {
                std::wstring p = std::wstring(REG_BASE_PREFIX) + caps[i];
                if (RegOpenKeyExW(HKEY_CURRENT_USER, p.c_str(), 0, KEY_NOTIFY | KEY_READ, &keys[i]) != ERROR_SUCCESS) {
                    keys[i] = nullptr;                                   // key may not exist yet
                    continue;
                }
            }
            if (RegNotifyChangeKeyValue(keys[i], TRUE,
                    REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET, evt[i], TRUE) == ERROR_SUCCESS)
                armed[i] = true;
            else { RegCloseKey(keys[i]); keys[i] = nullptr; }
        }

        HANDLE waits[3]; int which[3]; DWORD n = 0;
        waits[n] = g_hStopEvt; which[n++] = -1;
        for (int i = 0; i < 2; ++i) if (armed[i]) { waits[n] = evt[i]; which[n++] = i; }

        DWORD w = WaitForMultipleObjects(n, waits, FALSE, 30000);        // timeout => retry opening missing keys
        if (w == WAIT_TIMEOUT) continue;
        if (w >= WAIT_OBJECT_0 && w < WAIT_OBJECT_0 + n) {
            int idx = which[w - WAIT_OBJECT_0];
            if (idx < 0) break;                                          // stop requested
            armed[idx] = false;
            PostTrigger();
        }
        else break;                                                      // unexpected error
    }
    for (int i = 0; i < 2; ++i) { if (keys[i]) RegCloseKey(keys[i]); if (evt[i]) CloseHandle(evt[i]); }
    return 0;
}

// ---------------------- Live hardware item (camera + mic) ---
struct LiveCam { DWORD pid; std::wstring camera; };          // 'camera' = hardware name (camera or microphone)

static bool LiveLess(const LiveCam& a, const LiveCam& b) {
    return a.pid != b.pid ? a.pid < b.pid : a.camera < b.camera;
}
static bool LiveEq(const LiveCam& a, const LiveCam& b) { return a.pid == b.pid && a.camera == b.camera; }

// Small COM boilerplate for our callback objects
template <class Iface>
class ComSink : public Iface {
    LONG m_ref = 1;
public:
    virtual ~ComSink() {}
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(Iface)) {
            *ppv = static_cast<Iface*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        ULONG r = InterlockedDecrement(&m_ref);
        if (r == 0) delete this;
        return r;
    }
};

// ---------------------- CAMERA: Sensor Activity Monitor -----
class SensorCallback : public IMFSensorActivitiesReportCallback {
    LONG m_ref = 1;
public:
    std::mutex mtx;
    std::vector<LiveCam> live;          // sorted; currently streaming processes
    volatile LONG reports = 0;          // diagnostics: how many reports Windows sent

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFSensorActivitiesReportCallback) ||
            riid == __uuidof(IAgileObject)) {
            *ppv = static_cast<IMFSensorActivitiesReportCallback*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        ULONG r = InterlockedDecrement(&m_ref);
        if (r == 0) delete this;
        return r;
    }

    // Runs on a Media Foundation worker thread. Must never throw back into Windows.
    STDMETHODIMP OnActivitiesReport(IMFSensorActivitiesReport* report) override {
        try {
            std::vector<LiveCam> now;
            ULONG nReports = 0;
            if (report && SUCCEEDED(report->GetCount(&nReports))) {
                for (ULONG i = 0; i < nReports; ++i) {
                    IMFSensorActivityReport* act = nullptr;
                    if (FAILED(report->GetActivityReport(i, &act)) || !act) continue;

                    wchar_t camName[256] = L"";
                    ULONG written = 0;
                    act->GetFriendlyName(camName, (ULONG)_countof(camName), &written);
                    camName[_countof(camName) - 1] = L'\0';

                    ULONG nProc = 0;
                    if (SUCCEEDED(act->GetProcessCount(&nProc))) {
                        for (ULONG j = 0; j < nProc; ++j) {
                            IMFSensorProcessActivity* pa = nullptr;
                            if (FAILED(act->GetProcessActivity(j, &pa)) || !pa) continue;
                            BOOL streaming = FALSE; ULONG pid = 0;
                            if (SUCCEEDED(pa->GetStreamingState(&streaming)) && streaming &&
                                SUCCEEDED(pa->GetProcessId(&pid))) {
                                now.push_back(LiveCam{ pid, camName });
                            }
                            pa->Release();
                        }
                    }
                    act->Release();
                }
            }
            std::sort(now.begin(), now.end(), LiveLess);

            bool changed;
            {
                std::lock_guard<std::mutex> lk(mtx);
                changed = !(now.size() == live.size() &&
                            std::equal(now.begin(), now.end(), live.begin(), LiveEq));
                if (changed) live.swap(now);       // replace the whole list, exactly like Island
            }
            InterlockedIncrement(&reports);
            if (changed) PostTrigger();
        }
        catch (...) { /* swallow: exceptions must not cross the COM boundary */ }
        return S_OK;
    }
};

typedef HRESULT(WINAPI* PFN_MFCreateSensorActivityMonitor)(IMFSensorActivitiesReportCallback*,
                                                           IMFSensorActivityMonitor**);

static SensorCallback*           g_cb = nullptr;
static IMFSensorActivityMonitor* g_monitor = nullptr;
static bool                      g_mfStarted = false;
static bool                      g_sensorSupported = true;       // false => OS lacks the API, don't retry
static HRESULT                   g_sensorHr = E_FAIL;
static const wchar_t*            g_sensorStep = L"not started";

static void StopSensorMonitor() {
    if (g_monitor) { g_monitor->Stop(); g_monitor->Release(); g_monitor = nullptr; }
    if (g_cb) { g_cb->Release(); g_cb = nullptr; }
    if (g_mfStarted) { MFShutdown(); g_mfStarted = false; }
}

static void StartSensorMonitor() {
    if (g_monitor) return;                                       // already running

    g_sensorStep = L"LoadLibrary(mfsensorgroup.dll)";
    static HMODULE h = nullptr;                                  // load once, even if we retry later
    if (!h) h = LoadLibraryW(L"mfsensorgroup.dll");
    if (!h) { g_sensorHr = HRESULT_FROM_WIN32(GetLastError()); g_sensorSupported = false; return; }

    g_sensorStep = L"GetProcAddress(MFCreateSensorActivityMonitor)";
    auto create = (PFN_MFCreateSensorActivityMonitor)GetProcAddress(h, "MFCreateSensorActivityMonitor");
    if (!create) { g_sensorHr = HRESULT_FROM_WIN32(GetLastError()); g_sensorSupported = false; return; }

    g_sensorStep = L"MFStartup";
    g_sensorHr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
    if (FAILED(g_sensorHr)) return;
    g_mfStarted = true;

    g_sensorStep = L"MFCreateSensorActivityMonitor";
    g_cb = new (std::nothrow) SensorCallback();
    if (!g_cb) { g_sensorHr = E_OUTOFMEMORY; StopSensorMonitor(); return; }
    g_sensorHr = create(g_cb, &g_monitor);
    if (FAILED(g_sensorHr)) { g_monitor = nullptr; StopSensorMonitor(); return; }

    g_sensorStep = L"IMFSensorActivityMonitor::Start";
    g_sensorHr = g_monitor->Start();
    if (FAILED(g_sensorHr)) { StopSensorMonitor(); return; }

    g_sensorStep = L"running";
}

// ---------------------- MICROPHONE: WASAPI audio sessions ----
// A capture session in state Active == some process is recording from that microphone right now.
// Everything below runs on ONE dedicated worker thread (MTA). The COM callbacks only set an event.
static std::mutex            g_micMtx;
static std::vector<LiveCam>  g_micLive;                 // sorted; guarded by g_micMtx
static std::atomic<int>      g_micState{ 0 };           // 0 starting, 1 running, 2 audio service unavailable
static HANDLE                g_hMicWake = nullptr;      // auto-reset: "rescan please"
static HANDLE                g_hMicThread = nullptr;
static std::atomic<ULONGLONG> g_micIgnoreUntil{ 0 };    // callbacks are ignored while we (re)register

static void WakeMic() {
    // Registering a notification can make Windows call us back for already-existing sessions.
    // Ignoring callbacks during the registration window prevents a rescan feedback loop.
    if (GetTickCount64() < g_micIgnoreUntil.load()) return;
    if (g_hMicWake) SetEvent(g_hMicWake);
}

class MicSessEvents : public ComSink<IAudioSessionEvents> {
public:
    STDMETHODIMP OnDisplayNameChanged(LPCWSTR, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnIconPathChanged(LPCWSTR, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnSimpleVolumeChanged(float, BOOL, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnChannelVolumeChanged(DWORD, float[], DWORD, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnGroupingParamChanged(LPCGUID, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnStateChanged(AudioSessionState) override { WakeMic(); return S_OK; }
    STDMETHODIMP OnSessionDisconnected(AudioSessionDisconnectReason) override { WakeMic(); return S_OK; }
};

class MicNewSession : public ComSink<IAudioSessionNotification> {
public:
    STDMETHODIMP OnSessionCreated(IAudioSessionControl*) override { WakeMic(); return S_OK; }
};

class MicDeviceNotify : public ComSink<IMMNotificationClient> {
public:
    STDMETHODIMP OnDeviceStateChanged(LPCWSTR, DWORD) override { WakeMic(); return S_OK; }
    STDMETHODIMP OnDeviceAdded(LPCWSTR) override { WakeMic(); return S_OK; }
    STDMETHODIMP OnDeviceRemoved(LPCWSTR) override { WakeMic(); return S_OK; }
    STDMETHODIMP OnDefaultDeviceChanged(EDataFlow, ERole, LPCWSTR) override { WakeMic(); return S_OK; }
    STDMETHODIMP OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) override { return S_OK; }   // too chatty
};

struct MicDev  { IAudioSessionManager2* mgr; IAudioSessionNotification* notif; std::wstring name; };
struct MicSess { IAudioSessionControl* ctl; IAudioSessionEvents* ev; };

// PKEY_Device_FriendlyName ({a45c254e-df1c-4efd-8020-67d146a850e0}, 14) - declared here to avoid link issues
static const PROPERTYKEY kPkeyFriendlyName =
    { { 0xa45c254e, 0xdf1c, 0x4efd, { 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0 } }, 14 };

static std::wstring DeviceName(IMMDevice* dev) {
    std::wstring name;
    IPropertyStore* ps = nullptr;
    if (SUCCEEDED(dev->OpenPropertyStore(STGM_READ, &ps)) && ps) {
        PROPVARIANT pv; PropVariantInit(&pv);
        if (SUCCEEDED(ps->GetValue(kPkeyFriendlyName, &pv)) && pv.vt == VT_LPWSTR && pv.pwszVal)
            name = pv.pwszVal;
        PropVariantClear(&pv);
        ps->Release();
    }
    return name;
}

static void MicTeardown(std::vector<MicDev>& devs, std::vector<MicSess>& sess) {
    for (auto& s : sess) {                                        // unregister BEFORE releasing
        s.ctl->UnregisterAudioSessionNotification(s.ev);
        s.ev->Release();
        s.ctl->Release();
    }
    sess.clear();
    for (auto& d : devs) {
        d.mgr->UnregisterSessionNotification(d.notif);
        d.notif->Release();
        d.mgr->Release();
    }
    devs.clear();
}

// Register for events on every active capture endpoint and on each of its existing sessions.
static void MicRegisterAll(IMMDeviceEnumerator* en, std::vector<MicDev>& devs, std::vector<MicSess>& sess) {
    IMMDeviceCollection* col = nullptr;
    if (FAILED(en->EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, &col)) || !col) return;
    UINT n = 0; col->GetCount(&n);

    for (UINT i = 0; i < n; ++i) {
        IMMDevice* dev = nullptr;
        if (FAILED(col->Item(i, &dev)) || !dev) continue;
        std::wstring name = DeviceName(dev);

        IAudioSessionManager2* mgr = nullptr;
        if (SUCCEEDED(dev->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, (void**)&mgr)) && mgr) {
            MicNewSession* notif = new (std::nothrow) MicNewSession();
            bool registered = notif && SUCCEEDED(mgr->RegisterSessionNotification(notif));

            IAudioSessionEnumerator* se = nullptr;
            if (SUCCEEDED(mgr->GetSessionEnumerator(&se)) && se) {
                int cnt = 0; se->GetCount(&cnt);
                for (int j = 0; j < cnt; ++j) {
                    IAudioSessionControl* ctl = nullptr;
                    if (FAILED(se->GetSession(j, &ctl)) || !ctl) continue;
                    MicSessEvents* ev = new (std::nothrow) MicSessEvents();
                    if (ev && SUCCEEDED(ctl->RegisterAudioSessionNotification(ev))) {
                        sess.push_back(MicSess{ ctl, ev });       // we keep both references
                        continue;
                    }
                    if (ev) ev->Release();
                    ctl->Release();
                }
                se->Release();
            }

            if (registered) devs.push_back(MicDev{ mgr, notif, name });   // keeps mgr + notif
            else { if (notif) notif->Release(); mgr->Release(); }
        }
        dev->Release();
    }
    col->Release();
}

// Authoritative read: which processes have an ACTIVE capture session right now?
static void MicCollectLive(const std::vector<MicDev>& devs, std::vector<LiveCam>& out) {
    for (const auto& d : devs) {
        IAudioSessionEnumerator* se = nullptr;
        if (FAILED(d.mgr->GetSessionEnumerator(&se)) || !se) continue;
        int cnt = 0; se->GetCount(&cnt);
        for (int j = 0; j < cnt; ++j) {
            IAudioSessionControl* ctl = nullptr;
            if (FAILED(se->GetSession(j, &ctl)) || !ctl) continue;
            IAudioSessionControl2* c2 = nullptr;
            if (SUCCEEDED(ctl->QueryInterface(__uuidof(IAudioSessionControl2), (void**)&c2)) && c2) {
                AudioSessionState st = AudioSessionStateInactive;
                DWORD pid = 0;
                if (SUCCEEDED(c2->GetState(&st)) && st == AudioSessionStateActive &&
                    SUCCEEDED(c2->GetProcessId(&pid)) && pid != 0 &&
                    c2->IsSystemSoundsSession() != S_OK) {
                    out.push_back(LiveCam{ pid, d.name });
                }
                c2->Release();
            }
            ctl->Release();
        }
        se->Release();
    }
    std::sort(out.begin(), out.end(), LiveLess);
    out.erase(std::unique(out.begin(), out.end(), LiveEq), out.end());
}

static DWORD WINAPI MicWorkerProc(LPVOID) {
    HRESULT hrCom = CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    IMMDeviceEnumerator* en = nullptr;
    MicDeviceNotify* dn = nullptr;
    std::vector<MicDev> devs;
    std::vector<MicSess> sess;
    int lastState = -1;

    for (;;) {
        // (Re)create the enumerator if the audio service wasn't available before
        if (!en) {
            if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                           __uuidof(IMMDeviceEnumerator), (void**)&en)) && en) {
                dn = new (std::nothrow) MicDeviceNotify();
                if (dn && FAILED(en->RegisterEndpointNotificationCallback(dn))) { dn->Release(); dn = nullptr; }
            } else en = nullptr;
        }

        std::vector<LiveCam> now;
        if (en) {
            MicTeardown(devs, sess);
            ResetEvent(g_hMicWake);
            g_micIgnoreUntil.store(GetTickCount64() + 400);       // swallow registration-time callbacks
            MicRegisterAll(en, devs, sess);

            // let the ignore window pass (interruptible), then read the authoritative state
            ULONGLONG until = g_micIgnoreUntil.load(), tick = GetTickCount64();
            if (until > tick && WaitForSingleObject(g_hStopEvt, (DWORD)(until - tick)) == WAIT_OBJECT_0) break;
            MicCollectLive(devs, now);
            g_micState.store(1);
        }
        else g_micState.store(2);

        bool changed;
        {
            std::lock_guard<std::mutex> lk(g_micMtx);
            changed = !(now.size() == g_micLive.size() &&
                        std::equal(now.begin(), now.end(), g_micLive.begin(), LiveEq));
            if (changed) g_micLive.swap(now);
        }
        if (changed || lastState != g_micState.load()) { lastState = g_micState.load(); PostTrigger(); }

        HANDLE waits[2] = { g_hStopEvt, g_hMicWake };
        DWORD w = WaitForMultipleObjects(2, waits, FALSE, en ? 10000 : 5000);   // timeouts = safety rescan / retry
        if (w == WAIT_OBJECT_0) break;
        if (w == WAIT_OBJECT_0 + 1)                                              // burst? let it settle
            if (WaitForSingleObject(g_hStopEvt, 150) == WAIT_OBJECT_0) break;
    }

    MicTeardown(devs, sess);
    if (en && dn) en->UnregisterEndpointNotificationCallback(dn);
    if (dn) dn->Release();
    if (en) en->Release();
    if (SUCCEEDED(hrCom)) CoUninitialize();
    return 0;
}

// ---------------------- LIVE rows (camera + mic) ------------
// LIVE rows keep a stable "first seen" time, so the row doesn't change every refresh.
static std::unordered_map<std::wstring, ULONGLONG> g_firstSeen;

struct LiveItem { DWORD pid; std::wstring hw; const wchar_t* kind; const wchar_t* device; };

static void BuildLiveRows(std::vector<CamRow>& rows, const std::function<const ProcMap&()>& getProcs) {
    std::vector<LiveItem> items;
    if (g_cb) {
        std::lock_guard<std::mutex> lk(g_cb->mtx);
        for (const auto& c : g_cb->live) items.push_back(LiveItem{ c.pid, c.camera, L"LIVE (sensor)", L"Camera" });
    }
    {
        std::lock_guard<std::mutex> lk(g_micMtx);
        for (const auto& m : g_micLive) items.push_back(LiveItem{ m.pid, m.camera, L"LIVE (audio)", L"Microphone" });
    }
    if (items.empty()) { g_firstSeen.clear(); return; }

    const ProcMap& procs = getProcs();
    const DWORD selfPid = GetCurrentProcessId();
    const ULONGLONG now = NowFileTime();
    std::set<std::wstring> seen;

    for (const auto& it : items) {
        DWORD host = ResolveHostPid(it.pid, procs);
        if (host == selfPid) continue;                           // ignore ourselves

        std::wstring path = PidToExePath(host);
        if (path.empty()) {                                      // elevated/protected: use snapshot name
            auto p = procs.find(host);
            if (p != procs.end()) path = p->second.exe;
        }
        std::wstring key = ToLower(path.empty() ? (L"pid:" + std::to_wstring(host)) : path)
                         + L"|" + it.device + L"|" + it.hw;
        if (!seen.insert(key).second) continue;                  // several procs of one app -> one row

        auto fs = g_firstSeen.find(key);
        if (fs == g_firstSeen.end()) fs = g_firstSeen.emplace(key, now).first;

        CamRow r;
        r.kind      = it.kind;
        r.device    = it.device;
        r.exe       = path;
        r.app       = path.empty() ? (L"PID " + std::to_wstring(host)) : LeafName(path);
        if (!it.hw.empty()) r.app += L"  [" + it.hw + L"]";
        r.activeNow = true;
        r.startFt   = fs->second;
        r.stopFt    = 0;
        rows.push_back(std::move(r));
    }
    for (auto g = g_firstSeen.begin(); g != g_firstSeen.end();)  // forget sessions that ended
        g = seen.count(g->first) ? std::next(g) : g_firstSeen.erase(g);
}

// ---------------------- UI ----------------------------------
static void ListView_SetupColumns(HWND hList) {
    ListView_DeleteAllItems(hList);
    while (ListView_DeleteColumn(hList, 0)) {}

    LVCOLUMNW col{};
    col.mask = LVCF_TEXT | LVCF_WIDTH | LVCF_SUBITEM;

    col.pszText = const_cast<wchar_t*>(L"Kind");       col.cx = 105; col.iSubItem = 0; ListView_InsertColumn(hList, 0, &col);
    col.pszText = const_cast<wchar_t*>(L"Device");     col.cx = 85;  col.iSubItem = 1; ListView_InsertColumn(hList, 1, &col);
    col.pszText = const_cast<wchar_t*>(L"App");        col.cx = 280; col.iSubItem = 2; ListView_InsertColumn(hList, 2, &col);
    col.pszText = const_cast<wchar_t*>(L"EXE");        col.cx = 340; col.iSubItem = 3; ListView_InsertColumn(hList, 3, &col);
    col.pszText = const_cast<wchar_t*>(L"Active");     col.cx = 65;  col.iSubItem = 4; ListView_InsertColumn(hList, 4, &col);
    col.pszText = const_cast<wchar_t*>(L"Last Start"); col.cx = 140; col.iSubItem = 5; ListView_InsertColumn(hList, 5, &col);
    col.pszText = const_cast<wchar_t*>(L"Last Stop");  col.cx = 140; col.iSubItem = 6; ListView_InsertColumn(hList, 6, &col);
}

static void ListView_Populate(HWND hList, const std::vector<CamRow>& src, bool currentOnly) {
    SendMessageW(hList, WM_SETREDRAW, FALSE, 0);                 // no flicker while rebuilding
    ListView_DeleteAllItems(hList);

    int i = 0;
    for (const auto& r : src) {
        if (currentOnly && !r.activeNow) continue;

        std::wstring active = r.activeNow ? L"Yes" : (r.stale ? L"Stale?" : L"No");
        std::wstring startS = FtToLocalString(r.startFt);
        std::wstring stopS  = FtToLocalString(r.stopFt);

        LVITEMW item{};
        item.mask    = LVIF_TEXT;
        item.iItem   = i;
        item.pszText = const_cast<wchar_t*>(r.kind.c_str());
        int idx = ListView_InsertItem(hList, &item);
        if (idx < 0) continue;

        ListView_SetItemText(hList, idx, 1, const_cast<wchar_t*>(r.device.c_str()));
        ListView_SetItemText(hList, idx, 2, const_cast<wchar_t*>(r.app.c_str()));
        ListView_SetItemText(hList, idx, 3, const_cast<wchar_t*>(r.exe.c_str()));
        ListView_SetItemText(hList, idx, 4, const_cast<wchar_t*>(active.c_str()));
        ListView_SetItemText(hList, idx, 5, const_cast<wchar_t*>(startS.c_str()));
        ListView_SetItemText(hList, idx, 6, const_cast<wchar_t*>(stopS.c_str()));
        ++i;
    }
    SendMessageW(hList, WM_SETREDRAW, TRUE, 0);
    InvalidateRect(hList, nullptr, TRUE);
}

static void SetStatus(const std::wstring& text) {
    if (text == g_lastStatus) return;
    g_lastStatus = text;
    int parts[1] = { -1 };
    SendMessageW(g_hStatus, SB_SETPARTS, 1, (LPARAM)parts);
    SendMessageW(g_hStatus, SB_SETTEXT, 0, (LPARAM)text.c_str());
}

static void DoRefresh(bool force) {
    try {
        // Process snapshot is taken lazily, only if something needs it.
        ProcMap procs; bool haveProcs = false;
        std::function<const ProcMap&()> getProcs = [&]() -> const ProcMap& {
            if (!haveProcs) { procs = SnapshotProcesses(); haveProcs = true; }
            return procs;
        };

        std::vector<CamRow> reg;
        LoadRegistryRows(L"webcam", L"Camera", reg);
        LoadRegistryRows(L"microphone", L"Microphone", reg);
        std::sort(reg.begin(), reg.end(), [](const CamRow& a, const CamRow& b) {
            if (a.activeNow != b.activeNow) return a.activeNow > b.activeNow;
            return a.startFt > b.startFt;
        });

        // Stale protection for registry entries of desktop apps
        for (auto& r : reg) {
            if (r.activeNow && r.kind == L"Desktop" && !IsDesktopAppRunning(r.exe, getProcs())) {
                r.activeNow = false;
                r.stale = true;
            }
        }

        std::vector<CamRow> rows;
        BuildLiveRows(rows, getProcs);
        rows.insert(rows.end(), reg.begin(), reg.end());

        const bool curOnly = (Button_GetCheck(g_hChkCurrent) == BST_CHECKED);

        // Rebuild the list only when something visible changed
        std::wstring sig = curOnly ? L"1" : L"0";
        for (const auto& r : rows) {
            sig += r.kind; sig += L'\x1f'; sig += r.device; sig += L'\x1f'; sig += r.app; sig += L'\x1f';
            sig += r.exe; sig += L'\x1f';
            sig += (r.activeNow ? L'Y' : (r.stale ? L'S' : L'N')); sig += L'\x1f';
            sig += std::to_wstring(r.startFt); sig += L'\x1f'; sig += std::to_wstring(r.stopFt); sig += L'\x1e';
        }
        if (force || sig != g_lastSig) {
            g_lastSig = sig;
            ListView_Populate(g_hList, rows, curOnly);
        }

        wchar_t cam[200], st[512];
        if (g_monitor) wcscpy_s(cam, L"running");
        else swprintf_s(cam, L"%s (0x%08X), registry only", g_sensorStep, (unsigned)g_sensorHr);
        const int ms = g_micState.load();
        const wchar_t* mic = (ms == 1) ? L"running" : (ms == 2 ? L"audio service unavailable, registry only" : L"starting");
        swprintf_s(st, L"Ready - Bob Paydar | Camera live: %s | Mic live: %s | rows: %zu", cam, mic, rows.size());
        SetStatus(st);
    }
    catch (...) {
        SetStatus(L"Refresh failed (out of memory?) - will retry");
    }
}

static void ResizeLayout(HWND hWnd) {
    if (!g_hStatus || !g_hList || !g_hBtnRefresh || !g_hChkCurrent) return;   // WM_SIZE can arrive early
    RECT rc{}; GetClientRect(hWnd, &rc);

    SendMessageW(g_hStatus, WM_SIZE, 0, 0);
    RECT rcStatus{}; GetWindowRect(g_hStatus, &rcStatus);
    int sbHeight = rcStatus.bottom - rcStatus.top;

    int padding = 8;
    int btnW = 100, btnH = 28;
    int chkW = 140, chkH = 24;
    int topBarH = btnH + padding * 2;

    MoveWindow(g_hBtnRefresh, padding, padding, btnW, btnH, TRUE);
    MoveWindow(g_hChkCurrent, padding + btnW + 10, padding + 2, chkW, chkH, TRUE);

    int listY = topBarH;
    int listH = std::max<int>(0, rc.bottom - listY - sbHeight);
    MoveWindow(g_hList, 0, listY, rc.right - rc.left, listH, TRUE);
}

static void InitListView(HWND hList) {
    DWORD ex = ListView_GetExtendedListViewStyle(hList);
    ex |= LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER;
    ListView_SetExtendedListViewStyle(hList, ex);
    ListView_SetupColumns(hList);
}

// ---------------------- Win32 Boilerplate -------------------
static LRESULT CALLBACK WndProc(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
    case WM_CREATE:
        g_hMain.store(hWnd);

        g_hBtnRefresh = CreateWindowExW(0, L"BUTTON", L"Refresh",
            WS_CHILD | WS_VISIBLE | WS_TABSTOP,
            0, 0, 0, 0, hWnd, (HMENU)IDC_REFRESH, g_hInst, nullptr);

        g_hChkCurrent = CreateWindowExW(0, L"BUTTON", L"Current only",
            WS_CHILD | WS_VISIBLE | BS_AUTOCHECKBOX | WS_TABSTOP,
            0, 0, 0, 0, hWnd, (HMENU)IDC_CURONLY, g_hInst, nullptr);

        g_hList = CreateWindowExW(WS_EX_CLIENTEDGE, WC_LISTVIEWW, L"",
            WS_CHILD | WS_VISIBLE | LVS_REPORT | LVS_SHOWSELALWAYS,
            0, 0, 0, 0, hWnd, (HMENU)IDC_LIST, g_hInst, nullptr);

        g_hStatus = CreateWindowExW(0, STATUSCLASSNAMEW, L"",
            WS_CHILD | WS_VISIBLE, 0, 0, 0, 0, hWnd, (HMENU)IDC_STATUS, g_hInst, nullptr);

        InitListView(g_hList);
        ResizeLayout(hWnd);

        g_hStopEvt  = CreateEventW(nullptr, TRUE, FALSE, nullptr);    // manual-reset
        g_hMicWake  = CreateEventW(nullptr, FALSE, FALSE, nullptr);   // auto-reset

        StartSensorMonitor();                                         // camera live source (push)
        if (g_hStopEvt) g_hRegThread = CreateThread(nullptr, 0, RegWatchProc, nullptr, 0, nullptr);
        if (g_hStopEvt && g_hMicWake) g_hMicThread = CreateThread(nullptr, 0, MicWorkerProc, nullptr, 0, nullptr);

        DoRefresh(true);
        SetTimer(hWnd, TIMER_SLOW, 5000, nullptr);                    // safety net only
        return 0;

    case WM_APP_TRIGGER:
        SetTimer(hWnd, TIMER_DEBOUNCE, 150, nullptr);                 // coalesce bursts into one refresh
        return 0;

    case WM_TIMER:
        if (wParam == TIMER_DEBOUNCE) {
            KillTimer(hWnd, TIMER_DEBOUNCE);
            DoRefresh(false);
        }
        else if (wParam == TIMER_SLOW) {
            if (!g_monitor && g_sensorSupported) StartSensorMonitor();   // retry a failed start
            DoRefresh(false);                                         // re-evaluates stale entries
        }
        return 0;

    case WM_SIZE:
        ResizeLayout(hWnd);
        return 0;

    case WM_COMMAND:
        switch (LOWORD(wParam)) {
        case IDC_REFRESH:
            DoRefresh(true);
            return 0;
        case IDC_CURONLY:
            DoRefresh(false);                                         // signature includes the filter flag
            return 0;
        }
        break;

    case WM_DESTROY:
        KillTimer(hWnd, TIMER_SLOW);
        KillTimer(hWnd, TIMER_DEBOUNCE);
        g_hMain.store(nullptr);                                       // background threads stop posting
        if (g_hStopEvt) SetEvent(g_hStopEvt);
        if (g_hRegThread) { WaitForSingleObject(g_hRegThread, 3000); CloseHandle(g_hRegThread); g_hRegThread = nullptr; }
        if (g_hMicThread) { WaitForSingleObject(g_hMicThread, 5000); CloseHandle(g_hMicThread); g_hMicThread = nullptr; }
        if (g_hMicWake) { CloseHandle(g_hMicWake); g_hMicWake = nullptr; }
        if (g_hStopEvt) { CloseHandle(g_hStopEvt); g_hStopEvt = nullptr; }
        StopSensorMonitor();
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hWnd, msg, wParam, lParam);
}

int APIENTRY wWinMain(HINSTANCE hInstance, HINSTANCE, LPWSTR, int nCmdShow) {
    g_hInst = hInstance;

    // Island initialises COM as multithreaded before starting the sensor monitor.
    // (RPC_E_CHANGED_MODE just means COM was already initialised - harmless.)
    HRESULT hrCom = CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    INITCOMMONCONTROLSEX icc{ sizeof(icc), ICC_LISTVIEW_CLASSES | ICC_BAR_CLASSES };
    InitCommonControlsEx(&icc);

    WNDCLASSEXW wc{ sizeof(wc) };
    wc.lpfnWndProc = WndProc;
    wc.hInstance = hInstance;
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    wc.hIcon = LoadIcon(nullptr, IDI_APPLICATION);
    wc.hIconSm = wc.hIcon;
    wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
    wc.lpszClassName = kAppClass;

    int exitCode = 0;
    if (RegisterClassExW(&wc)) {
        HWND hWnd = CreateWindowExW(0, kAppClass, kAppTitle,
            WS_OVERLAPPEDWINDOW | WS_VISIBLE,
            CW_USEDEFAULT, CW_USEDEFAULT, 1150, 560,
            nullptr, nullptr, hInstance, nullptr);

        if (hWnd) {
            ShowWindow(hWnd, nCmdShow);
            UpdateWindow(hWnd);

            MSG msg{};
            while (GetMessageW(&msg, nullptr, 0, 0) > 0) {            // > 0: also stops on -1 (error)
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
            exitCode = (int)msg.wParam;
        }
    }

    if (SUCCEEDED(hrCom)) CoUninitialize();
    return exitCode;
}