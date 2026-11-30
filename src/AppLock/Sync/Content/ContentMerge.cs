using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AppLock.Sync.Content;

/// <summary>What this PC should do with one item after comparing its own copy with the cloud's.</summary>
public enum ContentDecision
{
    Ignore = 0,

    /// <summary>This PC's copy is newer (or the cloud has no copy): upload it.</summary>
    Push = 1,

    /// <summary>The cloud copy is newer (or this PC has nothing): apply it locally.</summary>
    Pull = 2,

    /// <summary>Both edits are live and within the conflict window: apply the cloud copy and keep ours as a copy.</summary>
    PullAndKeepConflict = 3,
}

/// <summary>
/// Conflict rules from spec 8.4, kept free of storage and transport so they can be tested directly:
/// last write wins by <c>updatedAt</c> plus <c>rev</c>, and two live edits from different devices inside
/// 60 s keep both by turning the losing one into a "conflict" copy instead of discarding it.
/// </summary>
public static class ContentMerge
{
    public const long ConflictWindowMs = 60_000;

    public static ContentDecision Decide(
        LocalContentState? local,
        ContentEntry? remote,
        string deviceId,
        long nowMs,
        long conflictWindowMs = ConflictWindowMs)
    {
        if (local is null && remote is null) return ContentDecision.Ignore;

        if (remote is null)
        {
            // Nothing in the cloud: a local tombstone has nothing to delete.
            return local!.Deleted || IsExpired(local.Deleted, local.UpdatedAt, nowMs)
                ? ContentDecision.Ignore
                : ContentDecision.Push;
        }

        if (local is null)
        {
            return remote.Deleted || IsExpired(remote.Deleted, remote.UpdatedAt, nowMs)
                ? ContentDecision.Ignore
                : ContentDecision.Pull;
        }

        // Our own write echoed back by the stream.
        if (local.SameAs(remote) && local.DeviceId == deviceId) return ContentDecision.Ignore;

        if (remote.UpdatedAt > local.UpdatedAt)
        {
            var conflict = remote.DeviceId != deviceId
                && remote.UpdatedAt - local.UpdatedAt <= conflictWindowMs
                && !local.Deleted
                && !remote.Deleted
                && remote.Json is not null;

            return conflict ? ContentDecision.PullAndKeepConflict : ContentDecision.Pull;
        }

        if (remote.UpdatedAt == local.UpdatedAt)
        {
            // Equal stamps from two devices: the higher revision (then the device id) breaks the tie so
            // both sides reach the same answer without a write loop.
            if (remote.Rev > local.Rev) return ContentDecision.Pull;

            if (remote.Rev < local.Rev) return ContentDecision.Push;

            var ordering = string.CompareOrdinal(remote.DeviceId, deviceId);

            if (ordering > 0) return ContentDecision.Pull;

            if (ordering < 0) return ContentDecision.Push;

            return ContentDecision.Ignore;
        }

        // A local tombstone that has outlived its 30 days is dropped instead of pushed forever.
        return IsExpired(local.Deleted, local.UpdatedAt, nowMs)
            ? ContentDecision.Ignore
            : ContentDecision.Push;
    }

    public static bool IsExpired(bool deleted, long updatedAtMs, long nowMs) =>
        deleted && nowMs - updatedAtMs > (long)ContentLimits.TombstoneLifetime.TotalMilliseconds;

    /// <summary>"&lt;title&gt; (conflict &lt;device&gt;, &lt;time&gt;)" from spec 8.4.</summary>
    public static string ConflictTitle(string title, string deviceId, long updatedAtMs)
    {
        var suffix = deviceId.Length > 6 ? deviceId[..6] : deviceId;
        var when = DateTimeOffset.FromUnixTimeMilliseconds(updatedAtMs).LocalDateTime
            .ToString("MMM d HH:mm", CultureInfo.InvariantCulture);

        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0) trimmed = "Untitled";

        return $"{trimmed} (conflict {suffix}, {when})";
    }

    /// <summary>Stable content hash for change detection; only the ciphertext travels.</summary>
    public static string Hash(string? json)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json ?? string.Empty));
        return Convert.ToHexString(bytes).ToLowerInvariant()[..32];
    }

    public static int Revision(LocalContentState? local, long updatedAt, bool deleted)
    {
        if (local is null) return 1;
        if (updatedAt > local.UpdatedAt) return Math.Max(1, local.Rev + 1);

        return Math.Max(1, local.Rev + (deleted != local.Deleted ? 1 : 0));
    }
}

/// <summary>
/// Which clipboard rows may be uploaded (spec feature 21): never images, never a row the detector marked
/// sensitive, never an excluded app, and nothing older than the TTL. Pause turns the whole category off.
/// </summary>
public static class ClipboardSyncPolicy
{
    public static bool ShouldSync(ClipboardCandidate candidate, ClipboardSyncOptions options, long nowMs)
    {
        if (options.Paused) return false;
        if (candidate.Text is null) return false;
        if (candidate.IsSensitive) return false;
        if (candidate.Text.Length == 0) return false;
        if (Encoding.UTF8.GetByteCount(candidate.Text) > ContentLimits.ClipboardTextBytes) return false;
        if (!options.IncludePinned && candidate.Pinned) return false;

        if (candidate.SourceProcess is { Length: > 0 } source &&
            options.IgnoredApps.Any(app =>
                !string.IsNullOrWhiteSpace(app) &&
                source.Contains(System.IO.Path.GetFileName(app), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (candidate.ExpiresAtMs is { } expiresAt && expiresAt <= nowMs) return false;

        var ttlMs = (long)TimeSpan.FromDays(options.TtlDays).TotalMilliseconds;
        return nowMs - candidate.CreatedAtMs <= ttlMs;
    }

    /// <summary>The newest allowed rows, capped at the configured item count.</summary>
    public static IReadOnlyList<ClipboardCandidate> Select(
        IEnumerable<ClipboardCandidate> candidates,
        ClipboardSyncOptions options,
        long nowMs)
    {
        if (options.Paused) return Array.Empty<ClipboardCandidate>();

        return candidates
            .Where(candidate => ShouldSync(candidate, options, nowMs))
            .OrderByDescending(candidate => candidate.CreatedAtMs)
            .Take(Math.Max(1, options.MaxItems))
            .ToList();
    }

    /// <summary>Ids on the cloud that are older than the TTL and should be deleted.</summary>
    public static IReadOnlyList<string> ExpiredRemoteIds(
        IEnumerable<(string Id, long CreatedAtMs)> remote,
        ClipboardSyncOptions options,
        long nowMs)
    {
        var ttlMs = (long)TimeSpan.FromDays(Math.Max(1, options.TtlDays)).TotalMilliseconds;

        return remote
            .Where(item => nowMs - item.CreatedAtMs > ttlMs)
            .Select(item => item.Id)
            .ToList();
    }
}
