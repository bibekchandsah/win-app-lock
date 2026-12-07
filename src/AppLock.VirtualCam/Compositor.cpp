#include "Compositor.h"
#include <dxgi1_2.h>

FrameCompositor::~FrameCompositor()
{
    Shutdown();
}

bool FrameCompositor::Initialize(uint32_t width, uint32_t height)
{
    Shutdown();

    D3D_FEATURE_LEVEL levels[] = {
        D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0,
        D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0
    };
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags,
        levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &_d3dDevice, nullptr, &_d3dContext);
    if (FAILED(hr))
    {
        hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, flags,
            levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &_d3dDevice, nullptr, &_d3dContext);
    }
    if (FAILED(hr)) return false;

    D2D1_FACTORY_OPTIONS opts{};
    hr = D2D1CreateFactory(D2D1_FACTORY_TYPE_MULTI_THREADED, __uuidof(ID2D1Factory1), &opts,
        reinterpret_cast<void**>(_d2dFactory.GetAddressOf()));
    if (FAILED(hr)) return false;

    ComPtr<IDXGIDevice> dxgiDevice;
    if (FAILED(_d3dDevice.As(&dxgiDevice))) return false;
    if (FAILED(_d2dFactory->CreateDevice(dxgiDevice.Get(), &_d2dDevice))) return false;
    if (FAILED(_d2dDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &_d2dCtx))) return false;

    if (FAILED(DWriteCreateFactory(DWRITE_FACTORY_TYPE_ISOLATED, __uuidof(IDWriteFactory),
        reinterpret_cast<IUnknown**>(_dwriteFactory.GetAddressOf()))))
        return false;

    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&_wicFactory))))
        return false;

    return EnsureSize(width, height);
}

void FrameCompositor::Shutdown()
{
    _imageCache.clear();
    _prevFrameBitmap.Reset();
    _liveSourceBitmap.Reset();
    _rtBitmap.Reset();
    _stagingTex.Reset();
    _rtTex.Reset();
    _d2dCtx.Reset();
    _d2dDevice.Reset();
    _d2dFactory.Reset();
    _dwriteFactory.Reset();
    _wicFactory.Reset();
    _d3dContext.Reset();
    _d3dDevice.Reset();
    _width = 0;
    _height = 0;
}

void FrameCompositor::InvalidateMediaCache()
{
    _imageCache.clear();
}

bool FrameCompositor::EnsureSize(uint32_t width, uint32_t height)
{
    if (width == 0 || height == 0) return false;
    if (_width == width && _height == height && _rtBitmap) return true;

    _rtBitmap.Reset();
    _stagingTex.Reset();
    _rtTex.Reset();
    _prevFrameBitmap.Reset();

    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width;
    desc.Height = height;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;

    if (FAILED(_d3dDevice->CreateTexture2D(&desc, nullptr, &_rtTex))) return false;

    D3D11_TEXTURE2D_DESC stage = desc;
    stage.Usage = D3D11_USAGE_STAGING;
    stage.BindFlags = 0;
    stage.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    if (FAILED(_d3dDevice->CreateTexture2D(&stage, nullptr, &_stagingTex))) return false;

    ComPtr<IDXGISurface> surface;
    if (FAILED(_rtTex.As(&surface))) return false;

    D2D1_BITMAP_PROPERTIES1 bp = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
    if (FAILED(_d2dCtx->CreateBitmapFromDxgiSurface(surface.Get(), &bp, &_rtBitmap))) return false;

    _width = width;
    _height = height;
    return true;
}

D2D1_COLOR_F FrameCompositor::ArgbToD2D(uint32_t argb, float opacityMult)
{
    float a = ((argb >> 24) & 0xFF) / 255.0f;
    float r = ((argb >> 16) & 0xFF) / 255.0f;
    float g = ((argb >> 8) & 0xFF) / 255.0f;
    float b = (argb & 0xFF) / 255.0f;
    return D2D1::ColorF(r, g, b, std::clamp(a * opacityMult, 0.0f, 1.0f));
}

ComPtr<ID2D1Bitmap1> FrameCompositor::GetOrLoadStoreImage(const std::string& mediaFile)
{
    if (mediaFile.empty()) return nullptr;
    auto it = _imageCache.find(mediaFile);
    if (it != _imageCache.end()) return it->second;

    std::wstring path = ResolveMediaPathInStore(mediaFile);
    if (path.empty() || !_wicFactory || !_d2dCtx) return nullptr;

    ComPtr<IWICBitmapDecoder> decoder;
    if (FAILED(_wicFactory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ,
        WICDecodeMetadataCacheOnLoad, &decoder)))
        return nullptr;

    ComPtr<IWICBitmapFrameDecode> frame;
    if (FAILED(decoder->GetFrame(0, &frame))) return nullptr;

    ComPtr<IWICFormatConverter> conv;
    if (FAILED(_wicFactory->CreateFormatConverter(&conv))) return nullptr;
    if (FAILED(conv->Initialize(frame.Get(), GUID_WICPixelFormat32bppPBGRA,
        WICBitmapDitherTypeNone, nullptr, 0.0f, WICBitmapPaletteTypeCustom)))
        return nullptr;

    ComPtr<ID2D1Bitmap1> bmp;
    if (FAILED(_d2dCtx->CreateBitmapFromWicBitmap(conv.Get(), nullptr, &bmp)))
        return nullptr;

    if (_imageCache.size() > 24) _imageCache.clear();
    _imageCache[mediaFile] = bmp;
    return bmp;
}

void FrameCompositor::DrawBitmapWithFit(ID2D1Bitmap* bmp, FitMode fit, float zoom, float panX, float panY,
    bool flipH, bool flipV, int rotateDeg, uint32_t bgColor)
{
    if (!bmp) return;
    _d2dCtx->Clear(ArgbToD2D(bgColor));

    D2D1_SIZE_F srcSize = bmp->GetSize();
    if (srcSize.width <= 0 || srcSize.height <= 0) return;

    float dstW = (float)_width;
    float dstH = (float)_height;
    bool swapDims = (rotateDeg == 90 || rotateDeg == 270);
    float effSrcW = swapDims ? srcSize.height : srcSize.width;
    float effSrcH = swapDims ? srcSize.width : srcSize.height;

    float drawW = dstW;
    float drawH = dstH;

    switch (fit)
    {
    case FitMode::Fit:
    {
        float scale = std::min(dstW / effSrcW, dstH / effSrcH);
        drawW = effSrcW * scale;
        drawH = effSrcH * scale;
        break;
    }
    case FitMode::Fill:
    {
        float scale = std::max(dstW / effSrcW, dstH / effSrcH);
        drawW = effSrcW * scale;
        drawH = effSrcH * scale;
        break;
    }
    case FitMode::Stretch:
        drawW = dstW;
        drawH = dstH;
        break;
    case FitMode::Center:
        drawW = effSrcW;
        drawH = effSrcH;
        break;
    }

    if (swapDims) std::swap(drawW, drawH);

    D2D1::Matrix3x2F mat = D2D1::Matrix3x2F::Identity();
    if (flipH || flipV)
        mat = mat * D2D1::Matrix3x2F::Scale(flipH ? -1.0f : 1.0f, flipV ? -1.0f : 1.0f, D2D1::Point2F(dstW * 0.5f, dstH * 0.5f));
    if (rotateDeg != 0)
        mat = mat * D2D1::Matrix3x2F::Rotation((float)rotateDeg, D2D1::Point2F(dstW * 0.5f, dstH * 0.5f));
    if (zoom > 1.001f || std::abs(panX) > 0.001f || std::abs(panY) > 0.001f)
    {
        mat = mat * D2D1::Matrix3x2F::Scale(zoom, zoom, D2D1::Point2F(dstW * 0.5f, dstH * 0.5f));
        float maxShiftX = (dstW * (zoom - 1.0f)) * 0.5f;
        float maxShiftY = (dstH * (zoom - 1.0f)) * 0.5f;
        mat = mat * D2D1::Matrix3x2F::Translation(-panX * maxShiftX, -panY * maxShiftY);
    }

    _d2dCtx->SetTransform(mat);
    float x = (dstW - drawW) * 0.5f;
    float y = (dstH - drawH) * 0.5f;
    _d2dCtx->DrawBitmap(bmp, D2D1::RectF(x, y, x + drawW, y + drawH), 1.0f, D2D1_INTERPOLATION_MODE_LINEAR);
    _d2dCtx->SetTransform(D2D1::Matrix3x2F::Identity());
}

static std::wstring ResolveTextTokens(const std::wstring& input, const WatermarkLayerConfig& layer)
{
    SYSTEMTIME st{};
    GetLocalTime(&st);

    wchar_t timeBuf[64]{};
    if (layer.use24Hour)
        swprintf_s(timeBuf, L"%02d:%02d:%02d", st.wHour, st.wMinute, st.wSecond);
    else
    {
        int h12 = st.wHour % 12; if (h12 == 0) h12 = 12;
        swprintf_s(timeBuf, L"%d:%02d:%02d %s", h12, st.wMinute, st.wSecond, st.wHour >= 12 ? L"PM" : L"AM");
    }

    wchar_t dateBuf[64]{};
    GetDateFormatEx(LOCALE_NAME_USER_DEFAULT, DATE_SHORTDATE, &st, nullptr, dateBuf, ARRAYSIZE(dateBuf), nullptr);

    wchar_t compBuf[MAX_COMPUTERNAME_LENGTH + 1]{};
    DWORD compLen = ARRAYSIZE(compBuf);
    GetComputerNameW(compBuf, &compLen);

    std::wstring out = input;
    auto replaceAll = [&](const std::wstring& tok, const std::wstring& val)
    {
        size_t pos = 0;
        while ((pos = out.find(tok, pos)) != std::wstring::npos)
        {
            out.replace(pos, tok.size(), val);
            pos += val.size();
        }
    };

    replaceAll(L"{time}", timeBuf);
    replaceAll(L"{date}", dateBuf);
    replaceAll(L"{computer}", compBuf);
    return out;
}

static std::wstring FormatDateTimeLayer(const WatermarkLayerConfig& layer)
{
    SYSTEMTIME st{};
    GetLocalTime(&st);

    const std::wstring& fmt = layer.dateTimeFormat;
    if (fmt == L"HH:mm")
    {
        wchar_t buf[32]{};
        if (layer.use24Hour) swprintf_s(buf, L"%02d:%02d", st.wHour, st.wMinute);
        else { int h = st.wHour % 12; if (!h) h = 12; swprintf_s(buf, L"%d:%02d %s", h, st.wMinute, st.wHour >= 12 ? L"PM" : L"AM"); }
        return buf;
    }
    if (fmt == L"HH:mm:ss" || fmt.empty())
    {
        wchar_t buf[32]{};
        if (layer.use24Hour) swprintf_s(buf, L"%02d:%02d:%02d", st.wHour, st.wMinute, st.wSecond);
        else { int h = st.wHour % 12; if (!h) h = 12; swprintf_s(buf, L"%d:%02d:%02d %s", h, st.wMinute, st.wSecond, st.wHour >= 12 ? L"PM" : L"AM"); }
        return buf;
    }

    wchar_t buf[128]{};
    if (GetDateFormatEx(LOCALE_NAME_USER_DEFAULT, 0, &st, fmt.c_str(), buf, ARRAYSIZE(buf), nullptr) > 0)
        return buf;
    return ResolveTextTokens(L"{date} {time}", layer);
}

void FrameCompositor::DrawTextLayer(const WatermarkLayerConfig& layer, float ax, float ay, float targetH)
{
    std::wstring text = (layer.type == LayerType::DateTime)
        ? FormatDateTimeLayer(layer)
        : ResolveTextTokens(layer.text, layer);
    if (text.empty()) return;

    float scaledFont = std::max(8.0f, layer.fontSize * ((float)_height / 720.0f));
    ComPtr<IDWriteTextFormat> fmt;
    HRESULT hr = _dwriteFactory->CreateTextFormat(
        layer.fontFamily.empty() ? L"Segoe UI" : layer.fontFamily.c_str(),
        nullptr,
        layer.bold ? DWRITE_FONT_WEIGHT_BOLD : DWRITE_FONT_WEIGHT_NORMAL,
        layer.italic ? DWRITE_FONT_STYLE_ITALIC : DWRITE_FONT_STYLE_NORMAL,
        DWRITE_FONT_STRETCH_NORMAL,
        scaledFont,
        L"en-US",
        &fmt);
    if (FAILED(hr))
    {
        hr = _dwriteFactory->CreateTextFormat(L"Segoe UI", nullptr,
            layer.bold ? DWRITE_FONT_WEIGHT_BOLD : DWRITE_FONT_WEIGHT_NORMAL,
            layer.italic ? DWRITE_FONT_STYLE_ITALIC : DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL, scaledFont, L"en-US", &fmt);
        if (FAILED(hr)) return;
    }

    if (layer.alignment == 1) fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER);
    else if (layer.alignment == 2) fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_TRAILING);
    else fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_LEADING);

    ComPtr<IDWriteTextLayout> layout;
    if (FAILED(_dwriteFactory->CreateTextLayout(text.c_str(), (UINT32)text.size(), fmt.Get(),
        (float)_width * 0.9f, (float)_height * 0.9f, &layout)))
        return;

    DWRITE_TEXT_METRICS tm{};
    layout->GetMetrics(&tm);
    float boxW = std::max(1.0f, tm.width);
    float boxH = std::max(1.0f, tm.height);

    int col = layer.anchor % 3;
    int row = layer.anchor / 3;
    float drawX = ax - (col == 0 ? 0.0f : (col == 1 ? boxW * 0.5f : boxW));
    float drawY = ay - (row == 0 ? 0.0f : (row == 1 ? boxH * 0.5f : boxH));

    D2D1::Matrix3x2F prev;
    _d2dCtx->GetTransform(&prev);
    if (std::abs(layer.rotationDeg) > 0.01f)
    {
        _d2dCtx->SetTransform(
            D2D1::Matrix3x2F::Rotation(layer.rotationDeg, D2D1::Point2F(drawX + boxW * 0.5f, drawY + boxH * 0.5f)) * prev);
    }

    if (layer.pillEnabled)
    {
        float pad = layer.pillPadding * ((float)_height / 720.0f);
        ComPtr<ID2D1SolidColorBrush> pillBrush;
        _d2dCtx->CreateSolidColorBrush(ArgbToD2D(layer.pillColorArgb, layer.pillOpacity * layer.opacity), &pillBrush);
        if (pillBrush)
        {
            D2D1_ROUNDED_RECT rr = D2D1::RoundedRect(
                D2D1::RectF(drawX - pad, drawY - pad * 0.6f, drawX + boxW + pad, drawY + boxH + pad * 0.6f),
                layer.pillCornerRadius, layer.pillCornerRadius);
            _d2dCtx->FillRoundedRectangle(rr, pillBrush.Get());
        }
    }

    if (layer.shadowEnabled)
    {
        ComPtr<ID2D1SolidColorBrush> shadowBrush;
        _d2dCtx->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 0.55f * layer.opacity), &shadowBrush);
        if (shadowBrush)
            _d2dCtx->DrawTextLayout(D2D1::Point2F(drawX + 1.5f, drawY + 1.5f), layout.Get(), shadowBrush.Get());
    }

    ComPtr<ID2D1SolidColorBrush> brush;
    _d2dCtx->CreateSolidColorBrush(ArgbToD2D(layer.colorArgb, layer.opacity), &brush);
    if (brush)
        _d2dCtx->DrawTextLayout(D2D1::Point2F(drawX, drawY), layout.Get(), brush.Get());

    _d2dCtx->SetTransform(prev);
}

void FrameCompositor::DrawImageLayer(const WatermarkLayerConfig& layer, float ax, float ay, float targetH)
{
    auto bmp = GetOrLoadStoreImage(layer.mediaId);
    if (!bmp) return;
    D2D1_SIZE_F sz = bmp->GetSize();
    if (sz.width <= 0 || sz.height <= 0) return;

    float h = std::max(8.0f, targetH);
    float w = h * (sz.width / sz.height);

    int col = layer.anchor % 3;
    int row = layer.anchor / 3;
    float drawX = ax - (col == 0 ? 0.0f : (col == 1 ? w * 0.5f : w));
    float drawY = ay - (row == 0 ? 0.0f : (row == 1 ? h * 0.5f : h));

    D2D1::Matrix3x2F prev;
    _d2dCtx->GetTransform(&prev);
    D2D1::Matrix3x2F m = D2D1::Matrix3x2F::Identity();
    if (layer.imageFlipH)
        m = m * D2D1::Matrix3x2F::Scale(-1.0f, 1.0f, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f));
    if (std::abs(layer.rotationDeg) > 0.01f)
        m = m * D2D1::Matrix3x2F::Rotation(layer.rotationDeg, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f));
    _d2dCtx->SetTransform(m * prev);

    _d2dCtx->DrawBitmap(bmp.Get(), D2D1::RectF(drawX, drawY, drawX + w, drawY + h),
        layer.opacity, D2D1_INTERPOLATION_MODE_LINEAR);
    _d2dCtx->SetTransform(prev);
}

void FrameCompositor::DrawWatermarkLayers(const VirtualCamConfig& cfg, SourceMode mode)
{
    for (const auto& layer : cfg.layers)
    {
        if (!layer.visible || !layer.AppliesTo(mode)) continue;

        int col = layer.anchor % 3;
        int row = layer.anchor / 3;
        float baseX = col == 0 ? 0.0f : (col == 1 ? _width * 0.5f : (float)_width);
        float baseY = row == 0 ? 0.0f : (row == 1 ? _height * 0.5f : (float)_height);

        float dirX = (col == 2) ? -1.0f : 1.0f;
        float dirY = (row == 2) ? -1.0f : 1.0f;
        float ax = baseX + dirX * (layer.xPercent / 100.0f) * (float)_width;
        float ay = baseY + dirY * (layer.yPercent / 100.0f) * (float)_height;
        float targetH = (layer.scalePercent / 100.0f) * (float)_height;

        if (layer.type == LayerType::Image) DrawImageLayer(layer, ax, ay, targetH);
        else DrawTextLayer(layer, ax, ay, targetH);
    }
}

bool FrameCompositor::RenderFrame(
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
    uint32_t outTotalSize)
{
    if (!_d2dCtx || !_rtBitmap || !outBuffer) return false;

    ULONGLONG now = GetTickCount64();
    if (effectiveMode != _lastMode || cfg.activeMediaFile != _lastMediaId)
    {
        if (cfg.crossfadeEnabled && cfg.transitionMs > 0)
        {
            if (!_prevFrameBitmap)
            {
                D2D1_BITMAP_PROPERTIES1 bp = D2D1::BitmapProperties1(
                    D2D1_BITMAP_OPTIONS_NONE,
                    D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
                _d2dCtx->CreateBitmap(D2D1::SizeU(_width, _height), nullptr, 0, &bp, &_prevFrameBitmap);
            }
            if (_prevFrameBitmap)
            {
                D2D1_POINT_2U z{ 0, 0 };
                D2D1_RECT_U r{ 0, 0, _width, _height };
                _prevFrameBitmap->CopyFromBitmap(&z, _rtBitmap.Get(), &r);
                _transitionStartTick = now;
                _transitionActive = true;
            }
        }
        _lastMode = effectiveMode;
        _lastMediaId = cfg.activeMediaFile;
    }

    _d2dCtx->SetTarget(_rtBitmap.Get());
    _d2dCtx->BeginDraw();

    if (effectiveMode == SourceMode::Color)
    {
        _d2dCtx->Clear(ArgbToD2D(cfg.colorArgb));
    }
    else if (effectiveMode == SourceMode::Picture)
    {
        auto bmp = GetOrLoadStoreImage(cfg.activeMediaFile);
        if (bmp)
            DrawBitmapWithFit(bmp.Get(), cfg.fitMode, cfg.zoom, cfg.panX, cfg.panY,
                cfg.flipH, cfg.flipV, cfg.rotateDeg, cfg.backgroundColorArgb);
        else
            _d2dCtx->Clear(ArgbToD2D(cfg.colorArgb));
    }
    else if (sourceBgra && srcWidth > 0 && srcHeight > 0)
    {
        if (!_liveSourceBitmap || _liveSrcW != srcWidth || _liveSrcH != srcHeight)
        {
            _liveSourceBitmap.Reset();
            D2D1_BITMAP_PROPERTIES1 bp = D2D1::BitmapProperties1(
                D2D1_BITMAP_OPTIONS_NONE,
                D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE));
            if (SUCCEEDED(_d2dCtx->CreateBitmap(D2D1::SizeU(srcWidth, srcHeight), sourceBgra, srcStride, &bp, &_liveSourceBitmap)))
            {
                _liveSrcW = srcWidth;
                _liveSrcH = srcHeight;
            }
        }
        else
        {
            D2D1_RECT_U r{ 0, 0, srcWidth, srcHeight };
            _liveSourceBitmap->CopyFromMemory(&r, sourceBgra, srcStride);
        }

        if (_liveSourceBitmap)
        {
            DrawBitmapWithFit(_liveSourceBitmap.Get(),
                effectiveMode == SourceMode::Video ? cfg.fitMode : FitMode::Fill,
                cfg.zoom, cfg.panX, cfg.panY,
                cfg.flipH, cfg.flipV ^ isSourceFlippedY, cfg.rotateDeg, cfg.backgroundColorArgb);
        }
        else
        {
            _d2dCtx->Clear(ArgbToD2D(cfg.colorArgb));
        }
    }
    else
    {
        _d2dCtx->Clear(ArgbToD2D(cfg.colorArgb));
    }

    if (_transitionActive && _prevFrameBitmap && cfg.transitionMs > 0)
    {
        float t = (float)(now - _transitionStartTick) / (float)cfg.transitionMs;
        if (t >= 1.0f)
        {
            _transitionActive = false;
        }
        else
        {
            float prevOpacity = std::clamp(1.0f - t, 0.0f, 1.0f);
            _d2dCtx->DrawBitmap(_prevFrameBitmap.Get(),
                D2D1::RectF(0, 0, (float)_width, (float)_height),
                prevOpacity, D2D1_INTERPOLATION_MODE_LINEAR);
        }
    }

    if (cfg.mirrorWatermarksWithVideo && (cfg.flipH || cfg.flipV))
    {
        _d2dCtx->SetTransform(D2D1::Matrix3x2F::Scale(
            cfg.flipH ? -1.0f : 1.0f,
            cfg.flipV ? -1.0f : 1.0f,
            D2D1::Point2F(_width * 0.5f, _height * 0.5f)));
    }
    DrawWatermarkLayers(cfg, effectiveMode);
    _d2dCtx->SetTransform(D2D1::Matrix3x2F::Identity());

    HRESULT hr = _d2dCtx->EndDraw();
    if (FAILED(hr)) return false;

    _d3dContext->CopyResource(_stagingTex.Get(), _rtTex.Get());

    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(_d3dContext->Map(_stagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped)))
        return false;

    const uint8_t* src = static_cast<const uint8_t*>(mapped.pData);
    if (outputSubtype == MFVideoFormat_NV12 && outTotalSize >= _width * _height * 3 / 2)
    {
        ConvertBgraToNv12(src, mapped.RowPitch, outBuffer, _width, _height);
    }
    else
    {
        ConvertBgraToRgb32(src, mapped.RowPitch, outBuffer, outStride, _width, _height);
    }

    _d3dContext->Unmap(_stagingTex.Get(), 0);
    return true;
}

void FrameCompositor::ConvertBgraToRgb32(const uint8_t* bgra, uint32_t bgraStride, uint8_t* rgb32, uint32_t outStride, uint32_t width, uint32_t height)
{
    uint32_t rowBytes = width * 4;
    for (uint32_t y = 0; y < height; ++y)
    {
        memcpy(rgb32 + y * outStride, bgra + y * bgraStride, rowBytes);
    }
}

void FrameCompositor::ConvertBgraToNv12(const uint8_t* bgra, uint32_t bgraStride, uint8_t* nv12, uint32_t width, uint32_t height)
{
    uint8_t* yPlane = nv12;
    uint8_t* uvPlane = nv12 + width * height;

    for (uint32_t j = 0; j < height; ++j)
    {
        const uint8_t* row = bgra + j * bgraStride;
        uint8_t* yRow = yPlane + j * width;
        for (uint32_t i = 0; i < width; ++i)
        {
            int b = row[i * 4 + 0];
            int g = row[i * 4 + 1];
            int r = row[i * 4 + 2];
            int y = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
            yRow[i] = (uint8_t)std::clamp(y, 0, 255);
        }

        if ((j & 1) == 0 && j + 1 < height)
        {
            const uint8_t* row2 = bgra + (j + 1) * bgraStride;
            uint8_t* uvRow = uvPlane + (j >> 1) * width;
            for (uint32_t i = 0; i + 1 < width; i += 2)
            {
                int b = (row[i * 4 + 0] + row[(i + 1) * 4 + 0] + row2[i * 4 + 0] + row2[(i + 1) * 4 + 0]) >> 2;
                int g = (row[i * 4 + 1] + row[(i + 1) * 4 + 1] + row2[i * 4 + 1] + row2[(i + 1) * 4 + 1]) >> 2;
                int r = (row[i * 4 + 2] + row[(i + 1) * 4 + 2] + row2[i * 4 + 2] + row2[(i + 1) * 4 + 2]) >> 2;
                int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                uvRow[i + 0] = (uint8_t)std::clamp(u, 0, 255);
                uvRow[i + 1] = (uint8_t)std::clamp(v, 0, 255);
            }
        }
    }
}
