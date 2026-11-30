using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace AppLock.Sync.Content;

/// <summary>The caps from spec 7.1: every value stays small enough for one encrypted node.</summary>
public static class ContentLimits
{
    /// <summary>One note's payload, after serialization.</summary>
    public const int NoteBytes = 100_000;

    /// <summary>One clipboard entry (spec feature 21: text up to 64 KB).</summary>
    public const int ClipboardTextBytes = 65_536;

    /// <summary>Notes and reminders per account, so the tree cannot grow without bound.</summary>
    public const int MaxItemsPerCategory = 500;

    /// <summary>Spec 8.4: deletes keep a tombstone for 30 days.</summary>
    public static readonly TimeSpan TombstoneLifetime = TimeSpan.FromDays(30);
}

/// <summary>What the cloud holds for one item: metadata in clear, content inside the envelope.</summary>
public sealed record ContentEntry(
    string Id,
    long UpdatedAt,
    int Rev,
    string DeviceId,
    bool Deleted,
    string? Json);

/// <summary>What this PC last agreed on for one item, kept in the local DPAPI ledger.</summary>
public sealed record LocalContentState(
    string Id,
    long UpdatedAt,
    int Rev,
    string DeviceId,
    bool Deleted,
    string Hash)
{
    public bool SameAs(ContentEntry entry) =>
        entry.UpdatedAt == UpdatedAt &&
        entry.Rev == Rev &&
        entry.Deleted == Deleted &&
        entry.DeviceId == DeviceId;
}

/// <summary>Note payload. Lower-case keys because the dashboard parses the same JSON.</summary>
public sealed class NoteContent
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}

/// <summary>Reminder payload; the PC fires it locally from its own copy, so the time is absolute.</summary>
public sealed class ReminderContent
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("dueAt")]
    public long DueAt { get; set; }

    [JsonPropertyName("completed")]
    public bool Completed { get; set; }

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }
}

/// <summary>One clipboard entry. Append-only, so it carries no revision of its own.</summary>
public sealed class ClipboardContent
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }
}

/// <summary>One clipboard row as the sync policy sees it, so the rule is testable without SQLite.</summary>
public sealed record ClipboardCandidate(
    string Id,
    string? Text,
    string? SourceProcess,
    bool IsSensitive,
    bool Pinned,
    long CreatedAtMs,
    long? ExpiresAtMs);

/// <summary>The clipboard upload rules from spec feature 21, as settings rather than globals.</summary>
public sealed record ClipboardSyncOptions(
    bool Paused,
    int MaxItems,
    int TtlDays,
    bool IncludePinned,
    IReadOnlyList<string> IgnoredApps)
{
    public static ClipboardSyncOptions FromSettings(
        bool paused,
        int maxItems,
        int ttlDays,
        IReadOnlyList<string>? ignoredApps = null)
        => new(
            paused,
            Math.Clamp(maxItems, 1, 200),
            Math.Clamp(ttlDays, 1, 90),
            true,
            ignoredApps ?? Array.Empty<string>());

    public static readonly ClipboardSyncOptions Default = new(false, 50, 7, true, Array.Empty<string>());
}
