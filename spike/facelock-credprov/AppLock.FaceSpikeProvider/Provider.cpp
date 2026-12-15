#include "Provider.h"
#include "Credential.h"
#include "Guids.h"

#include <shlguid.h>
#include <wtsapi32.h>
#include <sddl.h>
#include <new>
#include <cwchar>
#include <cstdio>
#include <vector>
#include <thread>

#pragma comment(lib, "wtsapi32.lib")
#pragma comment(lib, "ole32.lib")

extern LONG g_cDllRef;

// Diagnostic log so we can tell whether LogonUI ever loads this provider.
void ProviderLog(const char* stage, long value)
{
    HANDLE h = CreateFileW(L"C:\\ProgramData\\AppLock\\FaceLock\\provider.log",
                           FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;

    SYSTEMTIME st;
    GetLocalTime(&st);
    char buffer[256];
    int n = sprintf_s(buffer, "[%02u:%02u:%02u] pid=%lu %s=%ld\r\n",
                      st.wHour, st.wMinute, st.wSecond, GetCurrentProcessId(), stage, value);
    DWORD written = 0;
    WriteFile(h, buffer, (DWORD)n, &written, nullptr);
    CloseHandle(h);
}

// The user who owns the locked session. LogonUI runs as SYSTEM, so the token of
// the active session gives the SID even when no user array arrives.
static std::wstring SessionUserSid()
{
    std::wstring result;
    DWORD session = WTSGetActiveConsoleSessionId();
    if (session == 0xFFFFFFFF) return result;

    HANDLE token = nullptr;
    if (!WTSQueryUserToken(session, &token)) return result;

    DWORD size = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &size);
    if (size > 0)
    {
        std::vector<BYTE> buffer(size);
        if (GetTokenInformation(token, TokenUser, buffer.data(), size, &size))
        {
            auto* user = reinterpret_cast<TOKEN_USER*>(buffer.data());
            LPWSTR text = nullptr;
            if (ConvertSidToStringSidW(user->User.Sid, &text))
            {
                result = text;
                LocalFree(text);
            }
        }
    }
    CloseHandle(token);
    return result;
}

static HRESULT FieldDescriptorCopy(const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR* pSrc,
                                   CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppDst)
{
    if (!pSrc || !ppDst) return E_INVALIDARG;
    auto* pDst = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(
        CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
    if (!pDst) return E_OUTOFMEMORY;
    *pDst = *pSrc;
    pDst->pszLabel = nullptr;
    pDst->guidFieldType = pSrc->guidFieldType;

    if (pSrc->pszLabel)
    {
        size_t cch = std::wcslen(pSrc->pszLabel) + 1;
        pDst->pszLabel = static_cast<PWSTR>(CoTaskMemAlloc(cch * sizeof(wchar_t)));
        if (!pDst->pszLabel)
        {
            CoTaskMemFree(pDst);
            return E_OUTOFMEMORY;
        }
        wcscpy_s(pDst->pszLabel, cch, pSrc->pszLabel);
    }

    *ppDst = pDst;
    return S_OK;
}

CProvider::CProvider()
    : _cRef(1), _pEvents(nullptr), _upAdviseContext(0), _cpus(CPUS_INVALID),
      _pCredential(nullptr), _bFieldsSet(false), _hidden(0), _advisedAt(0),
      _retryGen(0), _autoRetryDue(0), _autoRetryUntil(0), _retryWorker(0)
{
    InterlockedIncrement(&g_cDllRef);
    ProviderLog("provider-created", 0);
    ZeroMemory(_rgFields, sizeof(_rgFields));
    _pCredential = new (std::nothrow) CProviderCredential();
    if (_pCredential)
    {
        _pCredential->SetProvider(this);
        _pCredential->SetUserSid(SessionUserSid());
    }
    SetFields();
}

CProvider::~CProvider()
{
    if (_pCredential) { _pCredential->Release(); _pCredential = nullptr; }
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    if (_bFieldsSet)
    {
        for (int i = 0; i < FLD_COUNT; ++i)
            CoTaskMemFree(_rgFields[i].pszLabel);
        _bFieldsSet = false;
    }
    InterlockedDecrement(&g_cDllRef);
}

void CProvider::SetFields()
{
    struct Entry { CREDENTIAL_PROVIDER_FIELD_TYPE type; PCWSTR label; };
    const Entry entries[FLD_COUNT] =
    {
        { CPFT_LARGE_TEXT,    L"Face Lock" },
        { CPFT_SMALL_TEXT,    L"Click the arrow to try your face." },
        { CPFT_SUBMIT_BUTTON, L"Sign in" },
        { CPFT_COMMAND_LINK,  L"Use the password tile instead" },
        { CPFT_TILE_IMAGE,    L"Face Lock icon" },
        { CPFT_SMALL_TEXT,    L"Face Lock" },
    };

    for (int i = 0; i < FLD_COUNT; ++i)
    {
        _rgFields[i].dwFieldID = (DWORD)i;
        _rgFields[i].cpft = entries[i].type;
        _rgFields[i].pszLabel = nullptr;
        _rgFields[i].guidFieldType = GUID_NULL;
        size_t cch = std::wcslen(entries[i].label) + 1;
        _rgFields[i].pszLabel = static_cast<PWSTR>(CoTaskMemAlloc(cch * sizeof(wchar_t)));
        if (_rgFields[i].pszLabel)
            wcscpy_s(_rgFields[i].pszLabel, cch, entries[i].label);
    }
    // Windows shows the tile image as the icon under "Sign-in options", and
    // reads the hidden small text as the name of that icon.
    _rgFields[FLD_TILE_IMAGE].guidFieldType = CPFG_CREDENTIAL_PROVIDER_LOGO;
    _rgFields[FLD_TOOLTIP].guidFieldType = CPFG_CREDENTIAL_PROVIDER_LABEL;

    _bFieldsSet = true;
}

bool CProvider::IsArmed()
{
    DWORD attrs = GetFileAttributesW(SPIKE_ARMED_FLAG);
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

STDMETHODIMP_(ULONG) CProvider::AddRef()
{
    return InterlockedIncrement(&_cRef);
}

STDMETHODIMP_(ULONG) CProvider::Release()
{
    LONG cRef = InterlockedDecrement(&_cRef);
    if (cRef == 0) delete this;
    return cRef;
}

STDMETHODIMP CProvider::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_INVALIDARG;
    *ppv = nullptr;
    if (riid == IID_IUnknown || riid == IID_ICredentialProvider)
        *ppv = static_cast<ICredentialProvider*>(this);
    else if (riid == IID_ICredentialProviderSetUserArray)
        *ppv = static_cast<ICredentialProviderSetUserArray*>(this);

    if (*ppv) { AddRef(); return S_OK; }
    return E_NOINTERFACE;
}

STDMETHODIMP CProvider::SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD dwFlags)
{
    UNREFERENCED_PARAMETER(dwFlags);
    // Unlock only. Boot/other scenarios stay untouched, so a normal restart is never affected.
    ProviderLog("usage-scenario", (long)cpus);

    // Spike only: this Windows build reports CPUS_LOGON (1) for a locked screen, so both
    // types are accepted. The tile still needs armed.flag, and nothing signs in by itself.
    // The shipping provider must accept CPUS_UNLOCK_WORKSTATION only.
    if (cpus != CPUS_UNLOCK_WORKSTATION && cpus != CPUS_LOGON)
        return E_NOTIMPL;

    _cpus = cpus;
    return S_OK;
}

STDMETHODIMP CProvider::SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs)
{
    UNREFERENCED_PARAMETER(pcpcs);
    return E_NOTIMPL;
}

STDMETHODIMP CProvider::Advise(ICredentialProviderEvents* pcpe, UINT_PTR upAdviseContext)
{
    ProviderLog("advise", 1);
    _advisedAt = GetTickCount64();
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _pEvents = pcpe;
    _upAdviseContext = upAdviseContext;
    if (_pEvents) _pEvents->AddRef();

    // Face Lock is on: the lock screen starts looking at the camera by itself a
    // moment after it comes up, so the user does not pick the tile or press the
    // arrow. A failed try starts the next one through the same retry worker.
    if (_pCredential && IsArmed() && !TileHidden())
    {
        _pCredential->StartAutoRetrySession();
        BeginRetrySession();
        ScheduleAutoRetry(1500, RetryGeneration());
        ProviderLog("auto-start-scheduled", 1);
    }
    return S_OK;
}

STDMETHODIMP CProvider::UnAdvise()
{
    ProviderLog("unadvise", 1);
    BeginRetrySession();   // a retry that is still waiting must not start after this
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _upAdviseContext = 0;
    return S_OK;
}

STDMETHODIMP CProvider::GetFieldDescriptorCount(DWORD* pdwCount)
{
    if (!pdwCount) return E_INVALIDARG;
    *pdwCount = FLD_COUNT;
    return S_OK;
}

STDMETHODIMP CProvider::GetFieldDescriptorAt(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd)
{
    if (!ppcpfd) return E_INVALIDARG;
    *ppcpfd = nullptr;
    if (dwIndex >= FLD_COUNT) return E_INVALIDARG;
    return FieldDescriptorCopy(&_rgFields[dwIndex], ppcpfd);
}

STDMETHODIMP CProvider::GetCredentialCount(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault)
{
    if (!pdwCount || !pdwDefault || !pbAutoLogonWithDefault) return E_INVALIDARG;

    bool show = _pCredential != nullptr &&
                (_cpus == CPUS_UNLOCK_WORKSTATION || _cpus == CPUS_LOGON) &&
                IsArmed() && !_hidden;
    // A retry this provider asked for: LogonUI reads the tiles again and starts
    // GetSerialization on the face tile at once. Any other time the tile never
    // signs in by itself.
    bool autoRetry = show &&
                     InterlockedCompareExchange(&_autoRetryDue, 0, 0) == 1 &&
                     GetTickCount64() <= _autoRetryUntil;
    ProviderLog("credential-count", show ? 1 : 0);
    if (autoRetry) ProviderLog("credential-count-auto-retry", 1);
    *pdwCount = show ? 1u : 0u;
    *pdwDefault = autoRetry ? 0u : CREDENTIAL_PROVIDER_NO_DEFAULT;
    *pbAutoLogonWithDefault = autoRetry ? TRUE : FALSE;
    return S_OK;
}

STDMETHODIMP CProvider::GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc)
{
    if (!ppcpc) return E_INVALIDARG;
    *ppcpc = nullptr;
    if (dwIndex != 0 || !_pCredential) return E_INVALIDARG;
    if ((_cpus != CPUS_UNLOCK_WORKSTATION && _cpus != CPUS_LOGON) || !IsArmed() || _hidden)
        return E_INVALIDARG;

    _pCredential->AddRef();
    *ppcpc = _pCredential;
    return S_OK;
}

// LogonUI sends the users it will show. The face tile belongs to the one signed
// in to this session, so Windows groups it under that user's tile.
STDMETHODIMP CProvider::SetUserArray(ICredentialProviderUserArray* users)
{
    if (!users) return E_INVALIDARG;

    DWORD count = 0;
    if (SUCCEEDED(users->GetCount(&count)))
    {
        ProviderLog("user-array-count", (long)count);
        for (DWORD i = 0; i < count; ++i)
        {
            ICredentialProviderUser* user = nullptr;
            if (FAILED(users->GetAt(i, &user)) || !user) continue;

            PWSTR sid = nullptr;
            if (SUCCEEDED(user->GetSid(&sid)) && sid && *sid)
            {
                _sid = sid;
            }
            if (sid) CoTaskMemFree(sid);
            user->Release();
            if (!_sid.empty()) break;
        }
    }

    if (_sid.empty()) _sid = SessionUserSid();
    if (_pCredential) _pCredential->SetUserSid(_sid);
    ProviderLog("user-sid-found", _sid.empty() ? 0 : 1);
    return S_OK;
}

// "Use the password tile instead": hide the face option, tell LogonUI to
// rebuild (it then shows the password tile), and bring the option back after a
// few seconds.
//
// LogonUI calls this from a thread with no message loop, so a timer never fires
// there. A worker thread with the callback shared through an agile reference
// always reaches LogonUI, whatever thread it is on.
void CProvider::UsePasswordTile()
{
    if (InterlockedCompareExchange(&_hidden, 1, 0) != 0) return;
    ProviderLog("password-tile-requested", 1);

    IAgileReference* agile = nullptr;
    if (_pEvents)
    {
        HRESULT ar = RoGetAgileReference(AGILEREFERENCE_DEFAULT, IID_ICredentialProviderEvents,
                                         _pEvents, &agile);
        if (FAILED(ar)) { agile = nullptr; ProviderLog("agile-reference-failed", (long)ar); }
    }
    UINT_PTR context = _upAdviseContext;

    if (_pEvents) _pEvents->CredentialsChanged(context);

    AddRef();   // keep this object alive until the worker has finished
    std::thread worker([this, agile, context]()
    {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        Sleep(6000);
        InterlockedExchange(&_hidden, 0);

        bool told = false;
        ICredentialProviderEvents* events = nullptr;
        if (agile && SUCCEEDED(agile->Resolve(IID_ICredentialProviderEvents, (void**)&events)) && events)
        {
            events->CredentialsChanged(context);
            events->Release();
            told = true;
        }
        if (agile) agile->Release();
        ProviderLog("password-tile-restored", told ? 1 : 0);

        CoUninitialize();
        Release();
    });
    worker.detach();
}

// A real pick comes after the lock screen has settled. The option Windows
// remembered for the user is selected while LogonUI builds the screen, within a
// second or so, and that selection must not start a face try.
bool CProvider::AutoStartAllowed() const
{
    if (_advisedAt == 0) return true;

    ULONGLONG elapsed = GetTickCount64() - _advisedAt;
    ProviderLog("set-selected-ms", (long)elapsed);
    return elapsed > 3000;
}

LONG CProvider::RetryGeneration() const
{
    return InterlockedCompareExchange(const_cast<volatile LONG*>(&_retryGen), 0, 0);
}

void CProvider::BeginRetrySession()
{
    InterlockedIncrement(&_retryGen);
    InterlockedExchange(&_autoRetryDue, 0);
}

bool CProvider::ConsumeAutoRetry()
{
    if (InterlockedCompareExchange(&_autoRetryDue, 0, 1) != 1) return false;
    return GetTickCount64() <= _autoRetryUntil;
}

bool CProvider::TileHidden() const
{
    return InterlockedCompareExchange(const_cast<volatile LONG*>(&_hidden), 0, 0) != 0;
}

// Keeps looking after a face try fails, so the user does not have to press the
// arrow after every miss. The worker waits a moment (the reason stays readable on
// the tile), then tells LogonUI the credential list changed. GetCredentialCount
// answers with auto logon for the face tile once, and LogonUI calls
// GetSerialization on it again. Only one worker waits at a time.
void CProvider::ScheduleAutoRetry(DWORD delayMs, LONG generation)
{
    if (InterlockedCompareExchange(&_retryWorker, 1, 0) != 0) return;
    ProviderLog("auto-retry-scheduled", (long)delayMs);

    IAgileReference* agile = nullptr;
    if (_pEvents)
    {
        HRESULT ar = RoGetAgileReference(AGILEREFERENCE_DEFAULT, IID_ICredentialProviderEvents,
                                         _pEvents, &agile);
        if (FAILED(ar)) { agile = nullptr; ProviderLog("agile-reference-failed", (long)ar); }
    }
    UINT_PTR context = _upAdviseContext;

    AddRef();   // keep this object alive until the worker has finished
    std::thread worker([this, agile, context, generation, delayMs]()
    {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        Sleep(delayMs);

        // The retry is dropped when the user left the face tile, picked the
        // password tile, the tile was hidden, or a new try session began.
        bool go = InterlockedCompareExchange(&_retryGen, 0, 0) == generation &&
                  InterlockedCompareExchange(&_hidden, 0, 0) == 0 &&
                  _pCredential != nullptr && _pCredential->AutoRetryAllowed();

        if (go)
        {
            _autoRetryUntil = GetTickCount64() + 8000;
            InterlockedExchange(&_autoRetryDue, 1);

            bool told = false;
            ICredentialProviderEvents* events = nullptr;
            if (agile && SUCCEEDED(agile->Resolve(IID_ICredentialProviderEvents, (void**)&events)) && events)
            {
                events->CredentialsChanged(context);
                events->Release();
                told = true;
            }
            if (!told) InterlockedExchange(&_autoRetryDue, 0);
            ProviderLog("auto-retry-signalled", told ? 1 : 0);
        }
        else
        {
            ProviderLog("auto-retry-skipped", 1);
        }

        if (agile) agile->Release();
        CoUninitialize();
        InterlockedExchange(&_retryWorker, 0);
        Release();
    });
    worker.detach();
}
