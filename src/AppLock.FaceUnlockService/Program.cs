using System.Runtime.InteropServices;

namespace AppLock.FaceUnlockService;

// Skeleton only. This service will own the camera at the lock screen and release the stored
// password once per attempt. Milestone 2 proves it starts, reads the provision state and stops.
// It does not touch the camera or the password yet.
internal static class Program
{
    private const string ServiceName = "AppLockFaceUnlock";

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "FaceUnlock");

    private static readonly CancellationTokenSource Stopping = new();
    private static ManualResetEventSlim? StopEvent;
    private static IntPtr StatusHandle = IntPtr.Zero;
    private static ServiceMainDelegate? _main;
    private static ServiceControlHandlerDelegate? _handler;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType, dwCurrentState, dwControlsAccepted;
        public uint dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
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
    private static extern bool StartServiceCtrlDispatcherW(IntPtr table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(
        string name, ServiceControlHandlerDelegate handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr handle, ref SERVICE_STATUS status);

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x10;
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
        _handler = new ServiceControlHandlerDelegate(ControlHandler);
        StatusHandle = RegisterServiceCtrlHandlerExW(ServiceName, _handler, IntPtr.Zero);
        SetState(SERVICE_RUNNING);
        Log(DescribeState());
        StopEvent.Wait();
        SetState(SERVICE_STOPPED);
    }

    private static int Main(string[] args)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DataDir)!);

        if (args.Contains("--console", StringComparer.OrdinalIgnoreCase))
        {
            Log(DescribeState());
            Console.ReadLine();
            return 0;
        }

        _main = new ServiceMainDelegate(ServiceMain);
        var table = new SERVICE_TABLE_ENTRY[2];
        table[0].lpServiceName = Marshal.StringToHGlobalUni(ServiceName);
        table[0].lpServiceProc = Marshal.GetFunctionPointerForDelegate(_main);
        table[1].lpServiceName = IntPtr.Zero;
        table[1].lpServiceProc = IntPtr.Zero;

        int size = Marshal.SizeOf<SERVICE_TABLE_ENTRY>();
        IntPtr tablePtr = Marshal.AllocHGlobal(size * 2);
        for (int i = 0; i < 2; i++)
            Marshal.StructureToPtr(table[i], tablePtr + (i * size), false);

        if (!StartServiceCtrlDispatcherW(tablePtr))
        {
            int error = Marshal.GetLastWin32Error();
            Console.Error.WriteLine($"Not started by the service manager (error {error}). Run with --console.");
            return error == 0 ? 1 : error;
        }
        return 0;
    }

    private static string DescribeState()
    {
        string embedding = Path.Combine(DataDir, "embedding.dat");
        return File.Exists(embedding)
            ? "started: provisioned. Matching and password release are not built yet."
            : "started: not provisioned. Face sign-in stays off.";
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
            Console.WriteLine(message);
        }
        catch { }
    }
}
