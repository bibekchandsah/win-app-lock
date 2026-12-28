using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace AppLock.Camera;

public sealed record RemoteCameraCaptureResult(bool Ok, string Message, byte[]? Jpeg = null);

/// <summary>
/// Takes one photo from the first usable camera for a remote capture command. The frame is resized
/// and compressed to a small JPEG so it can travel encrypted through the Sync live path.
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

            var capture = await OpenAsync(camera.Id);
            if (capture is null)
            {
                return new RemoteCameraCaptureResult(false,
                    "The camera could not be opened. Check camera access on this PC.");
            }

            try
            {
                await capture.StartPreviewAsync();
                try
                {
                    // Give auto exposure a moment to settle before grabbing the frame.
                    await Task.Delay(550, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    using var raw = new InMemoryRandomAccessStream();
                    await capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), raw);
                    ct.ThrowIfCancellationRequested();

                    var jpeg = await EncodePreviewAsync(raw);
                    if (jpeg is null || jpeg.Length == 0)
                    {
                        return new RemoteCameraCaptureResult(false, "The camera did not return a photo.");
                    }

                    return new RemoteCameraCaptureResult(true, "Camera photo captured.", jpeg);
                }
                finally
                {
                    try { await capture.StopPreviewAsync(); } catch { }
                }
            }
            finally
            {
                try { capture.Dispose(); } catch { }
            }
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
            System.Diagnostics.Debug.WriteLine($"[Sync] camera capture: {ex.Message}");
            return new RemoteCameraCaptureResult(false, "The camera failed to take a photo on this PC.");
        }
    }

    private static async Task<MediaCapture?> OpenAsync(string deviceId)
    {
        foreach (var shared in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
        {
            MediaCapture? capture = null;

            try
            {
                capture = new MediaCapture();
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    SharingMode = shared,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                });
                return capture;
            }
            catch
            {
                try { capture?.Dispose(); } catch { }
            }
        }

        return null;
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
