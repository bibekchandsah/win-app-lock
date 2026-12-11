using Windows.AI.MachineLearning;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.FaceAnalysis;


namespace AppLock.FaceSpikeMatch;

// Proof for milestone 3: can a process outside the WinUI app load the SFace model with
// Windows ML and run one inference? If this fails under SYSTEM, the service cannot use WinML.
internal static class Program
{
    private const int Size = 112;

    private static async Task<int> Main(string[] args)
    {
        // --out lets a SYSTEM scheduled task capture the result without shell redirection.
        int outIndex = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        string? outPath = outIndex >= 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : null;
        StreamWriter? writer = null;
        if (outPath != null)
        {
            writer = new StreamWriter(outPath, append: false) { AutoFlush = true };
            Console.SetOut(writer);
        }

        try { return await RunAsync(args); }
        finally { writer?.Dispose(); }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        string modelPath = args.Length > 0 && !args[0].StartsWith("--")
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory, "face_recognition_sface_2021dec.onnx");

        Console.WriteLine("model=" + modelPath);
        if (!File.Exists(modelPath))
        {
            Console.WriteLine("RESULT model file missing");
            return 2;
        }

        try
        {
            var file = modelPath;
            var model = LearningModel.LoadFromFilePath(file);
            Console.WriteLine($"model loaded. inputs={model.InputFeatures.Count} outputs={model.OutputFeatures.Count}");
            foreach (var f in model.InputFeatures) Console.WriteLine($"  in  {f.Name} {f.Kind} {string.Join(",", (f as TensorFeatureDescriptor)?.Shape ?? Array.Empty<long>())}");
            foreach (var f in model.OutputFeatures) Console.WriteLine($"  out {f.Name} {f.Kind} {string.Join(",", (f as TensorFeatureDescriptor)?.Shape ?? Array.Empty<long>())}");

            using var session = new LearningModelSession(model);

            int frameIndex = Array.FindIndex(args, a => a.Equals("--frame", StringComparison.OrdinalIgnoreCase));
            if (frameIndex >= 0 && frameIndex + 1 < args.Length)
            {
                string first = args[frameIndex + 1];
                string second = frameIndex + 2 < args.Length && !args[frameIndex + 2].StartsWith("--")
                    ? args[frameIndex + 2] : first;

                var t1 = Nv12ToTensor(first, 640, 480, out string n1);
                var t2 = Nv12ToTensor(second, 640, 480, out string n2);
                Console.WriteLine($"A: {n1}");
                Console.WriteLine($"B: {n2}");
                var e1 = await EmbedAsync(session, model, t1);
                var e2 = await EmbedAsync(session, model, t2);
                Console.WriteLine($"embedding length={e1.Length}");
                double score = Cosine(e1, e2);
                double threshold = 0.65;
                int tIndex = Array.FindIndex(args, a => a.Equals("--threshold", StringComparison.OrdinalIgnoreCase));
                if (tIndex >= 0 && tIndex + 1 < args.Length && double.TryParse(args[tIndex + 1], out double parsed))
                    threshold = parsed;
                Console.WriteLine($"score={score:F4} threshold={threshold:F2}");
                Console.WriteLine(score >= threshold ? "VERDICT pass" : "VERDICT fail");
                Console.WriteLine("RESULT frame match done");
                return 0;
            }

            int enrollIndex = Array.FindIndex(args, a => a.Equals("--enroll", StringComparison.OrdinalIgnoreCase));
            if (enrollIndex >= 0 && enrollIndex + 2 < args.Length)
            {
                string enrollPath = args[enrollIndex + 1];
                var sums = new double[128];
                int count = 0;
                for (int k = enrollIndex + 2; k < args.Length; k++)
                {
                    if (args[k].StartsWith("--")) break;
                    float[] t;
                    try { t = Nv12ToTensor(args[k], 640, 480, out string note); Console.WriteLine($"{Path.GetFileName(args[k])}: {note}"); }
                    catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(args[k])}: skipped ({ex.Message})"); continue; }
                    var e = await EmbedAsync(session, model, t);
                    for (int i = 0; i < Math.Min(128, e.Length); i++) sums[i] += e[i];
                    count++;
                }
                if (count == 0) { Console.WriteLine("RESULT no frames"); return 3; }
                var mean = sums.Select(v => (float)(v / count)).ToArray();
                File.WriteAllText(enrollPath, "{\"embedding\":" + System.Text.Json.JsonSerializer.Serialize(mean) + "}");
                Console.WriteLine($"enrolled from {count} frames -> {enrollPath}");
                Console.WriteLine("RESULT enroll done");
                return 0;
            }

            int compareIndex = Array.FindIndex(args, a => a.Equals("--compare", StringComparison.OrdinalIgnoreCase));
            if (compareIndex >= 0 && compareIndex + 2 < args.Length)
            {
                string framePath = args[compareIndex + 1];
                string storedPath = args[compareIndex + 2];
                var stored = System.Text.Json.JsonSerializer.Deserialize<EnrollFile>(File.ReadAllText(storedPath));
                if (stored?.embedding == null) { Console.WriteLine("RESULT stored embedding missing"); return 4; }

                var t = Nv12ToTensor(framePath, 640, 480, out string note);
                Console.WriteLine($"frame: {note}");
                var e = await EmbedAsync(session, model, t);
                double score = Cosine(stored.embedding, e);
                double threshold = 0.65;
                int tIndex2 = Array.FindIndex(args, a => a.Equals("--threshold", StringComparison.OrdinalIgnoreCase));
                if (tIndex2 >= 0 && tIndex2 + 1 < args.Length && double.TryParse(args[tIndex2 + 1], out double parsed2)) threshold = parsed2;
                Console.WriteLine($"score={score:F4} threshold={threshold:F2}");
                Console.WriteLine(score >= threshold ? "VERDICT pass" : "VERDICT fail");
                Console.WriteLine("RESULT compare done");
                return 0;
            }

            var binding = new LearningModelBinding(session);

            // One 1x3x112x112 tensor of zeros is enough to prove the pipeline runs.
            var shape = new long[] { 1, 3, Size, Size };
            var data = new float[1 * 3 * Size * Size];
            var tensor = TensorFloat.CreateFromArray(shape, data);
            binding.Bind(model.InputFeatures[0].Name, tensor);

            var results = await session.EvaluateAsync(binding, "spike");
            var output = results.Outputs[model.OutputFeatures[0].Name] as TensorFloat;
            Console.WriteLine($"inference ok. output length={(output?.GetAsVectorView().ToArray().Length ?? 0)}");

            Console.WriteLine("RESULT winml load and inference ok");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("RESULT failed: " + ex.GetType().Name + " " + ex.Message);
            return 1;
        }
    }

    private static float[] Nv12ToTensor(string path, int width, int height, out string note)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < width * height) throw new Exception("frame is too small: " + raw.Length);

        int centerX = width / 2, centerY = height / 2, side = Size;
        bool found = false;
        note = "no face found";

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
                side = Math.Max(Size, (int)(Math.Max(box.Width, box.Height) * 1.4));
                note = $"face {faces.Count}, box {box.Width}x{box.Height}";
                found = true;
            }
        }
        catch (Exception ex)
        {
            note = "detector failed: " + ex.Message;
        }

        // Never compare a crop that has no detected face in it.
        if (!found) throw new Exception("no face in frame: " + note);

        int x0 = Math.Clamp(centerX - side / 2, 0, Math.Max(0, width - side));
        int y0 = Math.Clamp(centerY - side / 2, 0, Math.Max(0, height - side));

        var values = new float[3 * Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int sx = Math.Min(width - 1, x0 + x * side / Size);
                int sy = Math.Min(height - 1, y0 + y * side / Size);
                // NV12 to RGB: Y plane, then one U and one V for each 2x2 block.
                float luma = raw[sy * width + sx];
                int uvIndex = width * height + (sy / 2) * width + (sx / 2) * 2;
                float u = raw[uvIndex] - 128f;
                float v = raw[uvIndex + 1] - 128f;
                float r = Math.Clamp(luma + 1.402f * v, 0f, 255f) / 255f;
                float g = Math.Clamp(luma - 0.344136f * u - 0.714136f * v, 0f, 255f) / 255f;
                float b = Math.Clamp(luma + 1.772f * u, 0f, 255f) / 255f;
                values[0 * Size * Size + y * Size + x] = r;
                values[1 * Size * Size + y * Size + x] = g;
                values[2 * Size * Size + y * Size + x] = b;
            }
        return values;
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

    private sealed class EnrollFile
    {
        public float[]? embedding { get; set; }
    }
}
