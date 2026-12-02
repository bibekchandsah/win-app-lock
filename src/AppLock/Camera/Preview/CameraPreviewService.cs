using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AppLock.Camera.Preview;

/// <summary>
/// Camera preview service with snapshot support
/// </summary>
public class CameraPreviewService : IDisposable
{
    private MediaCapture? _mediaCapture;
    private bool _isRunning;
    private string? _currentDeviceId;
    private readonly DispatcherQueue _dispatcher;

    public event EventHandler<PreviewStateChangedEventArgs>? StateChanged;
    public event EventHandler<string>? Error;

    public bool IsRunning => _isRunning;
    public string? CurrentDeviceId => _currentDeviceId;

    public CameraPreviewService(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public async Task<bool> StartPreviewAsync(string deviceId, VideoEncodingProperties? format = null)
    {
        try
        {
            if (_isRunning)
            {
                await StopPreviewAsync();
            }

            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                MemoryPreference = MediaCaptureMemoryPreference.Auto
            };

            _mediaCapture = new MediaCapture();
            await _mediaCapture.InitializeAsync(settings);

            // Set video format if specified
            if (format != null)
            {
                await _mediaCapture.VideoDeviceController.SetMediaStreamPropertiesAsync(
                    MediaStreamType.VideoPreview, format);
            }

            _currentDeviceId = deviceId;
            _isRunning = true;

            StateChanged?.Invoke(this, new PreviewStateChangedEventArgs
            {
                IsRunning = true,
                DeviceId = deviceId
            });

            return true;
        }
        catch (Exception ex)
        {
            Error?.Invoke(this, $"Failed to start preview: {ex.Message}");
            return false;
        }
    }

    public async Task StopPreviewAsync()
    {
        if (!_isRunning || _mediaCapture == null)
            return;

        try
        {
            _isRunning = false;
            var deviceId = _currentDeviceId;
            _currentDeviceId = null;

            _mediaCapture?.Dispose();
            _mediaCapture = null;

            StateChanged?.Invoke(this, new PreviewStateChangedEventArgs
            {
                IsRunning = false,
                DeviceId = deviceId
            });
        }
        catch (Exception ex)
        {
            Error?.Invoke(this, $"Error stopping preview: {ex.Message}");
        }
    }

    public MediaCapture? GetMediaCapture() => _mediaCapture;

    public async Task<string?> TakeSnapshotAsync(string? folderPath = null)
    {
        if (!_isRunning || _mediaCapture == null)
            return null;

        try
        {
            // Determine snapshot folder
            var folder = folderPath != null
                ? await StorageFolder.GetFolderFromPathAsync(folderPath)
                : await KnownFolders.PicturesLibrary.CreateFolderAsync("AppLock Camera", CreationCollisionOption.OpenIfExists);

            // Generate filename with timestamp
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var filename = $"camera_{timestamp}.png";
            var file = await folder.CreateFileAsync(filename, CreationCollisionOption.GenerateUniqueName);

            // Capture frame
            var lowLagCapture = await _mediaCapture.PrepareLowLagPhotoCaptureAsync(
                ImageEncodingProperties.CreatePng());
            
            var capturedPhoto = await lowLagCapture.CaptureAsync();
            var frame = capturedPhoto.Frame;

            // Save to file
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var decoder = await BitmapDecoder.CreateAsync(frame.CloneStream());
                var softwareBitmap = await decoder.GetSoftwareBitmapAsync();
                
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetSoftwareBitmap(softwareBitmap);
                await encoder.FlushAsync();
            }

            await lowLagCapture.FinishAsync();

            return file.Path;
        }
        catch (Exception ex)
        {
            Error?.Invoke(this, $"Snapshot failed: {ex.Message}");
            return null;
        }
    }

    public async Task<VideoFormatInfo[]> GetSupportedFormatsAsync(string deviceId)
    {
        try
        {
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            };

            using var tempCapture = new MediaCapture();
            await tempCapture.InitializeAsync(settings);

            var controller = tempCapture.VideoDeviceController;
            var formats = controller.GetAvailableMediaStreamProperties(MediaStreamType.VideoPreview)
                .OfType<VideoEncodingProperties>()
                .Select(p => new VideoFormatInfo
                {
                    Width = p.Width,
                    Height = p.Height,
                    FrameRate = p.FrameRate.Numerator / (double)p.FrameRate.Denominator,
                    Subtype = p.Subtype,
                    Properties = p
                })
                .OrderByDescending(f => f.Width * f.Height)
                .ThenByDescending(f => f.FrameRate)
                .ToArray();

            return formats;
        }
        catch (Exception ex)
        {
            Error?.Invoke(this, $"Failed to get formats: {ex.Message}");
            return Array.Empty<VideoFormatInfo>();
        }
    }

    public void Dispose()
    {
        _ = StopPreviewAsync();
        _mediaCapture?.Dispose();
        _mediaCapture = null;
    }
}

public class PreviewStateChangedEventArgs : EventArgs
{
    public bool IsRunning { get; set; }
    public string? DeviceId { get; set; }
}

public class VideoFormatInfo
{
    public uint Width { get; set; }
    public uint Height { get; set; }
    public double FrameRate { get; set; }
    public string Subtype { get; set; } = "";
    public VideoEncodingProperties? Properties { get; set; }

    public string DisplayName => $"{Width}x{Height} @ {FrameRate:F0}fps";
}
