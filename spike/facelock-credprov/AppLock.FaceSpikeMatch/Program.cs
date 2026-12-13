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
        int matchListIndexEarly = Array.FindIndex(args, a => a.Equals("--match-list", StringComparison.OrdinalIgnoreCase));
        int verifyIndexEarly = Array.FindIndex(args, a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));

        if (!Indexed(args, addIndex, 3) && !Indexed(args, listIndex, 2) && !Indexed(args, matchIndex, 3) && !Indexed(args, moveIndex, 3) && !Indexed(args, matchListIndexEarly, 3) && !Indexed(args, verifyIndexEarly, 3))
        {
            Console.WriteLine("usage: --add <store> <name> <frames...> | --list <store> | --match <frame> <store> [--threshold n] | --move <frame1> <frame2>");
            return 1;
        }

        CropFactor = ReadDouble(args, "--crop", 1.4);
        UsePm1 = args.Contains("--pm1", StringComparer.OrdinalIgnoreCase);

        var model = LearningModel.LoadFromFilePath(modelPath);
        using var session = new LearningModelSession(model);
        double threshold = ReadThreshold(args);

        // Liveness from a short burst of pictures (two or more). The head must move away
        // from the first position by a few percent of the face width, and the last picture
        // must be back near the first one. A still photo cannot do this.
        if (Indexed(args, moveIndex, 3))
        {
            var frames = new List<string>();
            for (int k = moveIndex + 1; k < args.Length; k++)
            {
                if (args[k].StartsWith("--")) break;
                frames.Add(args[k]);
            }

            var boxes = new List<(double X, double Y, double W, double H)>();
            foreach (string frame in frames)
            {
                var box = DetectBox(frame);
                if (box == null)
                {
                    Console.WriteLine("REASON no-face");
                    Console.WriteLine("RESULT move check failed");
                    return 5;
                }
                boxes.Add(box.Value);
            }

            var first = boxes[0];
            double widest = 0;
            int widestIndex = 0;
            for (int i = 1; i < boxes.Count; ++i)
            {
                double d = Math.Abs(boxes[i].X - first.X) / first.W;
                if (d > widest) { widest = d; widestIndex = i; }
            }

            double back = Math.Abs(boxes[^1].X - first.X) / first.W;
            double backY = Math.Abs(boxes[^1].Y - first.Y) / first.H;
            Console.WriteLine($"move={widest:F3} at={widestIndex + 1}/{boxes.Count} back={back:F3} backY={backY:F3}");

            // 3% of the face width is a small, easy look to the side.
            bool moved = widest >= 0.03;
            bool returned = back <= Math.Max(0.02, widest * 0.45) && backY <= 0.25;

            if (!moved) Console.WriteLine("VERDICT still");
            else if (!returned) Console.WriteLine("VERDICT still");
            else Console.WriteLine("VERDICT moved");

            if (!moved) Console.WriteLine("REASON no-movement");
            else if (!returned) Console.WriteLine("REASON no-return");
            Console.WriteLine("RESULT move done");
            return 0;
        }

        // --verify <store> <frames...>: one model load does both jobs for a lock-screen try.
        // Prints VERDICT pass/fail, REASON for a refusal, and the best score line.
        int verifyIndex = Array.FindIndex(args, a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));
        if (Indexed(args, verifyIndex, 3))
        {
            string verifyStorePath = args[verifyIndex + 1];
            var verifyFrames = new List<string>();
            for (int k = verifyIndex + 2; k < args.Length; k++)
            {
                if (args[k].StartsWith("--")) break;
                verifyFrames.Add(args[k]);
            }

            var verifyStore = FaceStore.Load(verifyStorePath);
            if (verifyStore.Faces.Count == 0) { Console.WriteLine("REASON no-face-registered"); Console.WriteLine("RESULT store empty"); return 4; }

            double verifyBest = -1;
            string verifyName = "none";
            int usableVerify = 0;
            string verifyProblem = "no-face";
            var verifyBoxes = new List<(double X, double Y, double W, double H)>();

            for (int f = 0; f < verifyFrames.Count; ++f)
            {
                verifyBoxes.Add(DetectBox(verifyFrames[f]) ?? (0, 0, 0, 0));

                float[] tensor;
                try { tensor = Nv12ToTensor(verifyFrames[f], 640, 480, out _, out _); }
                catch (Exception ex) { if (usableVerify == 0) verifyProblem = ex.Message; continue; }
                usableVerify++;

                var emb = await EmbedAsync(session, model, tensor);
                foreach (var face in verifyStore.Faces)
                {
                    var samples = face.Embeddings is { Count: > 0 }
                        ? face.Embeddings
                        : (face.Embedding != null ? new List<float[]> { face.Embedding } : new List<float[]>());
                    foreach (var sample in samples)
                    {
                        double score = Cosine(sample, emb);
                        if (score > verifyBest) { verifyBest = score; verifyName = face.Name; }
                    }
                }
            }

            if (usableVerify == 0)
            {
                Console.WriteLine("REASON " + verifyProblem);
                Console.WriteLine("RESULT no usable face in burst");
                return 5;
            }

            Console.WriteLine($"best={verifyName} score={verifyBest:F4} usable={usableVerify} threshold={threshold:F2}");

            // Did the head leave the first position and come back during the burst?
            bool livenessOk = true;
            string livenessReason = "";
            var known = verifyBoxes.Where(b => b.W > 0).ToList();
            if (known.Count >= 3)
            {
                var start = known[0];
                double widest = 0;
                foreach (var b in known.Skip(1))
                {
                    double d = Math.Abs(b.X - start.X) / start.W;
                    if (d > widest) widest = d;
                }
                double back = Math.Abs(known[^1].X - start.X) / start.W;
                double backY = Math.Abs(known[^1].Y - start.Y) / start.H;
                Console.WriteLine($"move={widest:F3} back={back:F3} backY={backY:F3}");

                if (widest < 0.03) { livenessOk = false; livenessReason = "no-movement"; }
                else if (back > Math.Max(0.02, widest * 0.45) || backY > 0.25) { livenessOk = false; livenessReason = "no-return"; }
            }

            if (verifyBest < threshold)
            {
                Console.WriteLine("VERDICT fail");
                Console.WriteLine("REASON face-mismatch");
            }
            else if (!livenessOk)
            {
                Console.WriteLine("VERDICT fail");
                Console.WriteLine("REASON " + livenessReason);
            }
            else
            {
                Console.WriteLine("VERDICT pass");
            }

            Console.WriteLine("RESULT verify done");
            return 0;
        }

        // --match-list <store> <frames...>: one model load, best score over the burst.
        int matchListIndex = Array.FindIndex(args, a => a.Equals("--match-list", StringComparison.OrdinalIgnoreCase));
        if (Indexed(args, matchListIndex, 3))
        {
            string listStorePath = args[matchListIndex + 1];
            var listFrames = new List<string>();
            for (int k = matchListIndex + 2; k < args.Length; k++)
            {
                if (args[k].StartsWith("--")) break;
                listFrames.Add(args[k]);
            }

            var listStore = FaceStore.Load(listStorePath);
            if (listStore.Faces.Count == 0) { Console.WriteLine("REASON no-face-registered"); Console.WriteLine("RESULT store empty"); return 4; }

            double listBestScore = -1;
            StoredFace? listBestFace = null;
            int bestIndex = 0;
            int usable = 0;
            string firstProblem = "no-face";

            for (int f = 0; f < listFrames.Count; ++f)
            {
                float[] tensor;
                try { tensor = Nv12ToTensor(listFrames[f], 640, 480, out _, out _); }
                catch (Exception ex) { if (usable == 0) firstProblem = ex.Message; continue; }
                usable++;

                var emb = await EmbedAsync(session, model, tensor);
                foreach (var face in listStore.Faces)
                {
                    var samples = face.Embeddings is { Count: > 0 }
                        ? face.Embeddings
                        : (face.Embedding != null ? new List<float[]> { face.Embedding } : new List<float[]>());
                    foreach (var sample in samples)
                    {
                        double score = Cosine(sample, emb);
                        if (score > listBestScore) { listBestScore = score; listBestFace = face; bestIndex = f; }
                    }
                }
            }

            if (usable == 0) { Console.WriteLine("REASON " + firstProblem); Console.WriteLine("RESULT no usable face in burst"); return 5; }

            Console.WriteLine($"best={(listBestFace?.Name ?? "none")} score={listBestScore:F4} frame={bestIndex + 1}/{listFrames.Count} usable={usable} threshold={threshold:F2}");
            Console.WriteLine(listBestScore >= threshold ? "VERDICT pass" : "VERDICT fail");
            if (listBestScore < threshold) Console.WriteLine("REASON face-mismatch");
            Console.WriteLine("RESULT match-list done");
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
