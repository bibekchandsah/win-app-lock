#pragma once
#include "Common.h"
#include "Config.h"
#include "Compositor.h"
#include <thread>

class VirtualCameraSource;

// Physical-camera capture state. Owned by both the stream and its worker thread so the
// worker can never touch a destroyed stream, and so closing the camera never has to wait
// on a ReadSample that is blocked inside Media Foundation.
struct CameraWorkerContext
{
    ComPtr<IMFMediaSource> source;
    ComPtr<IMFSourceReader> reader;
    std::wstring deviceId;
    uint32_t width = 0;
    uint32_t height = 0;
    std::thread thread;
    std::atomic<bool> stop{ false };
    std::mutex swapLock;
    std::vector<uint8_t> latestBgra;
    uint64_t latestGen = 0;
};

// Result of asking the video reader for the next frame. "Pending" means the decoder
// has not produced a frame yet (opening, seeking or looping); that is not a failure and
// must not make the source fall back to the physical camera.
enum class VideoReadResult
{
    Ready,   // effectiveMode still Video and a frame can be rendered (new or last good one)
    Pending, // decoder still warming up; render the last frame and try again next sample
    Missing  // video really is unavailable/ended; caller applies the configured fallback
};

class VirtualCameraStream : public IMFMediaStream2, public IMFGetService
{
public:
    VirtualCameraStream(VirtualCameraSource* parent, IMFStreamDescriptor* sd, const CameraIdentity& identity);
    virtual ~VirtualCameraStream();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD dwFlags, IMFMediaEvent** ppEvent) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* pCallback, IUnknown* punkState) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult* pResult, IMFMediaEvent** ppEvent) override;
    STDMETHODIMP QueueEvent(MediaEventType met, REFGUID guidExtendedType, HRESULT hrStatus, const PROPVARIANT* pvValue) override;

    // IMFMediaStream
    STDMETHODIMP GetMediaSource(IMFMediaSource** ppMediaSource) override;
    STDMETHODIMP GetStreamDescriptor(IMFStreamDescriptor** ppStreamDescriptor) override;
    STDMETHODIMP RequestSample(IUnknown* pToken) override;

    // IMFMediaStream2
    STDMETHODIMP SetStreamState(MF_STREAM_STATE value) override;
    STDMETHODIMP GetStreamState(MF_STREAM_STATE* value) override;

    // IMFGetService
    STDMETHODIMP GetService(REFGUID guidService, REFIID riid, LPVOID* ppvObject) override;

    HRESULT Start(IMFMediaType* activeType);
    HRESULT Stop();
    HRESULT Pause();
    HRESULT Shutdown();

private:
    std::atomic<long> _refCount{ 1 };
    std::mutex _lock;

    VirtualCameraSource* _parent = nullptr; // weak back-ptr; AddRef'd during GetMediaSource
    ComPtr<IMFStreamDescriptor> _sd;
    ComPtr<IMFMediaEventQueue> _eventQueue;
    MF_STREAM_STATE _state = MF_STREAM_STATE_STOPPED;
    bool _shutdown = false;

    uint32_t _width = 1280;
    uint32_t _height = 720;
    uint32_t _fps = 30;
    GUID _subtype = MFVideoFormat_NV12;
    LONGLONG _pts = 0;
    LONGLONG _timeBaseSysTime = 0; // monotonic sample-time base, set on every stream start

    // High-resolution QPC frame pacer
    LARGE_INTEGER _qpcFreq{};
    LONGLONG _nextFrameQpc = 0;
    HANDLE _hPacingTimer = nullptr;

    // Identity of the camera this stream serves: selects its own store folder and the
    // friendly name to skip when enumerating physical cameras.
    std::wstring _cameraDir;
    std::wstring _selfName;

    VirtualCamConfig _config;
    uint64_t _lastConfigTick = 0;
    ULONGLONG _lastConfigCheckTick = 0;
    uint64_t _lastRestartNonce = 0;
    uint64_t _lastSeekNonce = 0;
    ULONGLONG _lastStatusWriteTick = 0;

    FrameCompositor _compositor;

    // Video file reader (decoded ahead on background worker thread, QPC PTS-synced)
    ComPtr<IMFSourceReader> _videoReader;
    std::string _openVideoFile;
    uint32_t _videoW = 0, _videoH = 0;
    GUID _videoSubtype = MFVideoFormat_RGB32; // NV12 when the decoder can deliver it
    uint32_t _videoStride = 0;                // row pitch of the decoded frame
    bool _videoUsingDxgi = false;             // decoder hands out GPU textures, not CPU frames
    bool _videoForceSoftware = false;         // set by the worker when the GPU path fails
    bool _videoDxgiDisabled = false;          // hardware decode given up for this session
    int _videoGpuFailures = 0;
    int _videoWrapFailures = 0;      // failed restarts of a looping video
    LONGLONG _videoDuration100ns = 0; // file duration, used to restart a loop early
    ULONGLONG _videoLastWrapTick = 0;  // when the loop last restarted
    std::vector<uint8_t> _videoFrameBgra;
    bool _videoEnded = false;
    LONGLONG _videoStartQpc = 0;
    LONGLONG _videoStartPts = -1;
    LONGLONG _lastVideoPts = 0;
    float _lastVideoSpeed = 1.0f;
    bool _wasVideoPaused = false;

    std::thread _videoThread;
    std::atomic<bool> _videoThreadStop{ false };
    std::atomic<LONGLONG> _pendingSeekHns{ -1 };
    std::atomic<LONGLONG> _targetVideoPts{ -1 };
    int _videoSkipStreak = 0; // worker thread only: caps skip bursts when decode is slow
    std::mutex _videoSwapLock;
    HANDLE _videoNeedFrameEvent = nullptr;
    std::vector<uint8_t> _videoNextBgra;
    LONGLONG _videoNextPts = 0;
    bool _videoNextReady = false;
    bool _videoNextEos = false;
    bool _videoLoopFlag = true;
    VideoEndBehavior _videoEndBehavior = VideoEndBehavior::HoldLastFrame;

    // Physical camera reader (runs continuously on its own thread only in Camera mode)
    std::shared_ptr<CameraWorkerContext> _cam;
    uint32_t _camW = 0, _camH = 0;
    std::vector<uint8_t> _camFrameBgra;
    uint64_t _camConsumedGen = 0;
    ULONGLONG _nextCameraAttemptTick = 0; // throttle for failed physical-camera opens

    uint64_t _sourceFrameGen = 1;

    void WaitForNextFrameDeadline(uint32_t targetFps);
    void RefreshConfigIfNeeded();
    void CloseVideoReader();
    void CloseCameraReader();
    bool EnsureVideoReader(const std::string& mediaFile);
    void VideoDecodeWorker();
    VideoReadResult ReadNextVideoFrame(bool paused, float speed, bool loop, VideoEndBehavior endBehavior, SourceMode& effectiveMode);
    bool EnsureCameraReader(const std::wstring& deviceId);
    static void CameraCaptureWorker(std::shared_ptr<CameraWorkerContext> ctx);
    bool PullLatestCameraFrame();
};

class VirtualCameraSource : public IMFMediaSourceEx, public IMFGetService
{
public:
    VirtualCameraSource();
    virtual ~VirtualCameraSource();

    HRESULT Initialize(const CameraIdentity& identity);
    bool IsShutdown() const { return _shutdown; }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD dwFlags, IMFMediaEvent** ppEvent) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* pCallback, IUnknown* punkState) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult* pResult, IMFMediaEvent** ppEvent) override;
    STDMETHODIMP QueueEvent(MediaEventType met, REFGUID guidExtendedType, HRESULT hrStatus, const PROPVARIANT* pvValue) override;

    // IMFMediaSource
    STDMETHODIMP GetCharacteristics(DWORD* pdwCharacteristics) override;
    STDMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor** ppPresentationDescriptor) override;
    STDMETHODIMP Start(IMFPresentationDescriptor* pPresentationDescriptor, const GUID* pguidTimeFormat, const PROPVARIANT* pvarStartPosition) override;
    STDMETHODIMP Stop() override;
    STDMETHODIMP Pause() override;
    STDMETHODIMP Shutdown() override;

    // IMFMediaSourceEx
    STDMETHODIMP GetSourceAttributes(IMFAttributes** ppAttributes) override;
    STDMETHODIMP GetStreamAttributes(DWORD dwStreamIdentifier, IMFAttributes** ppAttributes) override;
    STDMETHODIMP SetD3DManager(IUnknown* pManager) override;

    // IMFGetService
    STDMETHODIMP GetService(REFGUID guidService, REFIID riid, LPVOID* ppvObject) override;

private:
    std::atomic<long> _refCount{ 1 };
    std::mutex _lock;
    bool _shutdown = false;
    bool _started = false;
    CameraIdentity _identity;

    ComPtr<IMFMediaEventQueue> _eventQueue;
    ComPtr<IMFPresentationDescriptor> _pd;
    ComPtr<IMFAttributes> _sourceAttributes;
    ComPtr<IMFAttributes> _streamAttributes;
    ComPtr<VirtualCameraStream> _stream;
};
