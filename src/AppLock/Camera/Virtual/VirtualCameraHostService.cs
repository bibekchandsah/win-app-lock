using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AppLock.Camera.Virtual;

/// <summary>
/// Manages the Windows 11 Media Foundation virtual camera ("AppLock Camera")
/// lifetime, installation status, undo/redo watermark history, and config sync.
/// </summary>
public sealed class VirtualCameraHostService : IDisposable
{
    public const string VirtualCameraName = "AppLock Camera";
    public const string SourceClsid = "{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}";

    private static VirtualCameraHostService? _instance;
    public static VirtualCameraHostService Instance => _instance ??= new VirtualCameraHostService();

    private readonly VirtualCameraStore _store = new();
    private readonly Stack<List<WatermarkLayer>> _undoStack = new();
    private readonly Stack<List<WatermarkLayer>> _redoStack = new();
    private readonly object _vcamLock = new();
    private nint _vcamPtr = nint.Zero;
    private Timer? _statusTimer;
    private string _lastStatusSummary = string.Empty;

    public VirtualCameraStore Store => _store;
    public VirtualCameraState State { get; private set; }
    public VirtualCameraRuntimeStatus RuntimeStatus { get; private set; } = new();
    public bool IsVirtualCameraRunning => _vcamPtr != nint.Zero;

    public static bool IsWindows11Supported => Environment.OSVersion.Version.Build >= 22000;

    public bool IsComSourceInstalled
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{SourceClsid}\InprocServer32");
                var dllPath = key?.GetValue(null) as string;
                return !string.IsNullOrEmpty(dllPath) && File.Exists(dllPath);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public event EventHandler? StateChanged;
    public event EventHandler<VirtualCameraRuntimeStatus>? RuntimeStatusChanged;

    private VirtualCameraHostService()
    {
        State = _store.LoadState();
        _statusTimer = new Timer(_ => PollStatus(), null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300));
    }

    // ── MFCreateVirtualCamera P/Invoke ───────────────────────────────────────

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfsensorgroup.dll", PreserveSig = true)]
    private static extern int MFCreateVirtualCamera(
        int type,
        int lifetime,
        int access,
        [MarshalAs(UnmanagedType.LPWStr)] string friendlyName,
        [MarshalAs(UnmanagedType.LPWStr)] string sourceId,
        nint categories,
        uint categoryCount,
        out nint virtualCamera);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnStart(nint self, nint pCallback);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnNoArg(nint self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint FnRelease(nint self);

    private static TDelegate GetVtableSlot<TDelegate>(nint comPtr, int slot) where TDelegate : Delegate
    {
        nint vtbl = Marshal.ReadIntPtr(comPtr);
        nint fn = Marshal.ReadIntPtr(vtbl, slot * nint.Size);
        return Marshal.GetDelegateForFunctionPointer<TDelegate>(fn);
    }

    public Task<(bool Success, string Message)> StartVirtualCameraAsync()
        => Task.Run(() => StartVirtualCamera());

    public Task StopVirtualCameraAsync()
        => Task.Run(() => StopVirtualCamera());

    // Windows' Frame Server keeps the previous AppLock Camera device node around for a
    // moment after a stop, an install or an app restart. Starting while that node is
    // still being torn down returns MF_E_VIDEO_RECORDING_DEVICE_INVALIDATED.
    private const int MfEVideoRecordingDeviceInvalidated = unchecked((int)0xC00D3EA2);
    private const int MfEInvalidRequest = unchecked((int)0xC00D36B2);

    private const int MaxStartAttempts = 4;

    public (bool Success, string Message) StartVirtualCamera()
    {
        if (!IsWindows11Supported)
            return (false, "AppLock Camera requires Windows 11 (build 22000 or later).");
        if (!IsComSourceInstalled)
            return (false, "AppLock Camera driver is not installed yet. Click 'Install AppLock Camera' first.");

        lock (_vcamLock)
        {
            if (_vcamPtr != nint.Zero)
                return (true, "AppLock Camera is active.");

            int lastHr = 0;
            try
            {
                MFStartup(0x00020070, 0);

                for (int attempt = 1; attempt <= MaxStartAttempts; attempt++)
                {
                    if (attempt > 1)
                        Thread.Sleep(250 * (attempt - 1));

                    // MFVirtualCameraType_SoftwareCameraSource = 0, Lifetime_Session = 0, Access_CurrentUser = 0
                    int hr = MFCreateVirtualCamera(0, 0, 0, VirtualCameraName, SourceClsid, nint.Zero, 0, out nint ptr);
                    if (hr < 0 || ptr == nint.Zero)
                    {
                        lastHr = hr;
                        continue;
                    }

                    // IMFVirtualCamera::Start is slot 36 (3 IUnknown + 30 IMFAttributes + AddDeviceSourceInfo(33), AddProperty(34), AddRegistryEntry(35))
                    hr = GetVtableSlot<FnStart>(ptr, 36)(ptr, nint.Zero);
                    if (hr >= 0)
                    {
                        _vcamPtr = ptr;
                        lastHr = 0;
                        break;
                    }

                    lastHr = hr;
                    // Shut the failed camera down before dropping it, otherwise the
                    // half-created node stays behind and the next start fails the same way.
                    TeardownCamera(ptr);

                    // Another AppLock window (or an app) is using the camera: retrying cannot help.
                    if (hr == MfEInvalidRequest)
                        break;
                }
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }

            if (_vcamPtr == nint.Zero)
                return (false, DescribeStartFailure(lastHr));
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return (true, "AppLock Camera is active.");
    }

    private static void TeardownCamera(nint ptr)
    {
        if (ptr == nint.Zero) return;
        try { GetVtableSlot<FnNoArg>(ptr, 37)(ptr); } catch { }   // Stop
        try { GetVtableSlot<FnNoArg>(ptr, 43)(ptr); } catch { }   // Shutdown
        try { GetVtableSlot<FnRelease>(ptr, 2)(ptr); } catch { }  // Release
    }

    private static string DescribeStartFailure(int hr) => hr switch
    {
        MfEVideoRecordingDeviceInvalidated =>
            "AppLock Camera could not start because Windows' camera service is still releasing the previous session. Close any app using AppLock Camera, then try again.",
        MfEInvalidRequest =>
            "AppLock Camera is already in use by another app or another AppLock window. Close it and try again.",
        _ => $"IMFVirtualCamera::Start failed (0x{hr:X8})."
    };

    public void StopVirtualCamera()
    {
        lock (_vcamLock)
        {
            if (_vcamPtr == nint.Zero) return;
            try
            {
                GetVtableSlot<FnNoArg>(_vcamPtr, 37)(_vcamPtr); // Stop
                GetVtableSlot<FnNoArg>(_vcamPtr, 43)(_vcamPtr); // Shutdown
                GetVtableSlot<FnRelease>(_vcamPtr, 2)(_vcamPtr); // Release
            }
            catch { }
            finally
            {
                _vcamPtr = nint.Zero;
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<(bool Success, string Message)> InstallComSourceAsync()
    {
        string? setupExe = FindSetupExe();
        string? dllPath = FindVirtualCamDll();
        if (setupExe == null)
            return (false, "AppLock.CameraSetup.exe was not found next to AppLock.");
        if (dllPath == null)
            return (false, "AppLockVirtualCam.dll was not found.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = setupExe,
                Arguments = $"--dll \"{dllPath}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Failed to launch elevated installer.");
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0)
                return (false, $"Installer exited with code {proc.ExitCode}.");

            StateChanged?.Invoke(this, EventArgs.Empty);
            return (true, "AppLock Camera installed.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Installation cancelled (UAC declined).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Success, string Message)> UninstallComSourceAsync(bool purgeMedia)
    {
        StopVirtualCamera();
        string? setupExe = FindSetupExe();
        if (setupExe == null)
            return (false, "AppLock.CameraSetup.exe was not found.");

        try
        {
            string args = purgeMedia ? "/uninstall /purge-media" : "/uninstall";
            var psi = new ProcessStartInfo
            {
                FileName = setupExe,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Failed to launch elevated uninstaller.");
            await proc.WaitForExitAsync();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return proc.ExitCode == 0
                ? (true, "AppLock Camera uninstalled.")
                : (false, $"Uninstaller exited with code {proc.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Uninstall cancelled (UAC declined).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string? FindSetupExe()
    {
        string baseDir = AppContext.BaseDirectory;
        string direct = Path.Combine(baseDir, "AppLock.CameraSetup.exe");
        if (File.Exists(direct)) return direct;

        // Dev fallback: walk up to repo root and search AppLock.CameraSetup\bin
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            string[] candidates =
            [
                Path.Combine(dir.FullName, "src", "AppLock.CameraSetup", "bin", "x64", "Release", "net8.0-windows10.0.19041.0", "win-x64", "AppLock.CameraSetup.exe"),
                Path.Combine(dir.FullName, "src", "AppLock.CameraSetup", "bin", "x64", "Debug", "net8.0-windows10.0.19041.0", "win-x64", "AppLock.CameraSetup.exe"),
                Path.Combine(dir.FullName, "src", "AppLock.CameraSetup", "bin", "Release", "net8.0-windows10.0.19041.0", "win-x64", "AppLock.CameraSetup.exe"),
                Path.Combine(dir.FullName, "src", "AppLock.CameraSetup", "bin", "Debug", "net8.0-windows10.0.19041.0", "win-x64", "AppLock.CameraSetup.exe")
            ];
            foreach (var c in candidates)
                if (File.Exists(c)) return c;
        }
        return null;
    }

    private static string? FindVirtualCamDll()
    {
        string baseDir = AppContext.BaseDirectory;
        string direct = Path.Combine(baseDir, "AppLockVirtualCam.dll");
        if (File.Exists(direct)) return direct;

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            string rel = Path.Combine(dir.FullName, "src", "AppLock.VirtualCam", "x64", "Release", "AppLockVirtualCam.dll");
            if (File.Exists(rel)) return rel;
            string dbg = Path.Combine(dir.FullName, "src", "AppLock.VirtualCam", "x64", "Debug", "AppLockVirtualCam.dll");
            if (File.Exists(dbg)) return dbg;
        }
        return null;
    }

    // ── Config & Undo/Redo ───────────────────────────────────────────────────

    public void SaveAndPushConfig(
        string physicalCameraDeviceId = "",
        bool flipH = false,
        bool flipV = false,
        int rotateDeg = 0,
        double zoom = 1.0,
        double panX = 0.0,
        double panY = 0.0,
        double brightness = 0.0,
        double contrast = 0.0,
        double saturation = 0.0)
    {
        _store.SaveState(State);
        _store.WriteNativeConfig(State, physicalCameraDeviceId, flipH, flipV, rotateDeg, zoom, panX, panY, brightness, contrast, saturation);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SwitchSource(VirtualCameraSourceMode mode)
    {
        State.SourceMode = mode;
        SaveAndPushConfig();
    }

    /// <summary>
    /// Panic/away action ("Show picture now"): immediately switches virtual camera to the chosen picture.
    /// </summary>
    public bool PanicSwitchToPicture()
    {
        var pic = State.FindMedia(State.FallbackPictureId)
            ?? State.FindMedia(State.ActiveMediaId)
            ?? State.MediaItems.FirstOrDefault(m => !m.IsVideo && !m.IsWatermarkAsset);

        if (pic != null)
        {
            State.ActiveMediaId = pic.Id;
            State.SourceMode = VirtualCameraSourceMode.Picture;
        }
        else
        {
            State.SourceMode = VirtualCameraSourceMode.Color;
        }
        SaveAndPushConfig();
        return pic != null;
    }

    public void RecordUndoSnapshot()
    {
        var snap = State.Layers.Select(l => l.Clone()).ToList();
        _undoStack.Push(snap);
        if (_undoStack.Count > 20)
        {
            var trimmed = _undoStack.Take(20).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in trimmed) _undoStack.Push(item);
        }
        _redoStack.Clear();
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        _redoStack.Push(State.Layers.Select(l => l.Clone()).ToList());
        State.Layers = _undoStack.Pop();
        SaveAndPushConfig();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        _undoStack.Push(State.Layers.Select(l => l.Clone()).ToList());
        State.Layers = _redoStack.Pop();
        SaveAndPushConfig();
        return true;
    }

    public void ApplyProfileLayers(List<WatermarkLayer>? profileLayers)
    {
        if (profileLayers == null) return;
        RecordUndoSnapshot();
        State.Layers = profileLayers.Take(10).Select(l => l.Clone()).ToList();
        SaveAndPushConfig();
    }

    public string FormatStatusLine()
    {
        if (!IsVirtualCameraRunning && !RuntimeStatus.Active)
            return "AppLock Camera is idle";

        string modeLabel = State.SourceMode switch
        {
            VirtualCameraSourceMode.Picture => $"Picture \"{State.FindMedia(State.ActiveMediaId)?.Name ?? "None"}\"",
            VirtualCameraSourceMode.Video => $"Video \"{State.FindMedia(State.ActiveMediaId)?.Name ?? "None"}\"",
            VirtualCameraSourceMode.Color => "Privacy Cover",
            _ => "Camera"
        };

        return RuntimeStatus.Active
            ? $"AppLock Camera is showing {modeLabel}"
            : $"AppLock Camera ready ({modeLabel})";
    }

    private void PollStatus()
    {
        try
        {
            var st = _store.ReadRuntimeStatus();
            string summary = $"{st.Active}|{st.SourceMode}|{st.MediaName}|{st.VideoPositionSeconds:0.0}";
            if (summary != _lastStatusSummary)
            {
                _lastStatusSummary = summary;
                RuntimeStatus = st;
                RuntimeStatusChanged?.Invoke(this, st);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _statusTimer?.Dispose();
        _statusTimer = null;
        StopVirtualCamera();
    }
}
