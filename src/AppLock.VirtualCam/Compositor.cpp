#include "Compositor.h"
#include <d3d11_4.h>
#include <dxgi1_2.h>
#include <emmintrin.h>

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
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags,
        levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &_d3dDevice, nullptr, &_d3dContext);
    if (FAILED(hr))
    {
        flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags,
            levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &_d3dDevice, nullptr, &_d3dContext);
    }
    if (FAILED(hr))
    {
        hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &_d3dDevice, nullptr, &_d3dContext);
    }
    if (FAILED(hr)) return false;

    ComPtr<ID3D11Multithread> mt;
    if (SUCCEEDED(_d3dDevice.As(&mt)) && mt)
        mt->SetMultithreadProtected(TRUE);

    if (SUCCEEDED(MFCreateDXGIDeviceManager(&_dxgiResetToken, &_dxgiManager)) && _dxgiManager)
        _dxgiManager->ResetDevice(_d3dDevice.Get(), _dxgiResetToken);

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

    _reusableBrush.Reset();
    return EnsureSize(width, height);
}

void FrameCompositor::Shutdown()
{
    _imageCache.clear();
    _textFormatCache.clear();
    _reusableBrush.Reset();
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
    _dxgiManager.Reset();
    _videoProc.Reset();
    _videoEnum.Reset();
    _videoProcOutView.Reset();
    _videoProcOut.Reset();
    _videoProcStaging.Reset();
    _videoContext.Reset();
    _videoDevice.Reset();
    _videoProcW = 0;
    _videoProcH = 0;
    _decodeManager.Reset();
    _decodeContext.Reset();
    _decodeDevice.Reset();
    _d3dContext.Reset();
    _d3dDevice.Reset();
    _cachedOutput.clear();
    _hasCachedOutput = false;
    _width = 0;
    _height = 0;
}

bool FrameCompositor::EnsureDecodeDevice()
{
    if (_decodeManager && _decodeDevice && _decodeContext) return true;

    const UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
    static const D3D_FEATURE_LEVEL levels[] = {
        D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0
    };
    D3D_FEATURE_LEVEL got{};
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags, levels,
        (UINT)ARRAYSIZE(levels), D3D11_SDK_VERSION, &device, &got, &context);
    if (FAILED(hr)) return false;

    ComPtr<ID3D10Multithread> mt;
    if (SUCCEEDED(device.As(&mt))) mt->SetMultithreadProtected(TRUE);

    ComPtr<IMFDXGIDeviceManager> manager;
    UINT resetToken = 0;
    if (FAILED(MFCreateDXGIDeviceManager(&resetToken, &manager))) return false;
    if (FAILED(manager->ResetDevice(device.Get(), resetToken))) return false;

    _decodeDevice = device;
    _decodeContext = context;
    _decodeManager = manager;
    return true;
}

IMFDXGIDeviceManager* FrameCompositor::GetDecodeDxgiManager()
{
    if (!EnsureDecodeDevice()) return nullptr;
    return _decodeManager.Get();
}

bool FrameCompositor::ConvertNv12TextureToBgra(ID3D11Texture2D* texture, uint32_t subresource,
    uint32_t width, uint32_t height, std::vector<uint8_t>& outBgra)
{
    if (!EnsureDecodeDevice() || !texture || width == 0 || height == 0) return false;

    if (!_videoDevice && FAILED(_decodeDevice.As(&_videoDevice))) return false;
    if (!_videoContext && FAILED(_decodeContext.As(&_videoContext))) return false;
    if (!_videoDevice || !_videoContext) return false;

    if (!_videoProc || _videoProcW != width || _videoProcH != height)
    {
        _videoProc.Reset();
        _videoEnum.Reset();
        _videoProcOutView.Reset();
        _videoProcOut.Reset();
        _videoProcStaging.Reset();

        D3D11_VIDEO_PROCESSOR_CONTENT_DESC cd{};
        cd.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        cd.InputWidth = width;
        cd.InputHeight = height;
        cd.OutputWidth = width;
        cd.OutputHeight = height;
        cd.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        if (FAILED(_videoDevice->CreateVideoProcessorEnumerator(&cd, &_videoEnum))) return false;
        if (FAILED(_videoDevice->CreateVideoProcessor(_videoEnum.Get(), 0, &_videoProc))) return false;

        D3D11_TEXTURE2D_DESC td{};
        td.Width = width;
        td.Height = height;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(_decodeDevice->CreateTexture2D(&td, nullptr, &_videoProcOut))) return false;

        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ovd{};
        ovd.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        ovd.Texture2D.MipSlice = 0;
        if (FAILED(_videoDevice->CreateVideoProcessorOutputView(_videoProcOut.Get(), _videoEnum.Get(), &ovd, &_videoProcOutView)))
            return false;

        td.BindFlags = 0;
        td.Usage = D3D11_USAGE_STAGING;
        td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(_decodeDevice->CreateTexture2D(&td, nullptr, &_videoProcStaging))) return false;

        // Studio-range BT.709 in, full-range RGB out (matches what the CPU path produced).
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE inCs{};
        inCs.Usage = 0;
        inCs.RGB_Range = 0;
        inCs.YCbCr_Matrix = 1;
        inCs.YCbCr_xvYCC = 0;
        inCs.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        _videoContext->VideoProcessorSetStreamColorSpace(_videoProc.Get(), 0, &inCs);

        D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs{};
        outCs.Usage = 0;
        outCs.RGB_Range = 0;
        outCs.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        _videoContext->VideoProcessorSetOutputColorSpace(_videoProc.Get(), &outCs);

        _videoProcW = width;
        _videoProcH = height;
    }

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC ivd{};
    ivd.FourCC = 0;
    ivd.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    ivd.Texture2D.MipSlice = 0;
    ivd.Texture2D.ArraySlice = subresource;

    ComPtr<ID3D11VideoProcessorInputView> inView;
    if (FAILED(_videoDevice->CreateVideoProcessorInputView(texture, _videoEnum.Get(), &ivd, &inView)))
        return false;

    D3D11_VIDEO_PROCESSOR_STREAM stream{};
    stream.Enable = TRUE;
    stream.OutputIndex = 0;
    stream.InputFrameOrField = 0;
    stream.pInputSurface = inView.Get();
    if (FAILED(_videoContext->VideoProcessorBlt(_videoProc.Get(), _videoProcOutView.Get(), 0, 1, &stream)))
        return false;

    _decodeContext->CopyResource(_videoProcStaging.Get(), _videoProcOut.Get());

    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(_decodeContext->Map(_videoProcStaging.Get(), 0, D3D11_MAP_READ, 0, &mapped)))
        return false;

    outBgra.resize((size_t)width * height * 4);
    const uint8_t* src = static_cast<const uint8_t*>(mapped.pData);
    for (uint32_t y = 0; y < height; ++y)
        memcpy(outBgra.data() + (size_t)y * width * 4, src + (size_t)y * mapped.RowPitch, (size_t)width * 4);
    _decodeContext->Unmap(_videoProcStaging.Get(), 0);
    return true;
}

void FrameCompositor::InvalidateMediaCache()
{
    _imageCache.clear();
    _hasCachedOutput = false;
}

bool FrameCompositor::EnsureSize(uint32_t width, uint32_t height)
{
    if (width == 0 || height == 0) return false;
    if (_width == width && _height == height && _rtBitmap) return true;

    _rtBitmap.Reset();
    _stagingTex.Reset();
    _rtTex.Reset();
    _prevFrameBitmap.Reset();
    _hasCachedOutput = false;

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

ComPtr<ID2D1SolidColorBrush> FrameCompositor::GetBrush(const D2D1_COLOR_F& color)
{
    if (!_d2dCtx) return nullptr;
    if (!_reusableBrush)
    {
        _d2dCtx->CreateSolidColorBrush(color, &_reusableBrush);
    }
    else
    {
        _reusableBrush->SetColor(color);
    }
    return _reusableBrush;
}

ComPtr<IDWriteTextFormat> FrameCompositor::GetOrCreateTextFormat(const WatermarkLayerConfig& layer, float scaledFont)
{
    std::string key = WideToUtf8(layer.fontFamily) + "|" + std::to_string((int)std::lround(scaledFont))
        + (layer.bold ? "|B" : "") + (layer.italic ? "|I" : "") + "|" + std::to_string(layer.alignment);
    auto it = _textFormatCache.find(key);
    if (it != _textFormatCache.end()) return it->second;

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
        if (FAILED(hr)) return nullptr;
    }

    if (layer.alignment == 1) fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER);
    else if (layer.alignment == 2) fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_TRAILING);
    else fmt->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_LEADING);

    if (_textFormatCache.size() > 32) _textFormatCache.clear();
    _textFormatCache[key] = fmt;
    return fmt;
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

    UINT imgW = 0, imgH = 0;
    if (FAILED(conv->GetSize(&imgW, &imgH)) || imgW == 0 || imgH == 0)
        return nullptr;

    std::vector<uint8_t> pixels((size_t)imgW * imgH * 4);
    if (FAILED(conv->CopyPixels(nullptr, imgW * 4, (UINT)pixels.size(), pixels.data())))
        return nullptr;

    D2D1_BITMAP_PROPERTIES1 bp = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_NONE,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
    ComPtr<ID2D1Bitmap1> bmp;
    if (FAILED(_d2dCtx->CreateBitmap(D2D1::SizeU(imgW, imgH), pixels.data(), imgW * 4, &bp, &bmp)))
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

void FrameCompositor::DrawTextLayer(const WatermarkLayerConfig& layer, float ax, float ay, float)
{
    std::wstring text = (layer.type == LayerType::DateTime)
        ? FormatDateTimeLayer(layer)
        : ResolveTextTokens(layer.text, layer);
    if (text.empty()) return;

    float scaledFont = std::max(8.0f, layer.fontSize * ((float)_height / 720.0f));
    auto fmt = GetOrCreateTextFormat(layer, scaledFont);
    if (!fmt) return;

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
    float padX = layer.pillEnabled ? (layer.pillPadding * ((float)_height / 720.0f)) : 0.0f;
    float padY = layer.pillEnabled ? (padX * 0.6f) : 0.0f;
    float totalW = boxW + padX * 2.0f;
    float totalH = boxH + padY * 2.0f;
    float drawX = (col == 0)
        ? (padX + (std::clamp(layer.xPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_width - totalW))
        : (ax - (col == 1 ? boxW * 0.5f : boxW));
    float drawY = (row == 0)
        ? (padY + (std::clamp(layer.yPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_height - totalH))
        : (ay - (row == 1 ? boxH * 0.5f : boxH));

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
        auto pillBrush = GetBrush(ArgbToD2D(layer.pillColorArgb, layer.pillOpacity * layer.opacity));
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
        auto shadowBrush = GetBrush(D2D1::ColorF(0, 0, 0, 0.55f * layer.opacity));
        if (shadowBrush)
            _d2dCtx->DrawTextLayout(D2D1::Point2F(drawX - tm.left + 1.5f, drawY + 1.5f), layout.Get(), shadowBrush.Get());
    }

    auto brush = GetBrush(ArgbToD2D(layer.colorArgb, layer.opacity));
    if (brush)
        _d2dCtx->DrawTextLayout(D2D1::Point2F(drawX - tm.left, drawY), layout.Get(), brush.Get());

    _d2dCtx->SetTransform(prev);
}

void FrameCompositor::DrawImageLayer(const WatermarkLayerConfig& layer, float ax, float ay, float targetH)
{
    auto bmp = GetOrLoadStoreImage(layer.mediaId);
    if (!bmp) return;
    D2D1_SIZE_F sz = bmp->GetSize();
    if (sz.width <= 0 || sz.height <= 0) return;

    bool isCircle = layer.pillCornerRadius >= 180.0f;
    float h = std::max(8.0f, targetH);
    float w = isCircle ? h : (h * (sz.width / sz.height));

    int col = layer.anchor % 3;
    int row = layer.anchor / 3;
    float drawX = (col == 0)
        ? ((std::clamp(layer.xPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_width - w))
        : (ax - (col == 1 ? w * 0.5f : w));
    float drawY = (row == 0)
        ? ((std::clamp(layer.yPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_height - h))
        : (ay - (row == 1 ? h * 0.5f : h));

    D2D1::Matrix3x2F prev;
    _d2dCtx->GetTransform(&prev);
    D2D1::Matrix3x2F m = D2D1::Matrix3x2F::Identity();
    if (layer.imageFlipH)
        m = m * D2D1::Matrix3x2F::Scale(-1.0f, 1.0f, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f));
    if (std::abs(layer.rotationDeg) > 0.01f)
        m = m * D2D1::Matrix3x2F::Rotation(layer.rotationDeg, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f));
    _d2dCtx->SetTransform(m * prev);

    D2D1_RECT_F rect = D2D1::RectF(drawX, drawY, drawX + w, drawY + h);
    float radius = isCircle
        ? (std::min(w, h) * 0.5f)
        : (std::min(w, h) * 0.5f * std::clamp(layer.pillCornerRadius / 180.0f, 0.0f, 1.0f));

    if (radius > 0.5f)
    {
        D2D1_ROUNDED_RECT rr = D2D1::RoundedRect(rect, radius, radius);
        float scaleY = h / sz.height;
        float scaleX = isCircle ? scaleY : (w / sz.width);
        float padX = isCircle ? ((sz.width * scaleX - w) * 0.5f) : 0.0f;
        D2D1_BITMAP_BRUSH_PROPERTIES1 bbp = D2D1::BitmapBrushProperties1(
            D2D1_EXTEND_MODE_CLAMP,
            D2D1_EXTEND_MODE_CLAMP,
            D2D1_INTERPOLATION_MODE_LINEAR);
        D2D1_BRUSH_PROPERTIES bp = D2D1::BrushProperties(
            layer.opacity,
            D2D1::Matrix3x2F::Scale(scaleX, scaleY) * D2D1::Matrix3x2F::Translation(drawX - padX, drawY));
        ComPtr<ID2D1BitmapBrush1> imgBrush;
        if (SUCCEEDED(_d2dCtx->CreateBitmapBrush(bmp.Get(), &bbp, &bp, &imgBrush)))
        {
            _d2dCtx->FillRoundedRectangle(rr, imgBrush.Get());
        }
        else
        {
            _d2dCtx->DrawBitmap(bmp.Get(), rect, layer.opacity, D2D1_INTERPOLATION_MODE_LINEAR);
        }
    }
    else
    {
        _d2dCtx->DrawBitmap(bmp.Get(), rect, layer.opacity, D2D1_INTERPOLATION_MODE_LINEAR);
    }
    _d2dCtx->SetTransform(prev);
}

void FrameCompositor::DrawCameraLayer(const WatermarkLayerConfig& layer, float ax, float ay, float targetH, bool flipH, bool flipV)
{
    if (!_camOverlayBitmap || _camOverlayW == 0 || _camOverlayH == 0) return;

    bool isCircle = layer.pillCornerRadius >= 180.0f;
    float h = std::max(24.0f, targetH);
    float srcAspect = (float)_camOverlayW / (float)_camOverlayH;
    float w = isCircle ? h : (h * srcAspect);

    int col = layer.anchor % 3;
    int row = layer.anchor / 3;
    float drawX = (col == 0)
        ? ((std::clamp(layer.xPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_width - w))
        : (ax - (col == 1 ? w * 0.5f : w));
    float drawY = (row == 0)
        ? ((std::clamp(layer.yPercent, 0.0f, 100.0f) / 100.0f) * std::max(0.0f, (float)_height - h))
        : (ay - (row == 1 ? h * 0.5f : h));

    D2D1::Matrix3x2F prev;
    _d2dCtx->GetTransform(&prev);
    D2D1::Matrix3x2F m = D2D1::Matrix3x2F::Identity();
    if (std::abs(layer.rotationDeg) > 0.01f)
        m = m * D2D1::Matrix3x2F::Rotation(layer.rotationDeg, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f));
    _d2dCtx->SetTransform(m * prev);

    D2D1_RECT_F rect = D2D1::RectF(drawX, drawY, drawX + w, drawY + h);
    float radius = isCircle
        ? (std::min(w, h) * 0.5f)
        : (std::min(w, h) * 0.5f * std::clamp(layer.pillCornerRadius / 180.0f, 0.0f, 1.0f));
    auto borderBrush = GetBrush(D2D1::ColorF(1.0f, 1.0f, 1.0f, 0.45f * layer.opacity));

    if (radius > 0.5f)
    {
        D2D1_ROUNDED_RECT rr = D2D1::RoundedRect(rect, radius, radius);
        float scaleY = h / (float)_camOverlayH;
        float scaleX = isCircle ? scaleY : (w / (float)_camOverlayW);
        float padX = isCircle ? (((float)_camOverlayW * scaleX - w) * 0.5f) : 0.0f;
        bool mirrorCamH = (!layer.imageFlipH) ^ flipH;
        D2D1::Matrix3x2F brushMat = D2D1::Matrix3x2F::Scale(mirrorCamH ? -scaleX : scaleX, flipV ? -scaleY : scaleY) *
            D2D1::Matrix3x2F::Translation(mirrorCamH ? (drawX + w + padX) : (drawX - padX), flipV ? (drawY + h) : drawY);
        D2D1_BRUSH_PROPERTIES bp = D2D1::BrushProperties(layer.opacity, brushMat);
        if (!_camOverlayBrush)
        {
            D2D1_BITMAP_BRUSH_PROPERTIES1 bbp = D2D1::BitmapBrushProperties1(
                D2D1_EXTEND_MODE_CLAMP,
                D2D1_EXTEND_MODE_CLAMP,
                D2D1_INTERPOLATION_MODE_LINEAR);
            _d2dCtx->CreateBitmapBrush(_camOverlayBitmap.Get(), &bbp, &bp, &_camOverlayBrush);
        }
        else
        {
            _camOverlayBrush->SetOpacity(layer.opacity);
            _camOverlayBrush->SetTransform(brushMat);
        }

        if (_camOverlayBrush)
        {
            _d2dCtx->FillRoundedRectangle(rr, _camOverlayBrush.Get());
            if (borderBrush)
                _d2dCtx->DrawRoundedRectangle(rr, borderBrush.Get(), 1.5f);
        }
        else
        {
            _d2dCtx->DrawBitmap(_camOverlayBitmap.Get(), rect, layer.opacity, D2D1_INTERPOLATION_MODE_LINEAR);
            if (borderBrush)
                _d2dCtx->DrawRectangle(rect, borderBrush.Get(), 1.5f);
        }
    }
    else
    {
        bool mirrorCamH = (!layer.imageFlipH) ^ flipH;
        if (mirrorCamH || flipV)
        {
            D2D1::Matrix3x2F cur;
            _d2dCtx->GetTransform(&cur);
            _d2dCtx->SetTransform(D2D1::Matrix3x2F::Scale(mirrorCamH ? -1.0f : 1.0f, flipV ? -1.0f : 1.0f, D2D1::Point2F(drawX + w * 0.5f, drawY + h * 0.5f)) * cur);
        }
        _d2dCtx->DrawBitmap(_camOverlayBitmap.Get(), rect, layer.opacity, D2D1_INTERPOLATION_MODE_LINEAR);
        if (borderBrush)
            _d2dCtx->DrawRectangle(rect, borderBrush.Get(), 1.5f);
    }

    _d2dCtx->SetTransform(prev);
}

void FrameCompositor::DrawWatermarkLayers(const VirtualCamConfig& cfg, SourceMode mode)
{
    for (const auto& layer : cfg.layers)
    {
        if (!layer.visible || !layer.AppliesTo(mode)) continue;
        if (layer.type == LayerType::Camera && mode == SourceMode::Camera) continue;

        int col = layer.anchor % 3;
        int row = layer.anchor / 3;
        float baseX = col == 0 ? 0.0f : (col == 1 ? _width * 0.5f : (float)_width);
        float baseY = row == 0 ? 0.0f : (row == 1 ? _height * 0.5f : (float)_height);

        float dirX = (col == 2) ? -1.0f : 1.0f;
        float dirY = (row == 2) ? -1.0f : 1.0f;
        float ax = baseX + dirX * (layer.xPercent / 100.0f) * (float)_width;
        float ay = baseY + dirY * (layer.yPercent / 100.0f) * (float)_height;
        float targetH = (layer.scalePercent / 100.0f) * (float)_height;

        if (layer.type == LayerType::Camera) DrawCameraLayer(layer, ax, ay, targetH, cfg.flipH, cfg.flipV);
        else if (layer.type == LayerType::Image) DrawImageLayer(layer, ax, ay, targetH);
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
    uint64_t sourceFrameGen,
    const GUID& outputSubtype,
    uint8_t* outBuffer,
    uint32_t outStride,
    uint32_t outTotalSize,
    const uint8_t* camBgra,
    uint32_t camWidth,
    uint32_t camHeight,
    uint32_t camStride,
    uint64_t camFrameGen)
{
    if (!_d2dCtx || !_rtBitmap || !outBuffer) return false;

    ULONGLONG now = GetTickCount64();
    if (effectiveMode != _lastMode || cfg.activeMediaFile != _lastMediaId)
    {
        _hasCachedOutput = false;
        if (cfg.crossfadeEnabled && cfg.transitionMs > 0 && _lastMediaId.size() + (size_t)_lastMode > 0)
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

    bool isNv12 = (outputSubtype == MFVideoFormat_NV12 && outTotalSize >= _width * _height * 3 / 2);
    bool isCacheable = !_transitionActive && (camBgra == nullptr);

    bool hasDynamicClock = false;
    for (const auto& l : cfg.layers)
    {
        if (l.visible && l.AppliesTo(effectiveMode) &&
            (l.type == LayerType::DateTime || l.text.find(L"{time}") != std::wstring::npos))
        {
            hasDynamicClock = true;
            break;
        }
    }

    uint32_t secKey = 0;
    if (hasDynamicClock)
    {
        SYSTEMTIME st{};
        GetLocalTime(&st);
        secKey = ((uint32_t)st.wHour << 12) | ((uint32_t)st.wMinute << 6) | (uint32_t)st.wSecond;
    }

    uint64_t effSourceGen = (effectiveMode == SourceMode::Color || effectiveMode == SourceMode::Picture) ? 0 : sourceFrameGen;
    if (isCacheable && _hasCachedOutput &&
        _cachedConfigVersion == cfg.version &&
        _cachedMode == effectiveMode &&
        _cachedW == _width &&
        _cachedH == _height &&
        _cachedNv12 == isNv12 &&
        _cachedClockSecKey == secKey &&
        _cachedSourceGen == effSourceGen &&
        _cachedOutput.size() == outTotalSize)
    {
        memcpy(outBuffer, _cachedOutput.data(), outTotalSize);
        return true;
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
                _uploadedLiveGen = sourceFrameGen;
            }
        }
        else if (sourceFrameGen == 0 || sourceFrameGen != _uploadedLiveGen)
        {
            D2D1_RECT_U r{ 0, 0, srcWidth, srcHeight };
            _liveSourceBitmap->CopyFromMemory(&r, sourceBgra, srcStride);
            _uploadedLiveGen = sourceFrameGen;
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

    if (camBgra && camWidth > 0 && camHeight > 0 && camStride >= camWidth * 4)
    {
        if (!_camOverlayBitmap || _camOverlayW != camWidth || _camOverlayH != camHeight)
        {
            _camOverlayBrush.Reset();
            _camOverlayBitmap.Reset();
            D2D1_BITMAP_PROPERTIES1 bp = D2D1::BitmapProperties1(
                D2D1_BITMAP_OPTIONS_NONE,
                D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED));
            if (SUCCEEDED(_d2dCtx->CreateBitmap(D2D1::SizeU(camWidth, camHeight), camBgra, camStride, &bp, &_camOverlayBitmap)))
            {
                _camOverlayW = camWidth;
                _camOverlayH = camHeight;
                _uploadedCamGen = camFrameGen;
            }
        }
        else if (camFrameGen == 0 || camFrameGen != _uploadedCamGen)
        {
            D2D1_RECT_U r{ 0, 0, camWidth, camHeight };
            _camOverlayBitmap->CopyFromMemory(&r, camBgra, camStride);
            _uploadedCamGen = camFrameGen;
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
    if (isNv12)
        ConvertBgraToNv12(src, mapped.RowPitch, outBuffer, _width, _height);
    else
        ConvertBgraToRgb32(src, mapped.RowPitch, outBuffer, outStride, _width, _height);

    _d3dContext->Unmap(_stagingTex.Get(), 0);

    if (isCacheable)
    {
        _cachedOutput.assign(outBuffer, outBuffer + outTotalSize);
        _cachedConfigVersion = cfg.version;
        _cachedMode = effectiveMode;
        _cachedW = _width;
        _cachedH = _height;
        _cachedNv12 = isNv12;
        _cachedClockSecKey = secKey;
        _cachedSourceGen = effSourceGen;
        _hasCachedOutput = true;
    }
    else
    {
        _hasCachedOutput = false;
    }

    return true;
}

void FrameCompositor::ConvertBgraToRgb32(const uint8_t* bgra, uint32_t bgraStride, uint8_t* rgb32, uint32_t outStride, uint32_t width, uint32_t height)
{
    uint32_t rowBytes = width * 4;
    if (bgraStride == outStride && outStride == rowBytes)
    {
        memcpy(rgb32, bgra, (size_t)rowBytes * height);
        return;
    }
    for (uint32_t y = 0; y < height; ++y)
    {
        memcpy(rgb32 + y * outStride, bgra + y * bgraStride, rowBytes);
    }
}

void FrameCompositor::ConvertBgraToNv12(const uint8_t* bgra, uint32_t bgraStride, uint8_t* nv12, uint32_t width, uint32_t height)
{
    uint8_t* yPlane = nv12;
    uint8_t* uvPlane = nv12 + (size_t)width * height;

    // Fast pure-SSE2 weights for 4 BGRA pixels -> 4 Y bytes
    // [B, G, R, A] -> [25, 129, 66, 0]
    const __m128i yCoeffs = _mm_set_epi16(0, 66, 129, 25, 0, 66, 129, 25);
    const __m128i bias128 = _mm_set1_epi32(128);
    const __m128i add16 = _mm_set1_epi16(16);
    const __m128i zero = _mm_setzero_si128();

    for (uint32_t j = 0; j < height; ++j)
    {
        const uint8_t* row = bgra + (size_t)j * bgraStride;
        uint8_t* yRow = yPlane + (size_t)j * width;

        uint32_t i = 0;
        for (; i + 8 <= width; i += 8)
        {
            __m128i p03 = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row + i * 4));
            __m128i p47 = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row + (i + 4) * 4));

            // Multiply [B, G, R, 0] with [25, 129, 66, 0] -> 32-bit partial sums [B*25+G*129, R*66] per pixel
            __m128i m01 = _mm_madd_epi16(_mm_unpacklo_epi8(p03, zero), yCoeffs); // [p0_lo, p0_hi, p1_lo, p1_hi]
            __m128i m23 = _mm_madd_epi16(_mm_unpackhi_epi8(p03, zero), yCoeffs); // [p2_lo, p2_hi, p3_lo, p3_hi]
            __m128i m45 = _mm_madd_epi16(_mm_unpacklo_epi8(p47, zero), yCoeffs);
            __m128i m67 = _mm_madd_epi16(_mm_unpackhi_epi8(p47, zero), yCoeffs);

            // Transpose pairs so even lanes hold lo parts and odd lanes hold hi parts
            __m128i lo03 = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(m01), _mm_castsi128_ps(m23), _MM_SHUFFLE(2, 0, 2, 0)));
            __m128i hi03 = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(m01), _mm_castsi128_ps(m23), _MM_SHUFFLE(3, 1, 3, 1)));
            __m128i lo47 = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(m45), _mm_castsi128_ps(m67), _MM_SHUFFLE(2, 0, 2, 0)));
            __m128i hi47 = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(m45), _mm_castsi128_ps(m67), _MM_SHUFFLE(3, 1, 3, 1)));

            __m128i sum03 = _mm_srai_epi32(_mm_add_epi32(_mm_add_epi32(lo03, hi03), bias128), 8);
            __m128i sum47 = _mm_srai_epi32(_mm_add_epi32(_mm_add_epi32(lo47, hi47), bias128), 8);

            __m128i y16 = _mm_add_epi16(_mm_packs_epi32(sum03, sum47), add16);
            __m128i y8 = _mm_packus_epi16(y16, y16);
            _mm_storel_epi64(reinterpret_cast<__m128i*>(yRow + i), y8);
        }
        for (; i < width; ++i)
        {
            int b = row[i * 4 + 0];
            int g = row[i * 4 + 1];
            int r = row[i * 4 + 2];
            yRow[i] = (uint8_t)std::clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16, 0, 255);
        }

        if ((j & 1) == 0 && j + 1 < height)
        {
            const uint8_t* row2 = bgra + (size_t)(j + 1) * bgraStride;
            uint8_t* uvRow = uvPlane + (size_t)(j >> 1) * width;
            // SSE2 4 chroma pairs (8 pixels wide) per iteration
            const __m128i uCoeffs = _mm_set_epi16(0, -38, -74, 112, 0, -38, -74, 112);  // [B, G, R, 0] -> U
            const __m128i vCoeffs = _mm_set_epi16(0, 112, -94, -18, 0, 112, -94, -18); // [B, G, R, 0] -> V

            uint32_t k = 0;
            for (; k + 8 <= width; k += 8)
            {
                __m128i r0a = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row + k * 4));
                __m128i r1a = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row2 + k * 4));
                __m128i r0b = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row + (k + 4) * 4));
                __m128i r1b = _mm_loadu_si128(reinterpret_cast<const __m128i*>(row2 + (k + 4) * 4));

                // Vertical 2-row average
                __m128i avgA = _mm_avg_epu8(r0a, r1a); // 4 pixels [p0, p1, p2, p3]
                __m128i avgB = _mm_avg_epu8(r0b, r1b); // 4 pixels [p4, p5, p6, p7]

                // Horizontal 2-pixel average: shift right by 4 bytes (1 pixel) and avg
                __m128i pairA = _mm_avg_epu8(avgA, _mm_srli_si128(avgA, 4)); // px 0=(0+1), px 2=(2+3)
                __m128i pairB = _mm_avg_epu8(avgB, _mm_srli_si128(avgB, 4)); // px 0=(4+5), px 2=(6+7)

                // Collect the 4 averaged BGRA pixels: [pairA[0], pairA[2], pairB[0], pairB[2]]
                __m128i px4 = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(pairA), _mm_castsi128_ps(pairB), _MM_SHUFFLE(2, 0, 2, 0)));

                __m128i lo16 = _mm_unpacklo_epi8(px4, zero);
                __m128i hi16 = _mm_unpackhi_epi8(px4, zero);

                __m128i u01 = _mm_madd_epi16(lo16, uCoeffs);
                __m128i u23 = _mm_madd_epi16(hi16, uCoeffs);
                __m128i v01 = _mm_madd_epi16(lo16, vCoeffs);
                __m128i v23 = _mm_madd_epi16(hi16, vCoeffs);

                __m128i uLo = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(u01), _mm_castsi128_ps(u23), _MM_SHUFFLE(2, 0, 2, 0)));
                __m128i uHi = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(u01), _mm_castsi128_ps(u23), _MM_SHUFFLE(3, 1, 3, 1)));
                __m128i vLo = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(v01), _mm_castsi128_ps(v23), _MM_SHUFFLE(2, 0, 2, 0)));
                __m128i vHi = _mm_castps_si128(_mm_shuffle_ps(_mm_castsi128_ps(v01), _mm_castsi128_ps(v23), _MM_SHUFFLE(3, 1, 3, 1)));

                __m128i uSum = _mm_add_epi32(_mm_srai_epi32(_mm_add_epi32(_mm_add_epi32(uLo, uHi), bias128), 8), _mm_set1_epi32(128));
                __m128i vSum = _mm_add_epi32(_mm_srai_epi32(_mm_add_epi32(_mm_add_epi32(vLo, vHi), bias128), 8), _mm_set1_epi32(128));

                // Interleave U and V into [U0, V0, U1, V1, U2, V2, U3, V3]
                __m128i uv16 = _mm_unpacklo_epi16(_mm_packs_epi32(uSum, uSum), _mm_packs_epi32(vSum, vSum));
                __m128i uv8 = _mm_packus_epi16(uv16, uv16);
                _mm_storel_epi64(reinterpret_cast<__m128i*>(uvRow + k), uv8);
            }
            for (; k + 1 < width; k += 2)
            {
                const uint8_t* a0 = row + k * 4;
                const uint8_t* a1 = row2 + k * 4;
                int b = (a0[0] + a0[4] + a1[0] + a1[4]) >> 2;
                int g = (a0[1] + a0[5] + a1[1] + a1[5]) >> 2;
                int r = (a0[2] + a0[6] + a1[2] + a1[6]) >> 2;
                uvRow[k + 0] = (uint8_t)std::clamp(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128, 0, 255);
                uvRow[k + 1] = (uint8_t)std::clamp(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128, 0, 255);
            }
        }
    }
}
