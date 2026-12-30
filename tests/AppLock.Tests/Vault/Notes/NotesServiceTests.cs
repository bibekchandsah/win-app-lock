using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AppLock.Models.Vault;
using AppLock.Services.Vault;
using Xunit;

namespace AppLock.Tests.Vault.Notes;

public class NotesServiceTests : IDisposable
{
    private readonly string _vaultDir;
    private readonly VaultSession _session;

    public NotesServiceTests()
    {
        _vaultDir = Path.Combine(Path.GetTempPath(), "AppLock_NotesTests_" + Guid.NewGuid().ToString("N"));
        VaultStorage.InitializeVaultFolder(_vaultDir);

        var vaultId = Guid.NewGuid();
        var vmk = new byte[32];
        RandomNumberGenerator.Fill(vmk);
        var index = new VaultIndexData
        {
            VaultId = vaultId,
            Revision = 1,
            Updated = DateTime.UtcNow
        };
        _session = new VaultSession(vaultId, _vaultDir, "Test Vault", vmk, index);
        VaultStorage.SaveIndex(_vaultDir, _session.Index, _session.IndexKey);
    }

    public void Dispose()
    {
        _session.Dispose();
        try { if (Directory.Exists(_vaultDir)) Directory.Delete(_vaultDir, recursive: true); } catch { }
    }

    [Fact]
    public void CreateReadReopen_RoundTripsExactContent()
    {
        var svc = new NotesService(_session);
        var created = svc.CreateNote("Diary", "Line 1\nLine 2\nUnicode: नमस्ते 🔐", new[] { "Personal", "personal", "  Journal  ", "" }, isSensitive: true);

        Assert.Equal("Diary", created.Title);
        Assert.Equal(new[] { "Personal", "Journal" }, created.Tags);
        Assert.True(created.IsSensitive);

        // Reload index from disk to confirm persistence
        var reloadedIndex = VaultStorage.LoadIndex(_vaultDir, _session.IndexKey, _session.VaultId);
        Assert.Single(reloadedIndex.Notes);

        var body = svc.ReadNoteBody(reloadedIndex.Notes[0]);
        Assert.Equal("Line 1\nLine 2\nUnicode: नमस्ते 🔐", body);
    }

    [Fact]
    public void NormalizeTags_TrimsDedupesAndEnforcesMax40Chars()
    {
        string longTag = new string('a', 55);
        var tags = NotesService.NormalizeTags(new[] { "  Work ", "work", "WORK", "", "   ", longTag });

        Assert.Equal(2, tags.Count);
        Assert.Equal("Work", tags[0]);
        Assert.Equal(40, tags[1].Length);
    }

    [Fact]
    public void SetPinned_DoesNotChangeUpdatedAtUtc()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Pin Me", "Hello");
        var originalUpdated = note.UpdatedAtUtc;

        System.Threading.Thread.Sleep(25);
        svc.SetPinned(note.Id, true);

        Assert.True(note.IsPinned);
        Assert.Equal(originalUpdated, note.UpdatedAtUtc);
    }

    [Fact]
    public void SetArchived_TogglesFlagAndPersists()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Old Note", "Archive me");

        svc.SetArchived(note.Id, true);
        var reloaded = VaultStorage.LoadIndex(_vaultDir, _session.IndexKey, _session.VaultId);
        Assert.True(reloaded.Notes[0].IsArchived);

        svc.SetArchived(note.Id, false);
        reloaded = VaultStorage.LoadIndex(_vaultDir, _session.IndexKey, _session.VaultId);
        Assert.False(reloaded.Notes[0].IsArchived);
    }

    [Fact]
    public void UpdateMetadata_DoesNotRewriteBodyObject()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Old", "Unchanged body");
        var originalObjId = note.BodyObjectId;

        svc.UpdateMetadata(note.Id, title: "New Title", tags: new[] { "renamed" });

        Assert.Equal("New Title", note.Title);
        Assert.Equal(originalObjId, note.BodyObjectId);
        Assert.Equal("Unchanged body", svc.ReadNoteBody(note));
    }

    [Fact]
    public void CrashInjection_FailAfterWriteTempBody_PreservesOldVersion()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Safe", "Original content");
        var oldObjId = note.BodyObjectId;

        var crashingSvc = new NotesService(_session, step =>
        {
            if (step == NoteSaveStep.AfterWriteTempBody)
                throw new IOException("Simulated crash after temp body write");
        });

        Assert.Throws<IOException>(() => crashingSvc.UpdateNote(note.Id, "Safe", "New draft"));

        Assert.Equal(oldObjId, note.BodyObjectId);
        var reloaded = VaultStorage.LoadIndex(_vaultDir, _session.IndexKey, _session.VaultId);
        Assert.Equal("Original content", svc.ReadNoteBody(reloaded.Notes[0]));
    }

    [Fact]
    public void CrashInjection_FailBeforeWriteIndex_RollsBackAndPreservesOldBody()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Safe", "V1 body");
        var oldObjId = note.BodyObjectId;

        var crashingSvc = new NotesService(_session, step =>
        {
            if (step == NoteSaveStep.BeforeWriteIndex)
                throw new IOException("Simulated crash before index replace");
        });

        Assert.Throws<IOException>(() => crashingSvc.UpdateNote(note.Id, "Changed", "V2 body"));

        // In-memory state rolled back and disk index still points to V1
        Assert.Equal(oldObjId, note.BodyObjectId);
        Assert.Equal("Safe", note.Title);

        var reloaded = VaultStorage.LoadIndex(_vaultDir, _session.IndexKey, _session.VaultId);
        Assert.Equal(oldObjId, reloaded.Notes[0].BodyObjectId);
        Assert.Equal("V1 body", svc.ReadNoteBody(reloaded.Notes[0]));
    }

    [Fact]
    public void UpdateNote_DeletesOldBodyObjectOnlyAfterIndexWriteSucceeds()
    {
        bool indexWritten = false;
        bool oldDeletedAfterIndex = false;

        var svc = new NotesService(_session);
        var note = svc.CreateNote("Swap", "First");
        var oldObjId = note.BodyObjectId;
        var oldPath = VaultStorage.GetObjectPath(_vaultDir, NotesService.GetBodyObjectFileName(oldObjId));
        Assert.True(File.Exists(oldPath));

        var hookSvc = new NotesService(_session, step =>
        {
            if (step == NoteSaveStep.BeforeWriteIndex)
                Assert.True(File.Exists(oldPath), "Old body must still exist before index write.");
            if (step == NoteSaveStep.AfterWriteIndex)
                indexWritten = true;
            if (step == NoteSaveStep.AfterDeleteOldBody)
                oldDeletedAfterIndex = indexWritten && !File.Exists(oldPath);
        });

        hookSvc.UpdateNote(note.Id, "Swap", "Second");

        Assert.True(oldDeletedAfterIndex);
        Assert.NotEqual(oldObjId, note.BodyObjectId);
        Assert.Equal("Second", svc.ReadNoteBody(note));
    }

    [Fact]
    public void DeleteNoteToTrash_MovesObjectToVaultTrashAndRecordsIndexItem()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Bye", "Trash me");
        var objName = NotesService.GetBodyObjectFileName(note.BodyObjectId);
        var dataPath = VaultStorage.GetObjectPath(_vaultDir, objName, isTrash: false);
        var trashPath = VaultStorage.GetObjectPath(_vaultDir, objName, isTrash: true);

        Assert.True(File.Exists(dataPath));
        var trashItem = svc.DeleteNoteToTrash(note.Id);

        Assert.Empty(_session.Index.Notes);
        Assert.False(File.Exists(dataPath));
        Assert.True(File.Exists(trashPath));
        Assert.True(trashItem.IsTrash);
        Assert.Equal("Bye.md", trashItem.Name);
        Assert.NotNull(trashItem.DeletedTimeUtc);
        Assert.Contains(_session.Index.Items, i => i.Id == note.Id && i.IsTrash);
    }

    [Fact]
    public void ReadNoteBody_TamperedObject_FailsClosed()
    {
        var svc = new NotesService(_session);
        var note = svc.CreateNote("Secret", "Do not leak");
        var objPath = VaultStorage.GetObjectPath(_vaultDir, NotesService.GetBodyObjectFileName(note.BodyObjectId));

        var bytes = File.ReadAllBytes(objPath);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(objPath, bytes);

        Assert.Throws<CryptographicException>(() => svc.ReadNoteBody(note));
    }
}
