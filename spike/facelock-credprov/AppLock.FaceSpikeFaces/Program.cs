using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AppLock.FaceSpikeFaces;

// Face list helper for the settings page of the Face Lock spike.
// Adds, lists and removes faces for the lock screen. Needs administrator rights.
//   --list                      list faces (also writes a public name list)
//   --add --name <name>         take 4 pictures and add one face
//   --remove --id <id>          remove one face
internal static class Program
{
    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "FaceLock");

    private static string StoreFile => Path.Combine(DataDir, "faces.json");
    // C:\Users\Public is readable by the app without administrator rights.
    private static string PublicDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "..", "AppLock");
    private static string PublicList => Path.Combine(PublicDir, "faces.public");
    private static string PublicStatus => Path.Combine(PublicDir, "faces.last");
    private static string PublicTileState => Path.Combine(PublicDir, "tile.state");
    private static string PublicTest => Path.Combine(PublicDir, "test.last");
    private static string PolicyFile => Path.Combine(DataDir, "policy.json");
    private static string PublicPolicy => Path.Combine(PublicDir, "policy.state");
    private static string PreviewFlag => Path.Combine(DataDir, "preview.flag");
    private static string ConfirmFlag => Path.Combine(DataDir, "confirm.flag");
    private static string RingFlag => Path.Combine(DataDir, "ring.flag");
    private static string RingScheduleFile => Path.Combine(DataDir, "ring.schedule");
    private static string ArmedFlag => Path.Combine(DataDir, "armed.flag");
    private static string AttemptsFile => Path.Combine(DataDir, "attempts.json");
    private static string FramePath => Path.Combine(Path.GetTempPath(), "facespike-add", "probe.nv12");

    private static string InstallDir => AppContext.BaseDirectory;
    private static string ProbeExe => Path.Combine(InstallDir, "AppLock.FaceSpikeProbe.exe");
    private static string MatchExe => Path.Combine(InstallDir, "match", "AppLock.FaceSpikeMatch.exe");
    private static string ModelFile => Path.Combine(InstallDir, "match", "face_recognition_sface_2021dec.onnx");

    private static int Main(string[] args)
    {
        if (!IsAdmin()) return Elevate(args);
        Directory.CreateDirectory(DataDir);

        try
        {
            if (args.Contains("--list", StringComparer.OrdinalIgnoreCase)) return List();
            if (args.Contains("--add", StringComparer.OrdinalIgnoreCase)) return Add(args);
            if (args.Contains("--remove", StringComparer.OrdinalIgnoreCase)) return Remove(args);
            if (args.Contains("--on", StringComparer.OrdinalIgnoreCase)) return SetTile(true, args);
            if (args.Contains("--off", StringComparer.OrdinalIgnoreCase)) return SetTile(false, args);
            if (args.Contains("--status", StringComparer.OrdinalIgnoreCase)) return PrintTileState();
            if (args.Contains("--test", StringComparer.OrdinalIgnoreCase)) return Test();
            if (args.Contains("--preview", StringComparer.OrdinalIgnoreCase)) return SetPreview(args);
            if (args.Contains("--confirm", StringComparer.OrdinalIgnoreCase)) return SetConfirm(args);
            if (args.Contains("--ring", StringComparer.OrdinalIgnoreCase)) return SetRing(args);
            if (args.Contains("--ring-schedule", StringComparer.OrdinalIgnoreCase)) return SetRingSchedule(args);
            Console.WriteLine("usage: --list | --add --name <name> | --remove --id <id> | --on | --off | --status");
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR " + ex.Message);
            return 1;
        }
    }

    // Live picture at the lock screen: the service then takes a picture about once a second.
    private static int SetPreview(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--preview", StringComparison.OrdinalIgnoreCase));
        string value = i >= 0 && i + 1 < args.Length ? args[i + 1].Trim().ToLowerInvariant() : "";
        bool on = value is "on" or "1" or "true";

        if (on) File.WriteAllText(PreviewFlag, "on");
        else try { File.Delete(PreviewFlag); } catch { }

        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(Path.Combine(PublicDir, "preview.state"), on ? "on" : "off", new UTF8Encoding(false));
        }
        catch { }

        Console.WriteLine(on ? "preview on" : "preview off");
        return 0;
    }

    // Confirm step at the lock screen: a face match waits for Enter or a click
    // on the "Go to screen" link, then ends after a few seconds.
    private static int SetConfirm(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--confirm", StringComparison.OrdinalIgnoreCase));
        string value = i >= 0 && i + 1 < args.Length ? args[i + 1].Trim().ToLowerInvariant() : "";
        bool on = value is "on" or "1" or "true";

        if (on) File.WriteAllText(ConfirmFlag, "on");
        else try { File.Delete(ConfirmFlag); } catch { }

        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(Path.Combine(PublicDir, "confirm.state"), on ? "on" : "off", new UTF8Encoding(false));
        }
        catch { }

        Console.WriteLine(on ? "confirm on" : "confirm off");
        return 0;
    }

    // Ring light at the lock screen. The app turns it on; the lock-screen tile
    // shows a "Ring light" checkbox so the user can switch it off for one sign-in.
    private static int SetRing(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--ring", StringComparison.OrdinalIgnoreCase));
        string value = i >= 0 && i + 1 < args.Length ? args[i + 1].Trim().ToLowerInvariant() : "";
        bool on = value is "on" or "1" or "true";

        if (on) File.WriteAllText(RingFlag, "on");
        else try { File.Delete(RingFlag); } catch { }

        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(Path.Combine(PublicDir, "ring.state"), on ? "on" : "off", new UTF8Encoding(false));
        }
        catch { }

        Console.WriteLine(on ? "ring on" : "ring off");
        return 0;
    }

    // Daily window for the ring light: "HH:mm-HH:mm" in local time, or "off" for always.
    private static int SetRingSchedule(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--ring-schedule", StringComparison.OrdinalIgnoreCase));
        string value = i >= 0 && i + 1 < args.Length ? args[i + 1].Trim() : "";

        string state = "off";
        if (value.Length > 0 && !value.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = value.Split('-');
            if (parts.Length != 2 || !TryClock(parts[0], out int startMin) || !TryClock(parts[1], out int endMin))
            {
                Console.WriteLine("ERROR ring schedule must be HH:mm-HH:mm or off");
                return 1;
            }
            state = $"{startMin / 60:00}:{startMin % 60:00}-{endMin / 60:00}:{endMin % 60:00}";
            File.WriteAllText(RingScheduleFile, state);
        }
        else
        {
            try { File.Delete(RingScheduleFile); } catch { }
        }

        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(Path.Combine(PublicDir, "ring.schedule.state"), state, new UTF8Encoding(false));
        }
        catch { }

        Console.WriteLine("ring schedule " + state);
        return 0;
    }

    private static bool TryClock(string text, out int minutes)
    {
        minutes = 0;
        string[] hm = text.Trim().Split(':');
        if (hm.Length != 2) return false;
        if (!int.TryParse(hm[0], out int h) || !int.TryParse(hm[1], out int m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        minutes = h * 60 + m;
        return true;
    }

    // Takes two pictures now and reports what the lock screen would decide.
    private static int Test()
    {
        MigrateOldEnrollment();
        if (LoadStore().Faces.Count == 0)
        {
            WriteTest("No face is registered. Add your face first.");
            return 3;
        }
        if (!File.Exists(ProbeExe) || !File.Exists(MatchExe) || !File.Exists(ModelFile))
        {
            WriteTest("The face tool files are missing. Run the installer again.");
            return 2;
        }

        // Same as the lock screen: one camera session, seven pictures 300 ms apart.
        string work = Path.Combine(Path.GetTempPath(), "facespike-test");
        Directory.CreateDirectory(work);
        foreach (var old in Directory.GetFiles(work, "burst.*.nv12")) { try { File.Delete(old); } catch { } }

        Run(ProbeExe, $"\"{Path.Combine(work, "burst")}\" --frames 7 --interval 300");

        var frames = Directory.GetFiles(work, "burst.*.nv12").OrderBy(f => f).ToList();
        if (frames.Count == 0)
        {
            WriteTest("The camera did not answer. Close other apps that use the camera, then try again.");
            return 4;
        }

        string quoted = string.Join(" ", frames.ConvertAll(f => "\"" + f + "\""));
        string matchOut = Run(MatchExe, $"\"{ModelFile}\" --match-list \"{StoreFile}\" {quoted} --threshold 0.72");
        string moveOut = frames.Count >= 2 ? Run(MatchExe, $"\"{ModelFile}\" --move {quoted}") : string.Empty;

        string text = Describe(matchOut, moveOut);
        WriteTest(text);
        Console.WriteLine(text);
        return 0;
    }

    private static string Describe(string matchOut, string moveOut)
    {
        string? reason = null;
        string? score = null;
        foreach (var raw in matchOut.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("REASON ", StringComparison.Ordinal)) reason = line[7..].Trim();
            if (line.StartsWith("best=", StringComparison.Ordinal)) score = line;
        }

        if (reason == "no-face") return "No face found. Look straight at the camera in good light, then try again.";
        if (reason == "dark") return "The picture is too dark. Clean the lens or sit in a brighter place.";
        if (reason == "blurry") return "The camera cannot see clearly. Clean the lens, then try again.";

        bool moved = moveOut.Contains("VERDICT moved", StringComparison.Ordinal);
        string moveText = string.Empty;
        foreach (var raw in moveOut.Split('\n'))
            if (raw.Contains("move=")) moveText = raw.Trim();

        bool pass = matchOut.Contains("VERDICT pass", StringComparison.Ordinal);
        string head = pass
            ? "Face matched (" + (score ?? "score unknown") + "). The lock screen would unlock."
            : "Face did not match (" + (score ?? "score unknown") + "). Another face is registered.";

        string tail = moved
            ? "Turn-and-return check passed (" + moveText + ")."
            : "Turn-and-return check would refuse: look to one side and back in about 2 seconds, in good light.";

        return head + " " + tail;
    }

    private static void WriteTest(string text)
    {
        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(PublicTest, text + "\n", new UTF8Encoding(false));
        }
        catch { }
    }

    // Turns the lock-screen tile on or off. Files, faces and the stored password stay.
    // --threshold, --tile-disable, --cooldown and --after let the app apply its settings.
    private static int SetTile(bool on, string[] args)
    {
        MigrateOldEnrollment();

        if (on)
        {
            ApplyPolicy(args);
            if (LoadStore().Faces.Count == 0)
            {
                WriteTileState(false);
                Console.WriteLine("ERROR no face is registered; add a face first");
                WriteStatus("Add your face first. The lock-screen tile needs at least one face.");
                return 3;
            }

            File.WriteAllText(ArmedFlag, "armed");
            try { File.Delete(AttemptsFile); } catch { }
            try { File.Delete(Path.Combine(DataDir, "cooldown.json")); } catch { }
            Run("sc.exe", "start AppLockFaceUnlock");
        }
        else
        {
            try { File.Delete(ArmedFlag); } catch { }
            Run("sc.exe", "stop AppLockFaceUnlock");
        }

        WriteTileState(on);
        Console.WriteLine(on ? "tile on" : "tile off");
        return 0;
    }

    // Writes the service policy from the app settings, keeps the current values for anything
    // the caller does not send, and publishes a readable copy.
    private static void ApplyPolicy(string[] args)
    {
        double threshold = ReadNumber(args, "--threshold", 0);
        int tileDisable = (int)ReadNumber(args, "--tile-disable", 0);
        int cooldown = (int)ReadNumber(args, "--cooldown", 0);
        int after = (int)ReadNumber(args, "--after", 0);

        if (threshold <= 0 && tileDisable <= 0 && cooldown <= 0 && after <= 0) return;

        double currentThreshold = 0.72;
        int currentDisable = 10, currentCooldown = 15, currentAfter = 5;
        if (File.Exists(PolicyFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(PolicyFile));
                var root = doc.RootElement;
                if (root.TryGetProperty("matchThreshold", out var t) && t.TryGetDouble(out double tv)) currentThreshold = tv;
                if (root.TryGetProperty("failuresBeforeTileDisabled", out var d) && d.TryGetInt32(out int dv)) currentDisable = dv;
                if (root.TryGetProperty("cooldownSeconds", out var c) && c.TryGetInt32(out int cv)) currentCooldown = cv;
                if (root.TryGetProperty("failuresBeforeCooldown", out var a) && a.TryGetInt32(out int av)) currentAfter = av;
            }
            catch { }
        }

        if (threshold > 0) currentThreshold = Math.Round(threshold, 2);
        if (tileDisable > 0) currentDisable = tileDisable;
        if (cooldown > 0) currentCooldown = cooldown;
        if (after > 0) currentAfter = after;

        var policy = new
        {
            failuresBeforeTileDisabled = currentDisable,
            matchThreshold = currentThreshold,
            failuresBeforeCooldown = currentAfter,
            cooldownSeconds = currentCooldown
        };
        File.WriteAllText(PolicyFile, JsonSerializer.Serialize(policy));

        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(PublicPolicy,
                $"threshold={currentThreshold:0.00} tileDisable={currentDisable} cooldown={currentCooldown} after={currentAfter}",
                new UTF8Encoding(false));
        }
        catch { }
    }

    private static double ReadNumber(string[] args, string name, double fallback)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            return v;
        return fallback;
    }

    private static int PrintTileState()
    {
        bool on = File.Exists(ArmedFlag);
        WriteTileState(on);
        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(Path.Combine(PublicDir, "preview.state"),
                File.Exists(PreviewFlag) ? "on" : "off", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(PublicDir, "confirm.state"),
                File.Exists(ConfirmFlag) ? "on" : "off", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(PublicDir, "ring.state"),
                File.Exists(RingFlag) ? "on" : "off", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(PublicDir, "ring.schedule.state"),
                File.Exists(RingScheduleFile) ? File.ReadAllText(RingScheduleFile).Trim() : "off", new UTF8Encoding(false));
        }
        catch { }
        Console.WriteLine(on ? "on" : "off");
        return 0;
    }

    private static void WriteTileState(bool on)
    {
        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(PublicTileState, on ? "on" : "off", new UTF8Encoding(false));
        }
        catch { }
    }

    private static int List()
    {
        var store = LoadStore();
        foreach (var face in store.Faces)
            Console.WriteLine($"FACE|{face.Id}|{face.Name}|{face.CreatedUtc:O}");
        WritePublicList(store);
        Console.WriteLine($"COUNT|{store.Faces.Count}");
        return 0;
    }

    private static int Add(string[] args)
    {
        int n = Array.FindIndex(args, a => a.Equals("--name", StringComparison.OrdinalIgnoreCase));
        string name = n >= 0 && n + 1 < args.Length ? args[n + 1] : "Face";

        if (!File.Exists(ProbeExe)) { Console.WriteLine("ERROR probe missing: " + ProbeExe); return 2; }
        if (!File.Exists(MatchExe)) { Console.WriteLine("ERROR match tool missing: " + MatchExe); return 2; }
        if (!File.Exists(ModelFile)) { Console.WriteLine("ERROR model missing: " + ModelFile); return 2; }

        Console.WriteLine("Look at the camera. Taking 4 pictures...");
        string work = Path.Combine(Path.GetTempPath(), "facespike-add");
        Directory.CreateDirectory(work);
        foreach (var old in Directory.GetFiles(work, "*.nv12")) File.Delete(old);

        var frames = new List<string>();
        Run("sc.exe", "stop AppLockFaceUnlock");
        try
        {
            Thread.Sleep(2500);
            for (int i = 1; i <= 4; i++)
            {
                try { File.Delete(FramePath); } catch { }
                var probe = Run(ProbeExe, $"\"{FramePath}\"");
                Thread.Sleep(400);
                if (File.Exists(FramePath))
                {
                    string copy = Path.Combine(work, $"f{i}.nv12");
                    File.Copy(FramePath, copy, overwrite: true);
                    frames.Add(copy);
                    Console.WriteLine($"picture {i} taken");
                }
                else
                {
                    Console.WriteLine($"picture {i} failed: {probe.Trim().Replace("\r", string.Empty).Replace("\n", " | ")}");
                }
                Thread.Sleep(1500);
            }

            if (frames.Count == 0)
            {
                Console.WriteLine("ERROR no picture taken. Check the camera and try again.");
                WriteStatus("Picture failed. Check that no other app uses the camera, clean the lens, and try again.");
                return 3;
            }

            var arguments = new StringBuilder();
            arguments.Append($"\"{ModelFile}\" --add \"{StoreFile}\" \"{name}\"");
            foreach (string frame in frames) arguments.Append($" \"{frame}\"");

            string output = Run(MatchExe, arguments.ToString());
            foreach (var line in output.Split('\n'))
                if (line.Trim().Length > 0) Console.WriteLine(line.TrimEnd());

            if (!output.Contains("RESULT add done", StringComparison.Ordinal))
            {
                Console.WriteLine("ERROR the face was not added. Light your face and try again.");
                WriteStatus("Picture too dark, blurry, or no face found. Sit in a bright place, clean the lens, and try again.");
                return 4;
            }

            try { File.Delete(AttemptsFile); } catch { }
            File.WriteAllText(ArmedFlag, "armed");
            WritePublicList(LoadStore());
            Console.WriteLine("OK face added and the lock-screen tile is ready");
            WriteStatus($"Face \"{name}\" added. {frames.Count} pictures used.");
            return 0;
        }
        finally
        {
            Run("sc.exe", "start AppLockFaceUnlock");
        }
    }

    private static int Remove(string[] args)
    {
        int n = Array.FindIndex(args, a => a.Equals("--id", StringComparison.OrdinalIgnoreCase));
        string id = n >= 0 && n + 1 < args.Length ? args[n + 1] : string.Empty;
        if (id.Length == 0) { Console.WriteLine("ERROR --id is missing"); return 1; }

        var store = LoadStore();
        int removed = store.Faces.RemoveAll(f => f.Id == id);
        if (removed == 0) { Console.WriteLine("ERROR no face with id " + id); return 2; }

        SaveStore(store);
        WritePublicList(store);
        WriteStatus("Face removed.");

        if (store.Faces.Count == 0)
        {
            Console.WriteLine("WARN no face is left; the lock-screen tile stays hidden until you add one");
        }
        Console.WriteLine($"OK removed {removed} face");
        return 0;
    }

    // The service writes this small name list. It has no face data, so the app can read it as the user.
    private static void WritePublicList(FaceStore store)
    {
        Directory.CreateDirectory(PublicDir);
        var lines = new StringBuilder();
        foreach (var face in store.Faces)
            lines.Append($"{face.Id}\t{face.Name}\t{face.CreatedUtc:O}\n");
        File.WriteAllText(PublicList, lines.ToString(), new UTF8Encoding(false));   // no BOM: the app reads line 1 as the id
    }

    private static void WriteStatus(string text)
    {
        try
        {
            Directory.CreateDirectory(PublicDir);
            File.WriteAllText(PublicStatus, text + "\n", new UTF8Encoding(false));
        }
        catch { }
    }

    private static FaceStore LoadStore()
    {
        MigrateOldEnrollment();
        if (!File.Exists(StoreFile)) return new FaceStore();
        try
        {
            return JsonSerializer.Deserialize<FaceStore>(File.ReadAllText(StoreFile)) ?? new FaceStore();
        }
        catch { return new FaceStore(); }
    }

    // Old installs kept one face in enroll.json. Copy it into the list once.
    private static void MigrateOldEnrollment()
    {
        try
        {
            string old = Path.Combine(DataDir, "enroll.json");
            if (File.Exists(StoreFile) || !File.Exists(old)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(old));
            if (!doc.RootElement.TryGetProperty("embedding", out var emb)) return;
            var embedding = JsonSerializer.Deserialize<float[]>(emb.GetRawText());
            if (embedding == null) return;

            var store = new FaceStore();
            store.Faces.Add(new StoredFace
            {
                Id = "migrated",
                Name = "My face",
                CreatedUtc = File.GetLastWriteTimeUtc(old),
                Embedding = embedding
            });
            SaveStore(store);
        }
        catch { }
    }

    private static void SaveStore(FaceStore store)
    {
        File.WriteAllText(StoreFile, JsonSerializer.Serialize(store));
    }

    private static string Run(string exe, string arguments)
    {
        try
        {
            var info = new ProcessStartInfo(exe, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) return string.Empty;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(60000);
            return output;
        }
        catch (Exception ex)
        {
            return "failed: " + ex.Message;
        }
    }

    private static int Elevate(string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath ?? "AppLock.FaceSpikeFaces.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
                RedirectStandardOutput = false
            };
            foreach (string a in args) info.ArgumentList.Add(a);
            Process.Start(info);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Administrator rights are required: " + ex.Message);
            return 1;
        }
    }

    private static bool IsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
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
}
