using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace AppLock.WindowIsland.Modules.Notifications;

public sealed class WindowsToastArgs(long order, string appName, string title, string detail) : EventArgs
{
    public long   Order   { get; } = order;
    public string AppName { get; } = appName;
    public string Title   { get; } = title;
    public string Detail  { get; } = detail;
}

/// <summary>
/// Watches Windows' local toast notification database (wpndatabase.db) in read-only mode
/// so unpackaged builds can mirror incoming Windows toast notifications into Window Island
/// without requiring MSIX package identity.
/// </summary>
public sealed class WindowsToastDbWatcher : IDisposable
{
    private readonly string _dbPath;
    private readonly string _dbDir;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private Timer? _pollTimer;
    private Timer? _debounceTimer;
    private long _lastOrder = -1;
    private int _scanning;
    private bool _disposed;

    public event EventHandler<WindowsToastArgs>? ToastReceived;

    public static string DefaultDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    public static bool IsAvailable => File.Exists(DefaultDbPath);

    public WindowsToastDbWatcher(string? dbPath = null)
    {
        _dbPath = string.IsNullOrWhiteSpace(dbPath) ? DefaultDbPath : dbPath;
        _dbDir = Path.GetDirectoryName(_dbPath) ?? string.Empty;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _pollTimer != null) return;
            if (!File.Exists(_dbPath)) return;

            // Seed _lastOrder so existing notifications are never replayed at launch.
            TrySeedLastOrder();

            try
            {
                if (Directory.Exists(_dbDir))
                {
                    _watcher = new FileSystemWatcher(_dbDir)
                    {
                        Filter = "wpndatabase.db*",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnDbFileChanged;
                    _watcher.Created += OnDbFileChanged;
                }
            }
            catch { }

            // Safety poll in case WAL writes don't raise a timely FileSystemWatcher event.
            _pollTimer = new Timer(_ => CheckForNewToasts(), null,
                dueTime: TimeSpan.FromSeconds(2),
                period: TimeSpan.FromSeconds(2));
        }
    }

    private void OnDbFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_disposed) return;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ => CheckForNewToasts(), null,
                dueTime: TimeSpan.FromMilliseconds(250),
                period: Timeout.InfiniteTimeSpan);
        }
    }

    private SqliteConnection OpenReadOnly()
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();

        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }

    private void TrySeedLastOrder()
    {
        try
        {
            using var conn = OpenReadOnly();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT IFNULL(MAX([Order]), 0) FROM Notification WHERE Type = 'toast';";
            object? result = cmd.ExecuteScalar();
            _lastOrder = result is long l ? l : Convert.ToInt64(result ?? 0);
        }
        catch
        {
            _lastOrder = -1;
        }
    }

    private void CheckForNewToasts()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return;

        try
        {
            if (!File.Exists(_dbPath)) return;
            if (_lastOrder < 0)
            {
                TrySeedLastOrder();
                return;
            }

            List<WindowsToastArgs>? pending = null;
            using (var conn = OpenReadOnly())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT n.[Order], IFNULL(h.PrimaryId, ''), n.Payload
                    FROM Notification n
                    LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                    WHERE n.Type = 'toast' AND n.[Order] > $lastOrder
                    ORDER BY n.[Order] ASC
                    LIMIT 10;";
                cmd.Parameters.AddWithValue("$lastOrder", _lastOrder);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long order = reader.GetInt64(0);
                    string primaryId = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    string payload = ReadPayload(reader, 2);

                    if (order > _lastOrder) _lastOrder = order;

                    // Ignore AppLock's own notifications to prevent echo loops.
                    if (primaryId.Contains("AppLock", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var (title, detail) = ParseToastXml(payload);
                    string appName = FriendlyAppName(primaryId);

                    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(detail))
                        continue;

                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = appName.Length > 0 ? appName : "Notification";
                    }
                    else if (string.IsNullOrWhiteSpace(detail) && appName.Length > 0 &&
                             !string.Equals(title, appName, StringComparison.OrdinalIgnoreCase))
                    {
                        detail = appName;
                    }
                    else if (!string.IsNullOrWhiteSpace(detail) && appName.Length > 0 &&
                             !title.Contains(appName, StringComparison.OrdinalIgnoreCase))
                    {
                        detail = $"{appName} · {detail}";
                    }

                    pending ??= new List<WindowsToastArgs>();
                    pending.Add(new WindowsToastArgs(order, appName, title, detail));
                }
            }

            if (pending != null)
            {
                foreach (var toast in pending)
                {
                    try { ToastReceived?.Invoke(this, toast); } catch { }
                }
            }
        }
        catch
        {
            // Transient SQLite lock / WAL busy — safe to retry on the next tick.
        }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
        }
    }

    private static string ReadPayload(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return string.Empty;
        try
        {
            var type = reader.GetFieldType(ordinal);
            if (type == typeof(byte[]))
            {
                byte[] bytes = (byte[])reader.GetValue(ordinal);
                return Encoding.UTF8.GetString(bytes);
            }
            return reader.GetString(ordinal);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (string Title, string Detail) ParseToastXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return (string.Empty, string.Empty);
        try
        {
            // Strip any leading NULs or BOMs before parsing.
            string cleaned = xml.Trim('\0', '\uFEFF', ' ', '\r', '\n', '\t');
            int start = cleaned.IndexOf('<');
            if (start < 0) return (string.Empty, string.Empty);
            if (start > 0) cleaned = cleaned[start..];

            var doc = XDocument.Parse(cleaned);
            var texts = new List<string>();
            foreach (var el in doc.Descendants())
            {
                if (!string.Equals(el.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase))
                    continue;
                string value = el.Value.Trim();
                if (value.Length > 0) texts.Add(value);
            }

            if (texts.Count == 0) return (string.Empty, string.Empty);
            string title = texts[0];
            string detail = texts.Count > 1 ? string.Join(" · ", texts.GetRange(1, Math.Min(2, texts.Count - 1))) : string.Empty;
            return (title, detail);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    private static string FriendlyAppName(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return string.Empty;

        string id = primaryId;
        int bang = id.IndexOf('!');
        if (bang > 0) id = id[..bang];

        // Package family names look like "5319275A.WhatsAppDesktop_cv1g1gvanyjgm".
        int underscore = id.IndexOf('_');
        if (underscore > 0) id = id[..underscore];

        int lastDot = id.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < id.Length - 1)
            id = id[(lastDot + 1)..];

        if (id.Equals("VisualStudioCode", StringComparison.OrdinalIgnoreCase)) return "VS Code";
        if (id.Equals("WhatsAppDesktop", StringComparison.OrdinalIgnoreCase)) return "WhatsApp";
        if (id.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase) && id.Length > 7)
            id = id[..^7];

        return id.Trim();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _watcher?.Dispose(); } catch { }
            _watcher = null;
            try { _debounceTimer?.Dispose(); } catch { }
            _debounceTimer = null;
            try { _pollTimer?.Dispose(); } catch { }
            _pollTimer = null;
        }
    }
}
