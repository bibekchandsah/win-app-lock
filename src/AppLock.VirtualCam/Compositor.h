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

    // Renders a frame into outBgra (width * height * 4 bytes, top-down BGRA) or directly writes NV12/RGB32 into buffer.
    // sourceBgra may be nullptr for Color/Picture modes (Picture loads from config.activeMediaFile).
    bool RenderFrame(
        const VirtualCamConfig& cfg,
        SourceMode effectiveMode,
        const uint8_t* sourceBgra,
        uint32_t srcWidth,
        uint32_t srcHeight,
        uint32_t srcStride,
        bool isSourceFlippedY,
        const GUID& outputSubtype,
        uint8_t* outBuffer,
        uint32_t outStride,
        uint32_t outTotalSize);

    void InvalidateMediaCache();

private:
    ComPtr<ID3D11Device> _d3dDevice;
    ComPtr<ID3D11DeviceContext> _d3dContext;
    ComPtr<ID2D1Factory1> _d2dFactory;
    ComPtr<ID2D1Device> _d2dDevice;
    ComPtr<ID2D1DeviceContext> _d2dCtx;
    ComPtr<IDWriteFactory> _dwriteFactory;
    ComPtr<IWICImagingFactory> _wicFactory;

    ComPtr<ID3D11Texture2D> _rtTex;
    ComPtr<ID3D11Texture2D> _stagingTex;
    ComPtr<ID2D1Bitmap1> _rtBitmap;
    ComPtr<ID2D1Bitmap1> _prevFrameBitmap;
    ComPtr<ID2D1Bitmap1> _liveSourceBitmap;
    uint32_t _liveSrcW = 0;
    uint32_t _liveSrcH = 0;

    uint32_t _width = 0;
    uint32_t _height = 0;

    std::unordered_map<std::string, ComPtr<ID2D1Bitmap1>> _imageCache;

    SourceMode _lastMode = SourceMode::Color;
    std::string _lastMediaId;
    ULONGLONG _transitionStartTick = 0;
    bool _transitionActive = false;

    ComPtr<ID2D1Bitmap1> GetOrLoadStoreImage(const std::string& mediaFile);
    void DrawBitmapWithFit(ID2D1Bitmap* bmp, FitMode fit, float zoom, float panX, float panY,
        bool flipH, bool flipV, int rotateDeg, uint32_t bgColor);
    void DrawWatermarkLayers(const VirtualCamConfig& cfg, SourceMode mode);
    void DrawTextLayer(const WatermarkLayerConfig& layer, float cx, float cy, float targetH);
    void DrawImageLayer(const WatermarkLayerConfig& layer, float cx, float cy, float targetH);

    static D2D1_COLOR_F ArgbToD2D(uint32_t argb, float opacityMult = 1.0f);
    static void ConvertBgraToNv12(const uint8_t* bgra, uint32_t bgraStride, uint8_t* nv12, uint32_t width, uint32_t height);
    static void ConvertBgraToRgb32(const uint8_t* bgra, uint32_t bgraStride, uint8_t* rgb32, uint32_t outStride, uint32_t width, uint32_t height);
};
