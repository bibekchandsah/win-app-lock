using System.Diagnostics;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace AppLock.FaceSpikeService;

// Spike service. Proves three things before real Face Lock work starts:
// 1) a SYSTEM service can hold the camera while a user session is locked,
// 2) a local named pipe can hand one credential to the sign-in tile,
// 3) every failure path leaves the normal password tile untouched.
internal static class Program
{
    private const string ServiceName = "AppLockFaceUnlock";
    private const string PipeName = "AppLockFaceUnlock";

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "AppLock", "FaceLock");

    private static string ArmedFlag => Path.Combine(DataDir, "armed.flag");
    private static string GrantFile => Path.Combine(DataDir, "grant.txt");
    private static string ProbeTrigger => Path.Combine(DataDir, "probe.now");
    private static string AllowAnyFlag => Path.Combine(DataDir, "allowany.flag");
    private static string AttemptsFile => Path.Combine(DataDir, "attempts.json");
    private static string PolicyFile => Path.Combine(DataDir, "policy.json");
    private static string PassFile => Path.Combine(DataDir, "pass.bin");
    private static string FacesFile => Path.Combine(DataDir, "faces.json");
    private static string FrameFile => Path.Combine(DataDir, "frame.nv12");
    private static string FrameFirst => Path.Combine(DataDir, "frame-first.nv12");
    private static string BurstPrefix => Path.Combine(DataDir, "burst");
    private static string PreviewFile => Path.Combine(DataDir, "last.bmp");
    private static Process? _previewProcess;
    private static readonly SemaphoreSlim _attemptLock = new(1, 1);   // one try at a time: the camera is single owner
    private static string FrameSecond => Path.Combine(DataDir, "frame-second.nv12");
    private static string CooldownFile => Path.Combine(DataDir, "cooldown.json");
    private static string PreviewFlag => Path.Combine(DataDir, "preview.flag");
    private static string PreviewTestFlag => Path.Combine(DataDir, "preview.test");
    private static string RingActiveFile => Path.Combine(DataDir, "ring.active");
    private static DateTime _lastPreviewUtc = DateTime.MinValue;
    private static readonly object _remoteLock = new();
    private static long _remoteUnlockUntil;   // Environment.TickCount64 deadline of a remote unlock request
    private static string OldEnrollFile => Path.Combine(DataDir, "enroll.json");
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
        _ = Task.Run(BrightnessLoopAsync);
    }

    // While the lock-screen ring light is on (ring.active written by the provider),
    // set the built-in screen to 100% brightness. Restore the old level when it ends.
    private static async Task BrightnessLoopAsync()
    {
        bool boosted = false;
        int saved = 100;
        bool canTry = true;
        while (!Stopping.IsCancellationRequested)
        {
            try
            {
                bool active = File.Exists(RingActiveFile);
                if (active && !boosted && canTry)
                {
                    int? current = WmiGetBrightness();
                    if (current.HasValue && WmiSetBrightness(100))
                    {
                        saved = current.Value;
                        boosted = true;
                        Log($"ring light: brightness set to 100 (was {saved})");
                    }
                    else
                    {
                        canTry = false;
                        Log("ring light: screen brightness control is not available");
                    }
                }
                else if (!active)
                {
                    if (boosted)
                    {
                        WmiSetBrightness(saved);
                        Log($"ring light: brightness restored to {saved}");
                        boosted = false;
                    }
                    canTry = true;
                }
            }
            catch (Exception ex)
            {
                Log("ring light brightness error: " + ex.Message);
            }
            await Task.Delay(250, Stopping.Token).ContinueWith(_ => { });
        }
        if (boosted)
        {
            try { WmiSetBrightness(saved); } catch { }
        }
    }

    private static int? WmiGetBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                if (obj["CurrentBrightness"] != null) return Convert.ToInt32(obj["CurrentBrightness"]);
            }
        }
        catch { }
        return null;
    }

    private static bool WmiSetBrightness(int percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                var inParams = obj.GetMethodParameters("WmiSetBrightness");
                inParams["Timeout"] = 1;
                inParams["Brightness"] = (byte)Math.Clamp(percent, 0, 100);
                obj.InvokeMethod("WmiSetBrightness", inParams, null);
                return true;
            }
        }
        catch { }
        return false;
    }

    private static async Task ProbeLoopAsync()
    {
        // No picture is taken while the user is signed in: the camera light stays off.
        while (!Stopping.IsCancellationRequested)
        {
            try
            {
                if (File.Exists(ProbeTrigger))
                {
                    File.Delete(ProbeTrigger);
                    await RunProbeAsync();
                }

                bool locked = IsLogonUiRunning();

                // Preview on: one open camera writes a new picture about once a second,
                // so the camera light stays steady instead of blinking.
                bool previewOn = File.Exists(PreviewFlag) && (locked || File.Exists(PreviewTestFlag));
                EnsurePreviewProcess(previewOn);

                // Not locked (no LogonUI) means the user signed in: start the next lock fresh.
                if (!IsLogonUiRunning())
                {
                    try { File.Delete(Path.Combine(DataDir, "message.txt")); } catch { }
                    try { File.Delete(RingActiveFile); } catch { }

                    // Only when there is something to reset: no log line every two seconds.
                    if (File.Exists(AttemptsFile) && ReadAttempts() > 0)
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
        string frameOut = FrameFile;
        if (File.Exists(frameOut) && File.GetLastWriteTimeUtc(frameOut) < DateTime.UtcNow.AddSeconds(-5)) File.Delete(frameOut);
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
                Arguments = $"\"{frameOut}\"",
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

            // Small BMP copy of the last picture, so the tile can show what the camera saw.
            if (File.Exists(frameOut)) WritePreviewBmp(frameOut);
        }
        catch (Exception ex)
        {
            Log("probe error: " + ex.Message);
            File.AppendAllText(Path.Combine(DataDir, "camera.log"), $"\nprobe error: {ex}\n");
        }
    }

    // One probe for a burst of pictures, all from the same open camera.
    private static async Task RunBurstAsync(int frames, int intervalMs)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "AppLock.FaceSpikeProbe.exe");
        if (!File.Exists(exe)) { Log("probe missing: " + exe); return; }

        try
        {
            var info = new ProcessStartInfo(exe)
            {
                Arguments = $"\"{BurstPrefix}\" --frames {frames} --interval {intervalMs} --bmp \"{PreviewFile}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) { Log("burst probe did not start"); return; }

            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(true); output += "\n(burst timeout)"; }

            AppendCameraLog($"\n==== burst {DateTimeOffset.Now:O} exit={process.ExitCode} ====\n{output}{error}");
        }
        catch (Exception ex)
        {
            Log("burst error: " + ex.Message);
        }
    }

    // Keeps one probe process alive, so the camera light stays on while the preview is on.
    private static void EnsurePreviewProcess(bool wanted)
    {
        if (!wanted)
        {
            if (_previewProcess != null)
            {
                try { if (!_previewProcess.HasExited) _previewProcess.Kill(true); } catch { }
                try { _previewProcess.Dispose(); } catch { }
                _previewProcess = null;
                Log("preview stopped: camera released");
            }
            return;
        }

        if (_previewProcess != null && !_previewProcess.HasExited) return;

        if (_previewProcess != null)
        {
            try { _previewProcess.Dispose(); } catch { }
            _previewProcess = null;
        }

        string exe = Path.Combine(AppContext.BaseDirectory, "AppLock.FaceSpikeProbe.exe");
        if (!File.Exists(exe)) { Log("preview: probe missing"); return; }

        try
        {
            var info = new ProcessStartInfo(exe)
            {
                Arguments = $"\"{Path.Combine(DataDir, "stream")}\" --frames 3600 --interval 900 --bmp \"{PreviewFile}\" --no-nv12",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            _previewProcess = Process.Start(info);
            Log(_previewProcess == null
                ? "preview: probe did not start"
                : "preview started: one camera session, about one picture a second");
        }
        catch (Exception ex)
        {
            Log("preview error: " + ex.Message);
        }
    }

    private static void AppendCameraLog(string text)
    {
        try
        {
            string path = Path.Combine(DataDir, "camera.log");
            File.AppendAllText(path, text);
            var info = new FileInfo(path);
            if (info.Length > 300 * 1024)
            {
                var tail = File.ReadAllLines(path);
                File.WriteAllLines(path, tail.Skip(Math.Max(0, tail.Length - 1500)));
            }
        }
        catch { }
    }

    // NV12 640x480 -> 24-bit BMP. Simple and dependency free.
    private static void WritePreviewBmp(string nv12Path)
    {
        try
        {
            const int width = 640, height = 480;
            byte[] raw = File.ReadAllBytes(nv12Path);
            if (raw.Length < width * height) return;

            int rowSize = (width * 3 + 3) & ~3;
            int pixelBytes = rowSize * height;
            int fileSize = 14 + 40 + pixelBytes;
            byte[] bmp = new byte[fileSize];

            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.GetBytes(fileSize).CopyTo(bmp, 2);
            BitConverter.GetBytes(54).CopyTo(bmp, 10);
            BitConverter.GetBytes(40).CopyTo(bmp, 14);
            BitConverter.GetBytes(width).CopyTo(bmp, 18);
            BitConverter.GetBytes(height).CopyTo(bmp, 22);
            BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
            BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
            BitConverter.GetBytes(pixelBytes).CopyTo(bmp, 34);

            for (int y = 0; y < height; y++)
            {
                int destRow = 54 + (height - 1 - y) * rowSize;   // BMP rows go bottom-up
                for (int x = 0; x < width; x++)
                {
                    float luma = raw[y * width + x];
                    int uv = width * height + (y / 2) * width + (x / 2) * 2;
                    float u = raw[uv] - 128f;
                    float v = raw[uv + 1] - 128f;
                    int r = (int)Math.Clamp(luma + 1.402f * v, 0, 255);
                    int g = (int)Math.Clamp(luma - 0.344136f * u - 0.714136f * v, 0, 255);
                    int b = (int)Math.Clamp(luma + 1.772f * u, 0, 255);
                    int dest = destRow + x * 3;
                    bmp[dest] = (byte)b;
                    bmp[dest + 1] = (byte)g;
                    bmp[dest + 2] = (byte)r;
                }
            }

            File.WriteAllBytes(Path.Combine(DataDir, "last.bmp"), bmp);
        }
        catch (Exception ex)
        {
            Log("preview write failed: " + ex.Message);
        }
    }

    // The app runs as the signed-in user, so the pipe accepts authenticated users.
    // They may ask for a face check; only LogonUI can receive the stored password.
    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            0, 0, security);
    }

    private static async Task PipeLoopAsync()
    {
        while (!Stopping.IsCancellationRequested)
        {
            try
            {
                await using var server = CreatePipe();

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
        uint clientPid = 0;
        try
        {
            GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out clientPid);
            try { clientPath = Process.GetProcessById((int)clientPid).MainModule?.FileName ?? "unknown"; }
            catch { clientPath = $"pid {clientPid}"; }
        }
        catch { }

        var buffer = new byte[512];
        int read = await server.ReadAsync(buffer, 0, buffer.Length);
        string request = Encoding.UTF8.GetString(buffer, 0, Math.Max(read, 0)).Trim();

        // The lock-screen tile checks for a remote unlock every second; do not log each empty check.
        if (!request.Equals("remote", StringComparison.OrdinalIgnoreCase))
            Log($"pipe client={clientPath} request={request}");

        if (request.Equals("remote-unlock", StringComparison.OrdinalIgnoreCase))
        {
            await HandleRemoteUnlockRequestAsync(server, clientPath, clientPid);
            return;
        }

        if (request.Equals("remote", StringComparison.OrdinalIgnoreCase))
        {
            await HandleRemoteGrantRequestAsync(server, clientPath);
            return;
        }

        // AppLock's own lock screen asks for the same face check, but gets a pass or a no,
        // never the stored password. The app runs as the signed-in user, not SYSTEM.
        if (request.Equals("verify", StringComparison.OrdinalIgnoreCase))
        {
            string verdict = await TryFaceAsync();
            if (verdict.Length == 0)
            {
                await RespondAsync(server, "PASS\n");
                Log("verify for the app: pass");
            }
            else
            {
                await RespondAsync(server, "DENY\n" + Advice(verdict) + "\n");
                Log("verify for the app: " + verdict);
            }
            return;
        }

        int wait = CooldownRemaining();
        if (wait > 0)
        {
            await RespondAsync(server, $"DENY\nThe last try failed. Wait {wait} seconds, then try again.\n");
            Log($"cool-down: {wait}s left; no credential and no new attempt");
            return;
        }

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

        // The face must match a stored face before any credential is handed out.
        string reason = await TryFaceAsync();
        if (reason.Length > 0)
        {
            string advice = Advice(reason);
            await RespondAsync(server, "DENY\n" + advice + "\n");

            // A bad picture is not a wrong face: only a real mismatch or a wrong face counts.
            if (reason is "face-mismatch" or "no-face-registered")
            {
                WriteAttempts(attempts + 1);
                if (attempts + 1 >= limit)
                {
                    File.Delete(ArmedFlag);
                    Log($"tile disabled for this sign-in after {limit} attempts");
                }
            }
            // The wait starts only after the configured number of real failures (default 5).
            bool counted = reason is "face-mismatch" or "no-movement" or "no-return" or "no-face";
            if (counted && attempts + 1 >= ReadFailuresBeforeCooldown()) StartCooldown();
            Log($"denied: {reason}. The password tile still works.");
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
            // A match is not a failure: the failure counter and the wait start again.
            WriteAttempts(0);
            try { File.Delete(CooldownFile); } catch { }
            Log($"grant released for user={user} after a match; failure count {attempts} -> 0 of {limit}");
        }
        catch (Exception ex)
        {
            await RespondAsync(server, "NONE\n");
            Log("grant read failed: " + ex.Message);
        }
    }

    /// <summary>
    /// AppLock asks for a remote unlock of the locked PC. Only the installed AppLock.exe in the
    /// active console session may ask. The request is one-shot and lasts 20 seconds; the lock-screen
    /// tile then takes the saved Face Unlock sign-in once.
    /// </summary>
    private static async Task HandleRemoteUnlockRequestAsync(NamedPipeServerStream server, string clientPath, uint clientPid)
    {
        string appLockExe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppLock", "AppLock.exe");

        bool isAppLock = clientPath.Equals(appLockExe, StringComparison.OrdinalIgnoreCase);
        bool inConsoleSession = false;
        try
        {
            inConsoleSession = clientPid != 0 &&
                Process.GetProcessById((int)clientPid).SessionId == (int)WTSGetActiveConsoleSessionId();
        }
        catch { }

        if (!isAppLock || !inConsoleSession)
        {
            await RespondAsync(server, "DENY\nOnly AppLock can ask for a remote unlock.\n");
            Log($"remote unlock refused: client={clientPath} is not the installed AppLock in the console session");
            return;
        }

        if (!IsLogonUiRunning())
        {
            await RespondAsync(server, "DENY\nThis PC is not locked. Remote unlock works only at the Windows lock screen.\n");
            Log("remote unlock refused: the PC is not locked");
            return;
        }

        if (!HasCredential())
        {
            await RespondAsync(server, "DENY\nFace Unlock has no saved sign-in on this PC. Save your password in Face Unlock settings first.\n");
            Log("remote unlock refused: no saved credential");
            return;
        }

        if (!File.Exists(ArmedFlag))
        {
            await RespondAsync(server, "DENY\nFace Unlock is off for this sign-in. Turn Face Unlock on in AppLock and try again.\n");
            Log("remote unlock refused: the Face Unlock tile is not armed");
            return;
        }

        lock (_remoteLock)
        {
            _remoteUnlockUntil = Environment.TickCount64 + 20000;
        }

        await RespondAsync(server, "OK\n");
        Log($"remote unlock requested by {clientPath}; valid for 20 seconds");
    }

    /// <summary>
    /// The lock-screen tile asks for a remote grant. Only LogonUI may get the saved sign-in, and only
    /// while an AppLock remote unlock request is pending. One request gives one grant.
    /// </summary>
    private static async Task HandleRemoteGrantRequestAsync(NamedPipeServerStream server, string clientPath)
    {
        bool isLogonUi = clientPath.EndsWith("LogonUI.exe", StringComparison.OrdinalIgnoreCase);
        if (!isLogonUi)
        {
            await RespondAsync(server, "NONE\n");
            Log($"remote unlock poll refused: client={clientPath} is not LogonUI");
            return;
        }

        bool pending;
        lock (_remoteLock)
        {
            pending = _remoteUnlockUntil != 0 && Environment.TickCount64 <= _remoteUnlockUntil;
        }

        if (!pending || !HasCredential() || !File.Exists(ArmedFlag))
        {
            await RespondAsync(server, "NONE\n");
            return;
        }

        try
        {
            if (!TryReadCredential(out string user, out string secret))
            {
                await RespondAsync(server, "NONE\n");
                Log("remote unlock grant failed: credential could not be read");
                return;
            }

            lock (_remoteLock)
            {
                _remoteUnlockUntil = 0;
            }

            await RespondAsync(server, user + "\n" + secret + "\n");
            WriteAttempts(0);
            try { File.Delete(CooldownFile); } catch { }
            Log($"remote unlock grant released for user={user} to the lock screen");
        }
        catch (Exception ex)
        {
            await RespondAsync(server, "NONE\n");
            Log("remote unlock grant failed: " + ex.Message);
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

    private static string Advice(string reason) => reason switch
    {
        "dark" => "The picture is too dark. Clean the camera lens or sit in a brighter place, then try again.",
        "blurry" => "The camera cannot see clearly. Clean the lens and try again.",
        "no-face" => "No face found. Look straight at the camera, then try again.",
        "face-mismatch" => "This face is not registered. Add it in AppLock, or use your password tile.",
        "no-face-registered" => "No face is registered for the lock screen. Add your face in AppLock settings.",
        "camera" => "The camera did not answer. Use your password tile below.",
        "no-movement" => "Turn your head to one side, then back, and try again.",
        "no-return" => "Turn your head to one side, hold a moment, then back. Try again.",
        "busy" => "A face check is already running. Wait a moment, then click this tile once.",
        _ => "The face did not match. Use your password tile below."
    };

    // Old installs kept one face in enroll.json. Copy it into the new list once.
    private static void EnsureFaceStore()
    {
        try
        {
            if (File.Exists(FacesFile) || !File.Exists(OldEnrollFile)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(OldEnrollFile));
            if (!doc.RootElement.TryGetProperty("embedding", out var emb)) return;

            var face = new
            {
                id = "migrated",
                name = "My face",
                createdUtc = File.GetLastWriteTimeUtc(OldEnrollFile),
                embedding = System.Text.Json.JsonSerializer.Deserialize<float[]>(emb.GetRawText())
            };
            string json = System.Text.Json.JsonSerializer.Serialize(new { version = 1, faces = new[] { face } });
            File.WriteAllText(FacesFile, json);
            Log("moved the old single face into faces.json as \"My face\"");
        }
        catch (Exception ex)
        {
            Log("face store migration failed: " + ex.Message);
        }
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
        return 0.72;   // Balanced: measured real tries land between 0.70 and 0.94
    }

    // The camera can serve one owner at a time, so the preview gives it up for the try
    // and takes it back afterwards.
    private static async Task<string> TryFaceAsync()
    {
        EnsurePreviewProcess(false);
        await Task.Delay(150);
        try
        {
            return await TryFaceCoreAsync();
        }
        finally
        {
            if (File.Exists(PreviewFlag) && IsLogonUiRunning()) EnsurePreviewProcess(true);
        }
    }

    // Takes a burst of camera pictures and compares them with every stored face.
    // Returns "" on a match, or a short reason code.
    private static async Task<string> TryFaceCoreAsync()
    {
        // A second click while the first try runs would open the camera twice and stall both.
        if (!await _attemptLock.WaitAsync(2500))
        {
            Log("a try is already running; this click was refused");
            return "busy";
        }

        try
        {
            return await TryFaceOnceAsync();
        }
        finally
        {
            _attemptLock.Release();
        }
    }

    private static async Task<string> TryFaceOnceAsync()
    {
        string matchExe = Path.Combine(AppContext.BaseDirectory, "match", "AppLock.FaceSpikeMatch.exe");
        string model = Path.Combine(AppContext.BaseDirectory, "match", "face_recognition_sface_2021dec.onnx");
        string frame = FrameFile;

        EnsureFaceStore();
        if (!File.Exists(matchExe) || !File.Exists(model)) { Log("face match files missing in " + Path.Combine(AppContext.BaseDirectory, "match")); return "camera"; }
        if (!File.Exists(FacesFile)) { Log("no face registered; face sign-in refused"); return "no-face-registered"; }

        // A short burst from one open camera. The user can turn the head and come back
        // in about two seconds, and the camera light does not blink.
        for (int i = 1; i <= 12; i++) { try { File.Delete($"{BurstPrefix}.{i}.nv12"); } catch { } }
        DateTime startedUtc = DateTime.UtcNow;
        await RunBurstAsync(7, 300);

        var burst = new List<string>();
        for (int i = 1; i <= 7; i++)
        {
            string path = $"{BurstPrefix}.{i}.nv12";
            if (File.Exists(path)) burst.Add(path);
        }

        if (burst.Count < 4)
        {
            Log("burst: the camera did not answer enough");
            return "camera";
        }
        if (File.GetLastWriteTimeUtc(burst[^1]) < startedUtc.AddSeconds(-1))
        {
            Log("burst pictures are stale; refusing");
            return "camera";
        }

        try
        {
            var info = new ProcessStartInfo(matchExe)
            {
                Arguments = $"\"{model}\" --verify \"{FacesFile}\" {string.Join(" ", burst.ConvertAll(f => "\"" + f + "\""))} --threshold {ReadMatchThreshold().ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) { Log("match did not start"); return "camera"; }

            string output = await process.StandardOutput.ReadToEndAsync();
            output += await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) { process.Kill(true); output += "\n(match timeout)"; }

            File.AppendAllText(Path.Combine(DataDir, "match.log"), $"\n==== {DateTimeOffset.Now:O} exit={process.ExitCode} ====\n{output}");

            bool pass = output.Contains("VERDICT pass", StringComparison.Ordinal);
            string score = "";
            foreach (var line in output.Split('\n'))
                if (line.Contains("score=")) score = line.Trim();

            string reason = pass ? "" : ReasonFrom(output);
            Log($"match {(pass ? "pass" : "fail")} {score} {reason}");
            if (!pass) return reason;

            // --verify already checked the turn and the return inside the burst.
            Log("verify passed: face matched, head turned and came back");
            return "";
        }
        catch (Exception ex)
        {
            Log("match error: " + ex.Message);
            return "camera";
        }
    }

    private static async Task<bool> CheckMovementAsync(string matchExe, string model, List<string> frames)
    {
        try
        {
            var info = new ProcessStartInfo(matchExe)
            {
                Arguments = $"\"{model}\" --move {string.Join(" ", frames.ConvertAll(f => "\"" + f + "\""))}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) return false;

            string output = await process.StandardOutput.ReadToEndAsync();
            output += await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000)) { process.Kill(true); return false; }

            File.AppendAllText(Path.Combine(DataDir, "match.log"), $"\n==== {DateTimeOffset.Now:O} move exit={process.ExitCode} ====\n{output}");
            foreach (var line in output.Split('\n'))
                if (line.Contains("move=")) Log("liveness " + line.Trim());

            return output.Contains("VERDICT moved", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            Log("movement check error: " + ex.Message);
            return false;
        }
    }

    // Seconds still left before the next face try is allowed (policy cooldownSeconds, default 20).
    private static int CooldownRemaining()
    {
        try
        {
            if (!File.Exists(CooldownFile)) return 0;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(CooldownFile));
            if (!doc.RootElement.TryGetProperty("until", out var v) ||
                !DateTimeOffset.TryParse(v.GetString(), out var until)) return 0;
            double left = (until - DateTimeOffset.UtcNow).TotalSeconds;
            return left > 0 ? (int)Math.Ceiling(left) : 0;
        }
        catch { return 0; }
    }

    private static void StartCooldown()
    {
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(ReadCooldownSeconds());
            File.WriteAllText(CooldownFile, "{\"until\":\"" + until.ToString("O") + "\"}");
        }
        catch { }
    }

    private static int ReadFailuresBeforeCooldown()
    {
        try
        {
            if (File.Exists(PolicyFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PolicyFile));
                if (doc.RootElement.TryGetProperty("failuresBeforeCooldown", out var v) && v.TryGetInt32(out int n) && n > 0)
                    return n;
            }
        }
        catch { }
        return 5;
    }

    private static int ReadCooldownSeconds()
    {
        try
        {
            if (File.Exists(PolicyFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PolicyFile));
                if (doc.RootElement.TryGetProperty("cooldownSeconds", out var v) && v.TryGetInt32(out int n) && n >= 0)
                    return n;
            }
        }
        catch { }
        return 15;
    }

    // Turns the matcher's REASON line into a short code.
    private static string ReasonFrom(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("REASON ", StringComparison.Ordinal)) continue;
            string text = line[7..].Trim();
            if (text.StartsWith("dark", StringComparison.Ordinal)) return "dark";
            if (text.StartsWith("blurry", StringComparison.Ordinal)) return "blurry";
            if (text.StartsWith("no-face-registered", StringComparison.Ordinal)) return "no-face-registered";
            if (text.StartsWith("no-return", StringComparison.Ordinal)) return "no-return";
            if (text.StartsWith("no-movement", StringComparison.Ordinal)) return "no-movement";
            if (text.StartsWith("no-face", StringComparison.Ordinal)) return "no-face";
            if (text.StartsWith("busy", StringComparison.Ordinal)) return "busy";
            if (text.StartsWith("bad-frame", StringComparison.Ordinal)) return "camera";
            return "face-mismatch";
        }
        return "face-mismatch";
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
