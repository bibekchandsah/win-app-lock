#define SECURITY_WIN32

#include "Credential.h"
#include "Guids.h"

#include <ntsecapi.h>
#include <stdio.h>
#include <string>

extern LONG g_cDllRef;
extern void ProviderLog(const char* stage, long value);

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

// Asks the SYSTEM service for one credential. The service answers once per request.
static HRESULT RequestGrantFromService(std::wstring* user, std::wstring* password, std::wstring* reason)
{
    user->clear();
    password->clear();
    reason->clear();

    HANDLE h = CreateFileW(SPIKE_PIPE_NAME, GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                           OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(GetLastError());

    HRESULT hr = E_FAIL;
    const char request[] = "GET\n";
    DWORD written = 0;
    if (!WriteFile(h, request, (DWORD)strlen(request), &written, nullptr))
    {
        hr = HRESULT_FROM_WIN32(GetLastError());
    }
    else
    {
        // The service takes two pictures (about 3 s), so the wait must cover both.
        ULONGLONG deadline = GetTickCount64() + 9000;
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

CProviderCredential::CProviderCredential()
    : _cRef(1), _hbmpLogo(nullptr),
      _pEvents(nullptr),
      _status(L"Spike build. The password tile always works.")
{
    InterlockedIncrement(&g_cDllRef);
    EnsureLogo();
}

CProviderCredential::~CProviderCredential()
{
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    if (_hbmpLogo) { DeleteObject(_hbmpLogo); _hbmpLogo = nullptr; }
    InterlockedDecrement(&g_cDllRef);
}

void CProviderCredential::EnsureLogo()
{
    if (_hbmpLogo) return;

    BITMAPINFO bmi = {};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = 32;
    bmi.bmiHeader.biHeight = -32;   // top-down
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bmp || !bits) return;

    auto* pixels = static_cast<DWORD*>(bits);
    for (int y = 0; y < 32; ++y)
        for (int x = 0; x < 32; ++x)
        {
            bool edge = (x < 2 || y < 2 || x > 29 || y > 29);
            bool eyeRow = (y >= 11 && y <= 13) && ((x >= 8 && x <= 11) || (x >= 20 && x <= 23));
            bool mouth = (y >= 21 && y <= 23) && (x >= 11 && x <= 20);
            DWORD color = edge ? 0x00A55E1A    /* dark blue */ :
                          eyeRow || mouth ? 0x00FFFFFF : 0x00D47800 /* accent blue, BGRA */;
            pixels[y * 32 + x] = color;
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
    if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredential)
    {
        *ppv = static_cast<ICredentialProviderCredential*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP CProviderCredential::Advise(ICredentialProviderCredentialEvents* pcpe)
{
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _pEvents = pcpe;
    if (_pEvents) _pEvents->AddRef();
    return S_OK;
}

STDMETHODIMP CProviderCredential::UnAdvise()
{
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetSelected(BOOL* pbAutoLogon)
{
    if (pbAutoLogon) *pbAutoLogon = FALSE;   // never sign in without a click
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetDeselected()
{
    return S_OK;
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
    case FLD_LARGE_TEXT:
        *pcpfs = CPFS_DISPLAY_IN_BOTH;
        break;
    case FLD_SUBMIT_BUTTON:
        *pcpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
        *pcpfis = CPFIS_FOCUSED;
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
        return AllocString(L"Face Lock spike", ppwsz);
    case FLD_STATUS_TEXT:
        return AllocString(_status.c_str(), ppwsz);
    case FLD_SUBMIT_BUTTON:
        return AllocString(L"Sign in", ppwsz);
    case FLD_COMMAND_LINK:
        return AllocString(L"Use the password tile instead", ppwsz);
    default:
        return E_INVALIDARG;
    }
}

STDMETHODIMP CProviderCredential::GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp)
{
    if (!phbmp) return E_INVALIDARG;
    *phbmp = nullptr;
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
    if (dwFieldID != FLD_COMMAND_LINK) return E_INVALIDARG;

    _status = L"Type your password below. This tile never replaces it.";
    ProviderLog("command-link-clicked", 0);

    // LogonUI repaints only when it is told the field changed.
    if (_pEvents)
        _pEvents->SetFieldString(this, FLD_STATUS_TEXT, _status.c_str());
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

    std::wstring user, password, reason;
    HRESULT hr = RequestGrantFromService(&user, &password, &reason);
    ProviderLog("grant-hr", (long)hr);

    if (hr == S_FALSE)
    {
        _status = L"The service has no credential for this try.";
        if (ppwszOptionalStatusText) AllocString(_status.c_str(), ppwszOptionalStatusText);
        if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_WARNING;
        return S_OK;
    }

    if (hr == E_ACCESSDENIED)
    {
        _status = reason.empty() ? L"The face did not match. Use your password tile below." : reason;
        if (ppwszOptionalStatusText) AllocString(_status.c_str(), ppwszOptionalStatusText);
        if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_WARNING;
        return S_OK;
    }

    if (FAILED(hr))
    {
        _status = L"The Face Lock service is not available. Use your password.";
        if (ppwszOptionalStatusText) AllocString(_status.c_str(), ppwszOptionalStatusText);
        if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
        return S_OK;
    }

    // LSA rejects "." as the domain for a local account: use the machine name.
    wchar_t machine[MAX_COMPUTERNAME_LENGTH + 1] = {};
    DWORD cchMachine = MAX_COMPUTERNAME_LENGTH + 1;
    if (!GetComputerNameExW(ComputerNameNetBIOS, machine, &cchMachine))
        wcscpy_s(machine, L".");
    ProviderLog("domain-length", (long)wcslen(machine));

    hr = BuildLogonSerialization(machine, user, password, pcpcs);
    SecureZeroMemory(&password[0], password.size() * sizeof(wchar_t));
    if (FAILED(hr))
    {
        _status = L"Could not prepare the sign-in. Use your password.";
        if (ppwszOptionalStatusText) AllocString(_status.c_str(), ppwszOptionalStatusText);
        if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
        return S_OK;
    }

    ProviderLog("serialization-ready", (long)pcpcs->cbSerialization);
    ProviderLog("serialization-package", (long)pcpcs->ulAuthenticationPackage);
    *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
    return S_OK;
}

STDMETHODIMP CProviderCredential::ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
                                               PWSTR* ppwszOptionalStatusText,
                                               CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    UNREFERENCED_PARAMETER(ntsStatus);
    UNREFERENCED_PARAMETER(ntsSubstatus);
    if (ppwszOptionalStatusText) *ppwszOptionalStatusText = nullptr;
    if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
    ProviderLog("report-result-status", (long)ntsStatus);
    ProviderLog("report-result-substatus", (long)ntsSubstatus);
    _status = L"Sign-in failed. The password tile below still works.";
    return S_OK;
}
