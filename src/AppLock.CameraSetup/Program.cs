using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace AppLock.CameraSetup;

internal static class Program
{
    private const string Clsid = "{8F4B2C91-5E3A-4D7B-9A1C-3F6E8D2A4B5C}";
    private const string FriendlyName = "AppLock Camera";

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
            return Install(sourceDll);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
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

        // Clean up any previously deferred .old DLLs if unlocked
        bool locked = false;
        foreach (var old in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*.old"))
        {
            try { File.Delete(old); } catch { locked = true; }
        }

        if (locked)
        {
            StopFrameServerService();
            foreach (var old in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*.old"))
            {
                try { File.Delete(old); } catch { }
            }
        }

        try
        {
            File.Copy(sourceDll, InstalledDllPath, overwrite: true);
        }
        catch (IOException)
        {
            // FrameServer has the previous DLL mapped in memory — stop FrameServer cleanly so it unloads
            StopFrameServerService();
            try
            {
                File.Copy(sourceDll, InstalledDllPath, overwrite: true);
            }
            catch
            {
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
        using var clsidKey = Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}", writable: true);
        clsidKey.SetValue(null, FriendlyName, RegistryValueKind.String);
        using var inproc = clsidKey.CreateSubKey("InprocServer32", writable: true);
        inproc.SetValue(null, dllPath, RegistryValueKind.String);
        inproc.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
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

        if (Directory.Exists(InstallDir))
        {
            bool needStop = false;
            foreach (var f in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*"))
            {
                try { File.Delete(f); }
                catch { needStop = true; }
            }
            if (needStop)
            {
                StopFrameServerService();
                foreach (var f in Directory.EnumerateFiles(InstallDir, "AppLockVirtualCam*"))
                {
                    try { File.Delete(f); }
                    catch { MoveFileEx(f, null, MOVEFILE_DELAY_UNTIL_REBOOT); }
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

    private static void StopFrameServerService()
    {
        try
        {
            using var p1 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = "stop FrameServerMonitor",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p1?.WaitForExit(3000);
        }
        catch { }

        try
        {
            using var p2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = "stop FrameServer",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p2?.WaitForExit(5000);
            Thread.Sleep(500);
        }
        catch { }
    }
}
