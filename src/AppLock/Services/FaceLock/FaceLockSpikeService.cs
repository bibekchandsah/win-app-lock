using System;
using System.Threading.Tasks;
using Windows.Security.Credentials.UI;
using Windows.Media.FaceAnalysis;
using Windows.Graphics.Imaging;
using System.Diagnostics;

namespace AppLock.Services.FaceLock;

/// <summary>
/// Spike service to evaluate Face Lock feasibility:
/// - Windows Hello availability via UserConsentVerifier
/// - Face detection via Windows.Media.FaceAnalysis.FaceDetector
/// - ONNX model evaluation (placeholder for now)
/// </summary>
public class FaceLockSpikeService
{
    public async Task<WindowsHelloAvailability> CheckWindowsHelloAvailabilityAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            return new WindowsHelloAvailability
            {
                IsAvailable = availability == UserConsentVerifierAvailability.Available,
                Status = availability,
                StatusDescription = availability switch
                {
                    UserConsentVerifierAvailability.Available => "Windows Hello is available and configured",
                    UserConsentVerifierAvailability.DeviceNotPresent => "No biometric device present",
                    UserConsentVerifierAvailability.NotConfiguredForUser => "Windows Hello not set up for this user",
                    UserConsentVerifierAvailability.DisabledByPolicy => "Disabled by group policy",
                    UserConsentVerifierAvailability.DeviceBusy => "Device is busy",
                    _ => $"Unknown status: {availability}"
                }
            };
        }
        catch (Exception ex)
        {
            return new WindowsHelloAvailability
            {
                IsAvailable = false,
                Status = UserConsentVerifierAvailability.DeviceNotPresent,
                StatusDescription = $"Error checking availability: {ex.Message}",
                Error = ex
            };
        }
    }

    public async Task<WindowsHelloVerificationResult> TestWindowsHelloVerificationAsync(string message = "AppLock Face Lock Test")
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await UserConsentVerifier.RequestVerificationAsync(message);
            sw.Stop();

            return new WindowsHelloVerificationResult
            {
                Success = result == UserConsentVerificationResult.Verified,
                Result = result,
                ResultDescription = result switch
                {
                    UserConsentVerificationResult.Verified => "User verified successfully",
                    UserConsentVerificationResult.DeviceNotPresent => "No biometric device present",
                    UserConsentVerificationResult.NotConfiguredForUser => "Windows Hello not configured",
                    UserConsentVerificationResult.DisabledByPolicy => "Disabled by policy",
                    UserConsentVerificationResult.DeviceBusy => "Device is busy",
                    UserConsentVerificationResult.RetriesExhausted => "Too many failed attempts",
                    UserConsentVerificationResult.Canceled => "User canceled",
                    _ => $"Unknown result: {result}"
                },
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new WindowsHelloVerificationResult
            {
                Success = false,
                Result = UserConsentVerificationResult.DeviceNotPresent,
                ResultDescription = $"Error during verification: {ex.Message}",
                Error = ex,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
    }

    public async Task<FaceDetectorAvailability> CheckFaceDetectorAvailabilityAsync()
    {
        try
        {
            // FaceDetector.IsSupportedAsync() is not available in SDK 10.0.19041.0
            // Try to create directly and catch if unsupported
            var faceDetector = await FaceDetector.CreateAsync();
            
            return new FaceDetectorAvailability
            {
                IsSupported = true,
                StatusDescription = "FaceDetector is available",
                MinDetectableFaceSize = faceDetector.MinDetectableFaceSize,
                MaxDetectableFaceSize = faceDetector.MaxDetectableFaceSize
            };
        }
        catch (Exception ex)
        {
            return new FaceDetectorAvailability
            {
                IsSupported = false,
                StatusDescription = $"FaceDetector not supported: {ex.Message}",
                Error = ex
            };
        }
    }

    public async Task<FaceDetectionTestResult> TestFaceDetectionAsync(SoftwareBitmap bitmap)
    {
        if (bitmap == null)
        {
            return new FaceDetectionTestResult
            {
                Success = false,
                ErrorMessage = "No bitmap provided"
            };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            // Convert to Gray8 if needed (FaceDetector requires Gray8 or Nv12)
            var convertedBitmap = bitmap;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Gray8 &&
                bitmap.BitmapPixelFormat != BitmapPixelFormat.Nv12)
            {
                convertedBitmap = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Gray8);
            }

            var faceDetector = await FaceDetector.CreateAsync();
            var faces = await faceDetector.DetectFacesAsync(convertedBitmap);
            
            sw.Stop();

            return new FaceDetectionTestResult
            {
                Success = true,
                FaceCount = faces.Count,
                ElapsedMs = sw.ElapsedMilliseconds,
                ImageWidth = (uint)convertedBitmap.PixelWidth,
                ImageHeight = (uint)convertedBitmap.PixelHeight
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new FaceDetectionTestResult
            {
                Success = false,
                ErrorMessage = $"Face detection failed: {ex.Message}",
                Error = ex,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
    }
}

public class WindowsHelloAvailability
{
    public bool IsAvailable { get; set; }
    public UserConsentVerifierAvailability Status { get; set; }
    public string StatusDescription { get; set; } = string.Empty;
    public Exception? Error { get; set; }
}

public class WindowsHelloVerificationResult
{
    public bool Success { get; set; }
    public UserConsentVerificationResult Result { get; set; }
    public string ResultDescription { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
    public Exception? Error { get; set; }
}

public class FaceDetectorAvailability
{
    public bool IsSupported { get; set; }
    public string StatusDescription { get; set; } = string.Empty;
    public BitmapSize MinDetectableFaceSize { get; set; }
    public BitmapSize MaxDetectableFaceSize { get; set; }
    public Exception? Error { get; set; }
}

public class FaceDetectionTestResult
{
    public bool Success { get; set; }
    public int FaceCount { get; set; }
    public long ElapsedMs { get; set; }
    public uint ImageWidth { get; set; }
    public uint ImageHeight { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
    public Exception? Error { get; set; }
}
