#include "Provider.h"
#include "Credential.h"
#include "Guids.h"

#include <new>
#include <cwchar>
#include <cstdio>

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
      _pCredential(nullptr), _bFieldsSet(false)
{
    InterlockedIncrement(&g_cDllRef);
    ProviderLog("provider-created", 0);
    ZeroMemory(_rgFields, sizeof(_rgFields));
    _pCredential = new (std::nothrow) CProviderCredential();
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
        { CPFT_LARGE_TEXT,    L"Face Lock spike" },
        { CPFT_SMALL_TEXT,    L"Test tile. The password tile below always works." },
        { CPFT_SUBMIT_BUTTON, L"Sign in" },
        { CPFT_COMMAND_LINK,  L"Use the password tile instead" },
        { CPFT_TILE_IMAGE,    L"Camera picture" },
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
        return E_NOINTERFACE;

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
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _pEvents = pcpe;
    _upAdviseContext = upAdviseContext;
    if (_pEvents) _pEvents->AddRef();
    return S_OK;
}

STDMETHODIMP CProvider::UnAdvise()
{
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
                IsArmed();
    ProviderLog("credential-count", show ? 1 : 0);
    *pdwCount = show ? 1u : 0u;
    *pdwDefault = CREDENTIAL_PROVIDER_NO_DEFAULT;
    *pbAutoLogonWithDefault = FALSE;   // never sign in by itself
    return S_OK;
}

STDMETHODIMP CProvider::GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc)
{
    if (!ppcpc) return E_INVALIDARG;
    *ppcpc = nullptr;
    if (dwIndex != 0 || !_pCredential) return E_INVALIDARG;
    if ((_cpus != CPUS_UNLOCK_WORKSTATION && _cpus != CPUS_LOGON) || !IsArmed()) return E_INVALIDARG;

    _pCredential->AddRef();
    *ppcpc = _pCredential;
    return S_OK;
}
