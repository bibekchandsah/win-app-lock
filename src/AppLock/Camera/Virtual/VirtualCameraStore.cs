using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace AppLock.Camera.Virtual;

/// <summary>
/// Manages the shared virtual camera store (%ProgramData%\AppLock\Camera\store),
/// atomic config.json updates, and safe picture/video import pipelines.
/// </summary>
public sealed class VirtualCameraStore
{
    public static readonly string[] SupportedImageExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".heic", ".heif"];
    public static readonly string[] SupportedVideoExtensions = [".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".m4v"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string StoreDirectory { get; }
    public string MediaDirectory { get; }
    public string LibraryFilePath { get; }
    public string CamerasFilePath { get; }
    public string AppearanceFilePath { get; }

    /// <summary>Camera whose config/status/state files this store reads and writes. Empty = built-in camera.</summary>
    public string ActiveCameraId { get; set; } = string.Empty;

    public VirtualCameraStore()
    {
        string programDataStore = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AppLock", "Camera", "store");

        StoreDirectory = EnsureWritableStoreDir(programDataStore)
            ? programDataStore
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "Camera", "store");

        MediaDirectory = Path.Combine(StoreDirectory, "media");
        LibraryFilePath = Path.Combine(StoreDirectory, "library.json");
        CamerasFilePath = Path.Combine(StoreDirectory, "cameras.json");
        AppearanceFilePath = Path.Combine(StoreDirectory, "appearance.json");

        Directory.CreateDirectory(StoreDirectory);
        Directory.CreateDirectory(MediaDirectory);
    }

    private static bool EnsureWritableStoreDir(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".write_probe_{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Folder that holds one camera's config.json / status.json / state.json.</summary>
    public string CameraDirectory(string? cameraId)
    {
        if (string.IsNullOrEmpty(cameraId)) return StoreDirectory;
        return Path.Combine(StoreDirectory, "cameras", cameraId);
    }

    public string ConfigFilePathFor(string? cameraId) => Path.Combine(CameraDirectory(cameraId), "config.json");
    public string StatusFilePathFor(string? cameraId) => Path.Combine(CameraDirectory(cameraId), "status.json");
    public string StateFilePathFor(string? cameraId) => Path.Combine(CameraDirectory(cameraId), "state.json");

    private static void AtomicWrite(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>All virtual cameras the user created. The built-in camera is always first.</summary>
    public List<VirtualCameraDevice> LoadCameras()
    {
        var list = new List<VirtualCameraDevice>();
        try
        {
            if (File.Exists(CamerasFilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<VirtualCameraDevice>>(File.ReadAllText(CamerasFilePath), JsonOpts);
                if (loaded != null) list.AddRange(loaded.Where(c => !string.IsNullOrEmpty(c.Name)));
            }
        }
        catch { }

        if (!list.Any(c => c.IsDefault))
            list.Insert(0, new VirtualCameraDevice());

        return list.OrderByDescending(c => c.IsDefault).ToList();
    }

    /// <summary>True when camera names keep the "(Windows Virtual Camera)" part Windows adds.</summary>
    public bool LoadShowVirtualCameraSuffix()
    {
        try
        {
            if (!File.Exists(AppearanceFilePath)) return true;
            using var doc = JsonDocument.Parse(File.ReadAllText(AppearanceFilePath));
            if (doc.RootElement.TryGetProperty("showWindowsVirtualCameraSuffix", out var v) &&
                (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                return v.GetBoolean();
        }
        catch { }
        return true;
    }

    public void SaveShowVirtualCameraSuffix(bool value)
    {
        try
        {
            Directory.CreateDirectory(StoreDirectory);
            AtomicWrite(AppearanceFilePath,
                JsonSerializer.Serialize(new { showWindowsVirtualCameraSuffix = value }, JsonOpts));
        }
        catch { }
    }

    public void SaveCameras(IEnumerable<VirtualCameraDevice> cameras)
    {
        Directory.CreateDirectory(StoreDirectory);
        AtomicWrite(CamerasFilePath, JsonSerializer.Serialize(cameras.ToList(), JsonOpts));
    }

    public VirtualCameraState LoadState(string? cameraId = null)
    {
        cameraId ??= ActiveCameraId;

        var state = new VirtualCameraState();
        VirtualCameraState? legacy = null;

        // Shared media library (older builds kept the whole state in this file).
        try
        {
            if (File.Exists(LibraryFilePath))
            {
                legacy = JsonSerializer.Deserialize<VirtualCameraState>(File.ReadAllText(LibraryFilePath), JsonOpts);
                if (legacy?.MediaItems != null) state.MediaItems = legacy.MediaItems;
            }
        }
        catch { }

        string statePath = StateFilePathFor(cameraId);
        try
        {
            if (File.Exists(statePath))
            {
                var cam = JsonSerializer.Deserialize<VirtualCameraState>(File.ReadAllText(statePath), JsonOpts);
                if (cam != null)
                {
                    cam.MediaItems = state.MediaItems;
                    return cam;
                }
            }
            else if (string.IsNullOrEmpty(cameraId) && legacy != null)
            {
                // First run after the multi-camera change: keep the existing settings.
                legacy.MediaItems = state.MediaItems;
                SaveState(legacy, cameraId);
                return legacy;
            }
        }
        catch { }

        return state;
    }

    public void SaveState(VirtualCameraState state, string? cameraId = null)
    {
        cameraId ??= ActiveCameraId;
        Directory.CreateDirectory(StoreDirectory);

        // Shared media list, one copy for every camera. A brand-new camera starts with an
        // empty list, so never let that overwrite the real library.
        if (state.MediaItems.Count > 0 || !File.Exists(LibraryFilePath))
        {
            var library = JsonSerializer.SerializeToNode(new { mediaItems = state.MediaItems }, JsonOpts);
            AtomicWrite(LibraryFilePath, library?.ToJsonString(JsonOpts) ?? "{}");
        }

        // Per-camera settings. The media list must not be written a second time.
        Directory.CreateDirectory(CameraDirectory(cameraId));
        var node = JsonSerializer.SerializeToNode(state, JsonOpts)?.AsObject();
        node?.Remove("mediaItems");
        AtomicWrite(StateFilePathFor(cameraId), node?.ToJsonString(JsonOpts) ?? "{}");
    }

    public long GetUsedBytes()
    {
        try
        {
            if (!Directory.Exists(MediaDirectory)) return 0;
            return new DirectoryInfo(MediaDirectory)
                .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Sum(f => f.Length);
        }
        catch { return 0; }
    }

    public VirtualCameraRuntimeStatus ReadRuntimeStatus(string? cameraId = null)
    {
        try
        {
            string statusPath = StatusFilePathFor(cameraId ?? ActiveCameraId);
            if (!File.Exists(statusPath)) return new VirtualCameraRuntimeStatus();
            using var fs = new FileStream(statusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            var json = sr.ReadToEnd();
            return JsonSerializer.Deserialize<VirtualCameraRuntimeStatus>(json, JsonOpts) ?? new VirtualCameraRuntimeStatus();
        }
        catch
        {
            return new VirtualCameraRuntimeStatus();
        }
    }

    /// <summary>
    /// Writes config.json atomically for the native C++ FrameServer COM source.
    /// </summary>
    public void WriteNativeConfig(
        VirtualCameraState state,
        string physicalCameraDeviceId,
        bool flipH,
        bool flipV,
        int rotateDeg,
        double zoom,
        double panX,
        double panY,
        double brightness,
        double contrast,
        double saturation)
    {
        Directory.CreateDirectory(StoreDirectory);
        Directory.CreateDirectory(CameraDirectory(ActiveCameraId));

        var activeMedia = state.FindMedia(state.ActiveMediaId);
        var fallbackPic = state.FindMedia(state.FallbackPictureId);

        var payload = new
        {
            sourceMode = state.SourceMode switch
            {
                VirtualCameraSourceMode.Camera => "camera",
                VirtualCameraSourceMode.Picture => "picture",
                VirtualCameraSourceMode.Video => "video",
                _ => "color"
            },
            activeMediaId = state.ActiveMediaId,
            activeMediaFile = activeMedia?.StoreFileName ?? string.Empty,
            fallbackPictureId = state.FallbackPictureId,
            fallbackPictureFile = fallbackPic?.StoreFileName ?? string.Empty,
            colorHex = state.ColorHex,
            privacyBlurCamera = state.PrivacyBlurCamera,
            fitMode = state.FitMode switch
            {
                MediaFitMode.Fill => "fill",
                MediaFitMode.Stretch => "stretch",
                MediaFitMode.Center => "center",
                _ => "fit"
            },
            backgroundColorHex = state.BackgroundColorHex,
            videoLoop = state.VideoLoop,
            videoEndBehavior = state.VideoEndBehavior switch
            {
                VideoEndBehavior.SwitchToCamera => "camera",
                VideoEndBehavior.SwitchToPicture => "picture",
                _ => "hold"
            },
            startFromBeginning = state.StartFromBeginning,
            videoPaused = state.VideoPaused,
            videoRestartNonce = state.VideoRestartNonce,
            videoSeekSeconds = state.VideoSeekSeconds,
            videoSeekNonce = state.VideoSeekNonce,
            playbackSpeed = Math.Clamp(state.PlaybackSpeed, 0.5, 2.0),
            crossfadeEnabled = state.CrossfadeEnabled,
            transitionMs = Math.Clamp(state.TransitionMs, 0, 500),
            outputWidth = Math.Clamp(state.OutputWidth, 320, 1920),
            outputHeight = Math.Clamp(state.OutputHeight, 240, 1080),
            outputFps = Math.Clamp(state.OutputFps, 15, 60),
            mirrorWatermarksWithVideo = state.MirrorWatermarksWithVideo,
            physicalCameraDeviceId = physicalCameraDeviceId ?? string.Empty,
            flipH,
            flipV,
            rotateDeg,
            zoom = Math.Clamp(zoom, 1.0, 4.0),
            panX = Math.Clamp(panX, -1.0, 1.0),
            panY = Math.Clamp(panY, -1.0, 1.0),
            brightness = Math.Clamp(brightness, -1.0, 1.0),
            contrast = Math.Clamp(contrast, -1.0, 1.0),
            saturation = Math.Clamp(saturation, -1.0, 1.0),
            fallbackOnMissing = state.FallbackToCameraOnMissing ? "camera" : "color",
            layers = state.Layers.Take(10).Select((l, idx) => new
            {
                id = l.Id,
                name = l.Name,
                type = l.Type switch
                {
                    WatermarkLayerType.Image => "image",
                    WatermarkLayerType.DateTime => "datetime",
                    WatermarkLayerType.Camera => "camera",
                    _ => "text"
                },
                visible = l.Visible,
                zOrder = idx,
                anchor = l.Anchor,
                xPercent = l.XPercent,
                yPercent = l.YPercent,
                scalePercent = l.ScalePercent,
                rotationDeg = l.RotationDeg,
                opacity = l.Opacity,
                applyCamera = l.ApplyCamera,
                applyPicture = l.ApplyPicture,
                applyVideo = l.ApplyVideo,
                applyColor = l.ApplyColor,
                text = l.Text,
                fontFamily = l.FontFamily,
                fontSize = l.FontSize,
                bold = l.Bold,
                italic = l.Italic,
                colorHex = l.ColorHex,
                outlineColorHex = l.OutlineColorHex,
                outlineWidth = l.OutlineWidth,
                shadowEnabled = l.ShadowEnabled,
                pillEnabled = l.PillEnabled,
                pillColorHex = l.PillColorHex,
                pillOpacity = l.PillOpacity,
                pillPadding = l.PillPadding,
                pillCornerRadius = l.PillCornerRadius,
                alignment = l.Alignment,
                dateTimeFormat = l.DateTimeFormat,
                use24Hour = l.Use24Hour,
                mediaFile = l.MediaFile,
                imageFlipH = l.ImageFlipH
            }).ToArray()
        };

        string configPath = ConfigFilePathFor(ActiveCameraId);
        AtomicWrite(configPath, JsonSerializer.Serialize(payload, JsonOpts));
    }

    public async Task<VirtualCameraMediaItem> ImportPictureAsync(
        string sourcePath,
        string backgroundColorHex,
        long capBytes,
        bool isWatermarkAsset = false)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Selected image file was not found.", sourcePath);

        if (GetUsedBytes() >= capBytes)
            throw new InvalidOperationException("Media library storage cap reached. Delete unused copies to import more.");

        var file = await StorageFile.GetFileFromPathAsync(sourcePath);
        using var inStream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(inStream);

        uint srcW = decoder.PixelWidth;
        uint srcH = decoder.PixelHeight;
        if (srcW == 0 || srcH == 0)
            throw new InvalidOperationException("Invalid image dimensions.");
        if ((ulong)srcW * srcH > 50_000_000UL)
            throw new InvalidOperationException("Image exceeds the 50 megapixel limit.");

        uint outW = srcW;
        uint outH = srcH;
        const uint maxLongEdge = 3840;
        if (Math.Max(srcW, srcH) > maxLongEdge)
        {
            double scale = (double)maxLongEdge / Math.Max(srcW, srcH);
            outW = Math.Max(1, (uint)Math.Round(srcW * scale));
            outH = Math.Max(1, (uint)Math.Round(srcH * scale));
        }

        var transform = new BitmapTransform
        {
            ScaledWidth = outW,
            ScaledHeight = outH,
            InterpolationMode = BitmapInterpolationMode.Fant
        };

        var pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);

        byte[] pixels = pixelData.DetachPixelData();

        // Oriented dimensions may swap when EXIF rotation is 90/270; recompute from pixel buffer if needed
        if (pixels.Length == (int)(outH * outW * 4))
        {
            // ok
        }
        else if (pixels.Length > 0 && pixels.Length % 4 == 0)
        {
            (outW, outH) = (outH, outW);
        }

        // Flatten transparency onto background color for background pictures (preserve alpha for watermark logos)
        if (!isWatermarkAsset)
        {
            var (bgR, bgG, bgB) = ParseHexRgb(backgroundColorHex);
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                if (a < 255)
                {
                    int invA = 255 - a;
                    pixels[i + 0] = (byte)Math.Clamp(pixels[i + 0] + (bgB * invA + 127) / 255, 0, 255);
                    pixels[i + 1] = (byte)Math.Clamp(pixels[i + 1] + (bgG * invA + 127) / 255, 0, 255);
                    pixels[i + 2] = (byte)Math.Clamp(pixels[i + 2] + (bgR * invA + 127) / 255, 0, 255);
                    pixels[i + 3] = 255;
                }
            }
        }

        string id = Guid.NewGuid().ToString("N")[..12];
        string fileName = $"{id}.png";
        string destPath = Path.Combine(MediaDirectory, fileName);

        var outStorage = await (await StorageFolder.GetFolderFromPathAsync(MediaDirectory))
            .CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
        using (var outStream = await outStorage.OpenAsync(FileAccessMode.ReadWrite))
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                isWatermarkAsset ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Ignore,
                outW,
                outH,
                96, 96,
                pixels);
            await encoder.FlushAsync();
        }

        var fi = new FileInfo(destPath);
        return new VirtualCameraMediaItem
        {
            Id = id,
            Name = Path.GetFileNameWithoutExtension(sourcePath),
            IsVideo = false,
            IsWatermarkAsset = isWatermarkAsset,
            OriginalPath = sourcePath,
            StoreFileName = fileName,
            Width = (int)outW,
            Height = (int)outH,
            FileSizeBytes = fi.Exists ? fi.Length : 0
        };
    }

    public async Task<VirtualCameraMediaItem> ImportVideoAsync(
        string sourcePath,
        int maxFps,
        long capBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Selected video file was not found.", sourcePath);

        var srcInfo = new FileInfo(sourcePath);
        if (srcInfo.Length > 4L * 1024 * 1024 * 1024)
            throw new InvalidOperationException("Video file exceeds the 4 GB limit.");

        if (GetUsedBytes() >= capBytes)
            throw new InvalidOperationException("Media library storage cap reached. Delete unused copies to import more.");

        var srcStorage = await StorageFile.GetFileFromPathAsync(sourcePath);
        var props = await srcStorage.Properties.GetVideoPropertiesAsync();
        if (props.Duration > TimeSpan.FromHours(2))
            throw new InvalidOperationException("Video duration exceeds the 2 hour limit.");

        string id = Guid.NewGuid().ToString("N")[..12];
        string fileName = $"{id}.mp4";
        string destPath = Path.Combine(MediaDirectory, fileName);

        var mediaFolder = await StorageFolder.GetFolderFromPathAsync(MediaDirectory);
        var dstStorage = await mediaFolder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);

        try
        {
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null; // Audio is not part of a camera
            if (profile.Video != null)
            {
                uint srcW = props.Width > 0 ? props.Width : 1280;
                uint srcH = props.Height > 0 ? props.Height : 720;
                if (srcW <= 1920 && srcH <= 1080)
                {
                    profile.Video.Width = (srcW % 2 == 0) ? srcW : srcW - 1;
                    profile.Video.Height = (srcH % 2 == 0) ? srcH : srcH - 1;
                }
                profile.Video.FrameRate.Numerator = (uint)Math.Clamp(maxFps, 15, 60);
                profile.Video.FrameRate.Denominator = 1;
            }

            var transcoder = new MediaTranscoder
            {
                HardwareAccelerationEnabled = true,
                VideoProcessingAlgorithm = MediaVideoProcessingAlgorithm.Default
            };

            var prep = await transcoder.PrepareFileTranscodeAsync(srcStorage, dstStorage, profile);
            if (!prep.CanTranscode)
                throw new InvalidOperationException($"Windows cannot transcode this video ({prep.FailureReason}).");

            var op = prep.TranscodeAsync();
            op.Progress = (_, pct) => progress?.Report(pct);
            using var reg = ct.Register(() => op.Cancel());
            await op;

            ct.ThrowIfCancellationRequested();

            var fi = new FileInfo(destPath);
            if (GetUsedBytes() > capBytes)
            {
                TryDeleteFile(destPath);
                throw new InvalidOperationException("Imported video exceeds the media library storage cap.");
            }

            var vidItem = new VirtualCameraMediaItem
            {
                Id = id,
                Name = Path.GetFileNameWithoutExtension(sourcePath),
                IsVideo = true,
                OriginalPath = sourcePath,
                StoreFileName = fileName,
                Width = (int)(profile.Video?.Width ?? props.Width),
                Height = (int)(profile.Video?.Height ?? props.Height),
                DurationSeconds = props.Duration.TotalSeconds,
                FileSizeBytes = fi.Exists ? fi.Length : 0
            };
            await EnsureVideoThumbnailAsync(vidItem);
            return vidItem;
        }
        catch
        {
            TryDeleteFile(destPath);
            throw;
        }
    }

    public string ThumbsDirectory => Path.Combine(StoreDirectory, "thumbs");

    public async Task<bool> EnsureVideoThumbnailAsync(VirtualCameraMediaItem item)
    {
        if (!item.IsVideo || string.IsNullOrEmpty(item.Id)) return false;
        string thumbPath = item.VideoThumbFilePath;
        if (File.Exists(thumbPath)) return true;
        string videoPath = item.StoreFilePath;
        if (string.IsNullOrEmpty(videoPath) || !File.Exists(videoPath)) return false;

        try
        {
            Directory.CreateDirectory(ThumbsDirectory);
            var sf = await StorageFile.GetFileFromPathAsync(videoPath);
            using var thumb = await sf.GetThumbnailAsync(
                Windows.Storage.FileProperties.ThumbnailMode.VideosView,
                320,
                Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);
            if (thumb == null || thumb.Size == 0) return false;

            using var inStream = thumb.AsStreamForRead();
            using var outStream = File.Create(thumbPath);
            await inStream.CopyToAsync(outStream);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void DeleteMediaFile(VirtualCameraMediaItem item)
    {
        if (!string.IsNullOrEmpty(item.StoreFileName))
            TryDeleteFile(Path.Combine(MediaDirectory, item.StoreFileName));
        if (!string.IsNullOrEmpty(item.VideoThumbFilePath))
            TryDeleteFile(item.VideoThumbFilePath);
    }

    public void DeleteAllMediaCopies(VirtualCameraState state)
    {
        if (Directory.Exists(MediaDirectory))
        {
            foreach (var f in Directory.EnumerateFiles(MediaDirectory))
                TryDeleteFile(f);
        }
        if (Directory.Exists(ThumbsDirectory))
        {
            foreach (var f in Directory.EnumerateFiles(ThumbsDirectory))
                TryDeleteFile(f);
        }
        state.MediaItems.Clear();
        state.ActiveMediaId = string.Empty;
        state.FallbackPictureId = string.Empty;
        SaveState(state);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static (byte R, byte G, byte B) ParseHexRgb(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (0, 0, 0);
        string s = hex.TrimStart('#');
        if (s.Length == 8) s = s[2..];
        if (s.Length == 6 &&
            byte.TryParse(s[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }
        return (0, 0, 0);
    }
}
