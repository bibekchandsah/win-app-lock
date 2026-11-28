using System.Security.Cryptography;
using AppLock.Sync.Auth;

namespace AppLock.Sync.Crypto;

/// <summary>
/// Holds the Sync Master Key (SMK) for this PC. While the app runs the SMK lives in memory; on disk
/// it is protected with DPAPI (CurrentUser) so the PC can keep syncing while the user is away — the
/// spec's explicit trade-off. Unlink deletes the file and wipes the memory copy.
/// </summary>
public sealed class SyncCryptoService
{
    private const string MasterKeyFileName = "sync.smk";

    private readonly string _directory;
    private readonly ISecretProtector _protector;
    private byte[]? _masterKey;

    public SyncCryptoService(string? directory = null, ISecretProtector? protector = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AppLock");
        _protector = protector ?? new DpapiSecretProtector();
    }

    public string MasterKeyPath => Path.Combine(_directory, MasterKeyFileName);

    public bool IsUnlocked => _masterKey is not null;

    /// <summary>Loads the DPAPI-protected SMK from disk; false when there is none or it is unreadable.</summary>
    public bool TryLoadMasterKey()
    {
        try
        {
            if (!File.Exists(MasterKeyPath)) return false;

            var raw = _protector.Unprotect(File.ReadAllBytes(MasterKeyPath));
            if (raw.Length != SyncKeys.KeyBytes)
            {
                CryptographicOperations.ZeroMemory(raw);
                return false;
            }

            ReplaceMasterKey(raw);
            return true;
        }
        catch
        {
            // A blob from another Windows user or a damaged file simply means "set up again".
            return false;
        }
    }

    /// <summary>Creates the SMK on first use and persists the DPAPI copy.</summary>
    public byte[] EnsureMasterKey()
    {
        if (_masterKey is not null) return _masterKey;
        if (TryLoadMasterKey()) return _masterKey!;

        var generated = SyncKeys.GenerateMasterKey();
        Persist(generated);
        ReplaceMasterKey(generated);
        return _masterKey!;
    }

    /// <summary>First-time passphrase setup: wraps the SMK twice and builds the verifier.</summary>
    public SyncKeySetup CreateSetup(string uid, string passphrase, out string recoveryKey)
    {
        var (setup, formatted) = SyncKeySetupFactory.Create(EnsureMasterKey(), uid, passphrase);
        recoveryKey = formatted;
        return setup;
    }

    /// <summary>Unlocks with the passphrase and adopts the SMK it unwraps.</summary>
    public byte[] UnlockWithPassphrase(string uid, string passphrase, SyncKdfParams kdf, SyncEnvelope passSlot)
    {
        var masterKey = SyncKeySetupFactory.UnlockWithPassphrase(uid, passphrase, kdf, passSlot);
        Persist(masterKey);
        ReplaceMasterKey(masterKey);
        return masterKey;
    }

    public byte[] UnlockWithRecoveryKey(string uid, string formattedRecoveryKey, SyncEnvelope recoverySlot)
    {
        var masterKey = SyncKeySetupFactory.UnlockWithRecoveryKey(uid, formattedRecoveryKey, recoverySlot);
        Persist(masterKey);
        ReplaceMasterKey(masterKey);
        return masterKey;
    }

    /// <summary>Changing the passphrase only re-wraps the existing SMK; data keys do not change.</summary>
    public SyncEnvelope ChangePassphrase(string uid, string newPassphrase, SyncKdfParams kdf)
        => SyncKeySetupFactory.RewrapForPassphrase(EnsureMasterKey(), uid, newPassphrase, kdf);

    public byte[] DeriveDataKey() => SyncKeys.DataKey(EnsureMasterKey());
    public byte[] DeriveCommandKey() => SyncKeys.CommandKey(EnsureMasterKey());
    public byte[] DeriveMetaKey() => SyncKeys.MetaKey(EnsureMasterKey());

    /// <summary>Forgets the in-memory key (idle lock, unlink) but keeps the DPAPI copy.</summary>
    public void Lock()
    {
        if (_masterKey is not null) SyncKeys.Wipe(_masterKey);
        _masterKey = null;
    }

    /// <summary>Unlink: wipe memory and delete the protected copy.</summary>
    public void DeleteKeys()
    {
        Lock();
        try
        {
            if (File.Exists(MasterKeyPath)) File.Delete(MasterKeyPath);
        }
        catch
        {
            // Best effort; the file is DPAPI-bound to this user anyway.
        }
    }

    private void Persist(byte[] masterKey)
    {
        Directory.CreateDirectory(_directory);
        var protectedBytes = _protector.Protect(masterKey);
        var tempPath = MasterKeyPath + ".tmp";

        try
        {
            File.WriteAllBytes(tempPath, protectedBytes);
            File.Move(tempPath, MasterKeyPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    private void ReplaceMasterKey(byte[] masterKey)
    {
        if (!ReferenceEquals(_masterKey, masterKey) && _masterKey is not null)
        {
            SyncKeys.Wipe(_masterKey);
        }
        _masterKey = masterKey;
    }
}
