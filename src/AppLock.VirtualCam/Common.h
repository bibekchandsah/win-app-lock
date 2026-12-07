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

inline void VCamLog(const char* msg, HRESULT hr = S_OK)
{
    try
    {
        std::wstring path = L"C:\\ProgramData\\AppLock\\Camera\\logs\\vcam.log";
        HANDLE h = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE)
        {
            char buf[512]{};
            int n = sprintf_s(buf, "[%lu/%lu] %s (0x%08X)\r\n",
                GetCurrentProcessId(), GetCurrentThreadId(), msg, (unsigned int)hr);
            if (n > 0) { DWORD w = 0; WriteFile(h, buf, (DWORD)n, &w, nullptr); }
            CloseHandle(h);
        }
    }
    catch (...) {}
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
