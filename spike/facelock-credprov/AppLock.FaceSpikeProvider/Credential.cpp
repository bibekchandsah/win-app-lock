#define SECURITY_WIN32

#include "Credential.h"
#include "Provider.h"
#include "Guids.h"

#include <ntsecapi.h>
#include <wincodec.h>
#include <stdio.h>
#include <string>
#include <vector>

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
        ULONGLONG deadline = GetTickCount64() + 13000;   // a burst of pictures plus the match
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

// Reads last.bmp into the next buffer and asks LogonUI to draw it.
void CProviderCredential::UpdatePreviewBitmap()
{
    // Only when the user turned the picture preview on. A repaint from this thread makes
    // LogonUI rebuild the tile, which clears the message and drops a running try.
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
    HBITMAP bmp = _previewBmps[slot];
    LeaveCriticalSection(&_previewLock);

    // A tile refresh during a sign-in try makes LogonUI rebuild the tile and drop the try,
    // so the user then sees no message at all.
    if (_pEvents && !_attempting)
    {
        ICredentialProviderCredentialEvents* events = _pEvents;
        events->AddRef();
        events->SetFieldBitmap(this, FLD_TILE_IMAGE, bmp);
        events->Release();
    }
}

CProviderCredential::CProviderCredential()
    : _cRef(1), _hbmpLogo(nullptr), _hbmpCamera(nullptr), _cameraTime{},
      _pEvents(nullptr), _previewThread(nullptr), _previewStop(0), _attempting(0), _previewNext(0), _previewTime{},
      _status(L"Look at the camera, then turn your head to one side and back."),
      _largeText(L"Face Lock"),
      _sid(), _pProvider(nullptr)
{
    InitializeCriticalSection(&_previewLock);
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
    StopPreviewThread();
    for (int i = 0; i < 3; ++i)
    {
        if (_previewBmps[i]) { DeleteObject(_previewBmps[i]); _previewBmps[i] = nullptr; _previewBits[i] = nullptr; }
    }
    DeleteCriticalSection(&_previewLock);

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
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    _pEvents = pcpe;
    if (_pEvents) _pEvents->AddRef();

    // The picture in the tile can then follow the camera about once a second.
    StartPreviewThread();
    return S_OK;
}

STDMETHODIMP CProviderCredential::UnAdvise()
{
    StopPreviewThread();
    if (_pEvents) { _pEvents->Release(); _pEvents = nullptr; }
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetSelected(BOOL* pbAutoLogon)
{
    // The user picked the face icon, so the check starts at once: LogonUI asks
    // for the sign-in data directly and the arrow is not needed. A failed check
    // keeps the tile, with the reason, and the arrow still starts a new try.
    // A selection that comes right after LogonUI connects is the option Windows
    // remembered for this user; that one must not start a try by itself.
    BOOL autoStart = (_pProvider && _pProvider->AutoStartAllowed()) ? TRUE : FALSE;
    ProviderLog("set-selected-auto-start", autoStart ? 1 : 0);
    if (pbAutoLogon) *pbAutoLogon = autoStart;
    return S_OK;
}

STDMETHODIMP CProviderCredential::SetDeselected()
{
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
        return AllocString(_status.c_str(), ppwsz);
    case FLD_SUBMIT_BUTTON:
        return AllocString(L"Sign in", ppwsz);
    case FLD_COMMAND_LINK:
        return AllocString(L"Use the password tile instead", ppwsz);
    case FLD_TILE_IMAGE:
        return AllocString(L"", ppwsz);
    case FLD_TOOLTIP:
        return AllocString(L"Face Lock", ppwsz);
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
    if (dwFieldID != FLD_COMMAND_LINK) return E_INVALIDARG;

    ProviderLog("command-link-clicked", 0);

    // Put the face option away for a moment, so LogonUI shows the user's own
    // tile with the password box, PIN and fingerprint.
    if (_pProvider) _pProvider->UsePasswordTile();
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

    // Mark the try and say what is happening at once, so the user does not click again.
    InterlockedExchange(&_attempting, 1);
    if (_pEvents)
    {
        _status = L"Look at the camera, then turn your head to one side and back.";
        WriteMessageFile(_status);
        _pEvents->SetFieldString(this, FLD_STATUS_TEXT, _status.c_str());
    }

    std::wstring user, password, reason;
    HRESULT hr = RequestGrantFromService(&user, &password, &reason);
    InterlockedExchange(&_attempting, 0);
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

        // Show the reason and what the camera saw, so a dark room or a dirty lens is easy to see.
        WriteMessageFile(_status);
        if (_pEvents)
        {
            _pEvents->SetFieldString(this, FLD_STATUS_TEXT, _status.c_str());
            LoadCameraBitmap();
            if (_hbmpCamera) _pEvents->SetFieldBitmap(this, FLD_TILE_IMAGE, _hbmpCamera);
        }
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
