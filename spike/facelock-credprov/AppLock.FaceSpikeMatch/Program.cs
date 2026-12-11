using Windows.AI.MachineLearning;
using Windows.Media;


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

                var e1 = await EmbedAsync(session, model, Nv12ToTensor(first, 640, 480));
                var e2 = await EmbedAsync(session, model, Nv12ToTensor(second, 640, 480));
                Console.WriteLine($"embedding length={e1.Length}");
                Console.WriteLine($"score={Cosine(e1, e2):F4}");
                Console.WriteLine("RESULT frame match done");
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

    private static float[] Nv12ToTensor(string path, int width, int height)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < width * height) throw new Exception("frame is too small: " + raw.Length);
        const int crop = Size;
        int x0 = (width - crop) / 2, y0 = (height - crop) / 2;
        var values = new float[3 * crop * crop];
        for (int y = 0; y < crop; y++)
            for (int x = 0; x < crop; x++)
            {
                float luma = raw[(y0 + y) * width + (x0 + x)] / 255f;
                for (int c = 0; c < 3; c++) values[c * crop * crop + y * crop + x] = luma;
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
}
