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

    public const int MaxCameras = 8;

    private readonly VirtualCameraStore _store = new();
    private readonly Stack<List<WatermarkLayer>> _undoStack = new();
    private readonly Stack<List<WatermarkLayer>> _redoStack = new();
    private readonly object _vcamLock = new();
    private readonly Dictionary<string, nint> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VirtualCameraState> _states = new(StringComparer.OrdinalIgnoreCase);
    private List<VirtualCameraDevice> _cameras = new();
    private Timer? _statusTimer;
    private string _lastStatusSummary = string.Empty;

    public VirtualCameraStore Store => _store;
    public VirtualCameraState State { get; private set; }
    public VirtualCameraRuntimeStatus RuntimeStatus { get; private set; } = new();
    public bool IsVirtualCameraRunning => IsCameraRunning(ActiveCameraId);

    /// <summary>Every virtual camera the user created. The built-in one is always first.</summary>
    public IReadOnlyList<VirtualCameraDevice> Cameras => _cameras;
    public string ActiveCameraId { get; private set; } = string.Empty;
    public VirtualCameraDevice ActiveCamera =>
        _cameras.FirstOrDefault(c => string.Equals(c.Id, ActiveCameraId, StringComparison.OrdinalIgnoreCase))
        ?? _cameras.FirstOrDefault()
        ?? new VirtualCameraDevice();

    public bool IsCameraRunning(string? cameraId) =>
        _running.ContainsKey(cameraId ?? ActiveCameraId);

    public static bool IsWindows11Supported => Environment.OSVersion.Version.Build >= 22000;

    public bool IsComSourceInstalled => IsComSourceInstalledFor(ActiveCamera.Clsid);

    /// <summary>True when the name belongs to any AppLock camera, so the app never lists or opens its own output.</summary>
    public bool IsOwnCameraName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return false;
        if (deviceName.Contains("AppLock Camera", StringComparison.OrdinalIgnoreCase)) return true;
        // Windows shows a virtual camera as "<name> (Windows Virtual Camera)".
        return _cameras.Any(c => !string.IsNullOrEmpty(c.Name) &&
            deviceName.StartsWith(c.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True = camera names keep the "(Windows Virtual Camera)" text that Windows adds.
    /// False = names show only the user's own text.
    /// </summary>
    public bool ShowVirtualCameraSuffix { get; private set; } = true;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public event EventHandler? StateChanged;
    public event EventHandler<VirtualCameraRuntimeStatus>? RuntimeStatusChanged;

    private VirtualCameraHostService()
    {
        _cameras = _store.LoadCameras();
        ActiveCameraId = _cameras[0].Id;
        _store.ActiveCameraId = ActiveCameraId;
        State = _store.LoadState(ActiveCameraId);
        _states[ActiveCameraId] = State;
        ShowVirtualCameraSuffix = _store.LoadShowVirtualCameraSuffix();
        _statusTimer = new Timer(_ => PollStatus(), null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300));
    }

    /// <summary>Switches the settings panel to another camera. Cameras keep running independently.</summary>
    public bool SetActiveCamera(string cameraId)
    {
        var camera = _cameras.FirstOrDefault(c => string.Equals(c.Id, cameraId, StringComparison.OrdinalIgnoreCase));
        if (camera == null) return false;

        ActiveCameraId = camera.Id;
        _store.ActiveCameraId = camera.Id;
        if (!_states.TryGetValue(camera.Id, out var state))
        {
            state = _store.LoadState(camera.Id);
            _states[camera.Id] = state;
        }
        State = state;
        _lastStatusSummary = string.Empty;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Adds one camera: new CLSID, own name, own settings folder. Needs admin once.</summary>
    public async Task<(bool Success, string Message)> AddCameraAsync(string name)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) return (false, "Enter a camera name.");
        if (name.Length > 40) return (false, "Camera name is too long (40 characters maximum).");
        if (_cameras.Count >= MaxCameras) return (false, $"You can create up to {MaxCameras} virtual cameras.");
        if (_cameras.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            return (false, "A camera with this name already exists.");

        string clsid = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}";
        string id = Guid.NewGuid().ToString("N")[..8];

        var (ok, msg) = await RunSetupAsync($"--add-camera \"{clsid}\" \"{id}\" \"{name}\"");
        if (!ok) return (false, msg);

        var camera = new VirtualCameraDevice { Id = id, Name = name, Clsid = clsid };
        _cameras.Add(camera);
        _store.SaveCameras(_cameras);
        _store.SaveState(new VirtualCameraState(), id);
        SetActiveCamera(id);

        // Publish it at once so Windows and other apps see the new camera.
        await Task.Run(() => StartVirtualCamera(id));
        return (true, $"Virtual camera \"{name}\" created.");
    }

    public async Task<(bool Success, string Message)> RenameCameraAsync(string cameraId, string name)
    {
        var camera = _cameras.FirstOrDefault(c => string.Equals(c.Id, cameraId, StringComparison.OrdinalIgnoreCase));
        if (camera == null) return (false, "Camera not found.");

        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) return (false, "Enter a camera name.");
        if (name.Length > 40) return (false, "Camera name is too long (40 characters maximum).");
        if (_cameras.Any(c => !ReferenceEquals(c, camera) && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            return (false, "A camera with this name already exists.");

        var (ok, msg) = await RunSetupAsync($"--rename-camera \"{camera.Clsid}\" \"{name}\"");
        if (!ok) return (false, msg);

        camera.Name = name;
        _store.SaveCameras(_cameras);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return (true, $"Camera renamed to \"{name}\".");
    }

    public async Task<(bool Success, string Message)> DeleteCameraAsync(string cameraId)
    {
        var camera = _cameras.FirstOrDefault(c => string.Equals(c.Id, cameraId, StringComparison.OrdinalIgnoreCase));
        if (camera == null) return (false, "Camera not found.");
        if (camera.IsDefault) return (false, "The built-in AppLock Camera cannot be deleted.");

        StopVirtualCamera(camera.Id);

        var (ok, msg) = await RunSetupAsync($"--remove-camera \"{camera.Clsid}\"");
        if (!ok) return (false, msg);

        _cameras.Remove(camera);
        _states.Remove(camera.Id);
        _store.SaveCameras(_cameras);
        try { Directory.Delete(_store.CameraDirectory(camera.Id), recursive: true); } catch { }

        if (string.Equals(ActiveCameraId, camera.Id, StringComparison.OrdinalIgnoreCase))
            SetActiveCamera(_cameras[0].Id);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return (true, $"Virtual camera \"{camera.Name}\" deleted.");
    }

    private async Task<(bool Success, string Message)> RunSetupAsync(string arguments)
    {
        string? setupExe = FindSetupExe();
        if (setupExe == null) return (false, "AppLock.CameraSetup.exe was not found next to AppLock.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = setupExe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Failed to launch the elevated setup helper.");
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0
                ? (true, "Done.")
                : (false, $"Setup helper exited with code {proc.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Change cancelled (UAC declined).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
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

    // MFVirtualCameraType_SoftwareCameraSource = 0, MFVirtualCameraAccess_CurrentUser = 0.
    private const int VirtualCameraTypeSoftwareSource = 0;
    private const int VirtualCameraAccessCurrentUser = 0;
    // System lifetime: the camera stays registered after this process closes, so every app
    // (WhatsApp, browsers, meeting apps) can open it even when AppLock is not running.
    private const int VirtualCameraLifetimeSystem = 1;

    // Windows' Frame Server keeps the previous AppLock Camera device node around for a
    // moment after a stop, an install or an app restart. Starting while that node is
    // still being torn down returns MF_E_VIDEO_RECORDING_DEVICE_INVALIDATED.
    private const int MfEVideoRecordingDeviceInvalidated = unchecked((int)0xC00D3EA2);
    private const int MfEInvalidRequest = unchecked((int)0xC00D36B2);

    private const int MaxStartAttempts = 4;

    public (bool Success, string Message) StartVirtualCamera(string? cameraId = null)
    {
        var camera = _cameras.FirstOrDefault(c => string.Equals(c.Id, cameraId ?? ActiveCameraId, StringComparison.OrdinalIgnoreCase))
            ?? ActiveCamera;

        if (!IsWindows11Supported)
            return (false, "AppLock Camera requires Windows 11 (build 22000 or later).");
        if (!IsComSourceInstalledFor(camera.Clsid))
            return (false, $"\"{camera.Name}\" is not installed yet. Click 'Install AppLock Camera' first.");

        lock (_vcamLock)
        {
            if (_running.ContainsKey(camera.Id))
                return (true, $"\"{camera.Name}\" is active.");

            int lastHr = 0;
            try
            {
                MFStartup(0x00020070, 0);

                for (int attempt = 1; attempt <= MaxStartAttempts; attempt++)
                {
                    if (attempt > 1)
                        Thread.Sleep(250 * (attempt - 1));

                    int hr = MFCreateVirtualCamera(
                        VirtualCameraTypeSoftwareSource, VirtualCameraLifetimeSystem,
                        VirtualCameraAccessCurrentUser, camera.Name, camera.Clsid, nint.Zero, 0, out nint ptr);
                    if (hr < 0 || ptr == nint.Zero)
                    {
                        lastHr = hr;
                        continue;
                    }

                    // IMFVirtualCamera::Start is slot 36 (3 IUnknown + 30 IMFAttributes + AddDeviceSourceInfo(33), AddProperty(34), AddRegistryEntry(35))
                    hr = GetVtableSlot<FnStart>(ptr, 36)(ptr, nint.Zero);
                    if (hr >= 0)
                    {
                        _running[camera.Id] = ptr;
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

            if (!_running.ContainsKey(camera.Id))
                return (false, DescribeStartFailure(lastHr));
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return (true, $"\"{camera.Name}\" is active.");
    }

    private bool IsComSourceInstalledFor(string clsid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{clsid}\InprocServer32");
            var dllPath = key?.GetValue(null) as string;
            return !string.IsNullOrEmpty(dllPath) && File.Exists(dllPath);
        }
        catch
        {
            return false;
        }
    }

    private static void TeardownCamera(nint ptr)
    {
        if (ptr == nint.Zero) return;
        try { GetVtableSlot<FnNoArg>(ptr, 37)(ptr); } catch { }   // Stop
        try { GetVtableSlot<FnNoArg>(ptr, 38)(ptr); } catch { }   // Remove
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

    public void StopVirtualCamera(string? cameraId = null)
    {
        string id = cameraId ?? ActiveCameraId;
        lock (_vcamLock)
        {
            if (!_running.TryGetValue(id, out nint ptr) || ptr == nint.Zero) return;
            try
            {
                GetVtableSlot<FnNoArg>(ptr, 37)(ptr); // Stop
                // System lifetime: a camera only disappears after Remove, so the stop
                // button must delete the device or it would stay in every app's list.
                GetVtableSlot<FnNoArg>(ptr, 38)(ptr); // Remove
                GetVtableSlot<FnNoArg>(ptr, 43)(ptr); // Shutdown
                GetVtableSlot<FnRelease>(ptr, 2)(ptr); // Release
            }
            catch { }
            finally
            {
                _running.Remove(id);
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopAllVirtualCameras()
    {
        foreach (var id in _running.Keys.ToList())
            StopVirtualCamera(id);
    }

    /// <summary>
    /// Publishes every installed camera so Windows lists it for all apps, also after AppLock
    /// closes. Cameras use system lifetime, so they stay until the user stops or deletes them.
    /// </summary>
    public async Task PublishAllCamerasAsync()
    {
        // Cameras that Windows already lists keep their device node, so a restart must not
        // create them again: that would reset a display name the user chose.
        var published = new List<string>();
        try
        {
            var devices = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                Windows.Devices.Enumeration.DeviceClass.VideoCapture);
            foreach (var d in devices) published.Add(d.Name);
        }
        catch { }

        foreach (var camera in _cameras.ToList())
        {
            bool exists = published.Any(n => n.StartsWith(camera.Name, StringComparison.OrdinalIgnoreCase));
            if (exists) continue;
            try { await Task.Run(() => StartVirtualCamera(camera.Id)); } catch { }
        }
    }

    /// <summary>Shows or hides the "(Windows Virtual Camera)" part of every camera name.</summary>
    public async Task<(bool Success, string Message)> SetVirtualCameraSuffixAsync(bool show)
    {
        ShowVirtualCameraSuffix = show;
        _store.SaveShowVirtualCameraSuffix(show);

        // One elevated run for every camera, so the user sees a single admin prompt.
        var spec = string.Join(";", _cameras.Select(c =>
        {
            string plain = c.Name.Replace("\"", string.Empty).Trim();
            string display = show ? plain + " (Windows Virtual Camera)" : plain;
            return $"{c.Clsid}|{plain}|{display}";
        }));
        var (allOk, lastMessage) = await RunSetupAsync($"--set-display-names \"{spec}\"");

        StateChanged?.Invoke(this, EventArgs.Empty);
        if (!allOk) return (false, lastMessage);
        return (true, show
            ? "Camera names show \"(Windows Virtual Camera)\" again."
            : "Camera names no longer show \"(Windows Virtual Camera)\".");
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
                return (false, $"Installer exited with code {proc.ExitCode} (0x{proc.ExitCode:X8}).");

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
        StopAllVirtualCameras();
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

            if (proc.ExitCode == 0)
            {
                // The uninstaller removed every camera registration, so the extra cameras are gone too.
                var defaultCamera = _cameras.FirstOrDefault(c => c.IsDefault) ?? new VirtualCameraDevice();
                _cameras.Clear();
                _cameras.Add(defaultCamera);
                _states.Clear();
                ActiveCameraId = defaultCamera.Id;
                _store.ActiveCameraId = ActiveCameraId;
                State = _store.LoadState(ActiveCameraId);
                _states[ActiveCameraId] = State;
                _store.SaveCameras(_cameras);
            }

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
        _store.SaveState(State, ActiveCameraId);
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
        string name = ActiveCamera.Name;
        if (!IsVirtualCameraRunning && !RuntimeStatus.Active)
            return $"{name} is idle";

        string modeLabel = State.SourceMode switch
        {
            VirtualCameraSourceMode.Picture => $"Picture \"{State.FindMedia(State.ActiveMediaId)?.Name ?? "None"}\"",
            VirtualCameraSourceMode.Video => $"Video \"{State.FindMedia(State.ActiveMediaId)?.Name ?? "None"}\"",
            VirtualCameraSourceMode.Color => "Privacy Cover",
            _ => "Camera"
        };

        return RuntimeStatus.Active
            ? $"{name} is showing {modeLabel}"
            : $"{name} ready ({modeLabel})";
    }

    private void PollStatus()
    {
        try
        {
            var st = _store.ReadRuntimeStatus(ActiveCameraId);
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
        StopAllVirtualCameras();
    }
}
