using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AppLock.Sync.Commands;

/// <summary>One metadata-only audit row: no payload, no proof, no decrypted content (spec 15).</summary>
public sealed record SyncCommandAuditEntry(
    string Id,
    DateTimeOffset At,
    string Type,
    string ClassId,
    int Tier,
    string Status,
    string Session,
    string Message,
    bool SecurityEvent);

/// <summary>
/// The local activity list from spec 12.2 section 6. It keeps the last 200 entries in memory, newest
/// first, and tells the settings page when it changed. The cloud copy is written by
/// <see cref="CommandProcessor"/> as bare metadata.
/// </summary>
public sealed class CommandAuditLog
{
    public const int Capacity = 200;

    private readonly LinkedList<SyncCommandAuditEntry> _entries = new();
    private readonly object _gate = new();

    public event EventHandler? Changed;

    public IReadOnlyList<SyncCommandAuditEntry> Snapshot()
    {
        lock (_gate) return _entries.Reverse().ToList();
    }

    public SyncCommandAuditEntry? Last
    {
        get
        {
            lock (_gate) return _entries.Last?.Value;
        }
    }

    public void Add(SyncCommandAuditEntry entry)
    {
        lock (_gate)
        {
            _entries.AddLast(entry);
            while (_entries.Count > Capacity) _entries.RemoveFirst();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Plain CSV for the settings page's export button; labels are the PC's own, not cloud text.</summary>
    public string ToCsv()
    {
        var builder = new StringBuilder("time,type,tier,status,session,security,message\r\n");

        foreach (var entry in Snapshot())
        {
            builder.Append(entry.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(',').Append(Escape(entry.Type))
                .Append(',').Append(entry.Tier.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(Escape(entry.Status))
                .Append(',').Append(Escape(entry.Session))
                .Append(',').Append(entry.SecurityEvent ? "yes" : "no")
                .Append(',').Append(Escape(entry.Message))
                .Append("\r\n");
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        var cleaned = value.Replace("\r", " ").Replace("\n", " ");
        return cleaned.Contains(',') || cleaned.Contains('"')
            ? $"\"{cleaned.Replace("\"", "\"\"")}\""
            : cleaned;
    }
}
