#include "MediaSource.h"
#include <emmintrin.h>

namespace
{
    HRESULT CreateVideoMediaType(const GUID& subtype, uint32_t w, uint32_t h, uint32_t fps, IMFMediaType** ppType)
    {
        ComPtr<IMFMediaType> mt;
        HRESULT hr = MFCreateMediaType(&mt);
        if (FAILED(hr)) return hr;
        hr = mt->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        if (SUCCEEDED(hr)) hr = mt->SetGUID(MF_MT_SUBTYPE, subtype);
        if (SUCCEEDED(hr)) hr = MFSetAttributeSize(mt.Get(), MF_MT_FRAME_SIZE, w, h);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(mt.Get(), MF_MT_FRAME_RATE, fps, 1);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(mt.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        if (SUCCEEDED(hr)) hr = mt->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        if (SUCCEEDED(hr)) hr = mt->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
        if (SUCCEEDED(hr)) hr = mt->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color);
        if (SUCCEEDED(hr))
        {
            uint32_t stride = w;
            uint32_t sampleSize = w * h * 3 / 2;
            if (subtype == MFVideoFormat_YUY2) { stride = w * 2; sampleSize = w * h * 2; }
            else if (subtype == MFVideoFormat_RGB32) { stride = w * 4; sampleSize = w * h * 4; }
            mt->SetUINT32(MF_MT_DEFAULT_STRIDE, stride);
            mt->SetUINT32(MF_MT_SAMPLE_SIZE, sampleSize);
        }
        if (SUCCEEDED(hr)) *ppType = mt.Detach();
        return hr;
    }

    void ConvertNv12ToI420(const uint8_t* src, uint8_t* dst, uint32_t w, uint32_t h)
    {
        const size_t ySize = (size_t)w * h;
        memcpy(dst, src, ySize);
        const uint8_t* srcUv = src + ySize;
        uint8_t* dstU = dst + ySize;
        uint8_t* dstV = dstU + ySize / 4;
        const size_t pairs = ySize / 4;
        for (size_t i = 0; i < pairs; ++i)
        {
            dstU[i] = srcUv[i * 2];
            dstV[i] = srcUv[i * 2 + 1];
        }
    }

    void ConvertNv12ToYuy2(const uint8_t* src, uint8_t* dst, uint32_t w, uint32_t h)
    {
        const uint8_t* yPlane = src;
        const uint8_t* uvPlane = src + (size_t)w * h;
        for (uint32_t y = 0; y < h; ++y)
        {
            const uint8_t* yRow = yPlane + (size_t)y * w;
            const uint8_t* uvRow = uvPlane + (size_t)(y / 2) * w;
            uint8_t* outRow = dst + (size_t)y * w * 2;
            for (uint32_t x = 0; x < w; x += 2)
            {
                outRow[x * 2 + 0] = yRow[x];
                outRow[x * 2 + 1] = uvRow[x];
                outRow[x * 2 + 2] = yRow[x + 1];
                outRow[x * 2 + 3] = uvRow[x + 1];
            }
        }
    }

    // Down-scale while decoding when the media is bigger than the stream output. Media
    // Foundation then does YUV->RGB and the scaling in one pass (hardware video processor
    // when available) instead of us converting a full 4K frame to BGRA on the CPU and
    // letting the compositor scale it afterwards. Aspect ratio is kept, never upscales.
    bool ComputeDecodeSize(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH, uint32_t& outW, uint32_t& outH)
    {
        if (srcW < 2 || srcH < 2 || dstW < 2 || dstH < 2) return false;
        double scale = std::min(1.0, std::min((double)dstW / (double)srcW, (double)dstH / (double)srcH));
        if (scale >= 0.999) return false;
        uint32_t w = (uint32_t)((double)srcW * scale) & ~1u;
        uint32_t h = (uint32_t)((double)srcH * scale) & ~1u;
        if (w < 16 || h < 16) return false;
        outW = w;
        outH = h;
        return true;
    }

    // NV12 (Y plane + interleaved UV) to BGRA. Media Foundation's YUV->RGB32 stage costs
    // about 16 ms per 1080p frame here, this loop about 4 ms, so decoding to NV12 and
    // converting ourselves is much cheaper. Chroma is fetched once per 2x2 block.
    void ConvertNv12ToBgra(const uint8_t* yPlane, uint32_t yStride, const uint8_t* uvPlane, uint32_t uvStride,
        uint8_t* bgra, uint32_t bgraStride, uint32_t width, uint32_t height)
    {
        for (uint32_t y = 0; y < height; ++y)
        {
            const uint8_t* yRow = yPlane + (size_t)y * yStride;
            const uint8_t* uvRow = uvPlane + (size_t)(y >> 1) * uvStride;
            uint8_t* dst = bgra + (size_t)y * bgraStride;

            for (uint32_t x = 0; x < width; x += 2)
            {
                int u = (int)uvRow[(x >> 1) * 2 + 0] - 128;
                int v = (int)uvRow[(x >> 1) * 2 + 1] - 128;
                int rAdd = (409 * v + 128) >> 8;
                int gAdd = (-100 * u - 208 * v + 128) >> 8;
                int bAdd = (516 * u + 128) >> 8;

                for (uint32_t k = 0; k < 2 && x + k < width; ++k)
                {
                    int c = 298 * ((int)yRow[x + k] - 16) + 128;
                    int r = (c + (rAdd << 8)) >> 8;
                    int g = (c + (gAdd << 8)) >> 8;
                    int b = (c + (bAdd << 8)) >> 8;
                    uint8_t* p = dst + (size_t)(x + k) * 4;
                    p[0] = (uint8_t)(b < 0 ? 0 : (b > 255 ? 255 : b));
                    p[1] = (uint8_t)(g < 0 ? 0 : (g > 255 ? 255 : g));
                    p[2] = (uint8_t)(r < 0 ? 0 : (r > 255 ? 255 : r));
                    p[3] = 0xFF;
                }
            }
        }
    }

    HRESULT SetPlainRgb32Output(IMFSourceReader* reader)
    {
        if (!reader) return E_POINTER;
        ComPtr<IMFMediaType> outType;
        HRESULT hr = MFCreateMediaType(&outType);
        if (FAILED(hr)) return hr;
        outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        outType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
        return reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, outType.Get());
    }

    // Asks the reader for RGB32 at the best size for the stream, falling back to the
    // source's own size when the decoder cannot scale on the fly.
    HRESULT SetScaledOutput(IMFSourceReader* reader, const GUID& subtype, uint32_t dstW, uint32_t dstH)
    {
        if (!reader) return E_POINTER;

        ComPtr<IMFMediaType> outType;
        HRESULT hr = MFCreateMediaType(&outType);
        if (FAILED(hr)) return hr;
        outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        outType->SetGUID(MF_MT_SUBTYPE, subtype);

        bool sized = false;
        ComPtr<IMFMediaType> nativeType;
        UINT32 srcW = 0, srcH = 0, decW = 0, decH = 0;
        if (SUCCEEDED(reader->GetNativeMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &nativeType)) &&
            SUCCEEDED(MFGetAttributeSize(nativeType.Get(), MF_MT_FRAME_SIZE, &srcW, &srcH)) &&
            ComputeDecodeSize(srcW, srcH, dstW, dstH, decW, decH))
        {
            MFSetAttributeSize(outType.Get(), MF_MT_FRAME_SIZE, decW, decH);
            sized = true;
        }

        hr = reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, outType.Get());
        if (FAILED(hr) && sized)
        {
            ComPtr<IMFMediaType> plain;
            MFCreateMediaType(&plain);
            plain->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            plain->SetGUID(MF_MT_SUBTYPE, subtype);
            hr = reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, plain.Get());
        }
        return hr;
    }

    std::string SourceModeToString(SourceMode m)
    {
        switch (m)
        {
        case SourceMode::Camera: return "Camera";
        case SourceMode::Picture: return "Picture";
        case SourceMode::Video: return "Video";
        case SourceMode::Color: return "Color";
        }
        return "Color";
    }

    void SelectBestCameraNativeType(IMFSourceReader* reader, uint32_t targetW, uint32_t targetH, uint32_t targetFps)
    {
        if (!reader) return;
        ComPtr<IMFMediaType> bestType;
        int bestScore = INT_MIN;

        for (DWORD idx = 0; idx < 128; ++idx)
        {
            ComPtr<IMFMediaType> nt;
            if (FAILED(reader->GetNativeMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, idx, &nt)) || !nt)
                break;

            UINT32 w = 0, h = 0, num = 0, den = 1;
            GUID sub = GUID_NULL;
            nt->GetGUID(MF_MT_SUBTYPE, &sub);
            MFGetAttributeSize(nt.Get(), MF_MT_FRAME_SIZE, &w, &h);
            MFGetAttributeRatio(nt.Get(), MF_MT_FRAME_RATE, &num, &den);
            double fps = (den > 0) ? (double)num / den : 30.0;
            if (w == 0 || h == 0) continue;

            // Score native types: match or stay near target resolution, prefer >= 24fps, prefer NV12/YUY2 over heavy MJPG
            int score = 0;
            if (w == targetW && h == targetH) score += 2000;
            else if (w >= targetW && h >= targetH) score += 1000 - (int)((w - targetW) + (h - targetH)) / 4;
            else score += 500 - (int)((targetW - w) + (targetH - h)) / 4;

            if (fps >= targetFps) score += 600;
            else if (fps >= 24.0) score += 300;
            else score -= 400;

            if (sub == MFVideoFormat_NV12 || sub == MFVideoFormat_RGB32) score += 150;
            else if (sub == MFVideoFormat_YUY2) score += 100;

            if (score > bestScore)
            {
                bestScore = score;
                bestType = nt;
            }
        }

        if (bestType)
            reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, bestType.Get());
    }
}

// ── VirtualCameraStream ──────────────────────────────────────────────────────

VirtualCameraStream::VirtualCameraStream(VirtualCameraSource* parent, IMFStreamDescriptor* sd, const CameraIdentity& identity)
    : _parent(parent), _sd(sd)
{
    _cameraDir = GetCameraStoreDirectory(identity.id);
    _selfName = identity.name.empty() ? std::wstring(kFriendlyName) : identity.name;
    g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    MFCreateEventQueue(&_eventQueue);
    QueryPerformanceFrequency(&_qpcFreq);
    if (_qpcFreq.QuadPart <= 0) _qpcFreq.QuadPart = 10000000LL;

    _hPacingTimer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!_hPacingTimer)
        _hPacingTimer = CreateWaitableTimerW(nullptr, FALSE, nullptr);
    _videoNeedFrameEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
}

VirtualCameraStream::~VirtualCameraStream()
{
    CloseVideoReader();
    CloseCameraReader();
    _compositor.Shutdown();
    if (_hPacingTimer) { CloseHandle(_hPacingTimer); _hPacingTimer = nullptr; }
    if (_videoNeedFrameEvent) { CloseHandle(_videoNeedFrameEvent); _videoNeedFrameEvent = nullptr; }
    g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
}

STDMETHODIMP VirtualCameraStream::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IMFMediaEventGenerator ||
        riid == IID_IMFMediaStream || riid == IID_IMFMediaStream2)
    {
        *ppv = static_cast<IMFMediaStream2*>(this);
        AddRef();
        return S_OK;
    }
    if (riid == IID_IMFGetService)
    {
        *ppv = static_cast<IMFGetService*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) VirtualCameraStream::AddRef() { return (ULONG)_refCount.fetch_add(1, std::memory_order_relaxed) + 1; }
STDMETHODIMP_(ULONG) VirtualCameraStream::Release()
{
    ULONG c = (ULONG)_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
    if (c == 0) delete this;
    return c;
}

STDMETHODIMP VirtualCameraStream::GetEvent(DWORD dwFlags, IMFMediaEvent** ppEvent)
{
    return _eventQueue ? _eventQueue->GetEvent(dwFlags, ppEvent) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraStream::BeginGetEvent(IMFAsyncCallback* pCallback, IUnknown* punkState)
{
    return _eventQueue ? _eventQueue->BeginGetEvent(pCallback, punkState) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraStream::EndGetEvent(IMFAsyncResult* pResult, IMFMediaEvent** ppEvent)
{
    return _eventQueue ? _eventQueue->EndGetEvent(pResult, ppEvent) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraStream::QueueEvent(MediaEventType met, REFGUID guidExtendedType, HRESULT hrStatus, const PROPVARIANT* pvValue)
{
    return _eventQueue ? _eventQueue->QueueEventParamVar(met, guidExtendedType, hrStatus, pvValue) : MF_E_SHUTDOWN;
}

STDMETHODIMP VirtualCameraStream::GetMediaSource(IMFMediaSource** ppMediaSource)
{
    if (!ppMediaSource) return E_POINTER;
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown || !_parent) return MF_E_SHUTDOWN;
    return _parent->QueryInterface(IID_PPV_ARGS(ppMediaSource));
}

STDMETHODIMP VirtualCameraStream::GetStreamDescriptor(IMFStreamDescriptor** ppStreamDescriptor)
{
    if (!ppStreamDescriptor) return E_POINTER;
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown || !_sd) return MF_E_SHUTDOWN;
    *ppStreamDescriptor = _sd.Get();
    (*ppStreamDescriptor)->AddRef();
    return S_OK;
}

STDMETHODIMP VirtualCameraStream::SetStreamState(MF_STREAM_STATE value)
{
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    _state = value;
    if (value == MF_STREAM_STATE_RUNNING)
    {
        _compositor.EnsureSize(_width, _height);
        _nextFrameQpc = 0;
    }
    else if (value == MF_STREAM_STATE_STOPPED)
    {
        CloseVideoReader();
        CloseCameraReader();
        WriteRuntimeStatus(false, SourceModeToString(_config.sourceMode), _config.activeMediaFile, 0.0, _cameraDir);
    }
    return S_OK;
}

STDMETHODIMP VirtualCameraStream::GetStreamState(MF_STREAM_STATE* value)
{
    if (!value) return E_POINTER;
    std::lock_guard<std::mutex> lock(_lock);
    *value = _state;
    return S_OK;
}

STDMETHODIMP VirtualCameraStream::GetService(REFGUID, REFIID, LPVOID* ppvObject)
{
    if (ppvObject) *ppvObject = nullptr;
    return MF_E_UNSUPPORTED_SERVICE;
}

HRESULT VirtualCameraStream::Start(IMFMediaType* activeType)
{
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;

    if (activeType)
    {
        UINT32 w = 1280, h = 720, num = 30, den = 1;
        GUID sub = MFVideoFormat_NV12;
        activeType->GetGUID(MF_MT_SUBTYPE, &sub);
        MFGetAttributeSize(activeType, MF_MT_FRAME_SIZE, &w, &h);
        MFGetAttributeRatio(activeType, MF_MT_FRAME_RATE, &num, &den);
        _width = w > 0 ? w : 1280;
        _height = h > 0 ? h : 720;
        _fps = (den > 0 && num > 0) ? std::clamp(num / den, 1u, 60u) : 30;
        if (sub == MFVideoFormat_RGB32) _subtype = MFVideoFormat_RGB32;
        else if (sub == MFVideoFormat_I420) _subtype = MFVideoFormat_I420;
        else if (sub == MFVideoFormat_YUY2) _subtype = MFVideoFormat_YUY2;
        else _subtype = MFVideoFormat_NV12;
    }

    // The negotiated type shows what the requesting app asked for.
    VCamLogW(L"Stream::Start camera=" + (_selfName.empty() ? std::wstring(L"(default)") : _selfName) +
        L" type=" + std::wstring(_subtype == MFVideoFormat_RGB32 ? L"RGB32" : L"NV12") +
        L" " + std::to_wstring(_width) + L"x" + std::to_wstring(_height) +
        L"@" + std::to_wstring(_fps));

    _compositor.Initialize(_width, _height);
    _lastConfigTick = 0;
    _lastConfigCheckTick = 0;
    RefreshConfigIfNeeded();
    _pts = 0;
    _timeBaseSysTime = MFGetSystemTime();
    _nextFrameQpc = 0;
    _videoEnded = false;
    _videoStartPts = -1;
    _state = MF_STREAM_STATE_RUNNING;

    WriteRuntimeStatus(true, SourceModeToString(_config.sourceMode), _config.activeMediaFile, 0.0, _cameraDir);

    PROPVARIANT var{};
    PropVariantInit(&var);
    if (_eventQueue) _eventQueue->QueueEventParamVar(MEStreamStarted, GUID_NULL, S_OK, &var);
    return S_OK;
}

HRESULT VirtualCameraStream::Stop()
{
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    VCamLogW(L"Stream::Stop camera=" + (_selfName.empty() ? std::wstring(L"(default)") : _selfName));
    _state = MF_STREAM_STATE_STOPPED;
    CloseVideoReader();
    CloseCameraReader();
    WriteRuntimeStatus(false, SourceModeToString(_config.sourceMode), _config.activeMediaFile);
    PROPVARIANT var{};
    PropVariantInit(&var);
    if (_eventQueue) _eventQueue->QueueEventParamVar(MEStreamStopped, GUID_NULL, S_OK, &var);
    return S_OK;
}

HRESULT VirtualCameraStream::Pause()
{
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    _state = MF_STREAM_STATE_PAUSED;
    PROPVARIANT var{};
    PropVariantInit(&var);
    if (_eventQueue) _eventQueue->QueueEventParamVar(MEStreamPaused, GUID_NULL, S_OK, &var);
    return S_OK;
}

HRESULT VirtualCameraStream::Shutdown()
{
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown) return S_OK;
    _shutdown = true;
    _state = MF_STREAM_STATE_STOPPED;
    CloseVideoReader();
    CloseCameraReader();
    _compositor.Shutdown();
    WriteRuntimeStatus(false, SourceModeToString(_config.sourceMode), _config.activeMediaFile);
    if (_eventQueue) _eventQueue->Shutdown();
    _sd.Reset();
    _parent = nullptr;
    return S_OK;
}

void VirtualCameraStream::WaitForNextFrameDeadline(uint32_t targetFps)
{
    LARGE_INTEGER nowQpc{};
    QueryPerformanceCounter(&nowQpc);
    LONGLONG intervalQpc = std::max<LONGLONG>(1LL, _qpcFreq.QuadPart / std::max(1u, targetFps));

    if (_nextFrameQpc == 0)
    {
        _nextFrameQpc = nowQpc.QuadPart + intervalQpc;
        return;
    }

    LONGLONG remainingQpc = _nextFrameQpc - nowQpc.QuadPart;
    if (remainingQpc > 0)
    {
        LONGLONG wait100ns = (remainingQpc * 10000000LL) / _qpcFreq.QuadPart;
        if (wait100ns > 1500 && _hPacingTimer)
        {
            LARGE_INTEGER due{};
            due.QuadPart = -wait100ns;
            if (SetWaitableTimer(_hPacingTimer, &due, 0, nullptr, nullptr, FALSE))
                WaitForSingleObject(_hPacingTimer, 200);
        }
        else if (wait100ns >= 10000)
        {
            Sleep((DWORD)(wait100ns / 10000));
        }
    }

    QueryPerformanceCounter(&nowQpc);
    // Advance fixed deadline without drift; snap forward if behind by > 2 frame intervals
    if (nowQpc.QuadPart - _nextFrameQpc > intervalQpc * 2)
        _nextFrameQpc = nowQpc.QuadPart + intervalQpc;
    else
        _nextFrameQpc += intervalQpc;
}

void VirtualCameraStream::RefreshConfigIfNeeded()
{
    ULONGLONG now = GetTickCount64();
    if (_lastConfigCheckTick != 0 && (now - _lastConfigCheckTick) < 100) return;
    _lastConfigCheckTick = now;

    VirtualCamConfig next;
    if (LoadVirtualCamConfig(next, _lastConfigTick, _cameraDir))
    {
        if (next.videoRestartNonce != _lastRestartNonce)
        {
            _lastRestartNonce = next.videoRestartNonce;
            CloseVideoReader();
            _videoEnded = false;
        }
        if (next.videoSeekNonce != _lastSeekNonce)
        {
            _lastSeekNonce = next.videoSeekNonce;
            _pendingSeekHns.store((LONGLONG)std::max(0.0, next.videoSeekSeconds * 10000000.0), std::memory_order_release);
            _videoEnded = false;
            _videoStartPts = -1;
            {
                std::lock_guard<std::mutex> lk(_videoSwapLock);
                _videoNextReady = false;
                _videoNextEos = false;
            }
            if (_videoNeedFrameEvent) SetEvent(_videoNeedFrameEvent);
        }
        bool modeChanged = (next.sourceMode != _config.sourceMode);
        bool camDeviceChanged = (next.physicalCameraDeviceId != _config.physicalCameraDeviceId);
        bool outputSizeChanged = (next.outputWidth != _config.outputWidth || next.outputHeight != _config.outputHeight);
        _config = std::move(next);
        // A new output size means the decode target changed: reopen on the next sample.
        if (outputSizeChanged && _config.sourceMode == SourceMode::Video) CloseVideoReader();

        bool needCameraOverlay = false;
        if (_config.sourceMode != SourceMode::Camera)
        {
            for (const auto& l : _config.layers)
            {
                if (l.visible && l.type == LayerType::Camera && l.AppliesTo(_config.sourceMode))
                {
                    needCameraOverlay = true;
                    break;
                }
            }
        }
        bool needCamera = (_config.sourceMode == SourceMode::Camera) || needCameraOverlay;

        if (modeChanged || _config.sourceMode != SourceMode::Video) CloseVideoReader();
        if (!needCamera || camDeviceChanged) CloseCameraReader();
        WriteRuntimeStatus(_state == MF_STREAM_STATE_RUNNING, SourceModeToString(_config.sourceMode), _config.activeMediaFile, (double)_lastVideoPts / 10000000.0);
    }
}

void VirtualCameraStream::CloseVideoReader()
{
    _videoThreadStop.store(true, std::memory_order_release);
    if (_videoNeedFrameEvent) SetEvent(_videoNeedFrameEvent);
    if (_videoThread.joinable())
        _videoThread.join();

    _videoReader.Reset();
    _openVideoFile.clear();
    _videoFrameBgra.clear();
    {
        std::lock_guard<std::mutex> lk(_videoSwapLock);
        _videoNextBgra.clear();
        _videoNextReady = false;
        _videoNextEos = false;
    }
    _videoStartPts = -1;
    _lastVideoPts = 0;
    _wasVideoPaused = false;
}

void VirtualCameraStream::CloseCameraReader()
{
    auto ctx = std::move(_cam);
    _cam.reset();
    if (ctx)
    {
        ctx->stop.store(true, std::memory_order_release);
        // Best effort: ask the device to stop so a pending ReadSample returns sooner.
        if (ctx->source) { try { ctx->source->Shutdown(); } catch (...) {} }
        // Never join here. This runs on the Frame Server request path, and a ReadSample
        // that is blocked inside Media Foundation would otherwise freeze the pipeline
        // (and the app's preview) until the app is restarted. The worker owns its own
        // Media Foundation objects through the shared context and cleans up on exit.
        if (ctx->thread.joinable())
            ctx->thread.detach();
    }

    _camFrameBgra.clear();
    _camConsumedGen = 0;
}

bool VirtualCameraStream::EnsureVideoReader(const std::string& mediaFile)
{
    if (_videoForceSoftware && _videoReader)
    {
        // The GPU converter failed: stop using hardware decode for this session.
        _videoDxgiDisabled = true;
        _videoForceSoftware = false;
        CloseVideoReader();
        VCamLog("video: GPU decode failed, falling back to software", S_FALSE);
    }
    if (_videoReader && _openVideoFile == mediaFile) return true;
    CloseVideoReader();
    std::wstring path = ResolveMediaPathInStore(mediaFile);
    if (path.empty()) return false;

    // Decode preference, best first:
    //  0. GPU decode: the reader gives DXGI surfaces (NV12), the GPU converts to BGRA
    //  1. software decode, scaled to the stream size, RGB32
    //  2. software decode at the source's own size, RGB32 (highest CPU use)
    IMFDXGIDeviceManager* decodeManager = _videoDxgiDisabled ? nullptr : _compositor.GetDecodeDxgiManager();
    const bool canUseDxgi = (decodeManager != nullptr);
    for (int pass = 0; pass < 3; ++pass)
    {
        const bool useDxgi = (pass == 0 && canUseDxgi);
        ComPtr<IMFAttributes> attrs;
        MFCreateAttributes(&attrs, 4);
        if (attrs)
        {
            if (useDxgi)
            {
                // Only the device manager here: the reader then hands out GPU textures.
                // Asking it for CPU frames at the same time is rejected (E_INVALIDARG).
                attrs->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, decodeManager);
            }
            else
            {
                attrs->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
                attrs->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
            }
        }

        ComPtr<IMFSourceReader> reader;
        if (FAILED(MFCreateSourceReaderFromURL(path.c_str(), attrs.Get(), &reader)))
            continue;

        // Measured on this machine: MF's YUV->RGB32 stage (~16 ms/frame at 1080p) is still
        // cheaper than decoding NV12 and converting in our own code (42 ms/frame total),
        // so RGB32 stays. Scaling is still requested to cut the conversion area.
        // Decode at most at the configured output size. The Frame Server advertises the
        // size its consumer picked (often 1920x1080), and converting 1080p frames while
        // the user selected 640x480 wastes most of the Frame Server CPU.
        uint32_t targetW = _width, targetH = _height;
        if (_config.outputWidth > 0 && (uint32_t)_config.outputWidth < targetW) targetW = (uint32_t)_config.outputWidth;
        if (_config.outputHeight > 0 && (uint32_t)_config.outputHeight < targetH) targetH = (uint32_t)_config.outputHeight;
        HRESULT typeHr = E_FAIL;
        if (useDxgi) typeHr = SetScaledOutput(reader.Get(), MFVideoFormat_NV12, targetW, targetH);
        else if (pass == 1) typeHr = SetScaledOutput(reader.Get(), MFVideoFormat_RGB32, targetW, targetH);
        else typeHr = SetPlainRgb32Output(reader.Get());
        if (FAILED(typeHr))
            continue;

        ComPtr<IMFMediaType> actual;
        if (SUCCEEDED(reader->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, &actual)))
        {
            MFGetAttributeSize(actual.Get(), MF_MT_FRAME_SIZE, &_videoW, &_videoH);
            actual->GetGUID(MF_MT_SUBTYPE, &_videoSubtype);
            UINT32 stride = 0;
            if (FAILED(actual->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride)) || stride < _videoW)
                stride = _videoW;
            _videoStride = stride;
        }
        _videoUsingDxgi = useDxgi;
        _videoDuration100ns = 0;
        {
            PROPVARIANT dur{};
            PropVariantInit(&dur);
            if (SUCCEEDED(reader->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &dur)) &&
                dur.vt == VT_UI8)
                _videoDuration100ns = (LONGLONG)dur.uhVal.QuadPart;
            PropVariantClear(&dur);
        }
        VCamLog("video open: GPU decode (DXGI surfaces)", useDxgi ? S_OK : S_FALSE);

        _videoReader = reader;
        _openVideoFile = mediaFile;
        _videoEnded = false;
        _videoStartPts = -1;
        _lastVideoPts = 0;
        _wasVideoPaused = false;
        _videoLoopFlag = _config.videoLoop;
        _videoEndBehavior = _config.videoEndBehavior;
        _videoThreadStop.store(false, std::memory_order_release);
        _videoThread = std::thread(&VirtualCameraStream::VideoDecodeWorker, this);
        if (_videoNeedFrameEvent) SetEvent(_videoNeedFrameEvent);
        return true;
    }
    return false;
}

void VirtualCameraStream::VideoDecodeWorker()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
    std::vector<uint8_t> scratch;
    while (!_videoThreadStop.load(std::memory_order_acquire))
    {
        bool alreadyFull = false;
        {
            std::lock_guard<std::mutex> lk(_videoSwapLock);
            alreadyFull = _videoNextReady || _videoNextEos;
        }
        if (alreadyFull)
        {
            if (_videoNeedFrameEvent) WaitForSingleObject(_videoNeedFrameEvent, 50);
            else Sleep(5);
            continue;
        }

        ComPtr<IMFSourceReader> reader = _videoReader;
        if (!reader) break;

        LONGLONG seekTarget = _pendingSeekHns.exchange(-1, std::memory_order_acq_rel);
        if (seekTarget >= 0)
        {
            PROPVARIANT pos{};
            pos.vt = VT_I8;
            pos.hVal.QuadPart = seekTarget;
            reader->SetCurrentPosition(GUID_NULL, pos);
            reader->Flush((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM);
        }

        DWORD streamIdx = 0, flags = 0;
        LONGLONG ts = 0;
        ComPtr<IMFSample> sample;
        HRESULT hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &streamIdx, &flags, &ts, &sample);

        if (SUCCEEDED(hr) && (flags & MF_SOURCE_READERF_ENDOFSTREAM))
        {
            if (_videoLoopFlag)
            {
                PROPVARIANT pos{};
                pos.vt = VT_I8;
                pos.hVal.QuadPart = 0;
                reader->SetCurrentPosition(GUID_NULL, pos);
                // A reader that already reported end of stream often needs a flush before
                // it decodes again. Without it the seek was ignored, every ReadSample
                // returned end of stream at once and the video stayed on frame 0 for ever.
                reader->Flush((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM);
                sample.Reset();
                hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &streamIdx, &flags, &ts, &sample);
                if (SUCCEEDED(hr) && sample && !(flags & MF_SOURCE_READERF_ENDOFSTREAM))
                {
                    _videoWrapFailures = 0;
                    // mark wrap so ReadNextVideoFrame re-anchors QPC timeline cleanly
                    ts = -1;
                }
                else
                {
                    // Keep trying, but do not spin for ever on a file that will not restart.
                    if (++_videoWrapFailures >= 15)
                    {
                        VCamLog("video: loop restart failed, holding last frame", S_FALSE);
                        std::lock_guard<std::mutex> lk(_videoSwapLock);
                        _videoNextEos = true;
                        continue;
                    }
                    Sleep(10);
                    continue;
                }
            }
            else
            {
                std::lock_guard<std::mutex> lk(_videoSwapLock);
                _videoNextEos = true;
                continue;
            }
        }

        if (FAILED(hr) || !sample)
        {
            Sleep(2);
            continue;
        }

        // During >1x playback speed (or catch-up), skip frames that are already behind
        // targetPts. The burst is capped: when the decoder is slower than the video
        // (a 60 fps file on a machine that decodes 35 fps) the target used to run away
        // and every decoded frame was dropped for ever: frozen picture, 100% CPU and
        // the file read nonstop. Now a frame is always delivered after a short burst.
        LONGLONG wantPts = _targetVideoPts.load(std::memory_order_acquire);
        if (wantPts >= 0 && ts >= 0 && ts + 200000LL < wantPts && _videoSkipStreak < 12)
        {
            ++_videoSkipStreak;
            continue;
        }
        _videoSkipStreak = 0;

        // Loop before the end of stream. A hardware decoder that already reported end of
        // stream needed about 5 s before it decoded again, so the looping video sat on
        // frame 0 each time. Restarting the reader just before the end avoids that state.
        bool wrappedNow = false;
        const ULONGLONG nowTick = GetTickCount64();
        const bool wrappedRecently = (_videoLastWrapTick != 0 && nowTick - _videoLastWrapTick < 1000);
        if (_videoLoopFlag && !wrappedRecently && _videoDuration100ns > 0 && ts >= 0 &&
            ts + 2000000LL >= _videoDuration100ns)
        {
            PROPVARIANT pos{};
            pos.vt = VT_I8;
            pos.hVal.QuadPart = 0;
            reader->SetCurrentPosition(GUID_NULL, pos);
            reader->Flush((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM);
            wrappedNow = true;
            _videoLastWrapTick = nowTick;
        }
        if (wrappedNow) ts = -1; // the request path re-anchors its clock on this frame

        if (_videoUsingDxgi)
        {
            // GPU decode: the sample holds a DXGI texture; the video processor converts it.
            ComPtr<IMFMediaBuffer> dxgiSurface;
            ComPtr<IMFDXGIBuffer> dxgiBuffer;
            ComPtr<ID3D11Texture2D> texture;
            UINT subresource = 0;
            const bool converted =
                SUCCEEDED(sample->GetBufferByIndex(0, &dxgiSurface)) && dxgiSurface &&
                SUCCEEDED(dxgiSurface.As(&dxgiBuffer)) && dxgiBuffer &&
                SUCCEEDED(dxgiBuffer->GetResource(IID_PPV_ARGS(&texture))) && texture &&
                SUCCEEDED(dxgiBuffer->GetSubresourceIndex(&subresource)) &&
                _videoW > 0 && _videoH > 0 &&
                _compositor.ConvertNv12TextureToBgra(texture.Get(), subresource, _videoW, _videoH, scratch);
            if (converted)
            {
                _videoGpuFailures = 0;
                std::lock_guard<std::mutex> lk(_videoSwapLock);
                _videoNextBgra.swap(scratch);
                _videoNextPts = ts;
                _videoNextReady = true;
            }
            else if (++_videoGpuFailures >= 8)
            {
                // The GPU path keeps failing: let the request path reopen in software
                // instead of showing a still picture for ever.
                _videoForceSoftware = true;
                break;
            }
        }
        else
        {
            ComPtr<IMFMediaBuffer> buf;
            if (FAILED(sample->ConvertToContiguousBuffer(&buf))) continue;
            BYTE* ptr = nullptr;
            DWORD len = 0;
            if (SUCCEEDED(buf->Lock(&ptr, nullptr, &len)) && ptr && _videoW > 0 && _videoH > 0)
            {
                size_t need = (size_t)_videoW * _videoH * 4;
                if (len >= need)
                {
                    if (scratch.size() != need) scratch.resize(need);
                    memcpy(scratch.data(), ptr, need);
                    std::lock_guard<std::mutex> lk(_videoSwapLock);
                    _videoNextBgra.swap(scratch);
                    _videoNextPts = ts;
                    _videoNextReady = true;
                }
                buf->Unlock();
            }
        }
    }
    CoUninitialize();
}

VideoReadResult VirtualCameraStream::ReadNextVideoFrame(bool paused, float speed, bool loop, VideoEndBehavior endBehavior, SourceMode& effectiveMode)
{
    if (!_videoReader) return VideoReadResult::Missing;
    _videoLoopFlag = loop;
    _videoEndBehavior = endBehavior;
    float clampedSpeed = std::clamp(speed, 0.5f, 2.0f);

    if (paused && _videoStartPts >= 0 && !_videoFrameBgra.empty())
    {
        _wasVideoPaused = true;
        return VideoReadResult::Ready;
    }
    if (_videoEnded && endBehavior == VideoEndBehavior::HoldLastFrame && !_videoFrameBgra.empty())
        return VideoReadResult::Ready;

    LARGE_INTEGER nowQpc{};
    QueryPerformanceCounter(&nowQpc);

    if (_wasVideoPaused || clampedSpeed != _lastVideoSpeed)
    {
        _wasVideoPaused = false;
        _lastVideoSpeed = clampedSpeed;
        if (_videoStartPts >= 0)
        {
            _videoStartPts = _lastVideoPts;
            _videoStartQpc = nowQpc.QuadPart;
        }
    }

    LONGLONG targetPts = 0;
    if (_videoStartPts >= 0)
    {
        LONGLONG elapsedQpc = nowQpc.QuadPart - _videoStartQpc;
        LONGLONG elapsed100ns = (LONGLONG)(((double)elapsedQpc * 10000000.0 / (double)_qpcFreq.QuadPart) * clampedSpeed);
        targetPts = _videoStartPts + elapsed100ns;

        // If the decoder cannot keep real time, move the anchor to the last delivered
        // frame instead of letting the target drift further away. Without this the gap
        // only grows (slow codec or disk) and playback freezes while the CPU stays busy.
        if (clampedSpeed <= 1.05f && !_videoFrameBgra.empty() &&
            _lastVideoPts + 1500000LL < targetPts)
        {
            _videoStartPts = _lastVideoPts;
            _videoStartQpc = nowQpc.QuadPart;
            targetPts = _lastVideoPts;
        }

        _targetVideoPts.store(targetPts, std::memory_order_release);
        if (!_videoFrameBgra.empty() && _lastVideoPts >= targetPts)
            return VideoReadResult::Ready;
    }
    else
    {
        _targetVideoPts.store(-1, std::memory_order_release);
    }

    bool grabbed = false;
    bool eos = false;
    {
        std::lock_guard<std::mutex> lk(_videoSwapLock);
        // Only take a decoded frame when it is due. Without this check a fast (GPU)
        // decoder pushed frames out as soon as they were ready and the video played
        // at whatever speed the decoder managed instead of its own frame rate.
        const LONGLONG dueTolerance = 100000LL; // 10 ms early is acceptable
        bool due = (_videoStartPts < 0) || (_videoNextPts < 0) || (_videoNextPts <= targetPts + dueTolerance);
        // The reader can restart at a point that is ahead of our clock (seek, loop
        // restart, decoder re-init). The frame is then never "due", the decoder waits
        // behind a full buffer and the picture stands still for seconds. Take that frame
        // and move the clock to it.
        bool reAnchor = false;
        if (!due && _videoNextPts > targetPts + 400000LL)
        {
            due = true;
            reAnchor = true;
        }
        if (_videoNextReady && due)
        {
            _videoFrameBgra.swap(_videoNextBgra);
            if (_videoNextPts < 0)
            {
                _videoStartPts = 0;
                _videoStartQpc = nowQpc.QuadPart;
                _lastVideoPts = 0;
            }
            else
            {
                if (_videoStartPts < 0)
                {
                    _videoStartPts = _videoNextPts;
                    _videoStartQpc = nowQpc.QuadPart;
                }
                _lastVideoPts = _videoNextPts;
                if (reAnchor)
                {
                    _videoStartPts = _lastVideoPts;
                    _videoStartQpc = nowQpc.QuadPart;
                }
            }
            _videoNextReady = false;
            grabbed = true;
        }
        else if (_videoNextEos)
        {
            eos = true;
        }
    }

    if (grabbed)
    {
        ++_sourceFrameGen;
        if (_videoNeedFrameEvent) SetEvent(_videoNeedFrameEvent);
    }
    else if (!eos && _videoNeedFrameEvent)
    {
        SetEvent(_videoNeedFrameEvent);
    }
    else if (eos)
    {
        _videoEnded = true;
        if (endBehavior == VideoEndBehavior::SwitchToCamera) { effectiveMode = SourceMode::Camera; return VideoReadResult::Missing; }
        if (endBehavior == VideoEndBehavior::SwitchToPicture) { effectiveMode = SourceMode::Picture; return VideoReadResult::Missing; }
        return _videoFrameBgra.empty() ? VideoReadResult::Missing : VideoReadResult::Ready;
    }
    else if (_videoFrameBgra.empty())
    {
        // Decoder is still opening/seeking: give it one short window, then report Pending.
        // (Falling back to the physical camera here is what used to open and close the
        // real camera every few frames while a video was starting up.)
        for (int wait = 0; wait < 4 && _videoFrameBgra.empty(); ++wait)
        {
            Sleep(2);
            std::lock_guard<std::mutex> lk(_videoSwapLock);
            if (_videoNextReady)
            {
                _videoFrameBgra.swap(_videoNextBgra);
                _videoStartPts = std::max(0LL, _videoNextPts);
                _videoStartQpc = nowQpc.QuadPart;
                _lastVideoPts = _videoStartPts;
                _videoNextReady = false;
                ++_sourceFrameGen;
                if (_videoNeedFrameEvent) SetEvent(_videoNeedFrameEvent);
                break;
            }
        }
        if (_videoFrameBgra.empty())
            return VideoReadResult::Pending;
    }
    return _videoFrameBgra.empty() ? VideoReadResult::Pending : VideoReadResult::Ready;
}

void VirtualCameraStream::CameraCaptureWorker(std::shared_ptr<CameraWorkerContext> ctx)
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<uint8_t> scratch;
    while (!ctx->stop.load(std::memory_order_acquire))
    {
        ComPtr<IMFSourceReader> reader = ctx->reader;
        if (!reader) break;

        DWORD streamIdx = 0, flags = 0;
        LONGLONG ts = 0;
        ComPtr<IMFSample> sample;
        HRESULT hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &streamIdx, &flags, &ts, &sample);
        if (ctx->stop.load(std::memory_order_acquire)) break;
        if (FAILED(hr))
        {
            Sleep(5);
            continue;
        }
        if (!sample) continue;

        ComPtr<IMFMediaBuffer> buf;
        if (FAILED(sample->ConvertToContiguousBuffer(&buf))) continue;
        BYTE* ptr = nullptr;
        DWORD len = 0;
        if (SUCCEEDED(buf->Lock(&ptr, nullptr, &len)) && ptr && ctx->width > 0 && ctx->height > 0)
        {
            size_t need = (size_t)ctx->width * ctx->height * 4;
            if (len >= need)
            {
                if (scratch.size() != need) scratch.resize(need);
                const uint8_t* srcBytes = ptr;
                uint8_t* dstBytes = scratch.data();
                size_t i = 0;
                const __m128i alphaMask = _mm_set1_epi32((int)0xFF000000u);
                for (; i + 16 <= need; i += 16)
                {
                    __m128i px = _mm_loadu_si128(reinterpret_cast<const __m128i*>(srcBytes + i));
                    px = _mm_or_si128(px, alphaMask);
                    _mm_storeu_si128(reinterpret_cast<__m128i*>(dstBytes + i), px);
                }
                for (; i + 4 <= need; i += 4)
                    *reinterpret_cast<uint32_t*>(dstBytes + i) = *reinterpret_cast<const uint32_t*>(srcBytes + i) | 0xFF000000u;
                std::lock_guard<std::mutex> lk(ctx->swapLock);
                ctx->latestBgra.swap(scratch);
                ++ctx->latestGen;
            }
            buf->Unlock();
        }
    }

    // Release the device from this thread; the stream may already be gone.
    ctx->reader.Reset();
    if (ctx->source) { try { ctx->source->Shutdown(); } catch (...) {} }
    CoUninitialize();
}

bool VirtualCameraStream::EnsureCameraReader(const std::wstring& deviceId)
{
    if (_cam && _cam->deviceId == deviceId) return true;

    // A physical camera open can take a second or two. If it fails (busy, unplugged),
    // do not retry on every single sample: that used to stall the Frame Server pipeline.
    ULONGLONG nowTick = GetTickCount64();
    if (_nextCameraAttemptTick != 0 && nowTick < _nextCameraAttemptTick) return false;
    _nextCameraAttemptTick = nowTick + 2000;

    CloseCameraReader();

    ComPtr<IMFAttributes> enumAttrs;
    MFCreateAttributes(&enumAttrs, 1);
    enumAttrs->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);

    IMFActivate** devices = nullptr;
    UINT32 count = 0;
    if (FAILED(MFEnumDeviceSources(enumAttrs.Get(), &devices, &count)) || count == 0)
        return false;

    ComPtr<IMFMediaSource> physSource;
    for (UINT32 i = 0; i < count; ++i)
    {
        LPWSTR sym = nullptr;
        UINT32 symLen = 0;
        bool isSelf = false;
        if (SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &sym, &symLen)) && sym)
        {
            if (IsOwnCameraName(sym, _selfName)) isSelf = true;
            CoTaskMemFree(sym);
            sym = nullptr;
        }
        if (isSelf) { devices[i]->Release(); continue; }

        if (!physSource)
        {
            bool match = deviceId.empty();
            if (!match && SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &sym, &symLen)) && sym)
            {
                if (_wcsicmp(sym, deviceId.c_str()) == 0) match = true;
                CoTaskMemFree(sym);
            }
            if (match)
                devices[i]->ActivateObject(IID_PPV_ARGS(&physSource));
        }
        devices[i]->Release();
    }
    CoTaskMemFree(devices);

    if (!physSource) return false;

    ComPtr<IMFAttributes> rAttrs;
    MFCreateAttributes(&rAttrs, 2);
    if (rAttrs)
    {
        rAttrs->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
        rAttrs->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
    }
    ComPtr<IMFSourceReader> reader;
    if (FAILED(MFCreateSourceReaderFromMediaSource(physSource.Get(), rAttrs.Get(), &reader)))
        return false;

    // Pick best-matching native camera stream resolution & fps before requesting RGB32
    SelectBestCameraNativeType(reader.Get(), _width, _height, _fps);

    // Convert and scale to the stream size in one step instead of copying full-size
    // camera frames to BGRA on the CPU for every frame.
    if (FAILED(SetScaledOutput(reader.Get(), MFVideoFormat_RGB32, _width, _height)))
        return false;

    uint32_t camW = 0, camH = 0;
    ComPtr<IMFMediaType> actual;
    if (SUCCEEDED(reader->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, &actual)))
        MFGetAttributeSize(actual.Get(), MF_MT_FRAME_SIZE, &camW, &camH);

    _camW = camW;
    _camH = camH;

    auto ctx = std::make_shared<CameraWorkerContext>();
    ctx->source = physSource;
    ctx->reader = reader;
    ctx->deviceId = deviceId;
    ctx->width = camW;
    ctx->height = camH;
    ctx->thread = std::thread(&VirtualCameraStream::CameraCaptureWorker, ctx);
    _cam = ctx;
    _nextCameraAttemptTick = 0;
    return true;
}

bool VirtualCameraStream::PullLatestCameraFrame()
{
    auto ctx = _cam;
    if (!ctx) return !_camFrameBgra.empty();
    std::lock_guard<std::mutex> lk(ctx->swapLock);
    if (ctx->latestGen != _camConsumedGen && !ctx->latestBgra.empty())
    {
        _camFrameBgra.swap(ctx->latestBgra);
        _camConsumedGen = ctx->latestGen;
        ++_sourceFrameGen;
    }
    return !_camFrameBgra.empty();
}

STDMETHODIMP VirtualCameraStream::RequestSample(IUnknown* pToken)
{
    try
    {
        static std::atomic<uint32_t> sampleCount{ 0 };
        uint32_t sampleIndex = sampleCount.fetch_add(1, std::memory_order_relaxed);
        if (sampleIndex < 3 || sampleIndex % 300 == 0)
            VCamLogW(L"RequestSample #" + std::to_wstring(sampleIndex + 1) +
                L" camera=" + (_selfName.empty() ? std::wstring(L"(default)") : _selfName));

        std::unique_lock<std::mutex> lock(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        if (_state != MF_STREAM_STATE_RUNNING) return MF_E_INVALIDREQUEST;

        RefreshConfigIfNeeded();
        uint32_t targetFps = std::clamp(_config.outputFps > 0 ? _config.outputFps : _fps, 15u, 60u);
        _compositor.EnsureSize(_width, _height);

        SourceMode effMode = _config.sourceMode;
        const uint8_t* srcBgra = nullptr;
        uint32_t srcW = 0, srcH = 0, srcStride = 0;

        if (effMode == SourceMode::Video)
        {
            if (!EnsureVideoReader(_config.activeMediaFile))
            {
                effMode = (_config.fallbackOnMissing == FallbackOnMissing::Camera) ? SourceMode::Camera : SourceMode::Color;
            }
            else
            {
                switch (ReadNextVideoFrame(_config.videoPaused, _config.playbackSpeed, _config.videoLoop, _config.videoEndBehavior, effMode))
                {
                case VideoReadResult::Ready:
                    srcBgra = _videoFrameBgra.data();
                    srcW = _videoW;
                    srcH = _videoH;
                    srcStride = _videoW * 4;
                    break;
                case VideoReadResult::Pending:
                    // Keep rendering the last frame (or the crossfade/cover) instead of
                    // spinning up the physical camera for a decoder that is still warming up.
                    break;
                case VideoReadResult::Missing:
                    if (effMode == SourceMode::Video)
                        effMode = (_config.fallbackOnMissing == FallbackOnMissing::Camera) ? SourceMode::Camera : SourceMode::Color;
                    break;
                }
            }
        }

        if (effMode == SourceMode::Camera)
        {
            if (EnsureCameraReader(_config.physicalCameraDeviceId) && PullLatestCameraFrame())
            {
                srcBgra = _camFrameBgra.data();
                srcW = _camW;
                srcH = _camH;
                srcStride = _camW * 4;
            }
        }

        if (effMode == SourceMode::Picture && ResolveMediaPathInStore(_config.activeMediaFile).empty())
        {
            effMode = (_config.fallbackOnMissing == FallbackOnMissing::Camera) ? SourceMode::Camera : SourceMode::Color;
        }

        const uint8_t* camOverlayBgra = nullptr;
        uint32_t camOverlayW = 0, camOverlayH = 0, camOverlayStride = 0;
        if (effMode != SourceMode::Camera)
        {
            bool needCameraOverlay = false;
            for (const auto& l : _config.layers)
            {
                if (l.visible && l.type == LayerType::Camera && l.AppliesTo(effMode))
                {
                    needCameraOverlay = true;
                    break;
                }
            }
            if (needCameraOverlay && EnsureCameraReader(_config.physicalCameraDeviceId) && PullLatestCameraFrame())
            {
                camOverlayBgra = _camFrameBgra.data();
                camOverlayW = _camW;
                camOverlayH = _camH;
                camOverlayStride = _camW * 4;
            }
        }

        bool isRgb = (_subtype == MFVideoFormat_RGB32);
        bool isYuy2 = (_subtype == MFVideoFormat_YUY2);
        // I420 and NV12 share the 12-bit size; the compositor always renders NV12 and the
        // plane layout is converted below when the app asked for another 4:2:0 format.
        bool needsConvert = !isRgb && (_subtype != MFVideoFormat_NV12);

        uint32_t outStride = isRgb ? (_width * 4) : (isYuy2 ? (_width * 2) : _width);
        uint32_t outTotal = isRgb ? (_width * _height * 4)
            : (isYuy2 ? (_width * _height * 2) : (_width * _height * 3 / 2));

        ComPtr<IMFMediaBuffer> buffer;
        HRESULT hr = MFCreateMemoryBuffer(outTotal, &buffer);
        if (FAILED(hr)) return hr;

        BYTE* outPtr = nullptr;
        DWORD maxLen = 0;
        hr = buffer->Lock(&outPtr, &maxLen, nullptr);
        if (FAILED(hr)) return hr;

        std::vector<uint8_t> nv12Scratch;
        uint8_t* renderPtr = outPtr;
        if (needsConvert)
        {
            nv12Scratch.resize((size_t)_width * _height * 3 / 2);
            renderPtr = nv12Scratch.data();
        }

        uint32_t renderStride = isRgb ? (_width * 4) : _width;
        uint32_t renderTotal = isRgb ? (_width * _height * 4) : (_width * _height * 3 / 2);
        if (needsConvert) { renderStride = _width; renderTotal = _width * _height * 3 / 2; }

        bool rendered = _compositor.RenderFrame(
            _config, effMode, srcBgra, srcW, srcH, srcStride, false, _sourceFrameGen,
            needsConvert ? MFVideoFormat_NV12 : _subtype, renderPtr, renderStride, renderTotal,
            camOverlayBgra, camOverlayW, camOverlayH, camOverlayStride, _camConsumedGen);

        if (!rendered) memset(renderPtr, 0, renderTotal);

        if (needsConvert)
        {
            if (isYuy2) ConvertNv12ToYuy2(renderPtr, outPtr, _width, _height);
            else ConvertNv12ToI420(renderPtr, outPtr, _width, _height);
        }
        buffer->Unlock();
        buffer->SetCurrentLength(outTotal);

        ComPtr<IMFSample> sample;
        hr = MFCreateSample(&sample);
        if (FAILED(hr)) return hr;
        sample->AddBuffer(buffer.Get());

        SourceMode deliveredMode = effMode;
        std::string deliveredFile = _config.activeMediaFile;
        double deliveredVideoPos = (double)_lastVideoPts / 10000000.0;
        bool shouldWriteVideoPos = (deliveredMode == SourceMode::Video);

        // Render first inside frame budget, then wait until the exact deadline so output
        // cadence is jitter-free. The lock is released first: Stop, Shutdown and config
        // changes must never sit behind a frame interval (that is what froze the pipeline).
        lock.unlock();
        WaitForNextFrameDeadline(targetFps);

        // Monotonic time base: timestamps advance by exactly one frame interval, so the
        // consumer's cadence does not inherit MFGetSystemTime() jitter.
        LONGLONG dur = 10000000LL / targetFps;
        LONGLONG sysTime = _timeBaseSysTime + _pts;
        sample->SetSampleTime(sysTime);
        sample->SetSampleDuration(dur);
        _pts += dur;

        if (pToken) sample->SetUnknown(MFSampleExtension_Token, pToken);

        HRESULT qhr = _eventQueue->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample.Get());
        if (shouldWriteVideoPos)
        {
            ULONGLONG stTick = GetTickCount64();
            if (stTick - _lastStatusWriteTick >= 500)
            {
                _lastStatusWriteTick = stTick;
                WriteRuntimeStatus(true, SourceModeToString(deliveredMode), deliveredFile, deliveredVideoPos, _cameraDir);
            }
        }
        return qhr;
    }
    catch (...)
    {
        return E_FAIL;
    }
}

// ── VirtualCameraSource ──────────────────────────────────────────────────────

VirtualCameraSource::VirtualCameraSource()
{
    g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
}

VirtualCameraSource::~VirtualCameraSource()
{
    Shutdown();
    g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
}

HRESULT VirtualCameraSource::Initialize(const CameraIdentity& identity)
{
    _identity = identity;
    HRESULT hr = MFCreateEventQueue(&_eventQueue);
    if (FAILED(hr)) return hr;

    hr = MFCreateAttributes(&_sourceAttributes, 4);
    if (FAILED(hr)) return hr;
    _sourceAttributes->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE);

    hr = MFCreateAttributes(&_streamAttributes, 4);
    if (FAILED(hr)) return hr;
    _streamAttributes->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE);
    _streamAttributes->SetUINT32(MF_DEVICESTREAM_STREAM_ID, 0);
    _streamAttributes->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, 1);
    _streamAttributes->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color);

    std::vector<IMFMediaType*> types;
    struct Mode { uint32_t w, h, fps; };
    const Mode modes[] = {
        { 1280, 720, 30 },
        { 1280, 720, 60 },
        { 1920, 1080, 30 },
        { 1920, 1080, 60 },
        { 640, 480, 30 },
        { 640, 360, 30 },
        { 1280, 720, 15 }
    };

    // Real cameras offer NV12, I420, YUY2 and RGB32. Some call apps ask for I420 or YUY2
    // first and report the camera as unavailable when it offers neither.
    for (const auto& m : modes)
    {
        const GUID order[] = { MFVideoFormat_NV12, MFVideoFormat_I420, MFVideoFormat_YUY2, MFVideoFormat_RGB32 };
        for (const GUID& sub : order)
        {
            IMFMediaType* t = nullptr;
            if (SUCCEEDED(CreateVideoMediaType(sub, m.w, m.h, m.fps, &t))) types.push_back(t);
        }
    }

    ComPtr<IMFStreamDescriptor> sd;
    hr = MFCreateStreamDescriptor(0, (DWORD)types.size(), types.data(), &sd);
    for (auto* t : types) t->Release();
    if (FAILED(hr)) return hr;

    sd->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE);
    sd->SetUINT32(MF_DEVICESTREAM_STREAM_ID, 0);
    sd->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, 1);
    sd->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color);

    ComPtr<IMFMediaTypeHandler> handler;
    if (SUCCEEDED(sd->GetMediaTypeHandler(&handler)) && !types.empty())
    {
        ComPtr<IMFMediaType> defType;
        if (SUCCEEDED(handler->GetMediaTypeByIndex(0, &defType)))
            handler->SetCurrentMediaType(defType.Get());
    }

    IMFStreamDescriptor* sdArr[1] = { sd.Get() };
    hr = MFCreatePresentationDescriptor(1, sdArr, &_pd);
    if (FAILED(hr)) return hr;
    _pd->SelectStream(0);

    _stream.Attach(new VirtualCameraStream(this, sd.Get(), _identity));
    return S_OK;
}

STDMETHODIMP VirtualCameraSource::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IMFMediaEventGenerator ||
        riid == IID_IMFMediaSource || riid == IID_IMFMediaSourceEx)
    {
        *ppv = static_cast<IMFMediaSourceEx*>(this);
        AddRef();
        return S_OK;
    }
    if (riid == IID_IMFGetService)
    {
        *ppv = static_cast<IMFGetService*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) VirtualCameraSource::AddRef() { return (ULONG)_refCount.fetch_add(1, std::memory_order_relaxed) + 1; }
STDMETHODIMP_(ULONG) VirtualCameraSource::Release()
{
    ULONG c = (ULONG)_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
    if (c == 0) delete this;
    return c;
}

STDMETHODIMP VirtualCameraSource::GetEvent(DWORD dwFlags, IMFMediaEvent** ppEvent)
{
    return _eventQueue ? _eventQueue->GetEvent(dwFlags, ppEvent) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraSource::BeginGetEvent(IMFAsyncCallback* pCallback, IUnknown* punkState)
{
    return _eventQueue ? _eventQueue->BeginGetEvent(pCallback, punkState) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraSource::EndGetEvent(IMFAsyncResult* pResult, IMFMediaEvent** ppEvent)
{
    return _eventQueue ? _eventQueue->EndGetEvent(pResult, ppEvent) : MF_E_SHUTDOWN;
}
STDMETHODIMP VirtualCameraSource::QueueEvent(MediaEventType met, REFGUID guidExtendedType, HRESULT hrStatus, const PROPVARIANT* pvValue)
{
    return _eventQueue ? _eventQueue->QueueEventParamVar(met, guidExtendedType, hrStatus, pvValue) : MF_E_SHUTDOWN;
}

STDMETHODIMP VirtualCameraSource::GetCharacteristics(DWORD* pdwCharacteristics)
{
    if (!pdwCharacteristics) return E_POINTER;
    *pdwCharacteristics = MFMEDIASOURCE_IS_LIVE;
    return S_OK;
}

STDMETHODIMP VirtualCameraSource::CreatePresentationDescriptor(IMFPresentationDescriptor** ppPresentationDescriptor)
{
    if (!ppPresentationDescriptor) return E_POINTER;
    std::lock_guard<std::mutex> lock(_lock);
    if (_shutdown || !_pd) return MF_E_SHUTDOWN;
    return _pd->Clone(ppPresentationDescriptor);
}

STDMETHODIMP VirtualCameraSource::Start(IMFPresentationDescriptor* pPresentationDescriptor, const GUID*, const PROPVARIANT* pvarStartPosition)
{
    try
    {
        std::lock_guard<std::mutex> lock(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;

        ComPtr<IMFMediaType> activeType;
        if (pPresentationDescriptor)
        {
            BOOL selected = FALSE;
            ComPtr<IMFStreamDescriptor> sd;
            if (SUCCEEDED(pPresentationDescriptor->GetStreamDescriptorByIndex(0, &selected, &sd)) && selected && sd)
            {
                ComPtr<IMFMediaTypeHandler> handler;
                if (SUCCEEDED(sd->GetMediaTypeHandler(&handler)))
                    handler->GetCurrentMediaType(&activeType);
            }
        }

        _eventQueue->QueueEventParamUnk(
            _started ? MEUpdatedStream : MENewStream,
            GUID_NULL, S_OK, static_cast<IMFMediaStream*>(_stream.Get()));
        _started = true;

        HRESULT hr = _stream->Start(activeType.Get());
        if (FAILED(hr)) return hr;

        PROPVARIANT var{};
        PropVariantInit(&var);
        if (pvarStartPosition) PropVariantCopy(&var, pvarStartPosition);
        _eventQueue->QueueEventParamVar(MESourceStarted, GUID_NULL, S_OK, &var);
        PropVariantClear(&var);
        return S_OK;
    }
    catch (...) { return E_FAIL; }
}

STDMETHODIMP VirtualCameraSource::Stop()
{
    try
    {
        std::lock_guard<std::mutex> lock(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        if (_stream) _stream->Stop();
        PROPVARIANT var{};
        PropVariantInit(&var);
        _eventQueue->QueueEventParamVar(MESourceStopped, GUID_NULL, S_OK, &var);
        return S_OK;
    }
    catch (...) { return E_FAIL; }
}

STDMETHODIMP VirtualCameraSource::Pause()
{
    try
    {
        std::lock_guard<std::mutex> lock(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        if (_stream) _stream->Pause();
        PROPVARIANT var{};
        PropVariantInit(&var);
        _eventQueue->QueueEventParamVar(MESourcePaused, GUID_NULL, S_OK, &var);
        return S_OK;
    }
    catch (...) { return E_FAIL; }
}

STDMETHODIMP VirtualCameraSource::Shutdown()
{
    try
    {
        std::lock_guard<std::mutex> lock(_lock);
        if (_shutdown) return S_OK;
        _shutdown = true;
        if (_stream) _stream->Shutdown();
        if (_eventQueue) _eventQueue->Shutdown();
        _stream.Reset();
        _pd.Reset();
        return S_OK;
    }
    catch (...) { return E_FAIL; }
}

STDMETHODIMP VirtualCameraSource::GetSourceAttributes(IMFAttributes** ppAttributes)
{
    if (!ppAttributes) return E_POINTER;
    if (!_sourceAttributes) return MF_E_SHUTDOWN;
    *ppAttributes = _sourceAttributes.Get();
    (*ppAttributes)->AddRef();
    return S_OK;
}

STDMETHODIMP VirtualCameraSource::GetStreamAttributes(DWORD dwStreamIdentifier, IMFAttributes** ppAttributes)
{
    if (!ppAttributes) return E_POINTER;
    if (dwStreamIdentifier != 0) return MF_E_INVALIDSTREAMNUMBER;
    if (!_streamAttributes) return MF_E_SHUTDOWN;
    *ppAttributes = _streamAttributes.Get();
    (*ppAttributes)->AddRef();
    return S_OK;
}

STDMETHODIMP VirtualCameraSource::SetD3DManager(IUnknown*)
{
    return S_OK;
}

STDMETHODIMP VirtualCameraSource::GetService(REFGUID, REFIID, LPVOID* ppvObject)
{
    if (ppvObject) *ppvObject = nullptr;
    return MF_E_UNSUPPORTED_SERVICE;
}
