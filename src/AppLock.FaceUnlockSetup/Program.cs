using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AppLock.FaceUnlockSetup;

// Elevated helper. Copies the per-user face embedding into a machine-scope, SYSTEM-readable
// store for the Windows sign-in tile. Owned by the Face Lock sign-in feature (off by default).
internal static class Program
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AppLock.FaceUnlock.v1");

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "FaceUnlock");

    private static string EmbeddingFile => Path.Combine(Dir, "embedding.dat");
    private static string MetadataFile => Path.Combine(Dir, "provision.json");

    private static int Main(string[] args)
    {
        if (!IsElevated())
        {
            Console.Error.WriteLine("Administrator rights are required.");
            return 1;
        }

        try
        {
            if (args.Contains("--remove", StringComparer.OrdinalIgnoreCase))
                return Remove();

            if (args.Contains("--status", StringComparer.OrdinalIgnoreCase))
            {
                Console.WriteLine(File.Exists(EmbeddingFile) ? "provisioned" : "not-provisioned");
                return 0;
            }

            int i = Array.FindIndex(args, a => a.Equals("--provision", StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                string? source = i + 1 < args.Length ? args[i + 1] : null;
                if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                {
                    Console.Error.WriteLine("Usage: AppLock.FaceUnlockSetup.exe --provision <per-user embedding.dat> [--sensitivity Strict|Balanced|Lenient]");
                    return 2;
                }
                int s = Array.FindIndex(args, a => a.Equals("--sensitivity", StringComparison.OrdinalIgnoreCase));
                string sensitivity = s >= 0 && s + 1 < args.Length ? args[s + 1] : "Strict";
                return Provision(source, sensitivity);
            }

            Console.Error.WriteLine("Usage: --provision <path> | --remove | --status");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }

    private static int Provision(string source, string sensitivity)
    {
        // The per-user file is DPAPI CurrentUser, so this must run as the same user, elevated.
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(source), null, DataProtectionScope.CurrentUser);
        using var doc = JsonDocument.Parse(plain);
        if (!doc.RootElement.TryGetProperty("Embedding", out var array) && !doc.RootElement.TryGetProperty("embedding", out array))
        {
            Console.Error.WriteLine("The source file has no face embedding.");
            return 3;
        }

        byte[] sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);

        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(EmbeddingFile, sealedBytes);

        var metadata = new
        {
            user = WindowsIdentity.GetCurrent().User?.Value,
            user_name = Environment.UserName,
            machine = Environment.MachineName,
            sensitivity,
            provisioned_utc = DateTimeOffset.UtcNow,
            note = "Machine-scope copy for the Face Lock sign-in tile. Delete when the feature is turned off."
        };
        File.WriteAllText(MetadataFile, JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));

        HardenAcl();

        Console.WriteLine("provisioned");
        Console.WriteLine(EmbeddingFile);
        return 0;
    }

    private static int Remove()
    {
        if (Directory.Exists(Dir))
        {
            foreach (var file in Directory.GetFiles(Dir))
            {
                try { ZeroFile(file); } catch { }
            }
            Directory.Delete(Dir, recursive: true);
        }
        Console.WriteLine("removed");
        return 0;
    }

    private static void ZeroFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > 4 * 1024 * 1024) { File.Delete(path); return; }
        byte[] zeros = new byte[info.Length];
        File.WriteAllBytes(path, zeros);
        File.Delete(path);
    }

    private static void HardenAcl()
    {
        try
        {
            var info = new DirectoryInfo(Dir);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                system, System.Security.AccessControl.FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                admins, System.Security.AccessControl.FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ACL warning: " + ex.Message);
        }
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
