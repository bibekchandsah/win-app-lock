using System;
using System.Collections.Generic;
using System.Linq;
using AppLock.Models.Vault;

namespace AppLock.Services.Vault;

/// <summary>
/// In-memory search over decrypted note titles, bodies, and tags.
/// Never writes any search index or plaintext to disk.
/// Call Clear() whenever the vault locks.
/// </summary>
public sealed class NotesSearchService
{
    private readonly Dictionary<Guid, string> _bodyCache = new();
    private readonly object _lock = new();

    public void SetCachedBody(Guid noteId, string body)
    {
        lock (_lock)
        {
            _bodyCache[noteId] = body ?? string.Empty;
        }
    }

    public bool TryGetCachedBody(Guid noteId, out string body)
    {
        lock (_lock)
        {
            return _bodyCache.TryGetValue(noteId, out body!);
        }
    }

    public void Remove(Guid noteId)
    {
        lock (_lock)
        {
            _bodyCache.Remove(noteId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _bodyCache.Clear();
        }
    }

    public IReadOnlyList<NoteIndexEntry> Search(
        IEnumerable<NoteIndexEntry> notes,
        string? query,
        string filter = "all",
        string? selectedTag = null,
        string sortOrder = "updated",
        Func<NoteIndexEntry, string>? bodyLoader = null,
        DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var recentCutoff = now.AddDays(-NotesService.RecentWindowDays);

        IEnumerable<NoteIndexEntry> q = filter switch
        {
            "pinned" => notes.Where(n => n.IsPinned && !n.IsArchived),
            "recent" => notes.Where(n => !n.IsArchived && n.UpdatedAtUtc >= recentCutoff),
            "archived" => notes.Where(n => n.IsArchived),
            "tag" when !string.IsNullOrWhiteSpace(selectedTag) =>
                notes.Where(n => !n.IsArchived && n.Tags.Any(t => string.Equals(t, selectedTag, StringComparison.OrdinalIgnoreCase))),
            _ => notes.Where(n => !n.IsArchived)
        };

        string trimmed = query?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmed))
        {
            var matches = new List<NoteIndexEntry>();
            foreach (var entry in q)
            {
                bool hit = (entry.Title?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false) ||
                           entry.Tags.Any(t => t.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

                if (!hit)
                {
                    string body;
                    if (!TryGetCachedBody(entry.Id, out body) && bodyLoader != null)
                    {
                        try
                        {
                            body = bodyLoader(entry) ?? string.Empty;
                            SetCachedBody(entry.Id, body);
                        }
                        catch
                        {
                            body = string.Empty;
                        }
                    }

                    if (!string.IsNullOrEmpty(body) && body.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                        hit = true;
                }

                if (hit) matches.Add(entry);
            }
            q = matches;
        }

        q = sortOrder switch
        {
            "created" => q.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.CreatedAtUtc),
            "az" => q.OrderByDescending(n => n.IsPinned).ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase),
            "za" => q.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.Title, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.UpdatedAtUtc)
        };

        return q.ToList();
    }
}
