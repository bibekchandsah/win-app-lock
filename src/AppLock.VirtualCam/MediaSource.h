#pragma once
#include "Common.h"
#include "Config.h"
#include "Compositor.h"

class VirtualCameraSource;

class VirtualCameraStream : public IMFMediaStream2, public IMFGetService
{
public:
    VirtualCameraStream(VirtualCameraSource* parent, IMFStreamDescriptor* sd);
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
    ULONGLONG _lastFrameTick = 0;

    VirtualCamConfig _config;
    uint64_t _lastConfigTick = 0;
    ULONGLONG _lastConfigCheckTick = 0;
    uint64_t _lastRestartNonce = 0;

    FrameCompositor _compositor;

    // Video file reader (only open in Video mode)
    ComPtr<IMFSourceReader> _videoReader;
    std::string _openVideoFile;
    uint32_t _videoW = 0, _videoH = 0;
    std::vector<uint8_t> _videoFrameBgra;
    bool _videoEnded = false;
    ULONGLONG _lastVideoSampleTick = 0;

    // Physical camera reader (only open in Camera mode)
    ComPtr<IMFSourceReader> _camReader;
    std::wstring _openCamId;
    uint32_t _camW = 0, _camH = 0;
    std::vector<uint8_t> _camFrameBgra;
    uint64_t _sourceFrameGen = 1;

    void RefreshConfigIfNeeded();
    void CloseVideoReader();
    void CloseCameraReader();
    bool EnsureVideoReader(const std::string& mediaFile);
    bool ReadNextVideoFrame(bool paused, float speed, bool loop, VideoEndBehavior endBehavior, SourceMode& effectiveMode);
    bool EnsureCameraReader(const std::wstring& deviceId);
    bool ReadNextCameraFrame();
};

class VirtualCameraSource : public IMFMediaSourceEx, public IMFGetService
{
public:
    VirtualCameraSource();
    virtual ~VirtualCameraSource();

    HRESULT Initialize();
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

    ComPtr<IMFMediaEventQueue> _eventQueue;
    ComPtr<IMFPresentationDescriptor> _pd;
    ComPtr<IMFAttributes> _sourceAttributes;
    ComPtr<IMFAttributes> _streamAttributes;
    ComPtr<VirtualCameraStream> _stream;
};
