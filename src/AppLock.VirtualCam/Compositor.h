#pragma once
#include "Config.h"
#include <unordered_map>

class FrameCompositor
{
public:
    FrameCompositor() = default;
    ~FrameCompositor();

    bool Initialize(uint32_t width, uint32_t height);
    void Shutdown();

    bool EnsureSize(uint32_t width, uint32_t height);

    bool RenderFrame(
        const VirtualCamConfig& cfg,
        SourceMode effectiveMode,
        const uint8_t* sourceBgra,
        uint32_t srcWidth,
        uint32_t srcHeight,
        uint32_t srcStride,
        bool isSourceFlippedY,
        uint64_t sourceFrameGen,
        const GUID& outputSubtype,
        uint8_t* outBuffer,
        uint32_t outStride,
        uint32_t outTotalSize,
        const uint8_t* camBgra = nullptr,
        uint32_t camWidth = 0,
        uint32_t camHeight = 0,
        uint32_t camStride = 0,
        uint64_t camFrameGen = 0);

    void InvalidateMediaCache();
    IMFDXGIDeviceManager* GetDxgiManager() const { return _dxgiManager.Get(); }

    // The decoder gets its own D3D device and device manager. Sharing the drawing device
    // made the Frame Server request thread and the decode thread fight over one D3D
    // context: the request thread then sat inside the draw call and never returned (the
    // preview and the app froze).
    IMFDXGIDeviceManager* GetDecodeDxgiManager();
    bool EnsureDecodeDevice();

    // Hardware decode path: an NV12 texture straight from the decoder (DXGI surface) is
    // converted to BGRA by the GPU video processor, so the CPU only copies the result.
    bool ConvertNv12TextureToBgra(ID3D11Texture2D* texture, uint32_t subresource,
        uint32_t width, uint32_t height, std::vector<uint8_t>& outBgra);

private:
    ComPtr<ID3D11Device> _d3dDevice;
    ComPtr<ID3D11DeviceContext> _d3dContext;
    ComPtr<IMFDXGIDeviceManager> _dxgiManager;
    UINT _dxgiResetToken = 0;
    ComPtr<ID2D1Factory1> _d2dFactory;
    ComPtr<ID2D1Device> _d2dDevice;
    ComPtr<ID2D1DeviceContext> _d2dCtx;
    ComPtr<IDWriteFactory> _dwriteFactory;
    ComPtr<IWICImagingFactory> _wicFactory;

    ComPtr<ID3D11Device> _decodeDevice;
    ComPtr<ID3D11DeviceContext> _decodeContext;
    ComPtr<IMFDXGIDeviceManager> _decodeManager;

    ComPtr<ID3D11VideoDevice> _videoDevice;
    ComPtr<ID3D11VideoContext> _videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> _videoEnum;
    ComPtr<ID3D11VideoProcessor> _videoProc;
    ComPtr<ID3D11VideoProcessorOutputView> _videoProcOutView;
    ComPtr<ID3D11Texture2D> _videoProcOut;
    ComPtr<ID3D11Texture2D> _videoProcStaging;
    uint32_t _videoProcW = 0;
    uint32_t _videoProcH = 0;

    ComPtr<ID3D11Texture2D> _rtTex;
    ComPtr<ID3D11Texture2D> _stagingTex;
    ComPtr<ID2D1Bitmap1> _rtBitmap;
    ComPtr<ID2D1Bitmap1> _prevFrameBitmap;
    ComPtr<ID2D1Bitmap1> _liveSourceBitmap;
    ComPtr<ID2D1Bitmap1> _camOverlayBitmap;
    ComPtr<ID2D1BitmapBrush1> _camOverlayBrush;
    ComPtr<ID2D1SolidColorBrush> _reusableBrush;
    uint32_t _liveSrcW = 0;
    uint32_t _liveSrcH = 0;
    uint64_t _uploadedLiveGen = 0;
    uint32_t _camOverlayW = 0;
    uint32_t _camOverlayH = 0;
    uint64_t _uploadedCamGen = 0;

    uint32_t _width = 0;
    uint32_t _height = 0;

    std::unordered_map<std::string, ComPtr<ID2D1Bitmap1>> _imageCache;
    std::unordered_map<std::string, ComPtr<IDWriteTextFormat>> _textFormatCache;

    SourceMode _lastMode = SourceMode::Color;
    std::string _lastMediaId;
    ULONGLONG _transitionStartTick = 0;
    bool _transitionActive = false;

    // Static-frame output cache (avoids GPU draw + readback + YUV conversion when output is unchanged)
    std::vector<uint8_t> _cachedOutput;
    bool _hasCachedOutput = false;
    uint64_t _cachedConfigVersion = 0;
    SourceMode _cachedMode = SourceMode::Color;
    uint32_t _cachedW = 0;
    uint32_t _cachedH = 0;
    bool _cachedNv12 = true;
    uint32_t _cachedClockSecKey = 0xFFFFFFFFu;
    uint64_t _cachedSourceGen = 0;

    ComPtr<ID2D1Bitmap1> GetOrLoadStoreImage(const std::string& mediaFile);
    ComPtr<ID2D1SolidColorBrush> GetBrush(const D2D1_COLOR_F& color);
    ComPtr<IDWriteTextFormat> GetOrCreateTextFormat(const WatermarkLayerConfig& layer, float scaledFont);
    void DrawBitmapWithFit(ID2D1Bitmap* bmp, FitMode fit, float zoom, float panX, float panY,
        bool flipH, bool flipV, int rotateDeg, uint32_t bgColor);
    void DrawWatermarkLayers(const VirtualCamConfig& cfg, SourceMode mode);
    void DrawTextLayer(const WatermarkLayerConfig& layer, float cx, float cy, float targetH);
    void DrawImageLayer(const WatermarkLayerConfig& layer, float cx, float cy, float targetH);
    void DrawCameraLayer(const WatermarkLayerConfig& layer, float cx, float cy, float targetH, bool flipH, bool flipV);

    static D2D1_COLOR_F ArgbToD2D(uint32_t argb, float opacityMult = 1.0f);
    static void ConvertBgraToNv12(const uint8_t* bgra, uint32_t bgraStride, uint8_t* nv12, uint32_t width, uint32_t height);
    static void ConvertBgraToRgb32(const uint8_t* bgra, uint32_t bgraStride, uint8_t* rgb32, uint32_t outStride, uint32_t width, uint32_t height);
};
