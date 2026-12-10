#pragma once

#include <windows.h>
#include <unknwn.h>
#include <wrl/client.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfobjects.h>
#include <mfreadwrite.h>
#include <mfvirtualcamera.h>
#include <mferror.h>
#include <ks.h>
#include <ksmedia.h>
#include <d3d11.h>
#include <d2d1_1.h>
#include <dwrite.h>
#include <wincodec.h>
#include <shlobj.h>
#include <shlwapi.h>

#include <atomic>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <vector>
#include <algorithm>
#include <cmath>

using Microsoft::WRL::ComPtr;

// {8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}
static const GUID CLSID_AppLockVirtualCamSource =
    { 0x8f4b2c91, 0x5e3a, 0x4d7b, { 0x9a, 0x1c, 0x3f, 0x6e, 0x8d, 0x2a, 0x4b, 0x5c } };

static constexpr wchar_t kClsidStr[] = L"{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}";
static constexpr wchar_t kFriendlyName[] = L"AppLock Camera";
static constexpr wchar_t kConfigChangedEventName[] = L"Global\\AppLockCameraConfigChanged";
static constexpr wchar_t kConfigChangedLocalEventName[] = L"Local\\AppLockCameraConfigChanged";

extern std::atomic<long> g_dllRefCount;

inline std::wstring Utf8ToWide(const std::string& utf8)
{
    if (utf8.empty()) return L"";
    int len = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), (int)utf8.size(), nullptr, 0);
    if (len <= 0) return L"";
    std::wstring out((size_t)len, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), (int)utf8.size(), out.data(), len);
    return out;
}

inline std::string WideToUtf8(const std::wstring& wide)
{
    if (wide.empty()) return "";
    int len = WideCharToMultiByte(CP_UTF8, 0, wide.data(), (int)wide.size(), nullptr, 0, nullptr, nullptr);
    if (len <= 0) return "";
    std::string out((size_t)len, '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), (int)wide.size(), out.data(), len, nullptr, nullptr);
    return out;
}

inline std::wstring GetStoreDirectory()
{
    PWSTR programData = nullptr;
    std::wstring base = L"C:\\ProgramData";
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_ProgramData, 0, nullptr, &programData)) && programData)
    {
        base = programData;
        CoTaskMemFree(programData);
    }
    return base + L"\\AppLock\\Camera\\store";
}

// Windows identifies a virtual camera by the CLSID it activates. Each camera CLSID key
// carries a "CameraId" value that selects that camera's own settings folder. The default
// camera has no value and keeps the original store layout.
struct CameraIdentity
{
    std::wstring id;   // empty = default AppLock Camera
    std::wstring name; // friendly name shown to apps
};

inline bool IsSafeCameraId(const std::wstring& id)
{
    if (id.empty() || id.size() > 32) return false;
    for (wchar_t c : id)
    {
        bool ok = (c >= L'a' && c <= L'z') || (c >= L'A' && c <= L'Z') ||
                  (c >= L'0' && c <= L'9') || c == L'-';
        if (!ok) return false;
    }
    return true;
}

inline std::wstring GetCameraStoreDirectory(const std::wstring& cameraId)
{
    if (cameraId.empty() || !IsSafeCameraId(cameraId)) return GetStoreDirectory();
    return GetStoreDirectory() + L"\\cameras\\" + cameraId;
}

// Names of every camera AppLock registered, written by the installer under
// HKLM\SOFTWARE\AppLock\Camera\Names. Used to skip our own outputs when the source mode
// is Camera, so one AppLock camera never captures another one.
inline bool IsOwnCameraName(const std::wstring& deviceName, const std::wstring& selfName)
{
    if (deviceName.empty()) return false;
    // Windows appends " (Windows Virtual Camera)" to the friendly name, so compare the start.
    if (!selfName.empty() && _wcsnicmp(deviceName.c_str(), selfName.c_str(), selfName.size()) == 0) return true;
    // Older builds always used this exact name.
    if (wcsstr(deviceName.c_str(), L"AppLock Camera") != nullptr) return true;

    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\AppLock\\Camera\\Names", 0, KEY_READ, &hKey) != ERROR_SUCCESS)
        return false;

    bool found = false;
    DWORD index = 0;
    wchar_t valueName[128]{};
    wchar_t data[256]{};
    while (!found)
    {
        DWORD cn = ARRAYSIZE(valueName);
        DWORD cb = sizeof(data);
        DWORD type = 0;
        LSTATUS st = RegEnumValueW(hKey, index++, valueName, &cn, nullptr, &type, reinterpret_cast<LPBYTE>(data), &cb);
        if (st != ERROR_SUCCESS) break;
        if (type != REG_SZ || cb < sizeof(wchar_t)) continue;
        if (_wcsnicmp(deviceName.c_str(), data, wcslen(data)) == 0) found = true;
    }
    RegCloseKey(hKey);
    return found;
}

inline void VCamLog(const char* msg, HRESULT hr = S_OK)
{
    try
    {
        std::wstring path = L"C:\\ProgramData\\AppLock\\Camera\\logs\\vcam.log";
        HANDLE h = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE)
        {
            SYSTEMTIME st{};
            GetLocalTime(&st);
            char buf[640]{};
            int n = sprintf_s(buf, "[%02u:%02u:%02u.%03u] [%lu/%lu] %s (0x%08X)\r\n",
                st.wHour, st.wMinute, st.wSecond, st.wMilliseconds,
                GetCurrentProcessId(), GetCurrentThreadId(), msg, (unsigned int)hr);
            if (n > 0) { DWORD w = 0; WriteFile(h, buf, (DWORD)n, &w, nullptr); }
            CloseHandle(h);
        }
    }
    catch (...) {}
}

inline void VCamLogW(const std::wstring& msg, HRESULT hr = S_OK)
{
    char narrow[480]{};
    WideCharToMultiByte(CP_UTF8, 0, msg.c_str(), -1, narrow, sizeof(narrow), nullptr, nullptr);
    VCamLog(narrow, hr);
}

inline bool IsValidMediaId(const std::string& id)
{
    if (id.empty() || id.size() > 64) return false;
    for (char c : id)
    {
        bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                  (c >= '0' && c <= '9') || c == '-' || c == '_';
        if (!ok) return false;
    }
    return true;
}

inline uint32_t ParseHexColor(const std::string& hex, uint32_t fallback = 0xFF18181Bu)
{
    if (hex.empty()) return fallback;
    std::string s = hex[0] == '#' ? hex.substr(1) : hex;
    if (s.size() == 6)
    {
        uint32_t rgb = 0;
        try { rgb = (uint32_t)std::stoul(s, nullptr, 16); } catch (...) { return fallback; }
        return 0xFF000000u | rgb;
    }
    if (s.size() == 8)
    {
        try { return (uint32_t)std::stoul(s, nullptr, 16); } catch (...) { return fallback; }
    }
    return fallback;
}
