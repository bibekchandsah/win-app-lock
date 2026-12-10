#pragma once
#include "Common.h"

enum class SourceMode
{
    Camera = 0,
    Picture = 1,
    Video = 2,
    Color = 3
};

enum class FitMode
{
    Fit = 0,
    Fill = 1,
    Stretch = 2,
    Center = 3
};

enum class VideoEndBehavior
{
    HoldLastFrame = 0,
    SwitchToCamera = 1,
    SwitchToPicture = 2
};

enum class LayerType
{
    Text = 0,
    Image = 1,
    DateTime = 2,
    Camera = 3
};

enum class FallbackOnMissing
{
    Camera = 0,
    Color = 1
};

struct WatermarkLayerConfig
{
    std::string id;
    std::string name;
    LayerType type = LayerType::Text;
    bool visible = true;
    int zOrder = 0;

    // Anchor: 0..8 (TopLeft, TopCenter, TopRight, MiddleLeft, Center, MiddleRight, BottomLeft, BottomCenter, BottomRight)
    int anchor = 6;
    float xPercent = 5.0f;
    float yPercent = 5.0f;
    float scalePercent = 5.0f; // relative to frame height for text/image
    float rotationDeg = 0.0f;
    float opacity = 1.0f;

    bool applyCamera = true;
    bool applyPicture = true;
    bool applyVideo = true;
    bool applyColor = true;

    // Text / DateTime
    std::wstring text;
    std::wstring fontFamily = L"Segoe UI";
    float fontSize = 28.0f;
    bool bold = false;
    bool italic = false;
    uint32_t colorArgb = 0xFFFFFFFFu;
    uint32_t outlineColorArgb = 0xFF000000u;
    float outlineWidth = 0.0f;
    bool shadowEnabled = true;
    bool pillEnabled = false;
    uint32_t pillColorArgb = 0xAA000000u;
    float pillOpacity = 0.65f;
    float pillPadding = 8.0f;
    float pillCornerRadius = 6.0f;
    int alignment = 0; // 0=left, 1=center, 2=right
    std::wstring dateTimeFormat = L"HH:mm:ss";
    bool use24Hour = true;

    // Image
    std::string mediaId;
    bool imageFlipH = false;

    bool AppliesTo(SourceMode mode) const
    {
        switch (mode)
        {
        case SourceMode::Camera: return applyCamera;
        case SourceMode::Picture: return applyPicture;
        case SourceMode::Video: return applyVideo;
        case SourceMode::Color: return applyColor;
        }
        return true;
    }
};

struct VirtualCamConfig
{
    uint64_t version = 0;
    SourceMode sourceMode = SourceMode::Color;
    std::string activeMediaId;
    std::string activeMediaFile; // validated relative file inside store\media\ e.g. "abc.png" or "abc.mp4"
    std::string fallbackPictureId;
    std::string fallbackPictureFile;
    uint32_t colorArgb = 0xFF1A1B26u;
    bool privacyBlurCamera = false;

    FitMode fitMode = FitMode::Fit;
    uint32_t backgroundColorArgb = 0xFF000000u;

    bool videoLoop = true;
    VideoEndBehavior videoEndBehavior = VideoEndBehavior::HoldLastFrame;
    bool startFromBeginning = true;
    bool videoPaused = false;
    uint64_t videoRestartNonce = 0;
    double videoSeekSeconds = 0.0;
    uint64_t videoSeekNonce = 0;
    float playbackSpeed = 1.0f;

    bool crossfadeEnabled = true;
    int transitionMs = 300;

    uint32_t outputWidth = 1280;
    uint32_t outputHeight = 720;
    uint32_t outputFps = 30;

    bool mirrorWatermarksWithVideo = false;
    std::wstring physicalCameraDeviceId;
    bool flipH = false;
    bool flipV = false;
    int rotateDeg = 0;
    float zoom = 1.0f;
    float panX = 0.0f;
    float panY = 0.0f;
    float brightness = 0.0f; // -1..1
    float contrast = 0.0f;   // -1..1
    float saturation = 0.0f; // -1..1

    FallbackOnMissing fallbackOnMissing = FallbackOnMissing::Color;
    std::vector<WatermarkLayerConfig> layers;
};

// cameraDir = folder that holds this camera's config.json / status.json (empty = default camera).
// The media library stays shared in the base store folder for every camera.
bool LoadVirtualCamConfig(VirtualCamConfig& outConfig, uint64_t& lastWriteTick, const std::wstring& cameraDir = L"");
std::wstring ResolveMediaPathInStore(const std::string& mediaFile);
void WriteRuntimeStatus(bool active, const std::string& sourceMode, const std::string& mediaName, double videoPosSeconds = 0.0, const std::wstring& cameraDir = L"");
