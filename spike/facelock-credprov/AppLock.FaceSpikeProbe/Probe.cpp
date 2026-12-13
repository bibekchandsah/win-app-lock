// Camera probe for the Face Lock credential provider.
// Opens the first physical camera with Media Foundation and reads frames.
//
//   Probe.exe <outPrefix> [--frames N] [--interval ms] [--bmp path] [--no-nv12]
//
// One frame (default): the NV12 picture goes to <outPrefix>.
// Many frames: each picture goes to <outPrefix>.<n>.nv12, taken every --interval ms,
// all from one open camera, so the camera light does not blink.
// --bmp writes a 640x480 24-bit BMP of the newest picture for the lock-screen tile.
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <cstdio>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

static const int FrameWidth = 640;
static const int FrameHeight = 480;

static bool IsVirtualCameraName(const std::wstring& name)
{
    return name.find(L"Virtual Camera") != std::wstring::npos ||
           name.find(L"AppLock Camera") != std::wstring::npos;
}

static HRESULT MakeNv12Type(IMFMediaType** out, UINT32 width, UINT32 height, UINT32 fps)
{
    ComPtr<IMFMediaType> type;
    HRESULT hr = MFCreateMediaType(&type);
    if (FAILED(hr)) return hr;
    type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, width, height);
    MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, fps, 1);
    MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    *out = type.Detach();
    return S_OK;
}

static void Clamp(int& v) { if (v < 0) v = 0; if (v > 255) v = 255; }

// NV12 (640x480) to 24-bit bottom-up BMP.
static bool WriteBmp(const BYTE* nv12, const std::wstring& path)
{
    const int rowSize = (FrameWidth * 3 + 3) & ~3;
    const int pixelBytes = rowSize * FrameHeight;
    const int total = 14 + 40 + pixelBytes;

    std::vector<BYTE> out(total, 0);
    out[0] = 'B'; out[1] = 'M';
    int* sizeField = reinterpret_cast<int*>(&out[2]);   *sizeField = total;
    int* offsetField = reinterpret_cast<int*>(&out[10]); *offsetField = 54;

    BYTE* info = &out[14];
    int* headerSize = reinterpret_cast<int*>(info);       *headerSize = 40;
    int* w = reinterpret_cast<int*>(info + 4);            *w = FrameWidth;
    int* h = reinterpret_cast<int*>(info + 8);            *h = FrameHeight;
    short* planes = reinterpret_cast<short*>(info + 12);  *planes = 1;
    short* bpp = reinterpret_cast<short*>(info + 14);     *bpp = 24;
    int* imageSize = reinterpret_cast<int*>(info + 20);   *imageSize = pixelBytes;

    const BYTE* yPlane = nv12;
    const BYTE* uvPlane = nv12 + FrameWidth * FrameHeight;

    for (int row = 0; row < FrameHeight; ++row)
    {
        BYTE* dst = &out[54 + (FrameHeight - 1 - row) * rowSize];
        for (int col = 0; col < FrameWidth; ++col)
        {
            int Y = yPlane[row * FrameWidth + col];
            int uvIndex = (row / 2) * FrameWidth + (col / 2) * 2;
            int U = uvPlane[uvIndex] - 128;
            int V = uvPlane[uvIndex + 1] - 128;

            int c = Y - 16;
            if (c < 0) c = 0;
            int r = (298 * c + 409 * V + 128) >> 8;
            int g = (298 * c - 100 * U - 208 * V + 128) >> 8;
            int b = (298 * c + 516 * U + 128) >> 8;
            Clamp(r); Clamp(g); Clamp(b);

            dst[col * 3 + 0] = (BYTE)b;
            dst[col * 3 + 1] = (BYTE)g;
            dst[col * 3 + 2] = (BYTE)r;
        }
    }

    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr,
                              CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD wrote = 0;
    BOOL ok = WriteFile(file, out.data(), (DWORD)out.size(), &wrote, nullptr);
    CloseHandle(file);
    return ok && wrote == (DWORD)out.size();
}

static bool WriteFrame(const BYTE* data, DWORD size, const std::wstring& path)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD wrote = 0;
    BOOL ok = WriteFile(file, data, size, &wrote, nullptr);
    CloseHandle(file);
    return ok;
}

int wmain(int argc, wchar_t** argv)
{
    std::wstring outPrefix = L"C:\\Users\\Public\\facespike-frame.nv12";
    if (argc > 1 && argv[1] && argv[1][0]) outPrefix = argv[1];

    int frameCount = 1;
    int intervalMs = 1000;
    std::wstring bmpPath;
    bool writeNv12 = true;

    for (int i = 2; i < argc; ++i)
    {
        std::wstring a = argv[i];
        if (a == L"--frames" && i + 1 < argc) frameCount = _wtoi(argv[++i]);
        else if (a == L"--interval" && i + 1 < argc) intervalMs = _wtoi(argv[++i]);
        else if (a == L"--bmp" && i + 1 < argc) bmpPath = argv[++i];
        else if (a == L"--no-nv12") writeNv12 = false;
    }
    if (frameCount < 1) frameCount = 1;
    if (intervalMs < 50) intervalMs = 50;

    setvbuf(stdout, nullptr, _IONBF, 0);   // no buffering: a crash must not hide the log
    printf("probe begin pid=%lu frames=%d interval=%d\n", GetCurrentProcessId(), frameCount, intervalMs);

    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    printf("CoInitialize hr=0x%08X\n", hr);
    hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
    printf("MFStartup hr=0x%08X\n", hr);
    if (FAILED(hr)) return 1;

    ComPtr<IMFAttributes> attrs;
    MFCreateAttributes(&attrs, 1);
    attrs->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);

    IMFActivate** devices = nullptr;
    UINT32 count = 0;
    hr = MFEnumDeviceSources(attrs.Get(), &devices, &count);
    printf("MFEnumDeviceSources hr=0x%08X count=%u\n", hr, count);

    ComPtr<IMFActivate> chosen;
    std::wstring chosenName;
    for (UINT32 i = 0; i < count; ++i)
    {
        LPWSTR name = nullptr;
        UINT32 len = 0;
        if (SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &name, &len)) && name)
        {
            printf("device[%u]=\"%ls\"\n", i, name);
            if (!chosen && !IsVirtualCameraName(name))
            {
                chosen = devices[i];
                chosenName = name;
            }
            CoTaskMemFree(name);
        }
        devices[i]->Release();
    }

    if (!chosen)
    {
        printf("RESULT no physical camera found\n");
        return 2;
    }
    printf("camera=\"%ls\"\n", chosenName.c_str());

    ComPtr<IMFMediaSource> source;
    hr = chosen->ActivateObject(IID_PPV_ARGS(&source));
    printf("ActivateObject hr=0x%08X\n", hr);
    if (FAILED(hr)) return 3;

    ComPtr<IMFSourceReader> reader;
    hr = MFCreateSourceReaderFromMediaSource(source.Get(), nullptr, &reader);
    printf("CreateSourceReader hr=0x%08X\n", hr);
    if (FAILED(hr)) return 4;

    ComPtr<IMFMediaType> type;
    MakeNv12Type(&type, FrameWidth, FrameHeight, 30);
    hr = reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, type.Get());
    printf("SetCurrentMediaType(NV12 640x480@30) hr=0x%08X\n", hr);

    int saved = 0;
    int requests = 0;
    DWORD bufferSize = 0;
    ULONGLONG lastSave = 0;
    ULONGLONG startTick = GetTickCount64();

    // One open camera; pictures are taken from the same session at the asked interval.
    // A short budget keeps a stuck camera from blocking the sign-in screen.
    while (saved < frameCount && requests < frameCount * 120 + 240 && GetTickCount64() - startTick < 8000)
    {
        ComPtr<IMFSample> sample;
        DWORD streamIndex = 0, flags = 0;
        LONGLONG timestamp = 0;
        hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0,
                                &streamIndex, &flags, &timestamp, &sample);
        ++requests;
        if (FAILED(hr)) break;
        if (!sample) { Sleep(10); continue; }

        ULONGLONG now = GetTickCount64();
        if (saved > 0 && now - lastSave < (ULONGLONG)intervalMs) { Sleep(10); continue; }

        ComPtr<IMFMediaBuffer> buffer;
        if (FAILED(sample->ConvertToContiguousBuffer(&buffer)) || !buffer) continue;
        buffer->GetCurrentLength(&bufferSize);

        BYTE* data = nullptr;
        DWORD maxLength = 0;
        if (SUCCEEDED(buffer->Lock(&data, &maxLength, nullptr)) && data && bufferSize >= (DWORD)(FrameWidth * FrameHeight * 3 / 2))
        {
            ++saved;
            if (writeNv12)
            {
                std::wstring path = frameCount == 1
                    ? outPrefix
                    : outPrefix + L"." + std::to_wstring(saved) + L".nv12";
                if (!WriteFrame(data, bufferSize, path))
                    printf("frame save failed: error=%lu path=%ls\n", GetLastError(), path.c_str());
                else if (frameCount == 1)
                    printf("frame saved: %u bytes to %ls\n", bufferSize, path.c_str());
            }
            if (!bmpPath.empty()) WriteBmp(data, bmpPath);
            lastSave = now;
            if (frameCount == 1 || saved % 20 == 0)
                printf("  picture %d of %d\n", saved, frameCount);
        }
        if (data) buffer->Unlock();
    }

    printf("saved=%d requests=%d bytes=%u\n", saved, requests, bufferSize);
    bool ok = saved >= frameCount;
    printf("RESULT %s\n", ok ? "camera owned and frames read" : "camera open failed");

    reader.Reset();
    source.Reset();
    chosen.Reset();
    if (devices) CoTaskMemFree(devices);
    MFShutdown();
    CoUninitialize();
    printf("probe end\n");
    return ok ? 0 : 5;
}
