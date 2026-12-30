using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;

namespace AppLock.Services.Vault;

/// <summary>
/// Defense-in-depth protection for encrypted vault files on disk:
/// 1. Hidden + System + ReadOnly attributes on internal folders and files (works on all filesystems).
/// 2. NTFS Deny-Write / Deny-Delete ACLs for the current user (blocks casual Explorer/app edits and deletes).
/// Note: A local Administrator can always override ACLs; always keep verified backups.
/// </summary>
public static class VaultProtectionService
{
    private const FileAttributes ProtectedAttributes =
        FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly;

    private const FileSystemRights DeniedRights =
        FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.WriteData |
        FileSystemRights.AppendData |
        FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes;

    private sealed class VaultGate
    {
        public readonly object Sync = new();
        public int UnprotectDepth;
    }

    private static readonly ConcurrentDictionary<string, VaultGate> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<SecurityIdentifier?> CurrentUserSid = new(() =>
    {
        try
        {
            return WindowsIdentity.GetCurrent().User;
        }
        catch
        {
            return null;
        }
    });

    private static VaultGate GetGate(string vaultPath)
    {
        string key;
        try { key = Path.GetFullPath(vaultPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { key = vaultPath; }
        return Gates.GetOrAdd(key, _ => new VaultGate());
    }

    public static bool IsProtectionEnabledForVault(string vaultPath)
    {
#if APPLOCK_TESTS
        return false;
#else
        try
        {
            var settings = AppLock.Services.ServiceContainer.Settings?.Vault;
            if (settings == null) return false;

            string normalized;
            try { normalized = Path.GetFullPath(vaultPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { normalized = vaultPath; }

            var reg = settings.Vaults?.FirstOrDefault(v =>
            {
                if (string.IsNullOrEmpty(v.Path)) return false;
                try
                {
                    var vp = Path.GetFullPath(v.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return string.Equals(vp, normalized, StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            });

            return reg?.TamperProtectionEnabled ?? settings.EnableTamperProtection;
        }
        catch
        {
            return false;
        }
#endif
    }

    /// <summary>
    /// Executes an authorized vault disk mutation with tamper protection temporarily lifted,
    /// then re-applies protection if enabled for the vault.
    /// </summary>
    public static void RunUnprotected(string vaultPath, Action action)
    {
        if (string.IsNullOrEmpty(vaultPath))
        {
            action();
            return;
        }

        var gate = GetGate(vaultPath);
        lock (gate.Sync)
        {
            bool lifted = false;
            if (gate.UnprotectDepth == 0)
            {
                RemoveProtectionInternal(vaultPath);
                lifted = true;
            }
            gate.UnprotectDepth++;

            try
            {
                action();
            }
            finally
            {
                gate.UnprotectDepth--;
                if (lifted && gate.UnprotectDepth == 0 && IsProtectionEnabledForVault(vaultPath))
                {
                    ApplyProtectionInternal(vaultPath);
                }
            }
        }
    }

    public static T RunUnprotected<T>(string vaultPath, Func<T> func)
    {
        T result = default!;
        RunUnprotected(vaultPath, new Action(() => { result = func(); }));
        return result;
    }

    public static async Task<T> RunUnprotectedAsync<T>(string vaultPath, Func<Task<T>> func)
    {
        if (string.IsNullOrEmpty(vaultPath))
            return await func();

        // Acquire the unprotected window synchronously, keep depth elevated across the await,
        // and re-protect once the last overlapping async operation completes.
        var gate = GetGate(vaultPath);
        lock (gate.Sync)
        {
            if (gate.UnprotectDepth == 0)
                RemoveProtectionInternal(vaultPath);
            gate.UnprotectDepth++;
        }

        try
        {
            return await func();
        }
        finally
        {
            lock (gate.Sync)
            {
                gate.UnprotectDepth--;
                if (gate.UnprotectDepth == 0 && IsProtectionEnabledForVault(vaultPath))
                {
                    ApplyProtectionInternal(vaultPath);
                }
            }
        }
    }

    public static void ApplyProtection(string vaultPath)
    {
        if (string.IsNullOrEmpty(vaultPath) || !Directory.Exists(vaultPath)) return;
        var gate = GetGate(vaultPath);
        lock (gate.Sync)
        {
            if (gate.UnprotectDepth == 0)
                ApplyProtectionInternal(vaultPath);
        }
    }

    public static void ApplyProtectionToAllEnabledVaults()
    {
#if !APPLOCK_TESTS
        try
        {
            var settings = AppLock.Services.ServiceContainer.Settings?.Vault;
            if (settings?.Vaults == null) return;

            foreach (var reg in settings.Vaults)
            {
                if (string.IsNullOrEmpty(reg.Path) || !Directory.Exists(reg.Path)) continue;
                bool enabled = reg.TamperProtectionEnabled ?? settings.EnableTamperProtection;
                if (enabled)
                {
                    try { ApplyProtection(reg.Path); } catch { }
                }
            }
        }
        catch { }
#endif
    }

    public static void RemoveProtection(string vaultPath)
    {
        if (string.IsNullOrEmpty(vaultPath) || !Directory.Exists(vaultPath)) return;
        var gate = GetGate(vaultPath);
        lock (gate.Sync)
        {
            RemoveProtectionInternal(vaultPath);
        }
    }

    private static void ApplyProtectionInternal(string vaultPath)
    {
        if (!Directory.Exists(vaultPath)) return;

        foreach (var fileName in new[]
        {
            VaultStorage.ConfigFileName,
            VaultStorage.ConfigBakFileName,
            VaultStorage.IndexFileName,
            VaultStorage.IndexBakFileName
        })
        {
            ProtectFile(Path.Combine(vaultPath, fileName));
        }

        foreach (var subDir in new[] { VaultStorage.DataDirName, VaultStorage.TrashDirName })
        {
            string dirPath = Path.Combine(vaultPath, subDir);
            if (!Directory.Exists(dirPath)) continue;
            ProtectDirectoryTree(dirPath);
        }
    }

    private static void RemoveProtectionInternal(string vaultPath)
    {
        if (!Directory.Exists(vaultPath)) return;

        foreach (var subDir in new[] { VaultStorage.DataDirName, VaultStorage.TrashDirName })
        {
            string dirPath = Path.Combine(vaultPath, subDir);
            if (!Directory.Exists(dirPath)) continue;
            UnprotectDirectoryTree(dirPath);
        }

        foreach (var fileName in new[]
        {
            VaultStorage.ConfigFileName,
            VaultStorage.ConfigBakFileName,
            VaultStorage.IndexFileName,
            VaultStorage.IndexBakFileName
        })
        {
            UnprotectFile(Path.Combine(vaultPath, fileName));
        }
    }

    private static void ProtectDirectoryTree(string dirPath)
    {
        // Protect children bottom-up before locking the parent directory.
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath))
                ProtectFile(file);
            foreach (var sub in Directory.EnumerateDirectories(dirPath))
                ProtectDirectoryTree(sub);
        }
        catch { }

        try
        {
            AddDenyAclToDirectory(dirPath);
        }
        catch { }

        try
        {
            var attrs = File.GetAttributes(dirPath);
            File.SetAttributes(dirPath, attrs | ProtectedAttributes);
        }
        catch { }
    }

    private static void UnprotectDirectoryTree(string dirPath)
    {
        // Unlock the parent directory first so we can enumerate and unlock children.
        try
        {
            RemoveDenyAclFromDirectory(dirPath);
        }
        catch { }

        try
        {
            var attrs = File.GetAttributes(dirPath);
            File.SetAttributes(dirPath, (attrs & ~ProtectedAttributes) | FileAttributes.Directory);
        }
        catch { }

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dirPath))
                UnprotectDirectoryTree(sub);
            foreach (var file in Directory.EnumerateFiles(dirPath))
                UnprotectFile(file);
        }
        catch { }
    }

    private static void ProtectFile(string filePath)
    {
        if (!File.Exists(filePath)) return;

        try
        {
            AddDenyAclToFile(filePath);
        }
        catch { }

        try
        {
            var attrs = File.GetAttributes(filePath);
            File.SetAttributes(filePath, attrs | ProtectedAttributes);
        }
        catch { }
    }

    private static void UnprotectFile(string filePath)
    {
        if (!File.Exists(filePath)) return;

        try
        {
            RemoveDenyAclFromFile(filePath);
        }
        catch { }

        try
        {
            var attrs = File.GetAttributes(filePath);
            var next = attrs & ~ProtectedAttributes;
            File.SetAttributes(filePath, next == 0 ? FileAttributes.Normal : next);
        }
        catch { }
    }

    private static void AddDenyAclToFile(string filePath)
    {
        var sid = CurrentUserSid.Value;
        if (sid == null) return;

        var info = new FileInfo(filePath);
        var sec = info.GetAccessControl();
        var rule = new FileSystemAccessRule(sid, DeniedRights, AccessControlType.Deny);
        sec.AddAccessRule(rule);
        info.SetAccessControl(sec);
    }

    private static void RemoveDenyAclFromFile(string filePath)
    {
        var sid = CurrentUserSid.Value;
        if (sid == null) return;

        var info = new FileInfo(filePath);
        var sec = info.GetAccessControl();
        bool changed = false;
        var rules = sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType == AccessControlType.Deny &&
                rule.IdentityReference.Equals(sid) &&
                (rule.FileSystemRights & DeniedRights) != 0)
            {
                sec.RemoveAccessRuleSpecific(rule);
                changed = true;
            }
        }
        if (changed)
            info.SetAccessControl(sec);
    }

    private static void AddDenyAclToDirectory(string dirPath)
    {
        var sid = CurrentUserSid.Value;
        if (sid == null) return;

        var info = new DirectoryInfo(dirPath);
        var sec = info.GetAccessControl();
        var rule = new FileSystemAccessRule(
            sid,
            DeniedRights,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Deny);
        sec.AddAccessRule(rule);
        info.SetAccessControl(sec);
    }

    private static void RemoveDenyAclFromDirectory(string dirPath)
    {
        var sid = CurrentUserSid.Value;
        if (sid == null) return;

        var info = new DirectoryInfo(dirPath);
        var sec = info.GetAccessControl();
        bool changed = false;
        var rules = sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType == AccessControlType.Deny &&
                rule.IdentityReference.Equals(sid) &&
                (rule.FileSystemRights & DeniedRights) != 0)
            {
                sec.RemoveAccessRuleSpecific(rule);
                changed = true;
            }
        }
        if (changed)
            info.SetAccessControl(sec);
    }
}
