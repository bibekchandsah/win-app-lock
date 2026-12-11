using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace AppLock.FaceSpikeService;

// Spike service. Proves three things before real Face Lock work starts:
// 1) a SYSTEM service can hold the camera while a user session is locked,
// 2) a local named pipe can hand one credential to the sign-in tile,
// 3) every failure path leaves the normal password tile untouched.
internal static class Program
{
    private const string ServiceName = "AppLockFaceSpike";
    private const string PipeName = "AppLockFaceSpike";

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "AppLock", "FaceSpike");

    private static string ArmedFlag => Path.Combine(DataDir, "armed.flag");
    private static string GrantFile => Path.Combine(DataDir, "grant.txt");
    private static string ProbeTrigger => Path.Combine(DataDir, "probe.now");
    private static string AllowAnyFlag => Path.Combine(DataDir, "allowany.flag");
    private static string AttemptsFile => Path.Combine(DataDir, "attempts.json");
    private static string PolicyFile => Path.Combine(DataDir, "policy.json");
    private static string PassFile => Path.Combine(DataDir, "pass.bin");
    private static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes("AppLock.FaceSpike.v1");

    private static readonly CancellationTokenSource Stopping = new();
    private static ManualResetEventSlim? StopEvent;
    private static IntPtr StatusHandle = IntPtr.Zero;
    private static ServiceMainDelegate? _serviceMain;   // keep the delegate alive

    // ── SCM plumbing ─────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_TABLE_ENTRY
    {
        public IntPtr lpServiceName;
        public IntPtr lpServiceProc;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainDelegate(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ServiceControlHandlerDelegate(int control, int eventType, IntPtr eventData, IntPtr context);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW(IntPtr serviceTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(
        string serviceName, ServiceControlHandlerDelegate handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr handle, ref SERVICE_STATUS status);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;
    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_ACCEPT_STOP = 1;
    private const int SERVICE_CONTROL_STOP = 1;

    private static void SetState(uint state)
    {
        if (StatusHandle == IntPtr.Zero) return;
        var status = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = state,
            dwControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP : 0
        };
        SetServiceStatus(StatusHandle, ref status);
    }

    private static int ControlHandler(int control, int eventType, IntPtr eventData, IntPtr context)
    {
        if (control == SERVICE_CONTROL_STOP)
        {
            SetState(SERVICE_STOP_PENDING);
            Stopping.Cancel();
            StopEvent?.Set();
        }
        return 0;
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        StopEvent = new ManualResetEventSlim(false);
        var handler = new ServiceControlHandlerDelegate(ControlHandler);
        StatusHandle = RegisterServiceCtrlHandlerExW(ServiceName, handler, IntPtr.Zero);
        SetState(SERVICE_RUNNING);
        GC.KeepAlive(handler);

        try
        {
            RunWork();
        }
        catch (Exception ex)
        {
            Log("fatal: " + ex);
            SetState(SERVICE_STOPPED);
            return;
        }

        StopEvent.Wait();
        SetState(SERVICE_STOPPED);
    }

    private static int Main(string[] args)
    {
        Directory.CreateDirectory(DataDir);

        if (args.Contains("--console", StringComparer.OrdinalIgnoreCase))
        {
            Log("console mode start, session=" + WTSGetActiveConsoleSessionId());
            RunWork();
            StopEvent = new ManualResetEventSlim(false);
            Console.ReadLine();
            Stopping.Cancel();
            return 0;
        }

        _serviceMain = new ServiceMainDelegate(ServiceMain);
        var table = new SERVICE_TABLE_ENTRY[2];
        table[0].lpServiceName = Marshal.StringToHGlobalUni(ServiceName);
        table[0].lpServiceProc = Marshal.GetFunctionPointerForDelegate(_serviceMain);
        table[1].lpServiceName = IntPtr.Zero;
        table[1].lpServiceProc = IntPtr.Zero;

        int size = Marshal.SizeOf<SERVICE_TABLE_ENTRY>();
        IntPtr tablePtr = Marshal.AllocHGlobal(size * table.Length);
        for (int i = 0; i < table.Length; i++)
            Marshal.StructureToPtr(table[i], tablePtr + (i * size), false);

        if (!StartServiceCtrlDispatcherW(tablePtr))
        {
            int error = Marshal.GetLastWin32Error();
            Console.Error.WriteLine($"Not started by the service manager (error {error}). Run with --console.");
            Marshal.FreeHGlobal(tablePtr);
            Marshal.FreeHGlobal(table[0].lpServiceName);
            return error == 0 ? 1 : error;
        }

        Marshal.FreeHGlobal(tablePtr);
        Marshal.FreeHGlobal(table[0].lpServiceName);
        return 0;
    }

    // ── Work ─────────────────────────────────────────────────────────────────

    private static void RunWork()
    {
        Log($"service start. session={WTSGetActiveConsoleSessionId()}, data={DataDir}");
        Directory.CreateDirectory(DataDir);

        _ = Task.Run(ProbeLoopAsync);
        _ = Task.Run(PipeLoopAsync);
    }

    private static async Task ProbeLoopAsync()
    {
        await RunProbeAsync();
        int ticks = 0;
        while (!Stopping.IsCancellationRequested)
        {
            try
            {
                if (File.Exists(ProbeTrigger))
                {
                    File.Delete(ProbeTrigger);
                    await RunProbeAsync();
                }

                // Every 30 s, so a locked-screen probe is visible in camera.log by time.
                if (++ticks >= 15)
                {
                    ticks = 0;
                    await RunProbeAsync();
                }

                // Not locked (no LogonUI) means the user signed in: start the next lock fresh.
                if (!IsLogonUiRunning())
                {
                    if (File.Exists(AttemptsFile))
                    {
                        WriteAttempts(0);
                        Log("signed in: failure count reset to 0");
                    }

                    if (!File.Exists(ArmedFlag))
                    {
                        File.WriteAllText(ArmedFlag, "armed");
                        Log("signed in: tile armed for the next lock");
                    }
                }
            }
            catch (Exception ex)
            {
                Log("probe trigger failed: " + ex.Message);
            }
            await Task.Delay(2000, Stopping.Token).ContinueWith(_ => { });
        }
    }

    private static bool IsLogonUiRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("LogonUI");
            bool running = processes.Length > 0;
            foreach (var p in processes) p.Dispose();
            return running;
        }
        catch { return true; }   // unsure means "locked": do not re-arm
    }

    private static async Task RunProbeAsync()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "AppLock.FaceSpikeProbe.exe");
        if (!File.Exists(exe))
        {
            Log("probe missing: " + exe);
            return;
        }

        try
        {
            var info = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) { Log("probe did not start"); return; }

            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000)) { process.Kill(true); output += "\n(probe timeout)"; }

            string text = $"\n==== probe {DateTimeOffset.Now:O} exit={process.ExitCode} ====\n{output}{error}";
            File.AppendAllText(Path.Combine(DataDir, "camera.log"), text);
            Log($"probe ran, exit={process.ExitCode}");
        }
        catch (Exception ex)
        {
            Log("probe error: " + ex.Message);
            File.AppendAllText(Path.Combine(DataDir, "camera.log"), $"\nprobe error: {ex}\n");
        }
    }

    private static async Task PipeLoopAsync()
    {
        while (!Stopping.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(Stopping.Token);
                await HandleClientAsync(server);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log("pipe error: " + ex.Message);
                await Task.Delay(1000);
            }
        }
    }

    private static async Task HandleClientAsync(NamedPipeServerStream server)
    {
        string clientPath = "unknown";
        try
        {
            GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out uint pid);
            try { clientPath = Process.GetProcessById((int)pid).MainModule?.FileName ?? "unknown"; }
            catch { clientPath = $"pid {pid}"; }
        }
        catch { }

        var buffer = new byte[512];
        int read = await server.ReadAsync(buffer, 0, buffer.Length);
        string request = Encoding.UTF8.GetString(buffer, 0, Math.Max(read, 0)).Trim();

        Log($"pipe client={clientPath} request={request}");

        int limit = ReadAttemptLimit();
        int attempts = ReadAttempts();
        if (!HasCredential() || !File.Exists(ArmedFlag))
        {
            await RespondAsync(server, "NONE\n");
            Log("no credential available");
            return;
        }
        if (attempts >= limit)
        {
            await RespondAsync(server, "NONE\n");
            Log($"refused: {attempts} attempts used, limit {limit}. The password tile still works.");
            return;
        }

        // The face must match before any credential is handed out.
        if (!await TryFaceAsync())
        {
            await RespondAsync(server, "DENY\n");
            WriteAttempts(attempts + 1);
            if (attempts + 1 >= limit)
            {
                File.Delete(ArmedFlag);
                Log($"tile disabled for this sign-in after {limit} attempts");
            }
            Log("denied: the face did not match. The password tile still works.");
            return;
        }

        bool isLogonUi = clientPath.EndsWith("LogonUI.exe", StringComparison.OrdinalIgnoreCase);
        bool allowAny = File.Exists(AllowAnyFlag);
        if (!isLogonUi && !allowAny)
        {
            await RespondAsync(server, "NONE\n");
            Log("refused: client is not LogonUI");
            return;
        }

        try
        {
            if (!TryReadCredential(out string user, out string secret))
            {
                await RespondAsync(server, "NONE\n");
                Log("credential could not be read");
                return;
            }

            await RespondAsync(server, user + "\n" + secret + "\n");
            // A match is not a failure: the failure counter starts again.
            WriteAttempts(0);
            Log($"grant released for user={user} after a match; failure count {attempts} -> 0 of {limit}");
        }
        catch (Exception ex)
        {
            await RespondAsync(server, "NONE\n");
            Log("grant read failed: " + ex.Message);
        }
    }

    private static bool HasCredential() => File.Exists(PassFile) || File.Exists(GrantFile);

    // The encrypted file from AppLock.FaceSpikeProvision comes first; grant.txt is for tests.
    private static bool TryReadCredential(out string user, out string password)
    {
        user = string.Empty;
        password = string.Empty;

        try
        {
            if (File.Exists(PassFile))
            {
                byte[] sealedBytes = File.ReadAllBytes(PassFile);
                byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(
                    sealedBytes, Entropy, System.Security.Cryptography.DataProtectionScope.LocalMachine);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(plain);
                    user = doc.RootElement.GetProperty("user").GetString() ?? string.Empty;
                    password = doc.RootElement.GetProperty("password").GetString() ?? string.Empty;
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
                }
                return user.Length > 0 && password.Length > 0;
            }

            if (File.Exists(GrantFile))
            {
                string[] lines = File.ReadAllLines(GrantFile, Encoding.UTF8);
                if (lines.Length < 2) return false;
                user = lines[0].Trim();
                password = lines[1];
                return user.Length > 0 && password.Length > 0;
            }
        }
        catch (Exception ex)
        {
            Log("credential read failed: " + ex.Message);
        }

        return false;
    }

    private static double ReadMatchThreshold()
    {
        try
        {
            if (File.Exists(PolicyFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PolicyFile));
                if (doc.RootElement.TryGetProperty("matchThreshold", out var v) && v.TryGetDouble(out double t) && t > 0 && t <= 1)
                    return t;
            }
        }
        catch { }
        return 0.80;
    }

    // Takes one camera frame and compares it with the enrollment. Any problem means "no".
    private static async Task<bool> TryFaceAsync()
    {
        string matchExe = Path.Combine(AppContext.BaseDirectory, "match", "AppLock.FaceSpikeMatch.exe");
        string model = Path.Combine(AppContext.BaseDirectory, "match", "face_recognition_sface_2021dec.onnx");
        string enrollment = Path.Combine(DataDir, "enroll.json");
        const string frame = @"C:\Users\Public\facespike-frame.nv12";

        if (!File.Exists(matchExe) || !File.Exists(model)) { Log("face match files missing in " + Path.Combine(AppContext.BaseDirectory, "match")); return false; }
        if (!File.Exists(enrollment)) { Log("no enrollment; face sign-in refused"); return false; }

        // Never match a picture left over from an earlier attempt.
        try { File.Delete(frame); } catch { }
        DateTime startedUtc = DateTime.UtcNow;

        await RunProbeAsync();
        if (!File.Exists(frame)) { Log("no camera frame; the camera did not answer"); return false; }

        DateTime writtenUtc = File.GetLastWriteTimeUtc(frame);
        if (writtenUtc < startedUtc.AddSeconds(-1))
        {
            Log("camera frame is stale; refusing");
            return false;
        }

        try
        {
            var info = new ProcessStartInfo(matchExe)
            {
                Arguments = $"--compare \"{frame}\" \"{enrollment}\" --threshold {ReadMatchThreshold().ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) { Log("match did not start"); return false; }

            string output = await process.StandardOutput.ReadToEndAsync();
            output += await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000)) { process.Kill(true); output += "\n(match timeout)"; }

            File.AppendAllText(Path.Combine(DataDir, "match.log"), $"\n==== {DateTimeOffset.Now:O} exit={process.ExitCode} ====\n{output}");

            bool pass = output.Contains("VERDICT pass", StringComparison.Ordinal);
            string score = "";
            foreach (var line in output.Split('\n'))
                if (line.Contains("score=")) score = line.Trim();
            Log($"match {(pass ? "pass" : "fail")} {score}");
            return pass;
        }
        catch (Exception ex)
        {
            Log("match error: " + ex.Message);
            return false;
        }
    }

    private static int ReadAttemptLimit()
    {
        try
        {
            if (File.Exists(PolicyFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PolicyFile));
                if (doc.RootElement.TryGetProperty("failuresBeforeTileDisabled", out var v) && v.TryGetInt32(out int n) && n > 0)
                    return n;
            }
        }
        catch { }
        return 3;
    }

    private static int ReadAttempts()
    {
        try
        {
            if (File.Exists(ArmedFlag) && File.Exists(AttemptsFile) &&
                File.GetLastWriteTimeUtc(ArmedFlag) > File.GetLastWriteTimeUtc(AttemptsFile))
                return 0;

            if (File.Exists(AttemptsFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(AttemptsFile));
                if (doc.RootElement.TryGetProperty("attempts", out var v) && v.TryGetInt32(out int n))
                    return n;
            }
        }
        catch { }
        return 0;
    }

    private static void WriteAttempts(int value)
    {
        try { File.WriteAllText(AttemptsFile, "{\"attempts\":" + value + "}"); } catch { }
    }

    private static async Task RespondAsync(NamedPipeServerStream server, string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        await server.WriteAsync(data);
        await server.FlushAsync();
    }

    private static readonly object LogLock = new();

    private static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(Path.Combine(DataDir, "service.log"),
                    $"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}\n");
            }
        }
        catch { }
    }
}
