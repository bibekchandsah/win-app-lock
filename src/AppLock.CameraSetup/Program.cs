using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Security.Principal;
using Microsoft.Win32;

namespace AppLock.CameraSetup;

internal static class Program
{
    private const string Clsid = "{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}";
    private const string FriendlyName = "AppLock Camera";
    private const string NamesKey = @"SOFTWARE\AppLock\Camera\Names";

    private static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppLock", "Camera");

    private static string InstalledDllPath => Path.Combine(InstallDir, "AppLockVirtualCam.dll");

    private static string StoreDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "Camera", "store");

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);
    private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

    private static int Main(string[] args)
    {
        bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase) || a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        bool purgeMedia = args.Any(a => a.Equals("/purge-media", StringComparison.OrdinalIgnoreCase) || a.Equals("--purge-media", StringComparison.OrdinalIgnoreCase));

        string? sourceDll = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--dll", StringComparison.OrdinalIgnoreCase) || args[i].Equals("/dll", StringComparison.OrdinalIgnoreCase))
                sourceDll = args[i + 1];
        }

        try
        {
            if (uninstall)
                return Uninstall(purgeMedia);

            int addIndex = Array.FindIndex(args, a => a.Equals("--add-camera", StringComparison.OrdinalIgnoreCase));
            if (addIndex >= 0)
            {
                if (args.Length < addIndex + 4)
                {
                    Console.Error.WriteLine("Usage: AppLock.CameraSetup.exe --add-camera <clsid> <cameraId> <name> [--dll <path>]");
                    return 3;
                }
                return AddCamera(sourceDll, args[addIndex + 1], args[addIndex + 2], args[addIndex + 3]);
            }

            int removeIndex = Array.FindIndex(args, a => a.Equals("--remove-camera", StringComparison.OrdinalIgnoreCase));
            if (removeIndex >= 0)
            {
                if (args.Length < removeIndex + 2)
                {
                    Console.Error.WriteLine("Usage: AppLock.CameraSetup.exe --remove-camera <clsid>");
                    return 3;
                }
                return RemoveCamera(args[removeIndex + 1]);
            }

            int renameIndex = Array.FindIndex(args, a => a.Equals("--rename-camera", StringComparison.OrdinalIgnoreCase));
            if (renameIndex >= 0)
            {
                if (args.Length < renameIndex + 3)
                {
                    Console.Error.WriteLine("Usage: AppLock.CameraSetup.exe --rename-camera <clsid> <name>");
                    return 3;
                }
                return RenameCamera(args[renameIndex + 1], args[renameIndex + 2]);
            }

            int displayIndex = Array.FindIndex(args, a => a.Equals("--set-display-name", StringComparison.OrdinalIgnoreCase));
            if (displayIndex >= 0)
            {
                if (args.Length < displayIndex + 4)
                {
                    Console.Error.WriteLine("Usage: AppLock.CameraSetup.exe --set-display-name <clsid> <baseName> <displayName>");
                    return 3;
                }
                return SetDisplayName(args[displayIndex + 1], args[displayIndex + 2], args[displayIndex + 3]);
            }

            int namesIndex = Array.FindIndex(args, a => a.Equals("--set-display-names", StringComparison.OrdinalIgnoreCase));
            if (namesIndex >= 0)
            {
                if (args.Length < namesIndex + 2)
                {
                    Console.Error.WriteLine("Usage: AppLock.CameraSetup.exe --set-display-names \"<clsid>|<baseName>|<displayName>;...\"");
                    return 3;
                }
                return SetDisplayNames(args[namesIndex + 1]);
            }

            return Install(sourceDll);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static bool IsValidClsid(string value) =>
        Guid.TryParseExact(value.Trim('{', '}'), "D", out _);

    private static bool IsValidCameraId(string value) =>
        value.Length is > 0 and <= 32 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static string NormalizeClsid(string value)
    {
        var guid = Guid.ParseExact(value.Trim('{', '}'), "D");
        return "{" + guid.ToString("D").ToUpperInvariant() + "}";
    }

    private static string CameraStoreDir(string cameraId) => Path.Combine(StoreDir, "cameras", cameraId);

    // ── Camera display name ──────────────────────────────────────────────────
    // Windows shows every software camera as "<name> (Windows Virtual Camera)". Writing
    // the device's FriendlyName overrides that text, so the user can choose to hide the
    // suffix. Only an elevated process may write it.

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfsensorgroup.dll", PreserveSig = true)]
    private static extern int MFCreateVirtualCamera(
        int type, int lifetime, int access,
        [MarshalAs(UnmanagedType.LPWStr)] string friendlyName,
        [MarshalAs(UnmanagedType.LPWStr)] string sourceId,
        nint categories, uint categoryCount, out nint virtualCamera);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnStart(nint self, nint callback);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnAddRegistryEntry(nint self,
        [MarshalAs(UnmanagedType.LPWStr)] string entryName,
        [MarshalAs(UnmanagedType.LPWStr)] string? subkeyPath,
        uint regType, byte[] data, uint cbData);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint FnRelease(nint self);

    private static TDelegate GetSlot<TDelegate>(nint comPtr, int slot) where TDelegate : Delegate
    {
        nint vtbl = Marshal.ReadIntPtr(comPtr);
        nint fn = Marshal.ReadIntPtr(vtbl, slot * nint.Size);
        return Marshal.GetDelegateForFunctionPointer<TDelegate>(fn);
    }

    /// <summary>Sets display names for several cameras in one elevated run.</summary>
    private static int SetDisplayNames(string spec)
    {
        int failures = 0;
        foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = part.Split('|');
            if (fields.Length != 3) { failures++; continue; }
            if (SetDisplayName(fields[0], fields[1], fields[2]) != 0) failures++;
        }
        return failures == 0 ? 0 : 5;
    }

    private static int SetDisplayName(string clsidArg, string baseName, string displayName)
    {
        displayName = displayName.Replace("\"", string.Empty).Trim();
        if (!IsValidClsid(clsidArg) || displayName.Length == 0)
        {
            Console.Error.WriteLine("Invalid display name arguments.");
            return 3;
        }

        string clsid = NormalizeClsid(clsidArg);
        MFStartup(0x00020070, 0);

        // Same identity as the running camera: system lifetime, current user.
        int hr = MFCreateVirtualCamera(0, 1, 0, baseName, clsid, nint.Zero, 0, out nint ptr);
        if (hr < 0 || ptr == nint.Zero)
        {
            Console.Error.WriteLine($"MFCreateVirtualCamera failed (0x{hr:X8}).");
            return 4;
        }

        try
        {
            byte[] data = Encoding.Unicode.GetBytes(displayName + "\0");
            // IMFVirtualCamera::AddRegistryEntry is slot 35 (3 IUnknown + 30 IMFAttributes
            // + AddDeviceSourceInfo(33) + AddProperty(34)). Slot 34 is AddProperty and crashes.
            var add = GetSlot<FnAddRegistryEntry>(ptr, 35);
            int hrName = add(ptr, "FriendlyName", null, 1 /* REG_SZ */, data, (uint)data.Length);
            int hrDesc = add(ptr, "DeviceDesc", null, 1, data, (uint)data.Length);
            int hrStart = GetSlot<FnStart>(ptr, 36)(ptr, nint.Zero);
            Console.WriteLine($"FriendlyName 0x{hrName:X8}, DeviceDesc 0x{hrDesc:X8}, Start 0x{hrStart:X8}");
            if (hrName < 0) return 5;
        }
        finally
        {
            GetSlot<FnRelease>(ptr, 2)(ptr);
        }

        Console.WriteLine($"Display name set to \"{displayName}\".");
        return 0;
    }

    /// <summary>
    /// Adds one extra virtual camera. Same DLL, new CLSID, own name and own store folder.
    /// </summary>
    private static int AddCamera(string? sourceDll, string clsidArg, string cameraId, string name)
    {
        if (!IsValidClsid(clsidArg) || !IsValidCameraId(cameraId) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Invalid camera arguments.");
            return 3;
        }

        int installResult = Install(sourceDll);
        if (installResult != 0) return installResult;

        string clsid = NormalizeClsid(clsidArg);
        string cleanName = name.Trim();

        RegisterCamera(clsid, cleanName, cameraId);

        string dir = CameraStoreDir(cameraId);
        Directory.CreateDirectory(dir);
        ApplyStoreAcl(dir);

        Console.WriteLine($"Virtual camera \"{cleanName}\" registered ({clsid}).");
        return 0;
    }

    private static int RenameCamera(string clsidArg, string name)
    {
        if (!IsValidClsid(clsidArg) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Invalid camera arguments.");
            return 3;
        }

        string clsid = NormalizeClsid(clsidArg);
        string cleanName = name.Trim();
        string subKey = $@"SOFTWARE\Classes\CLSID\{clsid}";

        using (var key = Registry.LocalMachine.OpenSubKey(subKey, writable: true))
        {
            if (key == null)
            {
                Console.Error.WriteLine($"Camera {clsid} is not installed.");
                return 4;
            }
            key.SetValue(null, cleanName, RegistryValueKind.String);
        }

        using (var names = Registry.LocalMachine.CreateSubKey(NamesKey, writable: true))
            names.SetValue(clsid, cleanName, RegistryValueKind.String);

        Console.WriteLine($"Virtual camera renamed to \"{cleanName}\".");
        return 0;
    }

    private static int RemoveCamera(string clsidArg)
    {
        if (!IsValidClsid(clsidArg))
        {
            Console.Error.WriteLine("Invalid CLSID.");
            return 3;
        }

        string clsid = NormalizeClsid(clsidArg);
        if (string.Equals(clsid, Clsid, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("The default AppLock Camera cannot be removed here. Use --uninstall.");
            return 4;
        }

        Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{clsid}", throwOnMissingSubKey: false);
        using (var names = Registry.LocalMachine.OpenSubKey(NamesKey, writable: true))
            names?.DeleteValue(clsid, throwOnMissingValue: false);

        Console.WriteLine($"Virtual camera {clsid} removed.");
        return 0;
    }

    private static void RegisterCamera(string clsid, string name, string? cameraId, string? dllPath = null)
    {
        using var clsidKey = Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\CLSID\{clsid}", writable: true);
        clsidKey.SetValue(null, name, RegistryValueKind.String);
        if (!string.IsNullOrEmpty(cameraId))
            clsidKey.SetValue("CameraId", cameraId, RegistryValueKind.String);

        using var inproc = clsidKey.CreateSubKey("InprocServer32", writable: true);
        inproc.SetValue(null, dllPath ?? InstalledDllPath, RegistryValueKind.String);
        inproc.SetValue("ThreadingModel", "Both", RegistryValueKind.String);

        using var names = Registry.LocalMachine.CreateSubKey(NamesKey, writable: true);
        names.SetValue(clsid, name, RegistryValueKind.String);
    }

    private static int Install(string? sourceDll)
    {
        sourceDll ??= Path.Combine(AppContext.BaseDirectory, "AppLockVirtualCam.dll");
        if (!File.Exists(sourceDll))
        {
            Console.Error.WriteLine($"Source DLL not found: {sourceDll}");
            return 2;
        }

        // 1) Create %ProgramFiles%\AppLock\Camera with secure ACL (SYSTEM/Admins write, Users/LocalService RX)
        Directory.CreateDirectory(InstallDir);
        ApplyInstallDirAcl(InstallDir);

        // Clean up any previously deferred .old DLLs if unlocked (never stop FrameServer; avoids STOP_PENDING deadlock)
        foreach (var old in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*.old"))
        {
            try { File.Delete(old); } catch { }
        }

        try
        {
            File.Copy(sourceDll, InstalledDllPath, overwrite: true);
        }
        catch (IOException)
        {
            // FrameServer has the previous DLL mapped in memory; rename aside (valid on Windows) or install side-by-side
            string stale = Path.Combine(InstallDir, $"AppLockVirtualCam_{Guid.NewGuid():N}.old");
            try
            {
                File.Move(InstalledDllPath, stale);
                MoveFileEx(stale, null, MOVEFILE_DELAY_UNTIL_REBOOT);
                File.Copy(sourceDll, InstalledDllPath, overwrite: true);
            }
            catch
            {
                string altPath = Path.Combine(InstallDir, $"AppLockVirtualCam_{DateTime.UtcNow:yyyyMMddHHmmss}.dll");
                File.Copy(sourceDll, altPath, overwrite: true);
                ApplyInstallDirAcl(altPath, isFile: true);
                RegisterClsid(altPath);
                ApplyStoreAndLogDirs();
                Console.WriteLine("AppLock Camera COM source (side-by-side) and store installed successfully.");
                return 0;
            }
        }
        ApplyInstallDirAcl(InstalledDllPath, isFile: true);

        // 2) Register COM CLSID under HKLM\SOFTWARE\Classes\CLSID\{...}
        RegisterClsid(InstalledDllPath);

        // 3) Create %ProgramData%\AppLock\Camera\store & media & logs
        ApplyStoreAndLogDirs();

        Console.WriteLine("AppLock Camera COM source and store installed successfully.");
        return 0;
    }

    private static void RegisterClsid(string dllPath)
    {
        // Keep the name the user gave the built-in camera; a reinstall must not rename it.
        string existing = ReadExistingName(Clsid);
        RegisterCamera(Clsid, string.IsNullOrWhiteSpace(existing) ? FriendlyName : existing, cameraId: null, dllPath: dllPath);
    }

    private static string ReadExistingName(string clsid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{clsid}");
            return key?.GetValue(null) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void ApplyStoreAndLogDirs()
    {
        var mediaDir = Path.Combine(StoreDir, "media");
        var logsDir = Path.Combine(Path.GetDirectoryName(StoreDir)!, "logs");
        Directory.CreateDirectory(StoreDir);
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(logsDir);
        ApplyStoreAcl(StoreDir);
        ApplyStoreAcl(mediaDir);
        ApplyLogAcl(logsDir);
    }

    private static int Uninstall(bool purgeMedia)
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{Clsid}", throwOnMissingSubKey: false);
        }
        catch { }

        // Remove every extra camera this app created.
        try
        {
            using var names = Registry.LocalMachine.OpenSubKey(NamesKey);
            if (names != null)
            {
                foreach (var extraClsid in names.GetValueNames())
                {
                    if (string.Equals(extraClsid, Clsid, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{extraClsid}", throwOnMissingSubKey: false);
                    }
                    catch { }
                }
            }
            Registry.LocalMachine.DeleteSubKeyTree(NamesKey, throwOnMissingSubKey: false);
        }
        catch { }

        if (Directory.Exists(InstallDir))
        {
            foreach (var f in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*"))
            {
                try { File.Delete(f); }
                catch
                {
                    try
                    {
                        string stale = f + $".{Guid.NewGuid():N}.old";
                        File.Move(f, stale);
                        MoveFileEx(stale, null, MOVEFILE_DELAY_UNTIL_REBOOT);
                    }
                    catch
                    {
                        MoveFileEx(f, null, MOVEFILE_DELAY_UNTIL_REBOOT);
                    }
                }
            }
        }

        if (Directory.Exists(InstallDir) && !Directory.EnumerateFileSystemEntries(InstallDir).Any())
        {
            try { Directory.Delete(InstallDir); } catch { }
        }

        if (purgeMedia && Directory.Exists(StoreDir))
        {
            try { Directory.Delete(StoreDir, recursive: true); } catch { }
        }
        else
        {
            // Keep the shared media, drop the per-camera settings of removed cameras.
            string camerasDir = Path.Combine(StoreDir, "cameras");
            if (Directory.Exists(camerasDir))
            {
                try { Directory.Delete(camerasDir, recursive: true); } catch { }
            }
        }

        Console.WriteLine("AppLock Camera uninstalled.");
        return 0;
    }

    private static void ApplyInstallDirAcl(string path, bool isFile = false)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var localSvc = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);

        if (isFile)
        {
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(localSvc, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(sec);
        }
        else
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(localSvc, FileSystemRights.ReadAndExecute, inh, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(sec);
        }
    }

    private static void ApplyStoreAcl(string dirPath)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var localSvc = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(localSvc, FileSystemRights.ReadAndExecute, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, inh, PropagationFlags.None, AccessControlType.Allow));

        new DirectoryInfo(dirPath).SetAccessControl(sec);
    }

    private static void ApplyLogAcl(string dirPath)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var localSvc = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(localSvc, FileSystemRights.Modify, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, inh, PropagationFlags.None, AccessControlType.Allow));

        new DirectoryInfo(dirPath).SetAccessControl(sec);
    }
}
