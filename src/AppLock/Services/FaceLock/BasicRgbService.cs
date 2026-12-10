using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.AI.MachineLearning;
using AppLock.Models;

namespace AppLock.Services.FaceLock;

/// <summary>
/// Basic Face Unlock service using RGB webcam + SFace embedding model.
/// Security: Vulnerable to photo/video replay. Use only for low-security scenarios.
/// </summary>
public class BasicRgbService : IDisposable
{
    private FaceDetector? _faceDetector;
    private LearningModel? _sfaceModel;
    private LearningModelSession? _session;
    private const string MODEL_PATH = "Assets/Models/FaceLock/face_recognition_sface_2021dec.onnx";
    private const int INPUT_SIZE = 112; // SFace expects 112x112 input

    /// <summary>
    /// Initialize face detection and SFace model.
    /// </summary>
    public async Task<bool> InitializeAsync()
    {
        try
        {
            // Initialize FaceDetector
            _faceDetector = await FaceDetector.CreateAsync();

            // Load SFace model from base directory (unpackaged app)
            var modelPath = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, 
                MODEL_PATH.Replace("/", "\\"));
            
            if (!System.IO.File.Exists(modelPath))
            {
                System.Diagnostics.Debug.WriteLine($"SFace model not found at: {modelPath}");
                return false;
            }

            var modelFile = await StorageFile.GetFileFromPathAsync(modelPath);
            _sfaceModel = await LearningModel.LoadFromStorageFileAsync(modelFile);
            _session = new LearningModelSession(_sfaceModel);

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BasicRgbService initialization failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Detect faces in the image and return face bounding boxes.
    /// </summary>
    public async Task<FaceDetectionResult> DetectFacesAsync(SoftwareBitmap bitmap)
    {
        if (_faceDetector == null)
        {
            return new FaceDetectionResult
            {
                Success = false,
                ErrorMessage = "Face detector not initialized"
            };
        }

        try
        {
            // Convert to Gray8 if needed
            var convertedBitmap = bitmap;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Gray8 &&
                bitmap.BitmapPixelFormat != BitmapPixelFormat.Nv12)
            {
                convertedBitmap = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Gray8);
            }

            var faces = await _faceDetector.DetectFacesAsync(convertedBitmap);

            return new FaceDetectionResult
            {
                Success = true,
                FaceCount = faces.Count,
                Faces = faces.Select(f => new FaceBox
                {
                    X = (int)f.FaceBox.X,
                    Y = (int)f.FaceBox.Y,
                    Width = (int)f.FaceBox.Width,
                    Height = (int)f.FaceBox.Height
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            return new FaceDetectionResult
            {
                Success = false,
                ErrorMessage = $"Face detection failed: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Generate face embedding using SFace model.
    /// </summary>
    public async Task<FaceEmbeddingResult> GenerateEmbeddingAsync(SoftwareBitmap faceBitmap)
    {
        if (_session == null || _sfaceModel == null)
        {
            return new FaceEmbeddingResult
            {
                Success = false,
                ErrorMessage = "SFace model not initialized"
            };
        }

        try
        {
            // Resize and prepare input (112x112 RGB)
            var resized = await ResizeAndNormalizeAsync(faceBitmap, INPUT_SIZE, INPUT_SIZE);

            // Create input tensor (1x3x112x112, CHW format, RGB, normalized [0,1])
            var inputTensor = await CreateInputTensorAsync(resized);

            // Run inference
            var inputFeatures = new Dictionary<string, object>
            {
                { _sfaceModel.InputFeatures[0].Name, inputTensor }
            };

            var binding = new LearningModelBinding(_session);
            foreach (var feature in inputFeatures)
            {
                binding.Bind(feature.Key, feature.Value);
            }

            var results = await _session.EvaluateAsync(binding, string.Empty);

            // Extract embedding (512-dim float vector)
            var outputName = _sfaceModel.OutputFeatures[0].Name;
            var output = results.Outputs[outputName] as TensorFloat;
            var embedding = output?.GetAsVectorView()?.ToArray();

            if (embedding == null || embedding.Length == 0)
            {
                return new FaceEmbeddingResult
                {
                    Success = false,
                    ErrorMessage = "Failed to extract embedding from model output"
                };
            }

            // Normalize embedding to unit length
            var normalized = NormalizeVector(embedding);

            return new FaceEmbeddingResult
            {
                Success = true,
                Embedding = normalized
            };
        }
        catch (Exception ex)
        {
            return new FaceEmbeddingResult
            {
                Success = false,
                ErrorMessage = $"Embedding generation failed: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Compare two face embeddings using cosine similarity.
    /// </summary>
    public double CompareFaces(float[] embedding1, float[] embedding2)
    {
        if (embedding1 == null || embedding2 == null ||
            embedding1.Length != embedding2.Length)
        {
            return 0.0;
        }

        // Cosine similarity (both vectors should already be normalized)
        double similarity = 0.0;
        for (int i = 0; i < embedding1.Length; i++)
        {
            similarity += embedding1[i] * embedding2[i];
        }

        return similarity;
    }

    /// <summary>
    /// Determine if similarity score meets threshold based on sensitivity.
    /// </summary>
    public bool IsMatch(double similarity, FaceSensitivity sensitivity)
    {
        double threshold = sensitivity switch
        {
            FaceSensitivity.Strict => 0.65,    // Higher threshold = more strict
            FaceSensitivity.Balanced => 0.55,
            FaceSensitivity.Lenient => 0.45,
            _ => 0.55
        };

        return similarity >= threshold;
    }

    /// <summary>
    /// Resize and normalize bitmap for SFace input.
    /// </summary>
    private async Task<SoftwareBitmap> ResizeAndNormalizeAsync(SoftwareBitmap source, int targetWidth, int targetHeight)
    {
        // Simple resize implementation - in production, use proper face alignment
        // For now, just resize to target dimensions
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        
        encoder.SetSoftwareBitmap(source);
        encoder.BitmapTransform.ScaledWidth = (uint)targetWidth;
        encoder.BitmapTransform.ScaledHeight = (uint)targetHeight;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Linear;
        
        await encoder.FlushAsync();
        
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>
    /// Create input tensor for SFace model (1x3x112x112, RGB, CHW, normalized [0,1]).
    /// Uses SoftwareBitmap.CopyToBuffer for safer memory access.
    /// </summary>
    private async Task<TensorFloat> CreateInputTensorAsync(SoftwareBitmap bitmap)
    {
        // Convert to BGRA8 if needed
        var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        // Use InMemoryRandomAccessStream to safely extract pixel data
        byte[] pixelData;
        using (var stream = new InMemoryRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, stream);
            encoder.SetSoftwareBitmap(converted);
            await encoder.FlushAsync();

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var pixelProvider = await decoder.GetPixelDataAsync();
            pixelData = pixelProvider.DetachPixelData();
        }

        // BMP format has file header, skip to pixel data (usually 54 bytes for BMP header)
        // For simplicity, we'll recalculate from BGRA pixel data
        // Expected: INPUT_SIZE x INPUT_SIZE x 4 bytes (BGRA)
        int pixelDataSize = INPUT_SIZE * INPUT_SIZE * 4;
        int offset = pixelData.Length - pixelDataSize;
        if (offset < 0) offset = 0;

        // Convert BGRA to RGB and normalize to [0,1], rearrange to CHW format
        var tensorData = new float[1 * 3 * INPUT_SIZE * INPUT_SIZE];
        int tensorIndex = 0;

        // R channel
        for (int y = 0; y < INPUT_SIZE; y++)
        {
            for (int x = 0; x < INPUT_SIZE; x++)
            {
                int pixelIndex = offset + (y * INPUT_SIZE + x) * 4;
                if (pixelIndex + 2 < pixelData.Length)
                    tensorData[tensorIndex] = pixelData[pixelIndex + 2] / 255.0f; // R
                tensorIndex++;
            }
        }

        // G channel
        for (int y = 0; y < INPUT_SIZE; y++)
        {
            for (int x = 0; x < INPUT_SIZE; x++)
            {
                int pixelIndex = offset + (y * INPUT_SIZE + x) * 4;
                if (pixelIndex + 1 < pixelData.Length)
                    tensorData[tensorIndex] = pixelData[pixelIndex + 1] / 255.0f; // G
                tensorIndex++;
            }
        }

        // B channel
        for (int y = 0; y < INPUT_SIZE; y++)
        {
            for (int x = 0; x < INPUT_SIZE; x++)
            {
                int pixelIndex = offset + (y * INPUT_SIZE + x) * 4;
                if (pixelIndex + 0 < pixelData.Length)
                    tensorData[tensorIndex] = pixelData[pixelIndex + 0] / 255.0f; // B
                tensorIndex++;
            }
        }

        var shape = new long[] { 1, 3, INPUT_SIZE, INPUT_SIZE };
        return TensorFloat.CreateFromArray(shape, tensorData);
    }

    /// <summary>
    /// Normalize vector to unit length.
    /// </summary>
    private float[] NormalizeVector(float[] vector)
    {
        double magnitude = 0.0;
        foreach (var v in vector)
        {
            magnitude += v * v;
        }
        magnitude = Math.Sqrt(magnitude);

        if (magnitude < 1e-6)
        {
            return vector; // Avoid division by zero
        }

        return vector.Select(v => (float)(v / magnitude)).ToArray();
    }

    public void Dispose()
    {
        _session?.Dispose();
        _session = null;
        _sfaceModel = null; // LearningModel doesn't have Close() or Dispose()
        _faceDetector = null;
    }
}

[System.Runtime.InteropServices.ComImport]
[System.Runtime.InteropServices.Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
[System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
unsafe interface IMemoryBufferByteAccess
{
    void GetBuffer(out byte* buffer, out uint capacity);
}

/// <summary>Face detection result.</summary>
public class FaceDetectionResult
{
    public bool Success { get; set; }
    public int FaceCount { get; set; }
    public List<FaceBox> Faces { get; set; } = new();
    public string ErrorMessage { get; set; } = string.Empty;
}

/// <summary>Face bounding box.</summary>
public class FaceBox
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>Face embedding result.</summary>
public class FaceEmbeddingResult
{
    public bool Success { get; set; }
    public float[]? Embedding { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}
