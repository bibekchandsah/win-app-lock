using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace AppLock.Models.Vault;

/// <summary>
/// Metadata for a private note stored inside the vault's existing encrypted index (index.enc).
/// Note body content and attachments live in data/ as ordinary vault file objects.
/// </summary>
public class NoteIndexEntry
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("createdAtUtc")]
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updatedAtUtc")]
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("isPinned")]
    public bool IsPinned { get; set; }

    [JsonPropertyName("isArchived")]
    public bool IsArchived { get; set; }

    [JsonPropertyName("isSensitive")]
    public bool IsSensitive { get; set; }

    [JsonPropertyName("bodyObjectId")]
    public Guid BodyObjectId { get; set; }

    [JsonPropertyName("bodyPlaintextLength")]
    public long BodyPlaintextLength { get; set; }

    [JsonPropertyName("attachmentObjectIds")]
    public List<Guid> AttachmentObjectIds { get; set; } = new();

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;
}
