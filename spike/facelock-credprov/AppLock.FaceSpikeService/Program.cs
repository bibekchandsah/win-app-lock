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
            }
            catch (Exception ex)
            {
                Log("probe trigger failed: " + ex.Message);
            }
            await Task.Delay(2000, Stopping.Token).ContinueWith(_ => { });
        }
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

        bool isLogonUi = clientPath.EndsWith("LogonUI.exe", StringComparison.OrdinalIgnoreCase);
        bool allowAny = File.Exists(AllowAnyFlag);
        if (!isLogonUi && !allowAny)
        {
            await RespondAsync(server, "NONE\n");
            Log("refused: client is not LogonUI");
            return;
        }

        if (!File.Exists(GrantFile) || !File.Exists(ArmedFlag))
        {
            await RespondAsync(server, "NONE\n");
            Log("no grant available");
            return;
        }

        try
        {
            string[] lines = File.ReadAllLines(GrantFile, Encoding.UTF8);
            if (lines.Length < 2 || lines[0].Trim().Length == 0 || lines[1].Length == 0)
            {
                await RespondAsync(server, "NONE\n");
                Log("grant file is incomplete");
                return;
            }

            await RespondAsync(server, lines[0].Trim() + "\n" + lines[1] + "\n");
            File.Delete(ArmedFlag);   // one release per arming
            Log($"grant released once for user={lines[0].Trim()}");
        }
        catch (Exception ex)
        {
            await RespondAsync(server, "NONE\n");
            Log("grant read failed: " + ex.Message);
        }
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
