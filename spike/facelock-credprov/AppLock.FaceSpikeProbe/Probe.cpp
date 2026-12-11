// Camera probe for the Face Lock credential provider spike.
// Opens the first physical camera with Media Foundation, reads one frame and prints the result.
// Runs as the app that starts it (a console, or the SYSTEM service).
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <cstdio>
#include <string>

using Microsoft::WRL::ComPtr;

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

int wmain(int argc, wchar_t** argv)
{
    // Frame path from the caller. A SYSTEM service cannot always write to C:\Users\Public,
    // so the service passes a path in its own data folder.
    std::wstring outPath = L"C:\\Users\\Public\\facespike-frame.nv12";
    if (argc > 1 && argv[1] && argv[1][0]) outPath = argv[1];

    setvbuf(stdout, nullptr, _IONBF, 0);   // no buffering: a crash must not hide the log
    printf("probe begin pid=%lu session=%lu\n", GetCurrentProcessId(),
           (unsigned long)WTSGetActiveConsoleSessionId());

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
    printf("MFEnumDeviceSources hr=0x%08X count=%u (session 0 = SYSTEM service)\n", hr, count);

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
    MakeNv12Type(&type, 640, 480, 30);
    hr = reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, type.Get());
    printf("SetCurrentMediaType(NV12 640x480@30) hr=0x%08X\n", hr);

    DWORD streamIndex = 0, flags = 0;
    LONGLONG timestamp = 0;
    ComPtr<IMFSample> sample;
    DWORD bufferSize = 0;
    int attempts = 0;

    // Cameras deliver the first frame after a few requests, not on the first call.
    for (; attempts < 60; ++attempts)
    {
        sample.Reset();
        flags = 0;
        hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0,
                                &streamIndex, &flags, &timestamp, &sample);
        if (FAILED(hr)) break;
        if (sample != nullptr)
        {
            printf("  sample %d received\n", attempts + 1);
            ComPtr<IMFMediaBuffer> buffer;
            if (SUCCEEDED(sample->ConvertToContiguousBuffer(&buffer)) && buffer)
            {
                buffer->GetCurrentLength(&bufferSize);

                // Save one NV12 frame so the match tool can run on a real picture.
                BYTE* data = nullptr;
                DWORD maxLength = 0;
                if (SUCCEEDED(buffer->Lock(&data, &maxLength, nullptr)) && data)
                {
                    HANDLE file = CreateFileW(outPath.c_str(),
                                              GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                                              FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (file != INVALID_HANDLE_VALUE)
                    {
                        DWORD wrote = 0;
                        WriteFile(file, data, bufferSize, &wrote, nullptr);
                        CloseHandle(file);
                        printf("frame saved: %u bytes to %ls\n", wrote, outPath.c_str());
                    }
                    else
                    {
                        printf("frame save failed: error=%lu path=%ls\n", GetLastError(), outPath.c_str());
                    }
                    buffer->Unlock();
                }
            }
            if (bufferSize > 0) break;
        }
        Sleep(50);
    }
    printf("ReadSample hr=0x%08X attempts=%d flags=0x%08X sample=%s bytes=%u\n",
           hr, attempts + 1, flags, sample ? "yes" : "no", bufferSize);

    bool ok = SUCCEEDED(hr) && sample != nullptr && bufferSize > 0;
    printf("RESULT %s\n", ok ? "camera owned and frame read" : "camera open failed");

    // Release in the opposite order of creation, then free the device array.
    sample.Reset();
    reader.Reset();
    source.Reset();
    chosen.Reset();
    if (devices) CoTaskMemFree(devices);
    MFShutdown();
    CoUninitialize();
    printf("probe end\n");
    return ok ? 0 : 5;
}
