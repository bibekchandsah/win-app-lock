using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppLock.Models.Vault;
using AppLock.Services.Vault;
using Xunit;

namespace AppLock.Tests.Vault.Notes;

public class NoteIndexEntryTests
{
    private static byte[] NewKey()
    {
        var key = new byte[32];
        RandomNumberGenerator.Fill(key);
        return key;
    }

    [Fact]
    public void EncryptDecrypt_RoundTrip_PreservesAllNoteFieldsAlongsideItems()
    {
        var vaultId = Guid.NewGuid();
        var key = NewKey();
        var created = new DateTime(2026, 12, 30, 1, 2, 3, DateTimeKind.Utc);
        var updated = new DateTime(2026, 12, 30, 4, 5, 6, DateTimeKind.Utc);
        var attach1 = Guid.NewGuid();
        var attach2 = Guid.NewGuid();

        var note = new NoteIndexEntry
        {
            Id = Guid.NewGuid(),
            Title = "API Recovery Codes",
            Tags = new List<string> { "security", "work" },
            CreatedAtUtc = created,
            UpdatedAtUtc = updated,
            IsPinned = true,
            IsArchived = false,
            IsSensitive = true,
            BodyObjectId = Guid.NewGuid(),
            BodyPlaintextLength = 2048,
            AttachmentObjectIds = new List<Guid> { attach1, attach2 },
            SchemaVersion = 1
        };

        var untitled = new NoteIndexEntry
        {
            Id = Guid.NewGuid(),
            Title = string.Empty,
            CreatedAtUtc = created,
            UpdatedAtUtc = created,
            IsArchived = true,
            BodyObjectId = Guid.NewGuid(),
            BodyPlaintextLength = 0
        };

        var data = new VaultIndexData
        {
            VaultId = vaultId,
            Revision = 7,
            Updated = updated,
            Items = new List<IndexItem>
            {
                new IndexItem
                {
                    Id = Guid.NewGuid(),
                    Name = "secret.pdf",
                    Size = 12345,
                    ObjectId = "abcdef.obj"
                }
            },
            Notes = new List<NoteIndexEntry> { note, untitled }
        };

        var encrypted = VaultIndex.EncryptIndex(data, key);
        var decrypted = VaultIndex.DecryptIndex(encrypted, key, vaultId, expectedMinRevision: 7);

        Assert.Equal(vaultId, decrypted.VaultId);
        Assert.Equal(7, decrypted.Revision);
        Assert.Single(decrypted.Items);
        Assert.Equal("secret.pdf", decrypted.Items[0].Name);

        Assert.Equal(2, decrypted.Notes.Count);

        var r1 = decrypted.Notes[0];
        Assert.Equal(note.Id, r1.Id);
        Assert.Equal("API Recovery Codes", r1.Title);
        Assert.Equal(new[] { "security", "work" }, r1.Tags);
        Assert.Equal(created, r1.CreatedAtUtc);
        Assert.Equal(updated, r1.UpdatedAtUtc);
        Assert.True(r1.IsPinned);
        Assert.False(r1.IsArchived);
        Assert.True(r1.IsSensitive);
        Assert.Equal(note.BodyObjectId, r1.BodyObjectId);
        Assert.Equal(2048, r1.BodyPlaintextLength);
        Assert.Equal(new[] { attach1, attach2 }, r1.AttachmentObjectIds);
        Assert.Equal(1, r1.SchemaVersion);

        var r2 = decrypted.Notes[1];
        Assert.Equal(untitled.Id, r2.Id);
        Assert.Equal(string.Empty, r2.Title);
        Assert.Empty(r2.Tags);
        Assert.Empty(r2.AttachmentObjectIds);
        Assert.True(r2.IsArchived);
        Assert.Equal(untitled.BodyObjectId, r2.BodyObjectId);
        Assert.Equal(0, r2.BodyPlaintextLength);
        Assert.Equal(1, r2.SchemaVersion);
    }

    [Fact]
    public void DecryptIndex_LegacyBlobWithoutNotesField_MigratesToEmptyNotesList()
    {
        var vaultId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var key = NewKey();
        long revision = 3;

        string legacyJson = $$"""
        {
          "vaultId": "{{vaultId}}",
          "revision": {{revision}},
          "updated": "2026-12-01T00:00:00Z",
          "items": [
            {
              "id": "{{itemId}}",
              "name": "legacy.txt",
              "isDirectory": false,
              "size": 42,
              "isTrash": false
            }
          ]
        }
        """;

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                var raw = Encoding.UTF8.GetBytes(legacyJson);
                gz.Write(raw, 0, raw.Length);
            }
            compressed = ms.ToArray();
        }

        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);
        var aad = new byte[24];
        Buffer.BlockCopy(vaultId.ToByteArray(), 0, aad, 0, 16);
        BinaryPrimitives.WriteInt64BigEndian(aad.AsSpan(16, 8), revision);

        var ciphertext = new byte[compressed.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, compressed, ciphertext, tag, aad);

        var blob = new byte[4 + 2 + 8 + 12 + ciphertext.Length + 16];
        Buffer.BlockCopy(VaultIndex.Magic, 0, blob, 0, 4);
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(4, 2), VaultIndex.Version);
        BinaryPrimitives.WriteInt64BigEndian(blob.AsSpan(6, 8), revision);
        Buffer.BlockCopy(nonce, 0, blob, 14, 12);
        Buffer.BlockCopy(ciphertext, 0, blob, 26, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, blob, 26 + ciphertext.Length, 16);

        var decrypted = VaultIndex.DecryptIndex(blob, key, vaultId, expectedMinRevision: 1);

        Assert.Single(decrypted.Items);
        Assert.Equal("legacy.txt", decrypted.Items[0].Name);
        Assert.NotNull(decrypted.Notes);
        Assert.Empty(decrypted.Notes);
    }

    [Fact]
    public void DecryptIndex_TamperedNoteBlob_FailsClosed()
    {
        var vaultId = Guid.NewGuid();
        var key = NewKey();
        var data = new VaultIndexData
        {
            VaultId = vaultId,
            Revision = 1,
            Notes = new List<NoteIndexEntry>
            {
                new NoteIndexEntry { Title = "Private", BodyObjectId = Guid.NewGuid() }
            }
        };

        var encrypted = VaultIndex.EncryptIndex(data, key);
        encrypted[^1] ^= 0xFF;

        Assert.Throws<CryptographicException>(() => VaultIndex.DecryptIndex(encrypted, key, vaultId));
    }

    [Fact]
    public void JsonRoundTrip_DefaultsMatchSpec()
    {
        var entry = new NoteIndexEntry();
        var json = JsonSerializer.Serialize(entry);
        var back = JsonSerializer.Deserialize<NoteIndexEntry>(json);

        Assert.NotNull(back);
        Assert.Equal(string.Empty, back!.Title);
        Assert.Empty(back.Tags);
        Assert.Empty(back.AttachmentObjectIds);
        Assert.Equal(1, back.SchemaVersion);
        Assert.False(back.IsPinned);
        Assert.False(back.IsArchived);
        Assert.False(back.IsSensitive);
    }
}
