using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace AppLock.Camera.Virtual;

public enum VirtualCameraSourceMode
{
    Camera = 0,
    Picture = 1,
    Video = 2,
    Color = 3
}

public enum MediaFitMode
{
    Fit = 0,
    Fill = 1,
    Stretch = 2,
    Center = 3
}

public enum VideoEndBehavior
{
    HoldLastFrame = 0,
    SwitchToCamera = 1,
    SwitchToPicture = 2
}

public enum WatermarkLayerType
{
    Text = 0,
    Image = 1,
    DateTime = 2,
    Camera = 3
}

public sealed class VirtualCameraMediaItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Media";
    public bool IsVideo { get; set; }
    public bool IsWatermarkAsset { get; set; }
    public string OriginalPath { get; set; } = string.Empty;
    public string StoreFileName { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public double DurationSeconds { get; set; }
    public long FileSizeBytes { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public string TypeBadge => IsVideo ? "Video" : "Picture";

    [JsonIgnore]
    public string StoreFilePath => string.IsNullOrEmpty(StoreFileName)
        ? string.Empty
        : System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AppLock", "Camera", "store", "media", StoreFileName);

    [JsonIgnore]
    public string VideoThumbFilePath => IsVideo && !string.IsNullOrEmpty(Id)
        ? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AppLock", "Camera", "store", "thumbs", $"{Id}.jpg")
        : string.Empty;

    [JsonIgnore]
    public string ThumbnailPath => IsVideo ? VideoThumbFilePath : StoreFilePath;

    [JsonIgnore]
    public Microsoft.UI.Xaml.Visibility PictureThumbVisibility =>
        !string.IsNullOrEmpty(ThumbnailPath) && System.IO.File.Exists(ThumbnailPath)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    [JsonIgnore]
    public Microsoft.UI.Xaml.Visibility VideoIconVisibility =>
        IsVideo && (string.IsNullOrEmpty(VideoThumbFilePath) || !System.IO.File.Exists(VideoThumbFilePath))
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    [JsonIgnore]
    public Microsoft.UI.Xaml.Visibility VideoBadgeVisibility =>
        IsVideo ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [JsonIgnore]
    public string SizeLabel
    {
        get
        {
            double mb = FileSizeBytes / (1024.0 * 1024.0);
            string size = mb >= 1.0 ? $"{mb:0.1} MB" : $"{Math.Max(1, FileSizeBytes / 1024)} KB";
            if (IsVideo && DurationSeconds > 0)
            {
                var ts = TimeSpan.FromSeconds(DurationSeconds);
                return $"{ts:m\\:ss} · {size}";
            }
            return Width > 0 && Height > 0 ? $"{Width}×{Height} · {size}" : size;
        }
    }
}

public sealed class WatermarkLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Text Layer";
    public WatermarkLayerType Type { get; set; } = WatermarkLayerType.Text;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; } = false;
    public int ZOrder { get; set; } = 0;

    /// <summary>0..8 (TopLeft..BottomRight)</summary>
    public int Anchor { get; set; } = 0; // TopLeft
    public double XPercent { get; set; } = 4.0;
    public double YPercent { get; set; } = 5.0;
    public double ScalePercent { get; set; } = 8.0;
    public double RotationDeg { get; set; } = 0.0;
    public double Opacity { get; set; } = 1.0;

    public bool ApplyCamera { get; set; } = true;
    public bool ApplyPicture { get; set; } = true;
    public bool ApplyVideo { get; set; } = true;
    public bool ApplyColor { get; set; } = true;

    // Text & DateTime properties
    public string Text { get; set; } = "{computer}";
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 28.0;
    public bool Bold { get; set; } = false;
    public bool Italic { get; set; } = false;
    public string ColorHex { get; set; } = "#FFFFFFFF";
    public string OutlineColorHex { get; set; } = "#FF000000";
    public double OutlineWidth { get; set; } = 0.0;
    public bool ShadowEnabled { get; set; } = true;
    public bool PillEnabled { get; set; } = true;
    public string PillColorHex { get; set; } = "#FF27293D";
    public double PillOpacity { get; set; } = 0.72;
    public double PillPadding { get; set; } = 10.0;
    public double PillCornerRadius { get; set; } = 8.0;
    public int Alignment { get; set; } = 0; // 0=Left, 1=Center, 2=Right
    public string DateTimeFormat { get; set; } = "HH:mm:ss";
    public bool Use24Hour { get; set; } = true;

    // Image / logo properties
    public string MediaFile { get; set; } = string.Empty;
    public bool ImageFlipH { get; set; } = false;

    public WatermarkLayer Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid().ToString("N")[..10] : Id,
        Name = Name,
        Type = Type,
        Visible = Visible,
        Locked = Locked,
        ZOrder = ZOrder,
        Anchor = Anchor,
        XPercent = XPercent,
        YPercent = YPercent,
        ScalePercent = ScalePercent,
        RotationDeg = RotationDeg,
        Opacity = Opacity,
        ApplyCamera = ApplyCamera,
        ApplyPicture = ApplyPicture,
        ApplyVideo = ApplyVideo,
        ApplyColor = ApplyColor,
        Text = Text,
        FontFamily = FontFamily,
        FontSize = FontSize,
        Bold = Bold,
        Italic = Italic,
        ColorHex = ColorHex,
        OutlineColorHex = OutlineColorHex,
        OutlineWidth = OutlineWidth,
        ShadowEnabled = ShadowEnabled,
        PillEnabled = PillEnabled,
        PillColorHex = PillColorHex,
        PillOpacity = PillOpacity,
        PillPadding = PillPadding,
        PillCornerRadius = PillCornerRadius,
        Alignment = Alignment,
        DateTimeFormat = DateTimeFormat,
        Use24Hour = Use24Hour,
        MediaFile = MediaFile,
        ImageFlipH = ImageFlipH
    };
}

public static class WatermarkPresets
{
    public static WatermarkLayer CreateNameTag(string text = "Bibek · {computer}") => new()
    {
        Name = "Name tag (bottom-left)",
        Type = WatermarkLayerType.Text,
        Anchor = 0,
        XPercent = 4.0,
        YPercent = 88.0,
        Text = text,
        FontFamily = "Segoe UI",
        FontSize = 24,
        Bold = true,
        PillEnabled = true,
        PillColorHex = "#FF27293D",
        PillOpacity = 0.78,
        PillCornerRadius = 8
    };

    public static WatermarkLayer CreateTimestamp() => new()
    {
        Name = "Date & Time (top-left)",
        Type = WatermarkLayerType.Text,
        Anchor = 0,
        XPercent = 4.0,
        YPercent = 4.0,
        Text = "{date} {time}",
        DateTimeFormat = "{date} {time}",
        Use24Hour = true,
        FontFamily = "Segoe UI",
        FontSize = 22,
        PillEnabled = true,
        PillColorHex = "#FF27293D",
        PillOpacity = 0.72,
        PillCornerRadius = 6
    };

    public static WatermarkLayer CreateBeRightBack() => new()
    {
        Name = "Be right back caption",
        Type = WatermarkLayerType.Text,
        Anchor = 0,
        XPercent = 38.0,
        YPercent = 44.0,
        Text = "Be right back",
        FontFamily = "Segoe UI",
        FontSize = 40,
        Bold = true,
        Alignment = 0,
        PillEnabled = true,
        PillColorHex = "#FF27293D",
        PillOpacity = 0.82,
        PillPadding = 16,
        PillCornerRadius = 12
    };

    public static WatermarkLayer CreateLogoCorner(string storeFile) => new()
    {
        Name = "Logo (top-right)",
        Type = WatermarkLayerType.Image,
        Anchor = 0,
        XPercent = 82.0,
        YPercent = 4.0,
        ScalePercent = 12.0,
        Opacity = 0.90,
        MediaFile = storeFile
    };

    public static WatermarkLayer CreateCameraOverlay() => new()
    {
        Name = "Camera (PiP)",
        Type = WatermarkLayerType.Camera,
        Text = string.Empty,
        Anchor = 0,
        XPercent = 72.0,
        YPercent = 66.0,
        ScalePercent = 24.0,
        Opacity = 1.0,
        ApplyCamera = false,
        ApplyPicture = true,
        ApplyVideo = true,
        ApplyColor = true,
        PillCornerRadius = 10
    };
}

/// <summary>
/// One virtual camera the user created. Windows identifies a camera by its source CLSID,
/// so every camera has its own CLSID and its own settings folder.
/// </summary>
public sealed class VirtualCameraDevice
{
    public const string DefaultClsid = "{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}";

    public string Id { get; set; } = string.Empty;      // empty = the built-in AppLock Camera
    public string Name { get; set; } = "AppLock Camera";
    public string Clsid { get; set; } = DefaultClsid;

    [JsonIgnore]
    public bool IsDefault => string.IsNullOrEmpty(Id);
}

public sealed class VirtualCameraState
{
    public VirtualCameraSourceMode SourceMode { get; set; } = VirtualCameraSourceMode.Camera;
    public string ActiveMediaId { get; set; } = string.Empty;
    public string FallbackPictureId { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#FF1A1B26";
    public bool PrivacyBlurCamera { get; set; } = false;

    public MediaFitMode FitMode { get; set; } = MediaFitMode.Fit;
    public string BackgroundColorHex { get; set; } = "#FF000000";

    public bool VideoLoop { get; set; } = true;
    public VideoEndBehavior VideoEndBehavior { get; set; } = VideoEndBehavior.HoldLastFrame;
    public bool StartFromBeginning { get; set; } = true;
    public bool VideoPaused { get; set; } = false;
    public int VideoRestartNonce { get; set; } = 0;
    public double VideoSeekSeconds { get; set; } = 0.0;
    public int VideoSeekNonce { get; set; } = 0;
    public double PlaybackSpeed { get; set; } = 1.0;

    public bool CrossfadeEnabled { get; set; } = true;
    public int TransitionMs { get; set; } = 300;

    public int OutputWidth { get; set; } = 1280;
    public int OutputHeight { get; set; } = 720;
    public int OutputFps { get; set; } = 30;

    public bool MirrorWatermarksWithVideo { get; set; } = false;
    public bool FlipHorizontal { get; set; } = false;
    public bool FlipVertical { get; set; } = false;
    public bool FallbackToCameraOnMissing { get; set; } = false;
    public long LibraryCapBytes { get; set; } = 2L * 1024 * 1024 * 1024; // 2 GB

    public List<VirtualCameraMediaItem> MediaItems { get; set; } = new();
    public List<WatermarkLayer> Layers { get; set; } = new();

    public VirtualCameraMediaItem? FindMedia(string id) =>
        string.IsNullOrEmpty(id) ? null : MediaItems.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
}

public sealed class VirtualCameraRuntimeStatus
{
    public bool Active { get; set; }
    public string SourceMode { get; set; } = "Color";
    public string MediaName { get; set; } = string.Empty;
    public double VideoPositionSeconds { get; set; } = 0.0;
    public int Pid { get; set; }
}
