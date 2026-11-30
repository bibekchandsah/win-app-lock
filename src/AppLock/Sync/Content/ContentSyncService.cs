using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services;
using AppLock.Sync.Crypto;
using AppLock.Sync.Rtdb;
using AppLock.WindowIsland.Modules;

namespace AppLock.Sync.Content;

/// <summary>
/// Account-wide content sync (spec 7.1 and 8.4): notes, reminders and clipboard under
/// <c>users/{uid}/sync</c>. Every payload is an envelope keyed by the item's own path, so the cloud only
/// sees ids, timestamps and sizes. The PC is the only writer of its local stores; the web writes the same
/// tree and this service merges it back with the conflict rules in <see cref="ContentMerge"/>.
/// </summary>
public sealed class ContentSyncService : IDisposable
{
    public const string NotesCategory = "notes";
    public const string RemindersCategory = "reminders";
    public const string ClipboardCategory = "clipboard";

    private readonly IRtdbClient _rtdb;
    private readonly Func<SyncSettings> _settings;
    private readonly Func<byte[]?> _dataKey;
    private readonly Func<WindowIslandNotesStore?> _notes;
    private readonly Func<WindowIslandReminderStore?> _reminders;
    private readonly Func<ClipboardStore?> _clipboard;
    private readonly Func<ClipboardSettings> _clipboardSettings;
    private readonly ContentLedger _ledger;
    private readonly Action<string>? _log;
    private readonly Func<long> _now;
    private readonly TimeSpan _interval;

    private CancellationTokenSource? _cts;
    private string _uid = string.Empty;
    private string _deviceId = string.Empty;

    public ContentSyncService(
        IRtdbClient rtdb,
        Func<SyncSettings> settings,
        Func<byte[]?> dataKey,
        Func<WindowIslandNotesStore?> notes,
        Func<WindowIslandReminderStore?> reminders,
        Func<ClipboardStore?> clipboard,
        Func<ClipboardSettings> clipboardSettings,
        Action<string>? log = null,
        string? ledgerPath = null,
        Func<long>? now = null,
        TimeSpan? interval = null)
    {
        _rtdb = rtdb ?? throw new ArgumentNullException(nameof(rtdb));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dataKey = dataKey ?? throw new ArgumentNullException(nameof(dataKey));
        _notes = notes ?? throw new ArgumentNullException(nameof(notes));
        _reminders = reminders ?? throw new ArgumentNullException(nameof(reminders));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _clipboardSettings = clipboardSettings ?? throw new ArgumentNullException(nameof(clipboardSettings));
        _ledger = new ContentLedger(ledgerPath);
        _log = log;
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _interval = interval ?? TimeSpan.FromSeconds(15);
    }

    public bool IsRunning => _cts is { IsCancellationRequested: false };

    public string LastError { get; private set; } = string.Empty;

    public long LastSyncAt { get; private set; }

    public void Start(string uid, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceId)) return;
        if (IsRunning && _uid == uid && _deviceId == deviceId) return;

        StopAsync().GetAwaiter().GetResult();

        _uid = uid;
        _deviceId = deviceId;
        _cts = new CancellationTokenSource();

        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    public Task StopAsync()
    {
        var cts = _cts;
        _cts = null;
        cts?.Cancel();
        cts?.Dispose();

        return Task.CompletedTask;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        // The first pass runs at once so a fresh start does not wait a whole interval.
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SyncNowAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _log?.Invoke($"[Sync] content: {ex.Message}");
            }

            try
            {
                await Task.Delay(_interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pull, then one push, per enabled category. Safe to call by hand in a test.</summary>
    public async Task SyncNowAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_uid) || string.IsNullOrEmpty(_deviceId)) return;

        var key = _dataKey();
        if (key is null || key.Length != 32) return;

        try
        {
            var settings = _settings();

            if (IsOn(settings, NotesCategory)) await SyncNotesAsync(key, settings, ct).ConfigureAwait(false);

            if (IsOn(settings, RemindersCategory))
                await SyncRemindersAsync(key, settings, ct).ConfigureAwait(false);

            if (IsOn(settings, ClipboardCategory))
                await SyncClipboardAsync(key, settings, ct).ConfigureAwait(false);

            LastSyncAt = _now();
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }

    // ---------------------------------------------------------------- notes

    private async Task SyncNotesAsync(byte[] key, SyncSettings settings, CancellationToken ct)
    {
        var store = _notes();
        if (store is null) return;

        var remoteNodes = await ReadCategoryAsync(NotesCategory, key, ct).ConfigureAwait(false);
        var local = store.Notes.Select(note => (note.Id, Json: NoteJson(note), note.UpdatedAtUtc)).ToList();
        var localIds = new HashSet<string>(local.Select(item => item.Id), StringComparer.Ordinal);
        var nowMs = _now();

        foreach (var remote in remoteNodes.Values)
        {
            ct.ThrowIfCancellationRequested();

            var ledger = _ledger.Get(NotesCategory, remote.Id);
            var decision = ContentMerge.Decide(ledger, remote, _deviceId, nowMs);

            switch (decision)
            {
                case ContentDecision.Ignore:
                    if (ledger is null) _ledger.Set(NotesCategory, ToLocal(remote, null));
                    continue;

                case ContentDecision.Pull when remote.Deleted:
                    store.RemoveSynced(remote.Id);
                    _ledger.Set(NotesCategory, ToLocal(remote, null));
                    continue;

                case ContentDecision.Pull:
                {
                    var payload = DeserializeNote(remote);
                    if (payload is null) continue;

                    store.ApplySynced(
                        remote.Id,
                        payload.Title,
                        payload.Content,
                        DateTimeOffset.FromUnixTimeMilliseconds(remote.UpdatedAt).UtcDateTime);

                    _ledger.Set(NotesCategory, ToLocal(remote, null));
                    continue;
                }

                case ContentDecision.PullAndKeepConflict:
                {
                    var payload = DeserializeNote(remote);
                    if (payload is null) continue;

                    // Keep the cloud version under its own id and preserve this PC's losing edit as a copy.
                    var mine = store.Find(remote.Id);
                    if (mine is not null)
                    {
                        var copyTitle = ContentMerge.ConflictTitle(mine.Title, _deviceId, nowMs);
                        var copy = store.CreateNote(copyTitle);
                        store.UpdateNote(copy.Id, mine.Content);
                    }

                    store.ApplySynced(
                        remote.Id,
                        payload.Title,
                        payload.Content,
                        DateTimeOffset.FromUnixTimeMilliseconds(remote.UpdatedAt).UtcDateTime);

                    _ledger.Set(NotesCategory, ToLocal(remote, null));
                    continue;
                }
            }
        }

        // Local items the cloud does not have, or that changed since the last agreement.
        foreach (var (id, json, updatedAtUtc) in local)
        {
            ct.ThrowIfCancellationRequested();

            var hash = ContentMerge.Hash(json);
            var ledger = _ledger.Get(NotesCategory, id);
            var updatedAt = new DateTimeOffset(DateTime.SpecifyKind(updatedAtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

            if (ledger is not null && ledger.Hash == hash && !ledger.Deleted) continue;

            await PushNoteAsync(key, id, json, hash, ledger, updatedAt, ct).ConfigureAwait(false);
        }

        // Deletions: anything the ledger knows about that is gone from the store becomes a tombstone.
        foreach (var pair in _ledger.For(NotesCategory))
        {
            if (localIds.Contains(pair.Key) || pair.Value.Deleted) continue;

            var tombstone = new LocalContentState(pair.Key, nowMs, pair.Value.Rev + 1, _deviceId, true, string.Empty);
            await PushTombstoneAsync(NotesCategory, tombstone, ct).ConfigureAwait(false);
            _ledger.Set(NotesCategory, tombstone);
        }
    }

    private static NoteContent? DeserializeNote(ContentEntry remote)
    {
        if (remote.Json is null) return null;

        try
        {
            return JsonSerializer.Deserialize<NoteContent>(remote.Json);
        }
        catch
        {
            return null;
        }
    }

    private static string NoteJson(IslandNote note)
    {
        var content = note.Content ?? string.Empty;
        if (content.Length > ContentLimits.NoteBytes) content = content[..ContentLimits.NoteBytes];

        return JsonSerializer.Serialize(new NoteContent { Title = note.Title, Content = content });
    }

    private async Task PushNoteAsync(
        byte[] key, string id, string json, string hash, LocalContentState? ledger, long updatedAt,
        CancellationToken ct)
    {
        var path = EnvelopePath(NotesCategory, id);
        var envelope = SyncEnvelopeCipher.EncryptString(key, json, path, SyncEnvelope.CurrentVersion);
        var rev = ContentMerge.Revision(ledger, updatedAt, deleted: false);
        var state = new LocalContentState(id, updatedAt, rev, _deviceId, false, hash);

        var node = new Dictionary<string, object>
        {
            ["envelope"] = SyncKeyPublisher.EnvelopeNode(envelope),
            ["updatedAt"] = updatedAt,
            ["deviceId"] = _deviceId,
            ["deleted"] = false,
        };

        await _rtdb.PutAsync(ItemPath(NotesCategory, id), node, ct).ConfigureAwait(false);
        _ledger.Set(NotesCategory, state);
    }

    // ---------------------------------------------------------------- reminders

    private async Task SyncRemindersAsync(byte[] key, SyncSettings settings, CancellationToken ct)
    {
        var store = _reminders();
        if (store is null) return;

        var remoteNodes = await ReadCategoryAsync(RemindersCategory, key, ct).ConfigureAwait(false);
        var local = store.All.ToList();
        var localIds = new HashSet<string>(local.Select(item => item.Id), StringComparer.Ordinal);
        var nowMs = _now();

        foreach (var remote in remoteNodes.Values)
        {
            ct.ThrowIfCancellationRequested();

            var ledger = _ledger.Get(RemindersCategory, remote.Id);
            var decision = ContentMerge.Decide(ledger, remote, _deviceId, nowMs);

            if (decision == ContentDecision.Ignore)
            {
                if (ledger is null) _ledger.Set(RemindersCategory, ToLocal(remote, null));
                continue;
            }

            if (decision == ContentDecision.Pull && remote.Deleted)
            {
                store.RemoveSynced(remote.Id);
                _ledger.Set(RemindersCategory, ToLocal(remote, null));
                continue;
            }

            if (decision is ContentDecision.Pull or ContentDecision.PullAndKeepConflict)
            {
                var payload = DeserializeReminder(remote);
                if (payload is null) continue;

                if (decision == ContentDecision.PullAndKeepConflict)
                {
                    var mine = store.All.FirstOrDefault(item => item.Id == remote.Id);
                    if (mine is not null)
                    {
                        var copy = store.Add(ContentMerge.ConflictTitle(mine.Title, _deviceId, nowMs),
                            DateTimeOffset.FromUnixTimeMilliseconds(payload.DueAt).UtcDateTime);
                        if (mine.IsCompleted) store.Complete(copy.Id);
                    }
                }

                store.ApplySynced(
                    remote.Id,
                    payload.Title,
                    DateTimeOffset.FromUnixTimeMilliseconds(payload.DueAt).UtcDateTime,
                    payload.Completed,
                    payload.CreatedAt > 0
                        ? DateTimeOffset.FromUnixTimeMilliseconds(payload.CreatedAt).UtcDateTime
                        : DateTime.UtcNow);

                _ledger.Set(RemindersCategory, ToLocal(remote, null));
            }
        }

        foreach (var reminder in local)
        {
            ct.ThrowIfCancellationRequested();

            var payload = new ReminderContent
            {
                Title = reminder.Title,
                DueAt = new DateTimeOffset(DateTime.SpecifyKind(reminder.DueTimeUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                Completed = reminder.IsCompleted,
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(reminder.CreatedAtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            };

            var json = JsonSerializer.Serialize(payload);
            var hash = ContentMerge.Hash(json);
            var ledger = _ledger.Get(RemindersCategory, reminder.Id);

            if (ledger is not null && ledger.Hash == hash && !ledger.Deleted) continue;

            // A reminder's updated time is when its payload last changed; completed edits move it forward.
            var updatedAt = Math.Max(payload.DueAt, payload.CreatedAt);
            updatedAt = Math.Max(updatedAt, _now());

            var path = EnvelopePath(RemindersCategory, reminder.Id);
            var envelope = SyncEnvelopeCipher.EncryptString(key, json, path, SyncEnvelope.CurrentVersion);
            var rev = ContentMerge.Revision(ledger, updatedAt, deleted: false);

            await _rtdb.PutAsync(ItemPath(RemindersCategory, reminder.Id), new Dictionary<string, object>
            {
                ["envelope"] = SyncKeyPublisher.EnvelopeNode(envelope),
                ["updatedAt"] = updatedAt,
                ["deviceId"] = _deviceId,
                ["deleted"] = false,
            }, ct).ConfigureAwait(false);

            _ledger.Set(RemindersCategory, new LocalContentState(reminder.Id, updatedAt, rev, _deviceId, false, hash));
        }

        foreach (var pair in _ledger.For(RemindersCategory))
        {
            if (localIds.Contains(pair.Key) || pair.Value.Deleted) continue;

            var tombstone = new LocalContentState(pair.Key, nowMs, pair.Value.Rev + 1, _deviceId, true, string.Empty);
            await PushTombstoneAsync(RemindersCategory, tombstone, ct).ConfigureAwait(false);
            _ledger.Set(RemindersCategory, tombstone);
        }
    }

    private static ReminderContent? DeserializeReminder(ContentEntry remote)
    {
        if (remote.Json is null) return null;

        try
        {
            return JsonSerializer.Deserialize<ReminderContent>(remote.Json);
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- clipboard

    private async Task SyncClipboardAsync(byte[] key, SyncSettings settings, CancellationToken ct)
    {
        var store = _clipboard();
        if (store is null) return;

        var clipboard = _clipboardSettings();
        var options = new ClipboardSyncOptions(
            settings.ClipboardSyncPaused || !clipboard.Enabled,
            settings.ClipboardItems,
            settings.ClipboardTtlDays,
            true,
            clipboard.IgnoredApps ?? new List<string>());

        if (options.Paused) return;

        var items = await store.GetItemsAsync(Math.Max(20, options.MaxItems * 2), "Text").ConfigureAwait(false);
        var nowMs = _now();

        // Only real text rows: an image's bytes decode as text and must never be uploaded.
        var candidates = items
            .Where(item => item.Type == "text")
            .Select(item => new ClipboardCandidate(
            ContentMerge.Hash(item.ContentString ?? string.Empty)[..16],
            item.ContentString,
            item.SourceProcess,
            item.IsSensitive,
            item.Pinned,
            item.CreatedAt,
            item.ExpiresAt)).ToList();

        var allowed = ClipboardSyncPolicy.Select(candidates, options, nowMs);

        foreach (var candidate in allowed)
        {
            ct.ThrowIfCancellationRequested();

            var ledger = _ledger.Get(ClipboardCategory, candidate.Id);
            if (ledger is not null) continue;

            var payload = JsonSerializer.Serialize(new ClipboardContent
            {
                Text = candidate.Text ?? string.Empty,
                CreatedAt = candidate.CreatedAtMs,
                Source = candidate.SourceProcess,
            });

            var path = EnvelopePath(ClipboardCategory, candidate.Id);
            var envelope = SyncEnvelopeCipher.EncryptString(key, payload, path, SyncEnvelope.CurrentVersion);

            await _rtdb.PutAsync(ItemPath(ClipboardCategory, candidate.Id), new Dictionary<string, object>
            {
                ["envelope"] = SyncKeyPublisher.EnvelopeNode(envelope),
                ["createdAt"] = candidate.CreatedAtMs,
                ["deviceId"] = _deviceId,
            }, ct).ConfigureAwait(false);

            _ledger.Set(ClipboardCategory, new LocalContentState(
                candidate.Id, candidate.CreatedAtMs, 1, _deviceId, false, ContentMerge.Hash(payload)));
        }

        // TTL cleanup: entries past the retention window are deleted for every device, not just here.
        var remote = await ReadCategoryAsync(ClipboardCategory, key, ct).ConfigureAwait(false);
        var remoteAges = remote.Values
            .Select(entry => (entry.Id, entry.UpdatedAt))
            .ToList();

        foreach (var id in ClipboardSyncPolicy.ExpiredRemoteIds(remoteAges, options, nowMs))
        {
            await _rtdb.DeleteAsync(ItemPath(ClipboardCategory, id), ct).ConfigureAwait(false);
            _ledger.Remove(ClipboardCategory, id);
        }
    }

    // ---------------------------------------------------------------- shared

    private bool IsOn(SyncSettings settings, string category)
    {
        return settings.Categories.TryGetValue(category, out var enabled) && enabled;
    }

    private string ItemPath(string category, string id) => $"users/{_uid}/sync/{category}/{id}";

    private string EnvelopePath(string category, string id) => $"{ItemPath(category, id)}/envelope";

    private async Task PushTombstoneAsync(string category, LocalContentState tombstone, CancellationToken ct)
    {
        await _rtdb.PutAsync(ItemPath(category, tombstone.Id), new Dictionary<string, object>
        {
            ["updatedAt"] = tombstone.UpdatedAt,
            ["deviceId"] = _deviceId,
            ["deleted"] = true,
        }, ct).ConfigureAwait(false);
    }

    /// <summary>One read of a category node, decrypting nothing: metadata plus the envelope text.</summary>
    private async Task<Dictionary<string, ContentEntry>> ReadCategoryAsync(
        string category, byte[] key, CancellationToken ct)
    {
        var result = new Dictionary<string, ContentEntry>(StringComparer.Ordinal);
        var node = await _rtdb.GetAsync($"users/{_uid}/sync/{category}", ct).ConfigureAwait(false);

        if (node is not { ValueKind: JsonValueKind.Object } root) return result;

        foreach (var item in root.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Object) continue;

            var json = ReadJson(item.Value, EnvelopePath(category, item.Name), key);

            result[item.Name] = new ContentEntry(
                item.Name,
                ReadLong(item.Value, "updatedAt"),
                ReadInt(item.Value, "rev", 1),
                ReadString(item.Value, "deviceId") ?? string.Empty,
                ReadBool(item.Value, "deleted"),
                json);
        }

        return result;
    }

    private static string? ReadJson(JsonElement node, string envelopePath, byte[] key)
    {
        if (!node.TryGetProperty("envelope", out var envelope) ||
            envelope.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var version = envelope.TryGetProperty("v", out var v) && v.TryGetInt32(out var parsedVersion)
            ? parsedVersion
            : 0;
        var nonce = ReadString(envelope, "n");
        var ciphertext = ReadString(envelope, "c");

        if (version != SyncEnvelope.CurrentVersion || string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(ciphertext))
        {
            return null;
        }

        try
        {
            return SyncEnvelopeCipher.DecryptString(
                key, new SyncEnvelope(version, nonce, ciphertext), envelopePath, SyncEnvelope.CurrentVersion);
        }
        catch
        {
            return null;
        }
    }

    private static long ReadLong(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.TryGetInt64(out var parsed) ? parsed : 0;

    private static int ReadInt(JsonElement node, string name, int fallback) =>
        node.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    private static string? ReadString(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ReadBool(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static LocalContentState ToLocal(ContentEntry remote, string? hash) =>
        new(remote.Id, remote.UpdatedAt, remote.Rev, remote.DeviceId, remote.Deleted,
            hash ?? ContentMerge.Hash(remote.Json));

    public void Dispose() => StopAsync().GetAwaiter().GetResult();
}
