using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace AppLock.Camera;

public sealed record RemoteCameraCaptureResult(bool Ok, string Message, byte[]? Jpeg = null);

/// <summary>
/// Takes one photo from the first usable camera for a remote capture command. It first asks for
/// exclusive control and uses the low-lag photo capture that the Camera page uses. If another app
/// already holds the camera, it falls back to shared read-only mode and copies one frame instead.
/// The frame is resized and compressed to a small JPEG so it can travel encrypted through Sync.
/// </summary>
public sealed class RemoteCameraCaptureService
{
    private const int MaxWidth = 960;
    private const int MaxHeight = 720;
    private const float JpegQuality = 0.72f;

    public async Task<RemoteCameraCaptureResult> CaptureAsync(CancellationToken ct = default)
    {
        try
        {
            var cameras = await new CameraEnumerator().EnumerateAsync();
            var camera = cameras.FirstOrDefault(item =>
                item.IsEnabled && !string.IsNullOrWhiteSpace(item.Id) && !LooksLikeInfrared(item.Name));

            if (camera is null) return new RemoteCameraCaptureResult(false, "This PC has no camera turned on.");

            // Exclusive control gives the normal photo capture path.
            var exclusive = await OpenAsync(camera.Id, MediaCaptureSharingMode.ExclusiveControl);
            if (exclusive is not null)
            {
                try
                {
                    var jpeg = await CaptureExclusiveAsync(exclusive, ct).ConfigureAwait(false);
                    if (jpeg is not null) return new RemoteCameraCaptureResult(true, "Camera photo captured.", jpeg);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Sync] camera exclusive capture: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { exclusive.Dispose(); } catch { }
                }
            }

            // Another app (for example WhatsApp) may hold the camera: copy one frame in shared mode.
            var shared = await OpenAsync(camera.Id, MediaCaptureSharingMode.SharedReadOnly);
            if (shared is not null)
            {
                try
                {
                    var jpeg = await CaptureSharedFrameAsync(shared, ct).ConfigureAwait(false);
                    if (jpeg is not null) return new RemoteCameraCaptureResult(true, "Camera photo captured.", jpeg);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Sync] camera shared capture: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { shared.Dispose(); } catch { }
                }
            }

            return new RemoteCameraCaptureResult(false,
                "The camera could not take a photo. Close any app that is using the camera, or check camera access on this PC.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return new RemoteCameraCaptureResult(false, "Camera access is turned off on this PC.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Sync] camera capture: {ex.GetType().Name}: {ex.Message}");
            return new RemoteCameraCaptureResult(false, "The camera failed to take a photo on this PC.");
        }
    }

    private static async Task<MediaCapture?> OpenAsync(string deviceId, MediaCaptureSharingMode sharingMode)
    {
        MediaCapture? capture = null;

        try
        {
            capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = sharingMode,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            });
            return capture;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Sync] camera open {sharingMode}: {ex.GetType().Name}: {ex.Message}");
            try { capture?.Dispose(); } catch { }
            return null;
        }
    }

    private static async Task<byte[]?> CaptureExclusiveAsync(MediaCapture capture, CancellationToken ct)
    {
        await capture.StartPreviewAsync();
        try
        {
            // Give auto exposure a moment to settle before grabbing the frame.
            await Task.Delay(550, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var lowLag = await capture.PrepareLowLagPhotoCaptureAsync(ImageEncodingProperties.CreateJpeg());
            try
            {
                var photo = await lowLag.CaptureAsync();
                using var raw = photo.Frame.CloneStream();
                return await EncodePreviewAsync(raw).ConfigureAwait(false);
            }
            finally
            {
                try { await lowLag.FinishAsync(); } catch { }
            }
        }
        finally
        {
            try { await capture.StopPreviewAsync(); } catch { }
        }
    }

    private static async Task<byte[]?> CaptureSharedFrameAsync(MediaCapture capture, CancellationToken ct)
    {
        var source = capture.FrameSources.Values
                         .FirstOrDefault(item => item.Info.SourceKind == MediaFrameSourceKind.Color)
                     ?? capture.FrameSources.Values.FirstOrDefault();

        if (source is null) return null;

        using var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        await reader.StartAsync();
        try
        {
            SoftwareBitmap? shot = null;
            var wait = Stopwatch.StartNew();

            while (wait.Elapsed < TimeSpan.FromSeconds(4) && shot is null)
            {
                ct.ThrowIfCancellationRequested();

                using var frame = reader.TryAcquireLatestFrame();
                var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (bitmap is not null)
                {
                    shot = SoftwareBitmap.Copy(bitmap);
                    break;
                }

                await Task.Delay(80, ct).ConfigureAwait(false);
            }

            if (shot is null) return null;

            using (shot)
            using (var raw = new InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, raw);
                encoder.SetSoftwareBitmap(shot);
                await encoder.FlushAsync();
                raw.Seek(0);
                return await EncodePreviewAsync(raw).ConfigureAwait(false);
            }
        }
        finally
        {
            try { await reader.StopAsync(); } catch { }
        }
    }

    private static async Task<byte[]?> EncodePreviewAsync(IRandomAccessStream raw)
    {
        raw.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(raw);
        uint width = decoder.PixelWidth;
        uint height = decoder.PixelHeight;
        if (width == 0 || height == 0) return null;

        var transform = new BitmapTransform();
        if (width > MaxWidth || height > MaxHeight)
        {
            double scale = Math.Min(MaxWidth / (double)width, MaxHeight / (double)height);
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        using var software = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(JpegQuality, PropertyType.Single),
        };

        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(software);
        await encoder.FlushAsync();

        output.Seek(0);
        var bytes = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static bool LooksLikeInfrared(string name)
    {
        var lower = (name ?? string.Empty).ToLowerInvariant();
        return lower.Contains("infrared") || lower.Contains("ir camera") || lower.Contains("windows hello");
    }
}
