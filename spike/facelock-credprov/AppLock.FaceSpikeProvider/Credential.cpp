#define SECURITY_WIN32

#include "Credential.h"
#include "Provider.h"
#include "Guids.h"

#include <ntsecapi.h>
#include <wincodec.h>
#include <stdio.h>
#include <string>
#include <vector>

#pragma comment(lib, "advapi32.lib")

extern LONG g_cDllRef;
extern void ProviderLog(const char* stage, long value);

// ── Automatic retry after a missed face ─────────────────────────────────────

// Time between the end of one try and the start of the next, so the reason on
// the tile stays readable for a moment.
static const DWORD kAutoRetryDelayMs = 1500;
// How long one session keeps trying by itself, counted from the lock screen
// coming up or from the try the user started. After that the arrow starts a new
// session.
static const ULONGLONG kAutoRetryWindowMs = 120000;
// With the confirm setting on, a matched face waits this long for the user to
// press Enter or click "Go to screen". After that the match ends.
static const ULONGLONG kConfirmWindowMs = 10000;

// True when the user turned on "Ask before going to the screen".
static bool ConfirmOn()
{
    DWORD attrs = GetFileAttributesW(SPIKE_CONFIRM_FLAG);
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

static std::wstring ConfirmStatus(int seconds)
{
    wchar_t buffer[160];
    swprintf_s(buffer, L"Face matched. Press Enter or click \"Go to screen\". %d s", seconds);
    return buffer;
}

// The service limits the rate after several failures and answers
// "The last try failed. Wait N seconds, then try again." The next try starts
// when the wait is over. Every other message gets the short delay.
static DWORD RetryDelayFor(const std::wstring& advice)
{
    const wchar_t* prefix = L"Wait ";
    size_t pos = advice.find(prefix);
    if (pos == std::wstring::npos) return kAutoRetryDelayMs;
    int seconds = _wtoi(advice.c_str() + pos + wcslen(prefix));
    if (seconds < 1) return kAutoRetryDelayMs;
    if (seconds > 60) seconds = 60;
    return (DWORD)(seconds + 1) * 1000;
}

// The negotiation package id. LogonUI rejects the serialization with
// "The parameter is incorrect" (87) when this is left at 0.
static ULONG AuthPackage()
{
    static ULONG cached = 0;
    if (cached != 0) return cached;

    LSA_OBJECT_ATTRIBUTES oa = {};
    oa.Length = sizeof(oa);
    LSA_HANDLE hLsa = nullptr;
    NTSTATUS st = LsaConnectUntrusted(&hLsa);
    if (st != 0)
    {
        ProviderLog("lsa-connect-failed", (long)st);
        return 0;
    }

    const char name[] = "Negotiate";
    LSA_STRING pkgName = {};
    pkgName.Buffer = const_cast<PCHAR>(name);
    pkgName.Length = (USHORT)strlen(name);
    pkgName.MaximumLength = (USHORT)(pkgName.Length + 1);

    ULONG id = 0;
    st = LsaLookupAuthenticationPackage(hLsa, &pkgName, &id);
    LsaClose(hLsa);

    if (st != 0)
    {
        ProviderLog("lsa-package-failed", (long)st);
        return 0;
    }

    cached = id;
    ProviderLog("auth-package", (long)id);
    return cached;
}

// Kept separate so both the status and the id reach the log.
static void LookupPackageOnce()
{
    LSA_OBJECT_ATTRIBUTES oa = {};
    oa.Length = sizeof(oa);
    LSA_HANDLE hLsa = nullptr;
    NTSTATUS st = LsaConnectUntrusted(&hLsa);
    ProviderLog("lsa-connect-st", (long)st);
    if (st != 0) return;

    const char name[] = "Negotiate";
    LSA_STRING pkgName = {};
    pkgName.Buffer = const_cast<PCHAR>(name);
    pkgName.Length = (USHORT)strlen(name);
    pkgName.MaximumLength = (USHORT)(pkgName.Length + 1);

    ULONG id = 0;
    st = LsaLookupAuthenticationPackage(hLsa, &pkgName, &id);
    ProviderLog("lsa-package-st", (long)st);
    ProviderLog("lsa-package-id", (long)id);
    LsaClose(hLsa);
}

// ── Small helpers ────────────────────────────────────────────────────────────

static HRESULT AllocString(PCWSTR text, PWSTR* out)
{
    if (!out) return E_INVALIDARG;
    *out = nullptr;
    if (!text) return S_OK;
    size_t cch = wcslen(text) + 1;
    PWSTR p = static_cast<PWSTR>(CoTaskMemAlloc(cch * sizeof(wchar_t)));
    if (!p) return E_OUTOFMEMORY;
    wcscpy_s(p, cch, text);
    *out = p;
    return S_OK;
}

// The last message is also kept on disk, so a rebuilt tile shows the same reason.
static void WriteMessageFile(const std::wstring& text)
{
    int len = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), -1, nullptr, 0, nullptr, nullptr);
    if (len <= 1) return;
    std::string utf8((size_t)len, 0);
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), -1, &utf8[0], len, nullptr, nullptr);

    HANDLE file = CreateFileW(SPIKE_MESSAGE_FILE, GENERIC_WRITE, FILE_SHARE_READ, nullptr,
                              CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;
    DWORD wrote = 0;
    WriteFile(file, utf8.c_str(), (DWORD)(utf8.size() - 1), &wrote, nullptr);
    CloseHandle(file);
}

static std::wstring ReadMessageFile()
{
    HANDLE file = CreateFileW(SPIKE_MESSAGE_FILE, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return std::wstring();

    char buffer[512] = {};
    DWORD read = 0;
    ReadFile(file, buffer, sizeof(buffer) - 1, &read, nullptr);
    CloseHandle(file);
    if (!read) return std::wstring();

    int len = MultiByteToWideChar(CP_UTF8, 0, buffer, (int)read, nullptr, 0);
    if (len <= 0) return std::wstring();
    std::wstring text((size_t)len, 0);
    MultiByteToWideChar(CP_UTF8, 0, buffer, (int)read, &text[0], len);
    return text;
}

// Asks the SYSTEM service for one credential. The service answers once per request.
// GET runs the face match; REMOTE only returns a grant when AppLock asked for a remote unlock.
static HRESULT RequestGrantFromService(std::wstring* user, std::wstring* password, std::wstring* reason,
                                       const char* requestLine = "GET\n", DWORD timeoutMs = 13000)
{
    user->clear();
    password->clear();
    reason->clear();

    HANDLE h = CreateFileW(SPIKE_PIPE_NAME, GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                           OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(GetLastError());

    HRESULT hr = E_FAIL;
    DWORD written = 0;
    if (!WriteFile(h, requestLine, (DWORD)strlen(requestLine), &written, nullptr))
    {
        hr = HRESULT_FROM_WIN32(GetLastError());
    }
    else
    {
        // The face match takes two pictures (about 3 s), so its wait must cover both.
        ULONGLONG deadline = GetTickCount64() + timeoutMs;
        for (;;)
        {
            DWORD available = 0;
            if (!PeekNamedPipe(h, nullptr, 0, nullptr, &available, nullptr))
            {
                hr = HRESULT_FROM_WIN32(GetLastError());
                break;
            }
            if (available > 0)
            {
                char buffer[1024] = {};
                DWORD read = 0;
                if (!ReadFile(h, buffer, sizeof(buffer) - 1, &read, nullptr))
                {
                    hr = HRESULT_FROM_WIN32(GetLastError());
                    break;
                }
                buffer[read] = 0;

                int wlen = MultiByteToWideChar(CP_UTF8, 0, buffer, -1, nullptr, 0);
                std::wstring text;
                if (wlen > 0)
                {
                    text.resize((size_t)wlen);
                    MultiByteToWideChar(CP_UTF8, 0, buffer, -1, &text[0], wlen);
                }
                while (!text.empty() && (text.back() == L'\n' || text.back() == L'\r' || text.back() == 0))
                    text.pop_back();

                size_t firstLine = text.find(L'\n');
                std::wstring head = firstLine == std::wstring::npos ? text : text.substr(0, firstLine);

                if (head == L"NONE")
                {
                    hr = S_FALSE;   // no credential for this try, not a service failure
                    break;
                }
                if (head == L"DENY")
                {
                    // The service may send a plain-language reason on the next line.
                    if (firstLine != std::wstring::npos)
                    {
                        std::wstring advice = text.substr(firstLine + 1);
                        while (!advice.empty() && (advice.back() == L'\r' || advice.back() == L'\n'))
                            advice.pop_back();
                        *reason = advice;
                    }
                    hr = E_ACCESSDENIED;
                    break;
                }

                size_t split = text.find(L'\n');
                if (split == std::wstring::npos)
                {
                    hr = E_FAIL;
                }
                else
                {
                    *user = text.substr(0, split);
                    *password = text.substr(split + 1);
                    while (!password->empty() && (password->back() == L'\r' || password->back() == L'\n'))
                        password->pop_back();
                    hr = (user->empty() || password->empty()) ? S_FALSE : S_OK;
                }
                break;
            }
            if (GetTickCount64() > deadline)
            {
                hr = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
                break;
            }
            Sleep(20);
        }
    }

    CloseHandle(h);
    return hr;
}

static HRESULT BuildLogonSerialization(const std::wstring& domain, const std::wstring& user,
                                       const std::wstring& password,
                                       CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs)
{
    if (!pcpcs) return E_INVALIDARG;

    const DWORD cchUser = (DWORD)user.length();
    const DWORD cchPass = (DWORD)password.length();
    const DWORD cchDomain = (DWORD)domain.length();

    DWORD cb = sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);
    cb += cchUser * sizeof(wchar_t);
    cb += cchPass * sizeof(wchar_t);
    cb += cchDomain * sizeof(wchar_t);

    BYTE* buffer = static_cast<BYTE*>(CoTaskMemAlloc(cb));
    if (!buffer) return E_OUTOFMEMORY;
    ZeroMemory(buffer, cb);

    auto* packed = reinterpret_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(buffer);
    BYTE* cursor = buffer + sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);

    packed->Logon.MessageType = KerbInteractiveLogon;

    // Winlogon copies this block to the logon process, so the UNICODE_STRING buffers
    // must be byte offsets from the start of the block, not pointers.
    auto append = [&](const std::wstring& text, UNICODE_STRING& field)
    {
        field.Length = field.MaximumLength = (USHORT)(text.length() * sizeof(wchar_t));
        field.Buffer = reinterpret_cast<PWSTR>(cursor - buffer);
        if (field.Length)
            memcpy(cursor, text.c_str(), field.Length);
        cursor += field.Length;
    };

    append(domain, packed->Logon.LogonDomainName);
    append(user, packed->Logon.UserName);
    append(password, packed->Logon.Password);

    pcpcs->clsidCredentialProvider = CLSID_FaceSpikeProvider;
    pcpcs->rgbSerialization = buffer;
    pcpcs->cbSerialization = cb;
    LookupPackageOnce();
    pcpcs->ulAuthenticationPackage = AuthPackage();
    return S_OK;
}

// ── Credential ───────────────────────────────────────────────────────────────

// Three preallocated pictures are reused, so no bitmap is freed while LogonUI may draw it.
void CProviderCredential::StartPreviewThread()
{
    if (_previewThread) return;

    if (!_previewBmps[0])
    {
        BITMAPINFO bmi = {};
        bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = 640;
        bmi.bmiHeader.biHeight = -480;   // top-down
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = BI_RGB;

        for (int i = 0; i < 3; ++i)
        {
            _previewBmps[i] = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &_previewBits[i], nullptr, 0);
            if (!_previewBmps[i]) return;
        }
    }

    InterlockedExchange(&_previewStop, 0);
    _previewThread = CreateThread(nullptr, 0, PreviewThreadProc, this, 0, nullptr);
}

void CProviderCredential::StopPreviewThread()
{
    if (!_previewThread) return;
    InterlockedExchange(&_previewStop, 1);
    WaitForSingleObject(_previewThread, 3000);
    CloseHandle(_previewThread);
    _previewThread = nullptr;
}

// ── Camera frame in the bottom-right corner of the sign-in screen ───────────

void CProviderCredential::StartOverlay()
{
    // LogonUI's window tells the overlay which desktop (and monitor) to use.
    HWND parent = nullptr;
    if (_pEvents) _pEvents->OnCreatingWindow(&parent);
    _overlay.Start(parent, this, &CProviderCredential::OverlayShouldShow,
                   &CProviderCredential::OverlayShouldShowRing,                    &CProviderCredential::OverlayCopyFrame,
                   &CProviderCredential::OverlayShouldShowRingToggle,
                   &CProviderCredential::OverlayGetRingOn, &CProviderCredential::OverlaySetRingOn,
                   &CProviderCredential::OverlayGetAccentColor);
}

// ── Ring light at the lock screen ───────────────────────────────────────────

// The app writes ring.flag when the user turns on the ring light, and often
// ring.schedule with "HH:mm-HH:mm" when the light should show only at night.
bool CProviderCredential::RingConfigured()
{
    DWORD attrs = GetFileAttributesW(SPIKE_RING_FLAG);
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

static bool ReadClock(const wchar_t*& p, int& minutes)
{
    while (*p == L' ' || *p == L'\t') ++p;
    if (p[0] < L'0' || p[0] > L'2' || p[1] < L'0' || p[1] > L'9' || p[2] != L':') return false;
    int h = (p[0] - L'0') * 10 + (p[1] - L'0');
    const wchar_t* q = p + 3;
    if (q[0] < L'0' || q[0] > L'5' || q[1] < L'0' || q[1] > L'9') return false;
    int m = (q[0] - L'0') * 10 + (q[1] - L'0');
    if (h > 23) return false;
    minutes = h * 60 + m;
    p = q + 2;
    return true;
}

bool CProviderCredential::RingScheduleAllowsNow()
{
    HANDLE file = CreateFileW(SPIKE_RING_SCHEDULE, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return true;   // no schedule: always allowed

    char bytes[64] = {};
    DWORD read = 0;
    ReadFile(file, bytes, sizeof(bytes) - 1, &read, nullptr);
    CloseHandle(file);
    if (!read) return true;

    int wlen = MultiByteToWideChar(CP_UTF8, 0, bytes, (int)read, nullptr, 0);
    if (wlen <= 0) return true;
    std::wstring text((size_t)wlen, 0);
    MultiByteToWideChar(CP_UTF8, 0, bytes, (int)read, &text[0], wlen);

    const wchar_t* p = text.c_str();
    if (p[0] == 0xFEFF) ++p;
    int start = 0, end = 0;
    if (!ReadClock(p, start)) return true;
    while (*p == L' ' || *p == L'\t') ++p;
    if (*p != L'-') return true;
    ++p;
    if (!ReadClock(p, end)) return true;

    SYSTEMTIME now = {};
    GetLocalTime(&now);
    int current = now.wHour * 60 + now.wMinute;
    if (start <= end) return current >= start && current <= end;
    return current >= start || current <= end;   // window crosses midnight
}

bool CProviderCredential::ShouldShowRingToggle()
{
    if (InterlockedCompareExchange(&_signedIn, 0, 0) != 0) return false;
    if (InterlockedCompareExchange(&_tileSelected, 0, 0) == 0) return false;
    if (!RingConfigured()) return false;
    if (GetFileAttributesW(SPIKE_ARMED_FLAG) == INVALID_FILE_ATTRIBUTES) return false;
    if (_pProvider && _pProvider->TileHidden()) return false;
    return true;
}

bool CProviderCredential::ComputeRingShouldShow()
{
    if (!ShouldShowRingToggle()) return false;
    return InterlockedCompareExchange(&_ringUserOn, 0, 0) != 0;
}

// Keeps the SYSTEM service informed while the ring light is on screen, so it can
// set the screen brightness to 100% and restore the old level when the light ends.
void CProviderCredential::SyncRingActive()
{
    bool show = ComputeRingShouldShow();
    bool was = InterlockedCompareExchange(&_ringActiveNotified, 0, 0) != 0;
    if (show == was) return;
    InterlockedExchange(&_ringActiveNotified, show ? 1 : 0);

    if (show)
    {
        HANDLE f = CreateFileW(SPIKE_RING_ACTIVE, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                               nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f != INVALID_HANDLE_VALUE) { DWORD w = 0; WriteFile(f, "1", 1, &w, nullptr); CloseHandle(f); }
    }
    else
    {
        DeleteFileW(SPIKE_RING_ACTIVE);
    }
    ProviderLog("ring-active", show ? 1 : 0);
}

bool CProviderCredential::ShouldShowRing()
{
    bool show = ComputeRingShouldShow();
    SyncRingActive();
    return show;
}

bool CProviderCredential::OverlayShouldShowRing(void* ctx)
{
    return static_cast<CProviderCredential*>(ctx)->ShouldShowRing();
}

bool CProviderCredential::OverlayShouldShowRingToggle(void* ctx)
{
    return static_cast<CProviderCredential*>(ctx)->ShouldShowRingToggle();
}

bool CProviderCredential::OverlayGetRingOn(void* ctx)
{
    auto* self = static_cast<CProviderCredential*>(ctx);
    return InterlockedCompareExchange(&self->_ringUserOn, 0, 0) != 0;
}

void CProviderCredential::OverlaySetRingOn(void* ctx, bool on)
{
    auto* self = static_cast<CProviderCredential*>(ctx);
    InterlockedExchange(&self->_ringUserOn, on ? 1 : 0);
    self->SyncRingActive();
    ProviderLog("ring-toggle", on ? 1 : 0);
}

// Reads the user's Windows accent color from their loaded registry hive.
// AccentColorMenu is 0xAARRGGBB. Falls back to the Windows default blue.
unsigned CProviderCredential::GetAccentColorRgb()
{
    if (!_sid.empty())
    {
        std::wstring key = _sid + L"\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent";
        DWORD value = 0, size = sizeof(value), type = 0;
        if (RegGetValueW(HKEY_USERS, key.c_str(), L"AccentColorMenu", RRF_RT_REG_DWORD,
                         &type, &value, &size) == ERROR_SUCCESS)
        {
            unsigned rgb = value & 0x00FFFFFFu;
            if (rgb != 0) return rgb;
        }
    }
    return 0x0078D4u;
}

unsigned CProviderCredential::OverlayGetAccentColor(void* ctx)
{
    return static_cast<CProviderCredential*>(ctx)->GetAccentColorRgb();
}

void CProviderCredential::StopOverlay()
{
    _overlay.Stop();
}

// The frame shows only while the preview switch is on, Face Lock is armed, a
// camera picture is ready, and nobody is signing in or using the password tile.
bool CProviderCredential::OverlayShouldShow(void* ctx)
{
    auto* self = static_cast<CProviderCredential*>(ctx);
    if (InterlockedCompareExchange(&self->_signedIn, 0, 0) != 0) return false;
    if (InterlockedCompareExchange(&self->_previewReady, 0, 0) == 0) return false;
    if (self->_pProvider && self->_pProvider->TileHidden()) return false;
    if (GetFileAttributesW(SPIKE_PREVIEW_FLAG) == INVALID_FILE_ATTRIBUTES) return false;
    if (GetFileAttributesW(SPIKE_ARMED_FLAG) == INVALID_FILE_ATTRIBUTES) return false;
    return true;
}

bool CProviderCredential::OverlayCopyFrame(void* ctx, void* dst, int width, int height, unsigned* serial)
{
    auto* self = static_cast<CProviderCredential*>(ctx);
    if (!dst || width != 640 || height != 480) return false;

    bool ok = false;
    EnterCriticalSection(&self->_previewLock);
    if (self->_previewSerial != 0)
    {
        int slot = (self->_previewNext + 2) % 3;   // the newest filled buffer
        if (self->_previewBits[slot])
        {
            memcpy(dst, self->_previewBits[slot], (size_t)width * height * 4);
            if (serial) *serial = self->_previewSerial;
            ok = true;
        }
    }
    LeaveCriticalSection(&self->_previewLock);
    return ok;
}

// ── Background face scanner ─────────────────────────────────────────────────

ICredentialProviderCredentialEvents* CProviderCredential::AcquireEvents()
{
    EnterCriticalSection(&_eventsLock);
    ICredentialProviderCredentialEvents* events = _pEvents;
    if (events) events->AddRef();
    LeaveCriticalSection(&_eventsLock);
    return events;
}

std::wstring CProviderCredential::CopyStatus()
{
    EnterCriticalSection(&_statusLock);
    std::wstring text = _status;
    LeaveCriticalSection(&_statusLock);
    return text;
}

// The scanner runs on its own thread, so the message is copied and pushed with
// the event pointer kept alive for the call.
void CProviderCredential::SetStatus(const std::wstring& text)
{
    EnterCriticalSection(&_statusLock);
    _status = text;
    LeaveCriticalSection(&_statusLock);
    WriteMessageFile(text);

    ICredentialProviderCredentialEvents* events = AcquireEvents();
    if (events)
    {
        events->SetFieldString(this, FLD_STATUS_TEXT, text.c_str());
        events->Release();
    }
}

// Shows or hides the "Go to screen" link on the tile. The link appears only
// after a face match with the confirm setting on.
void CProviderCredential::ShowGoLink(bool show)
{
    InterlockedExchange(&_confirming, show ? 1 : 0);
    ICredentialProviderCredentialEvents* events = AcquireEvents();
    if (!events) return;
    events->SetFieldState(this, FLD_GO_LINK,
                          show ? CPFS_DISPLAY_IN_SELECTED_TILE : CPFS_HIDDEN);
    events->SetFieldString(this, FLD_GO_LINK, L"Go to screen");
    events->Release();
}

void CProviderCredential::StartScanner()
{
    InterlockedExchange(&_scanStop, 0);
    if (InterlockedCompareExchange(&_scanRunning, 1, 0) != 0) return;   // one thread only

    if (_pProvider) _pProvider->AddRef();
    AddRef();   // the thread keeps the credential and the provider alive
    _scanThread = CreateThread(nullptr, 0, ScannerThreadProc, this, 0, nullptr);
    if (!_scanThread)
    {
        InterlockedExchange(&_scanRunning, 0);
        if (_pProvider) _pProvider->Release();
        Release();
        return;
    }
    ProviderLog("scanner-started", 1);
}

void CProviderCredential::StopScanner()
{
    InterlockedExchange(&_scanStop, 1);
    // The thread may wait for the service (up to 13 s). It holds its own
    // references and ends by itself; the lock screen must not wait for it.
    if (_scanThread)
    {
        WaitForSingleObject(_scanThread, 200);
        CloseHandle(_scanThread);
        _scanThread = nullptr;
    }
}

DWORD WINAPI CProviderCredential::ScannerThreadProc(LPVOID param)
{
    auto* self = static_cast<CProviderCredential*>(param);
    self->ScannerLoop();
    InterlockedExchange(&self->_scanRunning, 0);

    // A new sign-in screen may have asked for the scanner while this thread was
    // ending. Start it again for that request.
    if (InterlockedCompareExchange(&self->_scanStop, 0, 0) == 0 &&
        InterlockedCompareExchange(&self->_scanWant, 0, 0) == 1)
    {
        self->StartScanner();
    }

    if (self->_pProvider) self->_pProvider->Release();
    self->Release();
    return 0;
}

void CProviderCredential::ScannerLoop()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ProviderLog("scanner-loop", 1);

    while (InterlockedCompareExchange(&_scanStop, 0, 0) == 0)
    {
        const ULONGLONG now = GetTickCount64();
        if (InterlockedCompareExchange(&_confirming, 0, 0) == 1)
        {
            // The user must confirm the face match. When the time runs out,
            // the match ends and the PC stays locked.
            if (now >= _confirmUntil)
            {
                ClearGrant();
                ShowGoLink(false);
                if (_pProvider) _pProvider->ClearAutoLogon();
                SetStatus(L"Face match closed. Click the face tile to try again, or use your password.");
                if (GetFileAttributesW(SPIKE_PREVIEW_FLAG) == INVALID_FILE_ATTRIBUTES)
                {
                    // Camera frame off: keep the camera off until the next click.
                    InterlockedExchange(&_scanWant, 0);
                }
                else
                {
                    // A tile rebuild stops the scanner; with the camera frame on
                    // the scanner looks again after the short delay.
                    InterlockedExchange(&_scanWant, 1);
                    _retryAfter = now + 1500;
                }
                ProviderLog("confirm-expired", 1);
                continue;
            }

            const int seconds = (int)((_confirmUntil - now + 999) / 1000);
            if (seconds != InterlockedCompareExchange(&_confirmShownSec, 0, 0))
            {
                InterlockedExchange(&_confirmShownSec, seconds);
                SetStatus(ConfirmStatus(seconds));
            }
        }
        else if (InterlockedCompareExchange(&_scanGrant, 0, 0) == 1 &&
                 now - _grantAt > 12000)
        {
            // A matched face waits for LogonUI. If that does not happen in
            // time, drop it and look again.
            ClearGrant();
        }

        const bool want = InterlockedCompareExchange(&_scanWant, 0, 0) == 1 &&
                          InterlockedCompareExchange(&_signedIn, 0, 0) == 0 &&
                          InterlockedCompareExchange(&_scanGrant, 0, 0) == 0;
        if (!want) { Sleep(100); continue; }

        if (now < _retryAfter) { Sleep(100); continue; }

        if (now >= _scanDeadline)
        {
            InterlockedExchange(&_scanWant, 0);
            SetStatus(L"Face Unlock stopped trying. Press the arrow to try again, or use your password.");
            continue;
        }

        if (GetFileAttributesW(SPIKE_ARMED_FLAG) == INVALID_FILE_ATTRIBUTES)
        {
            InterlockedExchange(&_scanWant, 0);
            SetStatus(L"Face sign-in is not available now. Use the password tile below.");
            continue;
        }

        DoScanTry();
    }

    // Do not clear a matched credential here: LogonUI rebuilds the tiles after
    // the auto logon signal, and GetSerialization must still find it.
    ProviderLog("scanner-loop", 0);
    CoUninitialize();
}

void CProviderCredential::DoScanTry()
{
    SetStatus(L"Turn your head to one side, then back, and try again.");

    std::wstring user, password, reason;
    HRESULT hr = RequestGrantFromService(&user, &password, &reason);
    ProviderLog("scan-grant-hr", (long)hr);

    // The user left the face tile or the screen is gone: drop the answer.
    if (InterlockedCompareExchange(&_scanStop, 0, 0) != 0 ||
        InterlockedCompareExchange(&_scanWant, 0, 0) != 1 ||
        InterlockedCompareExchange(&_signedIn, 0, 0) != 0)
    {
        if (hr == S_OK) SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
        return;
    }

    if (hr == S_OK)
    {
        // The user may have picked another option while the service answered.
        if (InterlockedCompareExchange(&_scanWant, 0, 0) != 1)
        {
            SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
            return;
        }

        // Face matched: the ring light is no longer needed.
        InterlockedExchange(&_ringUserOn, 0);
        SyncRingActive();

        const bool confirm = ConfirmOn();
        const ULONGLONG now = GetTickCount64();
        EnterCriticalSection(&_grantLock);
        _grantUser = user;
        _grantPassword = password;
        _grantAt = now;
        LeaveCriticalSection(&_grantLock);
        SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
        _confirmUntil = now + kConfirmWindowMs;
        InterlockedExchange(&_confirming, confirm ? 1 : 0);
        InterlockedExchange(&_scanGrant, 1);

        if (confirm)
        {
            // Stay on the lock screen. The user presses Enter or clicks the
            // "Go to screen" link; without that the match ends. The fields
            // change in place, so the message and the link show at once.
            InterlockedExchange(&_confirmShownSec, (LONG)(kConfirmWindowMs / 1000));
            SetStatus(ConfirmStatus((int)(kConfirmWindowMs / 1000)));
            ShowGoLink(true);
            ProviderLog("scan-matched-confirm", 1);
            return;
        }

        SetStatus(L"Face matched. Signing in...");
        ProviderLog("scan-matched", 1);
        if (_pProvider) _pProvider->SignalAutoLogon();
        return;
    }

    if (hr == S_FALSE)
    {
        InterlockedExchange(&_scanWant, 0);
        SetStatus(L"Face sign-in is not available now. Use the password tile below.");
        return;
    }

    // E_ACCESSDENIED is a failure HRESULT too, so this branch must come before
    // the generic failure branch. The service sends the reason, and may ask for
    // a wait.
    if (hr == E_ACCESSDENIED)
    {
        const std::wstring text = reason.empty()
            ? L"The face did not match. Use your password tile below."
            : reason;
        SetStatus(text);
        // With the camera frame off, the camera is used only for the click the
        // user made: stop here, and wait for the next click.
        if (GetFileAttributesW(SPIKE_PREVIEW_FLAG) == INVALID_FILE_ATTRIBUTES)
        {
            InterlockedExchange(&_scanWant, 0);
            ProviderLog("scan-stopped-preview-off", 1);
            return;
        }
        const DWORD delay = RetryDelayFor(text);
        _retryAfter = GetTickCount64() + delay;
        ProviderLog("scan-retry-delay", (long)delay);
        return;
    }

    if (FAILED(hr))
    {
        InterlockedExchange(&_scanWant, 0);
        SetStatus(L"The Face Unlock service is not available. Use your password.");
        return;
    }
}

bool CProviderCredential::TryTakeRemoteGrant()
{
    if (InterlockedCompareExchange(&_signedIn, 0, 0) != 0) return false;

    // A grant that Windows did not take in time is dropped before the next request.
    if (InterlockedCompareExchange(&_scanGrant, 0, 0) == 1)
    {
        bool stale = false;
        EnterCriticalSection(&_grantLock);
        stale = _grantAt != 0 && GetTickCount64() - _grantAt > 12000;
        LeaveCriticalSection(&_grantLock);
        if (stale) ClearGrant();
        return false;
    }

    std::wstring user, password, reason;
    HRESULT hr = RequestGrantFromService(&user, &password, &reason, "REMOTE\n", 1500);
    if (hr != S_OK || user.empty() || password.empty())
    {
        if (!password.empty()) SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
        return false;
    }

    EnterCriticalSection(&_grantLock);
    if (!_grantPassword.empty())
        SecureZeroMemory(&_grantPassword[0], _grantPassword.size() * sizeof(wchar_t));
    _grantUser = user;
    _grantPassword = password;
    _grantAt = GetTickCount64();
    LeaveCriticalSection(&_grantLock);
    SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));

    // A remote unlock signs in at once; the local confirm step is for face matches only.
    InterlockedExchange(&_confirming, 0);
    InterlockedExchange(&_scanGrant, 1);
    InterlockedExchange(&_scanWant, 0);
    ShowGoLink(false);
    SetStatus(L"Remote unlock. Signing in...");
    ProviderLog("remote-unlock-grant", 1);
    return true;
}

void CProviderCredential::ClearGrant()
{
    EnterCriticalSection(&_grantLock);
    if (!_grantPassword.empty())
        SecureZeroMemory(&_grantPassword[0], _grantPassword.size() * sizeof(wchar_t));
    _grantUser.clear();
    _grantPassword.clear();
    _grantAt = 0;
    LeaveCriticalSection(&_grantLock);
    InterlockedExchange(&_scanGrant, 0);
}

bool CProviderCredential::TakeGrant(std::wstring* user, std::wstring* password)
{
    bool ready = false;
    EnterCriticalSection(&_grantLock);
    const bool waitConfirm = InterlockedCompareExchange(&_confirming, 0, 0) == 1;
    const ULONGLONG now = GetTickCount64();
    const bool fresh = waitConfirm ? now <= _confirmUntil
                                   : (_grantAt != 0 && now - _grantAt <= 15000);
    if (!_grantUser.empty() && !_grantPassword.empty() && _grantAt != 0 && fresh)
    {
        *user = _grantUser;
        *password = _grantPassword;
        ready = true;
    }
    if (!_grantPassword.empty())
        SecureZeroMemory(&_grantPassword[0], _grantPassword.size() * sizeof(wchar_t));
    _grantUser.clear();
    _grantPassword.clear();
    _grantAt = 0;
    LeaveCriticalSection(&_grantLock);
    InterlockedExchange(&_scanGrant, 0);
    return ready;
}

DWORD WINAPI CProviderCredential::PreviewThreadProc(LPVOID param)
{
    auto* self = static_cast<CProviderCredential*>(param);
    while (!self->_previewStop)
    {
        Sleep(600);
        if (self->_previewStop) break;
        self->UpdatePreviewBitmap();
    }
    return 0;
}

// Reads last.bmp into the next buffer. GetBitmapValue hands the newest buffer to LogonUI.
void CProviderCredential::UpdatePreviewBitmap()
{
    // Only when the user turned the picture preview on.
    if (GetFileAttributesW(SPIKE_PREVIEW_FLAG) == INVALID_FILE_ATTRIBUTES) return;

    WIN32_FILE_ATTRIBUTE_DATA info = {};
    if (!GetFileAttributesExW(SPIKE_PREVIEW_FILE, GetFileExInfoStandard, &info)) return;

    EnterCriticalSection(&_previewLock);
    bool same = info.ftLastWriteTime.dwLowDateTime == _previewTime.dwLowDateTime &&
                info.ftLastWriteTime.dwHighDateTime == _previewTime.dwHighDateTime;
    LeaveCriticalSection(&_previewLock);
    if (same) return;

    HANDLE file = CreateFileW(SPIKE_PREVIEW_FILE, GENERIC_READ, FILE_SHARE_READ, nullptr,
                              OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;

    DWORD size = GetFileSize(file, nullptr);
    if (size < 54 || size > 4 * 1024 * 1024) { CloseHandle(file); return; }

    std::vector<BYTE> buf(size);
    DWORD read = 0;
    BOOL ok = ReadFile(file, buf.data(), size, &read, nullptr);
    CloseHandle(file);
    if (!ok || read < 54) return;

    int offset = *reinterpret_cast<int*>(buf.data() + 10);
    int width = *reinterpret_cast<int*>(buf.data() + 18);
    int height = *reinterpret_cast<int*>(buf.data() + 22);
    short bpp = *reinterpret_cast<short*>(buf.data() + 28);

    if (offset <= 0 || offset >= (int)size || width <= 0 || width > 640 ||
        height <= 0 || height > 480 || (bpp != 24 && bpp != 32) || !_previewBits[0])
        return;

    int bytesPerPixel = bpp / 8;
    int srcStride = ((width * bytesPerPixel) + 3) & ~3;
    if (offset + srcStride * height > (int)read) return;

    EnterCriticalSection(&_previewLock);
    int slot = _previewNext;
    _previewNext = (_previewNext + 1) % 3;

    auto* dest = static_cast<BYTE*>(_previewBits[slot]);
    memset(dest, 0, 640 * 480 * 4);

    for (int y = 0; y < height; ++y)
    {
        const BYTE* src = buf.data() + offset + (height - 1 - y) * srcStride;   // BMP rows are bottom-up
        BYTE* dst = dest + (y * 640) * 4;
        for (int x = 0; x < width; ++x)
        {
            dst[x * 4 + 0] = src[x * bytesPerPixel + 0];
            dst[x * 4 + 1] = src[x * bytesPerPixel + 1];
            dst[x * 4 + 2] = src[x * bytesPerPixel + 2];
            dst[x * 4 + 3] = 255;
        }
    }

    _previewTime = info.ftLastWriteTime;
    ++_previewSerial;
    if (_previewSerial == 0) _previewSerial = 1;
    LeaveCriticalSection(&_previewLock);
    InterlockedExchange(&_previewReady, 1);

    // The newest picture is only kept in the buffer for GetBitmapValue. It is not pushed with
    // SetFieldBitmap: every push makes LogonUI rebuild the tile, which clears the message and
    // drops a running try. Pushing once a second made the lock screen refresh without end.
}

CProviderCredential::CProviderCredential()
    : _cRef(1), _hbmpLogo(nullptr), _hbmpCamera(nullptr), _cameraTime{},
      _pEvents(nullptr), _previewThread(nullptr), _previewStop(0), _previewNext(0), _previewTime{},
      _previewSerial(0), _previewReady(0), _signedIn(0), _tileSelected(0), _ringUserOn(0), _ringActiveNotified(0),
      _scanThread(nullptr), _scanStop(0), _scanWant(0), _scanGrant(0),
      _confirming(0), _confirmShownSec(0), _confirmUntil(0), _scanRunning(0),
      _scanDeadline(0), _retryAfter(0), _grantAt(0),
      _status(L"Turn your head to one side, then back, and try again."),
      _largeText(L"Face Unlock"),
      _sid(), _pProvider(nullptr)
{
    InitializeCriticalSection(&_previewLock);
    InitializeCriticalSection(&_grantLock);
    InitializeCriticalSection(&_statusLock);
    InitializeCriticalSection(&_eventsLock);
    for (int i = 0; i < 3; ++i) { _previewBmps[i] = nullptr; _previewBits[i] = nullptr; }

    // A rebuilt tile starts with the last message, not with an empty line.
    // The title stays a short name, so the message shows only once, in the middle.
    std::wstring last = ReadMessageFile();
    if (!last.empty())
        _status = last;

    InterlockedIncrement(&g_cDllRef);
    EnsureLogo();
}

CProviderCredential::~CProviderCredential()
{
    StopScanner();
    ClearGrant();
    StopOverlay();
    StopPreviewThread();
    for (int i = 0; i < 3; ++i)
    {
        if (_previewBmps[i]) { DeleteObject(_previewBmps[i]); _previewBmps[i] = nullptr; _previewBits[i] = nullptr; }
    }
    DeleteCriticalSection(&_eventsLock);
    DeleteCriticalSection(&_statusLock);
    DeleteCriticalSection(&_grantLock);
    DeleteCriticalSection(&_previewLock);

    if (InterlockedCompareExchange(&_ringActiveNotified, 0, 0) != 0)
    {
        DeleteFileW(SPIKE_RING_ACTIVE);
        InterlockedExchange(&_ringActiveNotified, 0);
    }
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    if (_hbmpCamera) { DeleteObject(_hbmpCamera); _hbmpCamera = nullptr; }
    if (_hbmpLogo) { DeleteObject(_hbmpLogo); _hbmpLogo = nullptr; }
    InterlockedDecrement(&g_cDllRef);
}

// Decodes a BMP or PNG file into an HBITMAP that LogonUI can draw.
static HBITMAP LoadBitmapFile(PCWSTR path)
{
    IWICImagingFactory* factory = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                IID_PPV_ARGS(&factory))))
        return nullptr;

    IWICBitmapDecoder* decoder = nullptr;
    IWICBitmapFrameDecode* frame = nullptr;
    IWICFormatConverter* converter = nullptr;
    HBITMAP result = nullptr;

    if (SUCCEEDED(factory->CreateDecoderFromFilename(path, nullptr, GENERIC_READ,
                                                     WICDecodeMetadataCacheOnDemand, &decoder)) &&
        SUCCEEDED(decoder->GetFrame(0, &frame)) &&
        SUCCEEDED(factory->CreateFormatConverter(&converter)) &&
        SUCCEEDED(converter->Initialize(frame, GUID_WICPixelFormat32bppPBGRA, WICBitmapDitherTypeNone,
                                        nullptr, 0.0, WICBitmapPaletteTypeCustom)))
    {
        UINT width = 0, height = 0;
        if (SUCCEEDED(converter->GetSize(&width, &height)) && width > 0 && height > 0)
        {
            BITMAPINFO bmi = {};
            bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            bmi.bmiHeader.biWidth = (LONG)width;
            bmi.bmiHeader.biHeight = -(LONG)height;   // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = BI_RGB;

            void* bits = nullptr;
            HBITMAP dib = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
            if (dib && bits)
            {
                UINT stride = width * 4;
                if (SUCCEEDED(converter->CopyPixels(nullptr, stride, stride * height, static_cast<BYTE*>(bits))))
                    result = dib;
                else
                    DeleteObject(dib);
            }
            else if (dib)
            {
                DeleteObject(dib);
            }
        }
    }

    if (converter) converter->Release();
    if (frame) frame->Release();
    if (decoder) decoder->Release();
    factory->Release();
    return result;
}

// Keeps one bitmap of the last camera picture; reloads it only when the file changes.
void CProviderCredential::LoadCameraBitmap()
{
    WIN32_FILE_ATTRIBUTE_DATA info = {};
    if (!GetFileAttributesExW(SPIKE_PREVIEW_FILE, GetFileExInfoStandard, &info)) return;

    if (_hbmpCamera &&
        info.ftLastWriteTime.dwLowDateTime == _cameraTime.dwLowDateTime &&
        info.ftLastWriteTime.dwHighDateTime == _cameraTime.dwHighDateTime)
        return;

    HBITMAP fresh = LoadBitmapFile(SPIKE_PREVIEW_FILE);
    if (!fresh) return;

    if (_hbmpCamera) DeleteObject(_hbmpCamera);
    _hbmpCamera = fresh;
    _cameraTime = info.ftLastWriteTime;
}

// A white face inside a scan frame on a transparent background. Windows draws it
// under "Sign-in options", and the tile shows it until the camera has a picture.
void CProviderCredential::EnsureLogo()
{
    if (_hbmpLogo) return;

    const int kSize = 72;
    BITMAPINFO bmi = {};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = kSize;
    bmi.bmiHeader.biHeight = -kSize;   // top-down
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bmp || !bits) return;

    auto* pixels = static_cast<DWORD*>(bits);
    ZeroMemory(pixels, kSize * kSize * sizeof(DWORD));
    auto put = [&](int x, int y)
    {
        if (x >= 0 && x < kSize && y >= 0 && y < kSize)
            pixels[y * kSize + x] = 0xFFFFFFFF;
    };

    // Corner brackets of a viewfinder.
    for (int i = 0; i < 15; ++i)
        for (int t = 0; t < 4; ++t)
        {
            put(6 + i, 6 + t);   put(6 + i, 65 - t);
            put(65 - i, 6 + t);  put(65 - i, 65 - t);
            put(6 + t, 6 + i);   put(65 - t, 6 + i);
            put(6 + t, 65 - i);  put(65 - t, 65 - i);
        }

    // Head, neck and shoulders.
    for (int y = 0; y < kSize; ++y)
        for (int x = 0; x < kSize; ++x)
        {
            int hx = x - 36, hy = y - 27;
            if (hx * hx + hy * hy <= 100) put(x, y);
            if (x >= 32 && x <= 40 && y >= 35 && y <= 44) put(x, y);
            int sx = x - 36, sy = y - 60;
            if (y >= 45 && sx * sx * 121 + sy * sy * 256 <= 121 * 256) put(x, y);
        }

    _hbmpLogo = bmp;
}

STDMETHODIMP_(ULONG) CProviderCredential::AddRef()
{
    return InterlockedIncrement(&_cRef);
}

STDMETHODIMP_(ULONG) CProviderCredential::Release()
{
    LONG cRef = InterlockedDecrement(&_cRef);
    if (cRef == 0) delete this;
    return cRef;
}

STDMETHODIMP CProviderCredential::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_INVALIDARG;
    *ppv = nullptr;
    if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredential ||
        riid == IID_ICredentialProviderCredential2)
    {
        *ppv = static_cast<ICredentialProviderCredential2*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP CProviderCredential::Advise(ICredentialProviderCredentialEvents* pcpe)
{
    EnterCriticalSection(&_eventsLock);
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _pEvents = pcpe;
    if (_pEvents) _pEvents->AddRef();
    LeaveCriticalSection(&_eventsLock);

    // A new sign-in screen: the camera frame comes back and the scanner may run.
    InterlockedExchange(&_signedIn, 0);
    InterlockedExchange(&_confirming, 0);
    InterlockedExchange(&_tileSelected, 0);
    // The ring light starts on when the app allows it now (schedule permitting).
    InterlockedExchange(&_ringUserOn, (RingConfigured() && RingScheduleAllowsNow()) ? 1 : 0);
    SyncRingActive();

    // The picture in the tile can then follow the camera about once a second.
    StartPreviewThread();
    StartOverlay();
    StartScanner();
    return S_OK;
}

STDMETHODIMP CProviderCredential::UnAdvise()
{
    // Keep a matched credential: LogonUI unadvises the old tile and advises the
    // new one before it calls GetSerialization for the auto logon.
    InterlockedExchange(&_scanWant, 0);
    InterlockedExchange(&_confirming, 0);
    InterlockedExchange(&_ringUserOn, 0);
    SyncRingActive();
    StopScanner();
    StopOverlay();
    StopPreviewThread();

    EnterCriticalSection(&_eventsLock);
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    LeaveCriticalSection(&_eventsLock);
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetSelected(BOOL* pbAutoLogon)
{
    // The face tile is chosen, either by the user or by the option Windows
    // remembered. With the camera frame on, the scanner looks at the camera on
    // its own thread, and LogonUI keeps the normal tile view, so the "Sign-in
    // options" row stays clickable. With the camera frame off, the camera turns
    // on only when the user clicks the tile (GetSerialization), not here.
    // Windows is not asked to auto log on here: that would hide the row and
    // start a try before the user can pick another option.
    if (pbAutoLogon) *pbAutoLogon = FALSE;
    InterlockedExchange(&_tileSelected, 1);
    SyncRingActive();
    if (InterlockedCompareExchange(&_signedIn, 0, 0) != 0) return S_OK;

    // The user picked the face icon: the face tile may be the default again.
    if (_pProvider) _pProvider->ClearPasswordChoice();

    if (GetFileAttributesW(SPIKE_PREVIEW_FLAG) == INVALID_FILE_ATTRIBUTES)
    {
        InterlockedExchange(&_scanWant, 0);
        ProviderLog("set-selected-no-scan-preview-off", 1);
        return S_OK;
    }

    _scanDeadline = GetTickCount64() + kAutoRetryWindowMs;
    _retryAfter = GetTickCount64() + 600;
    InterlockedExchange(&_scanWant, 1);
    StartScanner();
    ProviderLog("set-selected-scan-start", 1);
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetDeselected()
{
    // The user moved to another sign-in option: stop looking at the camera, and
    // keep the face tile out of the default spot while the password is in use.
    InterlockedExchange(&_tileSelected, 0);
    SyncRingActive();
    InterlockedExchange(&_scanWant, 0);
    if (InterlockedCompareExchange(&_confirming, 0, 0) == 1)
    {
        // A face match that waited for a click is no longer used.
        InterlockedExchange(&_confirming, 0);
        ClearGrant();
        ProviderLog("confirm-cancelled-deselect", 1);
    }
    if (_pProvider) _pProvider->PasswordChosen();
    return S_OK;
}

// Windows needs the SID to put the face icon under the user's own tile.
STDMETHODIMP CProviderCredential::GetUserSid(PWSTR* ppwszSid)
{
    if (!ppwszSid) return E_INVALIDARG;
    *ppwszSid = nullptr;
    if (_sid.empty()) return S_FALSE;
    return AllocString(_sid.c_str(), ppwszSid);
}

STDMETHODIMP CProviderCredential::GetFieldState(DWORD dwFieldID,
                                                CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs,
                                                CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis)
{
    if (!pcpfs || !pcpfis) return E_INVALIDARG;
    if (dwFieldID >= FLD_COUNT) return E_INVALIDARG;

    *pcpfis = CPFIS_NONE;
    switch (dwFieldID)
    {
    case FLD_TOOLTIP:
        *pcpfs = CPFS_HIDDEN;   // only names the icon under "Sign-in options"
        break;
    case FLD_LARGE_TEXT:
        *pcpfs = CPFS_DISPLAY_IN_BOTH;
        break;
    case FLD_SUBMIT_BUTTON:
        *pcpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
        *pcpfis = CPFIS_FOCUSED;
        break;
    case FLD_GO_LINK:
        *pcpfs = InterlockedCompareExchange(&_confirming, 0, 0) == 1
            ? CPFS_DISPLAY_IN_SELECTED_TILE : CPFS_HIDDEN;
        break;
    default:
        *pcpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
        break;
    }
    return S_OK;
}

STDMETHODIMP CProviderCredential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz)
{
    if (!ppwsz) return E_INVALIDARG;
    *ppwsz = nullptr;

    switch (dwFieldID)
    {
    case FLD_LARGE_TEXT:
        return AllocString(_largeText.c_str(), ppwsz);
    case FLD_STATUS_TEXT:
    {
        const std::wstring status = CopyStatus();
        return AllocString(status.c_str(), ppwsz);
    }
    case FLD_SUBMIT_BUTTON:
        return AllocString(L"Sign in", ppwsz);
    case FLD_GO_LINK:
        return AllocString(L"Go to screen", ppwsz);
    case FLD_COMMAND_LINK:
        return AllocString(L"Use the password tile instead", ppwsz);
    case FLD_TILE_IMAGE:
        return AllocString(L"", ppwsz);
    case FLD_TOOLTIP:
        return AllocString(L"Face Unlock", ppwsz);
    default:
        return E_INVALIDARG;
    }
}

STDMETHODIMP CProviderCredential::GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp)
{
    if (!phbmp) return E_INVALIDARG;
    *phbmp = nullptr;

    // The picture the camera took at the last try, so the user can see what it saw.
    // When the preview thread runs, the newest of its three buffers is used.
    if (dwFieldID == FLD_TILE_IMAGE)
    {
        if (_previewThread && GetFileAttributesW(SPIKE_PREVIEW_FLAG) != INVALID_FILE_ATTRIBUTES)
        {
            EnterCriticalSection(&_previewLock);
            HBITMAP live = _previewBmps[(_previewNext + 2) % 3];
            LeaveCriticalSection(&_previewLock);
            if (live) { *phbmp = live; return S_OK; }
        }

        LoadCameraBitmap();
        if (_hbmpCamera) { *phbmp = _hbmpCamera; return S_OK; }

        // No camera picture yet: the face icon fills the option under "Sign-in options".
        EnsureLogo();
        *phbmp = _hbmpLogo;
        return _hbmpLogo ? S_OK : E_FAIL;
    }

    if (dwFieldID != FLD_LARGE_TEXT) return E_INVALIDARG;
    EnsureLogo();
    *phbmp = _hbmpLogo;
    return S_OK;
}

STDMETHODIMP CProviderCredential::GetCheckboxValue(DWORD, BOOL*, PWSTR*)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::GetComboBoxValueCount(DWORD, DWORD*, DWORD*)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::GetComboBoxValueAt(DWORD, DWORD, PWSTR*)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo)
{
    if (!pdwAdjacentTo) return E_INVALIDARG;
    if (dwFieldID != FLD_SUBMIT_BUTTON) return E_INVALIDARG;
    *pdwAdjacentTo = FLD_STATUS_TEXT;
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetStringValue(DWORD, PCWSTR)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::SetCheckboxValue(DWORD, BOOL)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::SetComboBoxSelectedValue(DWORD, DWORD)
{
    return E_NOTIMPL;
}

STDMETHODIMP CProviderCredential::CommandLinkClicked(DWORD dwFieldID)
{
    if (dwFieldID == FLD_GO_LINK)
    {
        // The user confirmed the face match: sign in with the stored credential.
        if (InterlockedCompareExchange(&_confirming, 0, 0) == 1 &&
            InterlockedCompareExchange(&_scanGrant, 0, 0) == 1 &&
            GetTickCount64() <= _confirmUntil)
        {
            ProviderLog("go-to-screen-clicked", 1);
            if (_pProvider) _pProvider->SignalAutoLogon();
        }
        return S_OK;
    }
    if (dwFieldID != FLD_COMMAND_LINK) return E_INVALIDARG;

    ProviderLog("command-link-clicked", 0);

    // Stop looking at the camera and put the face option away for a moment, so
    // LogonUI shows the user's own tile with the password box, PIN and fingerprint.
    InterlockedExchange(&_scanWant, 0);
    InterlockedExchange(&_confirming, 0);
    ClearGrant();
    if (_pProvider)
    {
        _pProvider->PasswordChosen();
        _pProvider->ClearAutoLogon();
        _pProvider->UsePasswordTile();
    }
    return S_OK;
}

STDMETHODIMP CProviderCredential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
                                                   CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
                                                   PWSTR* ppwszOptionalStatusText,
                                                   CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    if (!pcpgsr || !pcpcs) return E_INVALIDARG;

    *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    ZeroMemory(pcpcs, sizeof(*pcpcs));
    if (ppwszOptionalStatusText) *ppwszOptionalStatusText = nullptr;
    if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_NONE;

    if (_pProvider) _pProvider->ClearAutoLogon();

    // A face matched in the background scanner: sign in with that credential.
    std::wstring user, password;
    if (TakeGrant(&user, &password))
    {
        ProviderLog("serialization-from-scan", 1);
        InterlockedExchange(&_signedIn, 1);
        InterlockedExchange(&_scanWant, 0);
        if (InterlockedCompareExchange(&_confirming, 0, 0) == 1)
        {
            InterlockedExchange(&_confirming, 0);
            ProviderLog("serialization-from-confirm", 1);
        }

        // LSA rejects "." as the domain for a local account: use the machine name.
        wchar_t machine[MAX_COMPUTERNAME_LENGTH + 1] = {};
        DWORD cchMachine = MAX_COMPUTERNAME_LENGTH + 1;
        if (!GetComputerNameExW(ComputerNameNetBIOS, machine, &cchMachine))
            wcscpy_s(machine, L".");
        ProviderLog("domain-length", (long)wcslen(machine));

        HRESULT hr = BuildLogonSerialization(machine, user, password, pcpcs);
        SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
        if (FAILED(hr))
        {
            InterlockedExchange(&_signedIn, 0);
            SetStatus(L"Could not prepare the sign-in. Use your password.");
            const std::wstring status = CopyStatus();
            if (ppwszOptionalStatusText) AllocString(status.c_str(), ppwszOptionalStatusText);
            if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
            return S_OK;
        }

        ProviderLog("serialization-ready", (long)pcpcs->cbSerialization);
        ProviderLog("serialization-package", (long)pcpcs->ulAuthenticationPackage);
        *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
        return S_OK;
    }

    // The arrow (or the Enter key) without a matched face: keep the tile and
    // its message, and make sure the scanner has a fresh time window.
    // No optional status text goes back here: with it, LogonUI swaps the tile
    // for a small message with an "OK" button and stops showing the fields.
    // The message field updates in place instead (SetStatus -> SetFieldString).
    if (InterlockedCompareExchange(&_signedIn, 0, 0) == 0)
    {
        _scanDeadline = GetTickCount64() + kAutoRetryWindowMs;
        _retryAfter = 0;
        InterlockedExchange(&_scanWant, 1);
        StartScanner();
        ProviderLog("try-arrow-scan", 1);
    }

    if (ppwszOptionalStatusText) *ppwszOptionalStatusText = nullptr;
    if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_NONE;
    return S_OK;
}

STDMETHODIMP CProviderCredential::ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
                                               PWSTR* ppwszOptionalStatusText,
                                               CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    if (ppwszOptionalStatusText) *ppwszOptionalStatusText = nullptr;
    if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
    ProviderLog("report-result-status", (long)ntsStatus);
    ProviderLog("report-result-substatus", (long)ntsSubstatus);

    // STATUS_SUCCESS means the session is unlocked. Keep the camera frame and the
    // scanner off until LogonUI sets up the next sign-in screen.
    InterlockedExchange(&_signedIn, ntsStatus == 0 ? 1 : 0);
    InterlockedExchange(&_tileSelected, 0);
    InterlockedExchange(&_ringUserOn, 0);
    SyncRingActive();
    InterlockedExchange(&_scanWant, 0);
    if (InterlockedCompareExchange(&_confirming, 0, 0) == 1)
        ShowGoLink(false);
    if (_pProvider) _pProvider->ClearAutoLogon();
    ClearGrant();
    if (ntsStatus != 0)
    {
        // The face matched but Windows refused the saved password. Retrying the
        // face would send the same password again, so stop and show the message.
        SetStatus(L"Sign-in failed. The password tile below still works.");
    }
    return S_OK;
}
