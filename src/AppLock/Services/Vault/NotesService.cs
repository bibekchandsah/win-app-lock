using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AppLock.Models.Vault;
using AppLock.Services.Vault.Crypto;

namespace AppLock.Services.Vault;

/// <summary>
/// Steps in the atomic note-save sequence (vault-note.md §5).
/// Exposed for deterministic crash-injection testing.
/// </summary>
public enum NoteSaveStep
{
    BeforeWriteTempBody,
    AfterWriteTempBody,
    AfterPromoteNewBody,
    BeforeWriteIndex,
    AfterWriteIndex,
    AfterDeleteOldBody
}

/// <summary>
/// Manages private encrypted notes inside an unlocked vault.
/// Reuses VaultIndex, VaultStorage, FileObjectWriter, FileObjectReader, and the vault's existing trash.
/// No new encryption schemes, keys, or storage formats are introduced here.
/// </summary>
public sealed class NotesService
{
    public const int RecentWindowDays = 7;
    public const int MaxTagLength = 40;
    public const string NoteBodyContentType = "text/markdown";

    private readonly VaultSession _session;
    private readonly Action<NoteSaveStep>? _saveHook;

    public NotesService(VaultSession session, Action<NoteSaveStep>? saveHook = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _saveHook = saveHook;
    }

    public static string GetBodyObjectFileName(Guid objectId) => $"{objectId:N}.obj";

    public static List<string> NormalizeTags(IEnumerable<string>? tags)
    {
        var result = new List<string>();
        if (tags == null) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string cleaned = raw.Trim();
            if (cleaned.Length > MaxTagLength)
                cleaned = cleaned.Substring(0, MaxTagLength).TrimEnd();
            if (cleaned.Length == 0) continue;
            if (seen.Add(cleaned))
                result.Add(cleaned);
        }
        return result;
    }

    public IReadOnlyList<NoteIndexEntry> GetAllNotes()
    {
        lock (_session)
            return _session.Index.Notes.ToList();
    }

    public NoteIndexEntry? GetNote(Guid noteId)
    {
        lock (_session)
            return _session.Index.Notes.FirstOrDefault(n => n.Id == noteId);
    }

    public NoteIndexEntry CreateNote(
        string title = "",
        string body = "",
        IEnumerable<string>? tags = null,
        bool isSensitive = false)
    {
        var now = DateTime.UtcNow;
        var bodyObjectId = Guid.NewGuid();
        var bodyBytes = Encoding.UTF8.GetBytes(body ?? string.Empty);

        try
        {
            WriteBodyObjectAtomic(bodyObjectId, bodyBytes, out long plainLen);

            var entry = new NoteIndexEntry
            {
                Id = Guid.NewGuid(),
                Title = title?.Trim() ?? string.Empty,
                Tags = NormalizeTags(tags),
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                IsPinned = false,
                IsArchived = false,
                IsSensitive = isSensitive,
                BodyObjectId = bodyObjectId,
                BodyPlaintextLength = plainLen,
                AttachmentObjectIds = new List<Guid>(),
                SchemaVersion = 1
            };

            lock (_session)
            {
                long prevRevision = _session.Index.Revision;
                DateTime prevUpdated = _session.Index.Updated;
                _session.Index.Notes.Add(entry);
                _session.Index.Revision = prevRevision + 1;
                _session.Index.Updated = now;

                try
                {
                    _saveHook?.Invoke(NoteSaveStep.BeforeWriteIndex);
                    VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
                    _saveHook?.Invoke(NoteSaveStep.AfterWriteIndex);
                }
                catch
                {
                    _session.Index.Notes.Remove(entry);
                    _session.Index.Revision = prevRevision;
                    _session.Index.Updated = prevUpdated;
                    TryDeleteObjectFile(bodyObjectId);
                    throw;
                }
            }

            return entry;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bodyBytes);
        }
    }

    public string ReadNoteBody(NoteIndexEntry entry)
    {
        if (entry == null) throw new ArgumentNullException(nameof(entry));
        if (entry.BodyObjectId == Guid.Empty) return string.Empty;

        string objPath = VaultStorage.GetObjectPath(
            _session.VaultPath,
            GetBodyObjectFileName(entry.BodyObjectId),
            isTrash: false);

        if (!File.Exists(objPath))
            throw new FileNotFoundException("Encrypted note body object was not found.", objPath);

        using var input = new FileStream(objPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new MemoryStream();
        FileObjectReader.DecryptAll(input, output, _session.FekWrapKey, entry.BodyPlaintextLength);

        var bytes = output.ToArray();
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Atomically saves updated note title/body/tags per vault-note.md §5:
    /// 1. Encrypt body into a NEW object file via temp name + flush.
    /// 2. Update index entry and atomically replace index.enc (keeping index.enc.bak).
    /// 3. Delete old body object ONLY after index write succeeds.
    /// </summary>
    public NoteIndexEntry UpdateNote(
        Guid noteId,
        string? title,
        string body,
        IEnumerable<string>? tags = null,
        bool? isSensitive = null)
    {
        var entry = GetNote(noteId) ?? throw new KeyNotFoundException($"Note {noteId} not found.");

        Guid oldBodyObjectId = entry.BodyObjectId;
        long oldPlainLen = entry.BodyPlaintextLength;
        string oldTitle = entry.Title;
        var oldTags = new List<string>(entry.Tags);
        bool oldSensitive = entry.IsSensitive;
        DateTime oldUpdated = entry.UpdatedAtUtc;
        long oldRevision = _session.Index.Revision;
        DateTime oldIndexUpdated = _session.Index.Updated;

        var newBodyObjectId = Guid.NewGuid();
        var bodyBytes = Encoding.UTF8.GetBytes(body ?? string.Empty);

        try
        {
            // Step 1: Write new encrypted body object under temp name, flush, promote.
            WriteBodyObjectAtomic(newBodyObjectId, bodyBytes, out long newPlainLen);

            // Step 2: Update in-memory entry and atomically persist index.
            var now = DateTime.UtcNow;
            entry.BodyObjectId = newBodyObjectId;
            entry.BodyPlaintextLength = newPlainLen;
            if (title != null) entry.Title = title.Trim();
            if (tags != null) entry.Tags = NormalizeTags(tags);
            if (isSensitive.HasValue) entry.IsSensitive = isSensitive.Value;
            entry.UpdatedAtUtc = now;

            _session.Index.Revision = oldRevision + 1;
            _session.Index.Updated = now;

            try
            {
                _saveHook?.Invoke(NoteSaveStep.BeforeWriteIndex);
                VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
                _saveHook?.Invoke(NoteSaveStep.AfterWriteIndex);
            }
            catch
            {
                // Roll back in-memory state and remove the unreferenced new object;
                // old index.enc and old body object remain valid.
                entry.BodyObjectId = oldBodyObjectId;
                entry.BodyPlaintextLength = oldPlainLen;
                entry.Title = oldTitle;
                entry.Tags = oldTags;
                entry.IsSensitive = oldSensitive;
                entry.UpdatedAtUtc = oldUpdated;
                _session.Index.Revision = oldRevision;
                _session.Index.Updated = oldIndexUpdated;

                TryDeleteObjectFile(newBodyObjectId);
                throw;
            }

            // Step 3: Only after index write succeeds, delete the old body object.
            if (oldBodyObjectId != Guid.Empty && oldBodyObjectId != newBodyObjectId)
            {
                TryDeleteObjectFile(oldBodyObjectId);
                _saveHook?.Invoke(NoteSaveStep.AfterDeleteOldBody);
            }

            return entry;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bodyBytes);
        }
    }

    /// <summary>Updates title/tags/sensitive flag without rewriting the encrypted body object.</summary>
    public NoteIndexEntry UpdateMetadata(
        Guid noteId,
        string? title = null,
        IEnumerable<string>? tags = null,
        bool? isSensitive = null)
    {
        var entry = GetNote(noteId) ?? throw new KeyNotFoundException($"Note {noteId} not found.");

        string oldTitle = entry.Title;
        var oldTags = new List<string>(entry.Tags);
        bool oldSensitive = entry.IsSensitive;
        DateTime oldUpdated = entry.UpdatedAtUtc;
        long oldRevision = _session.Index.Revision;
        DateTime oldIndexUpdated = _session.Index.Updated;

        var now = DateTime.UtcNow;
        if (title != null) entry.Title = title.Trim();
        if (tags != null) entry.Tags = NormalizeTags(tags);
        if (isSensitive.HasValue) entry.IsSensitive = isSensitive.Value;
        entry.UpdatedAtUtc = now;

        _session.Index.Revision = oldRevision + 1;
        _session.Index.Updated = now;

        try
        {
            VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
        }
        catch
        {
            entry.Title = oldTitle;
            entry.Tags = oldTags;
            entry.IsSensitive = oldSensitive;
            entry.UpdatedAtUtc = oldUpdated;
            _session.Index.Revision = oldRevision;
            _session.Index.Updated = oldIndexUpdated;
            throw;
        }

        return entry;
    }

    /// <summary>Toggles IsPinned without touching UpdatedAtUtc (pinning is not an edit).</summary>
    public NoteIndexEntry SetPinned(Guid noteId, bool isPinned)
    {
        var entry = GetNote(noteId) ?? throw new KeyNotFoundException($"Note {noteId} not found.");
        if (entry.IsPinned == isPinned) return entry;

        bool oldPinned = entry.IsPinned;
        long oldRevision = _session.Index.Revision;
        DateTime oldIndexUpdated = _session.Index.Updated;

        entry.IsPinned = isPinned;
        _session.Index.Revision = oldRevision + 1;
        _session.Index.Updated = DateTime.UtcNow;

        try
        {
            VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
        }
        catch
        {
            entry.IsPinned = oldPinned;
            _session.Index.Revision = oldRevision;
            _session.Index.Updated = oldIndexUpdated;
            throw;
        }

        return entry;
    }

    public NoteIndexEntry SetArchived(Guid noteId, bool isArchived)
    {
        var entry = GetNote(noteId) ?? throw new KeyNotFoundException($"Note {noteId} not found.");
        if (entry.IsArchived == isArchived) return entry;

        bool oldArchived = entry.IsArchived;
        long oldRevision = _session.Index.Revision;
        DateTime oldIndexUpdated = _session.Index.Updated;

        entry.IsArchived = isArchived;
        _session.Index.Revision = oldRevision + 1;
        _session.Index.Updated = DateTime.UtcNow;

        try
        {
            VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
        }
        catch
        {
            entry.IsArchived = oldArchived;
            _session.Index.Revision = oldRevision;
            _session.Index.Updated = oldIndexUpdated;
            throw;
        }

        return entry;
    }

    /// <summary>
    /// Moves a note's body object into the vault's existing encrypted trash and records a trash
    /// IndexItem so the existing Restore / Empty trash UI and retention policy apply unchanged.
    /// </summary>
    public IndexItem DeleteNoteToTrash(Guid noteId)
    {
        return VaultProtectionService.RunUnprotected(_session.VaultPath, () =>
        {
            var entry = GetNote(noteId) ?? throw new KeyNotFoundException($"Note {noteId} not found.");
            string objFileName = GetBodyObjectFileName(entry.BodyObjectId);
            string srcPath = VaultStorage.GetObjectPath(_session.VaultPath, objFileName, isTrash: false);
            string trashPath = VaultStorage.GetObjectPath(_session.VaultPath, objFileName, isTrash: true);

            bool movedFile = false;
            if (entry.BodyObjectId != Guid.Empty && File.Exists(srcPath))
            {
                File.Move(srcPath, trashPath, overwrite: true);
                movedFile = true;
            }

            var now = DateTime.UtcNow;
            var trashName = string.IsNullOrWhiteSpace(entry.Title)
                ? "Untitled note.md"
                : (entry.Title.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? entry.Title : entry.Title + ".md");

            var trashItem = new IndexItem
            {
                Id = entry.Id,
                ParentId = null,
                Name = trashName,
                IsDirectory = false,
                Size = entry.BodyPlaintextLength,
                CreatedTimeUtc = entry.CreatedAtUtc,
                ModifiedTimeUtc = entry.UpdatedAtUtc,
                ContentType = NoteBodyContentType,
                ObjectId = objFileName,
                IsTrash = true,
                DeletedTimeUtc = now,
                NoteMetadataJson = System.Text.Json.JsonSerializer.Serialize(entry)
            };

            long oldRevision = _session.Index.Revision;
            DateTime oldIndexUpdated = _session.Index.Updated;
            int noteIndex = _session.Index.Notes.IndexOf(entry);

            _session.Index.Notes.Remove(entry);
            _session.Index.Items.Add(trashItem);
            _session.Index.Revision = oldRevision + 1;
            _session.Index.Updated = now;

            try
            {
                VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey);
            }
            catch
            {
                _session.Index.Items.Remove(trashItem);
                if (noteIndex >= 0 && noteIndex <= _session.Index.Notes.Count)
                    _session.Index.Notes.Insert(noteIndex, entry);
                else
                    _session.Index.Notes.Add(entry);
                _session.Index.Revision = oldRevision;
                _session.Index.Updated = oldIndexUpdated;

                if (movedFile && File.Exists(trashPath))
                {
                    try { File.Move(trashPath, srcPath, overwrite: true); } catch { }
                }
                throw;
            }

            return trashItem;
        });
    }

    private void WriteBodyObjectAtomic(Guid objectId, byte[] plaintextBytes, out long plaintextLength)
    {
        long localLen = 0;
        VaultProtectionService.RunUnprotected(_session.VaultPath, () =>
        {
            string objFileName = GetBodyObjectFileName(objectId);
            string finalPath = VaultStorage.GetObjectPath(_session.VaultPath, objFileName, isTrash: false);
            string tmpPath = finalPath + ".tmp";

            _saveHook?.Invoke(NoteSaveStep.BeforeWriteTempBody);
            try
            {
                using (var input = new MemoryStream(plaintextBytes, writable: false))
                using (var output = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var (len, _) = FileObjectWriter.WriteObject(input, output, _session.FekWrapKey, objectId);
                    output.Flush(flushToDisk: true);
                    localLen = len;
                }
                _saveHook?.Invoke(NoteSaveStep.AfterWriteTempBody);

                File.Move(tmpPath, finalPath, overwrite: true);
                _saveHook?.Invoke(NoteSaveStep.AfterPromoteNewBody);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        });
        plaintextLength = localLen;
    }

    private void TryDeleteObjectFile(Guid objectId)
    {
        if (objectId == Guid.Empty) return;
        try
        {
            VaultProtectionService.RunUnprotected(_session.VaultPath, () =>
            {
                string path = VaultStorage.GetObjectPath(_session.VaultPath, GetBodyObjectFileName(objectId), isTrash: false);
                if (File.Exists(path)) File.Delete(path);
            });
        }
        catch { }
    }
}
