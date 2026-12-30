using System;
using System.Collections.Generic;

namespace AppLock.Models.Vault;

public class VaultSettings
{
    public List<VaultRegistration> Vaults { get; set; } = new();
    public int DefaultAutoLockMinutes { get; set; } = 10;
    public bool LockOnPcLock { get; set; } = true;
    public int LockOnMinimizeMinutes { get; set; } = 5;
    public bool LockOnExit { get; set; } = true;
    public bool ExcludeFromCapture { get; set; } = true;
    public bool SecurePreviewOnly { get; set; }
    public bool TempGenericNames { get; set; } = true;
    public bool TempOverwriteOnDelete { get; set; } = true;
    public bool DeleteOriginalsAfterVerify { get; set; } = true;
    public bool OverwriteOriginals { get; set; }
    public int TrashDays { get; set; } = 30;
    public bool SendToEnabled { get; set; } = true;
    public bool ContextMenuEnabled { get; set; } = true;
    public bool EnableSizePadding { get; set; } = true;
    public bool EnableTamperProtection { get; set; } = true;
    public bool RequireFreshAuth { get; set; } = true;
    public List<PasswordManagerEntry> PasswordManagers { get; set; } = new();
    public string ActivePasswordManagerUrl { get; set; } = string.Empty;
}

public class PasswordManagerEntry
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
}

public class VaultRegistration
{
    public Guid Id { get; set; }                 // matches vault.config id
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public DateTime LastOpened { get; set; }
    public int? AutoLockMinutes { get; set; }    // per-vault override
    public bool? SecurePreviewOnly { get; set; }
    public bool? ExcludeFromCapture { get; set; }   // per-vault screen capture protection override
    public bool? DeleteOriginalsAfterVerify { get; set; } // per-vault delete originals override
    public bool? TamperProtectionEnabled { get; set; }    // per-vault tamper/delete protection override
    public int? TrashDays { get; set; }             // per-vault trash retention override (0 = immediate)
    public bool UsesAdminPassword { get; set; }
    public bool IsPasswordless { get; set; }
    public string? PasswordlessSecretProtected { get; set; }
    public bool PendingRewrap { get; set; }
    public long HighestIndexRevision { get; set; }
}
