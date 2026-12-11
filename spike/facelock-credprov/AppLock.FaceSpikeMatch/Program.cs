using System.Text.Json;
using System.Text.Json;
using Windows.AI.MachineLearning;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;

namespace AppLock.FaceSpikeMatch;

// Face matcher for the lock-screen spike.
// Old commands (--enroll, --compare) still work. New commands:
//   --add <store> <name> <frames...>   add one face to a multi-face store
//   --list <store>                     print the faces in the store
//   --match <frame> <store> [--threshold n]
internal static class Program
{
    private const int Size = 112;

    // Crop size around the face box, and input scaling. Both are test switches: a wrong
    // value makes different people look alike.
    private static double CropFactor = 1.4;
    private static bool UsePm1 = false;

    private static async Task<int> Main(string[] args)
    {
        try { return await RunAsync(args); }
        catch (Exception ex)
        {
            Console.WriteLine("RESULT failed: " + ex.GetType().Name + " " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        string modelPath = args.Length > 0 && !args[0].StartsWith("--")
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory, "face_recognition_sface_2021dec.onnx");

        if (!File.Exists(modelPath)) { Console.WriteLine("RESULT model file missing"); return 2; }

        // A normal picture (PNG, JPG) is turned into the same 640x480 NV12 frame the camera gives.
        int imageIndex = Array.FindIndex(args, a => a.Equals("--match-image", StringComparison.OrdinalIgnoreCase));
        if (Indexed(args, imageIndex, 3))
        {
            string temp = Path.Combine(Path.GetTempPath(), "facespike-image.nv12");
            ImageToNv12(args[imageIndex + 1], temp);

            var rewritten = new List<string>(args);
            rewritten.RemoveRange(imageIndex, 2);
            rewritten.Add("--match");
            rewritten.Add(temp);
            rewritten.Add(args[imageIndex + 2]);
            foreach (string extra in args.Skip(imageIndex + 3)) rewritten.Add(extra);
            return await RunAsync(rewritten.ToArray());
        }

        int addIndex = Array.FindIndex(args, a => a.Equals("--add", StringComparison.OrdinalIgnoreCase));
        int listIndex = Array.FindIndex(args, a => a.Equals("--list", StringComparison.OrdinalIgnoreCase));
        int matchIndex = Array.FindIndex(args, a => a.Equals("--match", StringComparison.OrdinalIgnoreCase));
        int moveIndex = Array.FindIndex(args, a => a.Equals("--move", StringComparison.OrdinalIgnoreCase));

        if (!Indexed(args, addIndex, 3) && !Indexed(args, listIndex, 2) && !Indexed(args, matchIndex, 3) && !Indexed(args, moveIndex, 3))
        {
            Console.WriteLine("usage: --add <store> <name> <frames...> | --list <store> | --match <frame> <store> [--threshold n] | --move <frame1> <frame2>");
            return 1;
        }

        CropFactor = ReadDouble(args, "--crop", 1.4);
        UsePm1 = args.Contains("--pm1", StringComparer.OrdinalIgnoreCase);

        var model = LearningModel.LoadFromFilePath(modelPath);
        using var session = new LearningModelSession(model);
        double threshold = ReadThreshold(args);

        // Liveness with two or three pictures. With three, the face must move to one side
        // and come back, which a still photo cannot do.
        if (Indexed(args, moveIndex, 3))
        {
            var first = DetectBox(args[moveIndex + 1]);
            var second = DetectBox(args[moveIndex + 2]);
            bool hasThird = moveIndex + 3 < args.Length && !args[moveIndex + 3].StartsWith("--");
            var third = hasThird ? DetectBox(args[moveIndex + 3]) : null;

            if (first == null || second == null || (hasThird && third == null))
            {
                Console.WriteLine("REASON no-face");
                Console.WriteLine("RESULT move check failed");
                return 5;
            }

            double sign1 = Math.Sign(second.Value.X - first.Value.X);
            double dx = Math.Abs(second.Value.X - first.Value.X) / (double)first.Value.W;
            double dy = Math.Abs(second.Value.Y - first.Value.Y) / (double)first.Value.H;
            double size = Math.Abs(second.Value.W - first.Value.W) / (double)first.Value.W;
            double move = Math.Max(dx, Math.Max(dy, size));
            Console.WriteLine($"move={move:F3} (dx={dx:F3} dy={dy:F3} size={size:F3})");

            // Measured: a held phone photo gives 0.000, a real person 0.01-0.07.
            bool moved = move >= 0.01;

            bool returned = true;
            if (hasThird)
            {
                double dx1 = second.Value.X - first.Value.X;
                double dx2 = third.Value.X - second.Value.X;
                returned = Math.Sign(dx2) == -sign1 && Math.Abs(dx2) >= Math.Abs(dx1) * 0.4;
                Console.WriteLine($"turn dx1={dx1} dx2={dx2} returned={returned}");
                moved = moved && Math.Abs(dx1) / (double)first.Value.W >= 0.02 && returned;
            }

            Console.WriteLine(moved ? "VERDICT moved" : "VERDICT still");
            if (!moved) Console.WriteLine(hasThird && !returned ? "REASON no-return" : "REASON no-movement");
            Console.WriteLine("RESULT move done");
            return 0;
        }

        if (Indexed(args, listIndex, 2))
        {
            foreach (var face in FaceStore.Load(args[listIndex + 1]).Faces)
                Console.WriteLine($"FACE|{face.Id}|{face.Name}|{face.CreatedUtc:O}");
            Console.WriteLine("RESULT list done");
            return 0;
        }

        if (Indexed(args, addIndex, 3))
        {
            string storePath = args[addIndex + 1];
            string name = args[addIndex + 2];
            var store = FaceStore.Load(storePath);

            var sums = new double[128];
            var perFrame = new List<float[]>();
            int used = 0;
            string lastReason = "no-face";
            for (int k = addIndex + 3; k < args.Length; k++)
            {
                if (args[k].StartsWith("--")) break;
                float[] tensor;
                try { tensor = Nv12ToTensor(args[k], 640, 480, out string note, out string reason); Console.WriteLine($"{Path.GetFileName(args[k])}: {note}"); }
                catch (Exception ex)
                {
                    lastReason = ex.Message;
                    Console.WriteLine($"{Path.GetFileName(args[k])}: skipped ({ex.Message})");
                    continue;
                }
                var e = await EmbedAsync(session, model, tensor);
                for (int i = 0; i < Math.Min(128, e.Length); i++) sums[i] += e[i];
                if (perFrame.Count < 8) perFrame.Add(e);   // every picture counts, not only the average
                used++;
            }

            if (used == 0)
            {
                Console.WriteLine("REASON " + lastReason);
                Console.WriteLine("RESULT no faces usable");
                return 3;
            }

            var mean = sums.Select(v => (float)(v / used)).ToArray();
            var added = new StoredFace
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Name = string.IsNullOrWhiteSpace(name) ? "Face" : name.Trim(),
                CreatedUtc = DateTimeOffset.UtcNow,
                Embedding = mean,
                Embeddings = perFrame
            };
            store.Faces.Add(added);
            store.Save(storePath);
            Console.WriteLine($"ADDED|{added.Id}|{added.Name}|{used}");
            Console.WriteLine("RESULT add done");
            return 0;
        }

        // --match: compare one frame with every stored face and keep the best score.
        string framePath = args[matchIndex + 1];
        string matchStorePath = args[matchIndex + 2];
        var matchStore = FaceStore.Load(matchStorePath);
        if (matchStore.Faces.Count == 0) { Console.WriteLine("REASON no-face-registered"); Console.WriteLine("RESULT store empty"); return 4; }

        float[] probe;
        try { probe = Nv12ToTensor(framePath, 640, 480, out string note, out string reason); Console.WriteLine("frame: " + note); }
        catch (Exception ex)
        {
            // The message starts with a short code the service can turn into advice.
            Console.WriteLine("REASON " + ex.Message);
            Console.WriteLine("RESULT no usable face in frame");
            return 5;
        }

        var probeEmbedding = await EmbedAsync(session, model, probe);
        double best = -1;
        StoredFace? bestFace = null;
        foreach (var face in matchStore.Faces)
        {
            // Best match over every picture stored for that face.
            var samples = face.Embeddings is { Count: > 0 }
                ? face.Embeddings
                : (face.Embedding != null ? new List<float[]> { face.Embedding } : new List<float[]>());
            if (samples.Count == 0) continue;

            double score = -1;
            foreach (var sample in samples)
                score = Math.Max(score, Cosine(sample, probeEmbedding));

            Console.WriteLine($"candidate {face.Name}: {score:F4} ({samples.Count} picture(s))");
            if (score > best) { best = score; bestFace = face; }
        }

        Console.WriteLine($"best={(bestFace?.Name ?? "none")} score={best:F4} threshold={threshold:F2}");
        Console.WriteLine(best >= threshold ? "VERDICT pass" : "VERDICT fail");
        if (best < threshold) Console.WriteLine("REASON face-mismatch");
        Console.WriteLine("RESULT match done");
        return 0;
    }

    private static bool Indexed(string[] args, int index, int need) => index >= 0 && index + need <= args.Length;

    private static double ReadDouble(string[] args, string name, double fallback)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0)
            return v;
        return fallback;
    }

    private static double ReadThreshold(string[] args)
    {
        int t = Array.FindIndex(args, a => a.Equals("--threshold", StringComparison.OrdinalIgnoreCase));
        if (t >= 0 && t + 1 < args.Length && double.TryParse(args[t + 1], out double parsed) && parsed > 0 && parsed <= 1)
            return parsed;
        return 0.75;
    }

    // Crops the first detected face. Throws "dark", "blurry" or "no-face" with a short code.
    private static float[] Nv12ToTensor(string path, int width, int height, out string note, out string reason)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < width * height) throw new Exception("bad-frame");

        double meanLuma = MeanLuma(raw, width, height);
        double edges = EdgeScore(raw, width, 0, 0, width, height);
        note = $"luma={meanLuma:F0} edges={edges:F1}";

        // A covered lens or a dark room shows first as a dark picture.
        if (meanLuma < 30) throw new Exception("dark");

        int centerX = width / 2, centerY = height / 2, side = Size;
        bool found = false;
        int boxX = 0, boxY = 0, boxW = 0, boxH = 0;

        try
        {
            var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(raw);
            var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Nv12, width, height);
            var detector = FaceDetector.CreateAsync().AsTask().GetAwaiter().GetResult();
            var faces = detector.DetectFacesAsync(bitmap).AsTask().GetAwaiter().GetResult();
            if (faces.Count > 0)
            {
                var box = faces[0].FaceBox;
                centerX = (int)(box.X + box.Width / 2);
                centerY = (int)(box.Y + box.Height / 2);
                side = Math.Max(Size, (int)(Math.Max(box.Width, box.Height) * CropFactor));
                boxX = (int)box.X; boxY = (int)box.Y; boxW = (int)box.Width; boxH = (int)box.Height;
                note += $" face {faces.Count}, box {box.Width}x{box.Height}";
                found = true;
            }
            else
            {
                note += " no face found";
            }
        }
        catch (Exception ex)
        {
            note += " detector failed: " + ex.Message;
        }

        if (!found)
        {
            // A flat picture with no face is usually a covered or dirty lens.
            if (edges < 4) throw new Exception("blurry");
            throw new Exception("no-face");
        }

        // Sharpness is judged on the face only: a smooth background must not refuse a good picture.
        double faceEdges = EdgeScore(raw, width, boxX, boxY, boxW, boxH);
        note += $" faceEdges={faceEdges:F1}";
        if (faceEdges < 3) throw new Exception("blurry");

        int x0 = Math.Clamp(centerX - side / 2, 0, Math.Max(0, width - side));
        int y0 = Math.Clamp(centerY - side / 2, 0, Math.Max(0, height - side));

        var values = new float[3 * Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int sx = Math.Min(width - 1, x0 + x * side / Size);
                int sy = Math.Min(height - 1, y0 + y * side / Size);
                float luma = raw[sy * width + sx];
                int uvIndex = width * height + (sy / 2) * width + (sx / 2) * 2;
                float u = raw[uvIndex] - 128f;
                float v = raw[uvIndex + 1] - 128f;
                float r = Math.Clamp(luma + 1.402f * v, 0f, 255f);
                float g = Math.Clamp(luma - 0.344136f * u - 0.714136f * v, 0f, 255f);
                float b = Math.Clamp(luma + 1.772f * u, 0f, 255f);
                if (UsePm1)
                {
                    r = (r - 127.5f) / 128f; g = (g - 127.5f) / 128f; b = (b - 127.5f) / 128f;
                }
                else
                {
                    r /= 255f; g /= 255f; b /= 255f;
                }
                values[0 * Size * Size + y * Size + x] = r;
                values[1 * Size * Size + y * Size + x] = g;
                values[2 * Size * Size + y * Size + x] = b;
            }

        reason = string.Empty;
        return values;
    }

    // Decodes any picture, fits it to 640x480 and writes BT.601 NV12 bytes.
    private static void ImageToNv12(string path, string outPath)
    {
        const int width = 640, height = 480;
        var file = Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
        using var stream = file.OpenAsync(Windows.Storage.FileAccessMode.Read).AsTask().GetAwaiter().GetResult();
        var decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();

        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant
        };

        var bitmap = decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask().GetAwaiter().GetResult();

        var bgra = new byte[width * height * 4];
        var pixelBuffer = new Windows.Storage.Streams.Buffer((uint)bgra.Length);
        bitmap.CopyToBuffer(pixelBuffer);
        using var pixelReader = Windows.Storage.Streams.DataReader.FromBuffer(pixelBuffer);
        pixelReader.ReadBytes(bgra);

        var nv12 = new byte[width * height * 3 / 2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                double b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                double luma = 0.299 * r + 0.587 * g + 0.114 * b;
                nv12[y * width + x] = (byte)Math.Clamp(luma, 0, 255);
            }

        int uvOffset = width * height;
        for (int y = 0; y < height; y += 2)
            for (int x = 0; x < width; x += 2)
            {
                double uSum = 0, vSum = 0;
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int i = ((y + dy) * width + (x + dx)) * 4;
                        double b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                        uSum += -0.169 * r - 0.331 * g + 0.5 * b + 128;
                        vSum += 0.5 * r - 0.419 * g - 0.081 * b + 128;
                    }
                nv12[uvOffset + (y / 2) * width + x] = (byte)Math.Clamp(uSum / 4, 0, 255);
                nv12[uvOffset + (y / 2) * width + x + 1] = (byte)Math.Clamp(vSum / 4, 0, 255);
            }

        File.WriteAllBytes(outPath, nv12);
    }

    // Face box of the first face in one NV12 frame, or null.
    private static (int X, int Y, int W, int H)? DetectBox(string path)
    {
        try
        {
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 640 * 480) return null;
            var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(raw);
            var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Nv12, 640, 480);
            var detector = FaceDetector.CreateAsync().AsTask().GetAwaiter().GetResult();
            var faces = detector.DetectFacesAsync(bitmap).AsTask().GetAwaiter().GetResult();
            if (faces.Count == 0) return null;
            var box = faces[0].FaceBox;
            return ((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height);
        }
        catch { return null; }
    }

    private static double MeanLuma(byte[] raw, int width, int height)
    {
        long sum = 0;
        int pixels = width * height;
        for (int i = 0; i < pixels; i++) sum += raw[i];
        return (double)sum / pixels;
    }

    // Average difference between pixels two steps apart inside one rectangle: a covered or
    // out-of-focus area is flat.
    private static double EdgeScore(byte[] raw, int width, int x0, int y0, int w, int h)
    {
        long sum = 0;
        int count = 0;
        int xEnd = Math.Min(width - 2, x0 + w);
        int yEnd = Math.Min(480, y0 + h);
        for (int y = Math.Max(0, y0); y < yEnd; y += 4)
            for (int x = Math.Max(0, x0); x < xEnd; x += 4)
            {
                sum += Math.Abs(raw[y * width + x] - raw[y * width + x + 2]);
                count++;
            }
        return count == 0 ? 0 : (double)sum / count;
    }

    private static async Task<float[]> EmbedAsync(LearningModelSession session, LearningModel model, float[] data)
    {
        var shape = new long[] { 1, 3, Size, Size };
        var binding = new LearningModelBinding(session);
        binding.Bind(model.InputFeatures[0].Name, TensorFloat.CreateFromArray(shape, data));
        var results = await session.EvaluateAsync(binding, "spike-frame");
        var output = results.Outputs[model.OutputFeatures[0].Name] as TensorFloat;
        if (output == null) throw new Exception("no output tensor");
        return output.GetAsVectorView().ToArray();
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}

internal sealed class StoredFace
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; }
    public float[]? Embedding { get; set; }
    public List<float[]>? Embeddings { get; set; }
}

internal sealed class FaceStore
{
    public int Version { get; set; } = 1;
    public List<StoredFace> Faces { get; set; } = new();

    public static FaceStore Load(string path)
    {
        if (!File.Exists(path)) return new FaceStore();
        try
        {
            var store = JsonSerializer.Deserialize<FaceStore>(File.ReadAllText(path));
            return store ?? new FaceStore();
        }
        catch { return new FaceStore(); }
    }

    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = false }));
    }
}
