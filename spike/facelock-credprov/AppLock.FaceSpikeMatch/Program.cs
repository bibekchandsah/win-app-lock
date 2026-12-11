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
}
