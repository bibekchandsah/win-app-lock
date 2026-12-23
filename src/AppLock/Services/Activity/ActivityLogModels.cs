using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppLock.Services.Activity;

/// <summary>The event kinds written to the JSONL activity files (log.md section 8).</summary>
public enum ActivityEventType
{
    ActiveWindowChanged,
    SpecialKey,
    Shortcut,
    ScreenshotSaved,
    SessionStarted,
    SessionPaused,
    SessionResumed,
    SessionStopped,
    RetentionCleanup
}

/// <summary>
/// One activity entry. Only permitted metadata is stored: the type has no field for typed text,
/// passwords or clipboard contents, so such data can never be written.
/// </summary>
public sealed class ActivityLogEntry
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("timestampUtc")]
    public DateTimeOffset TimestampUtc { get; set; }

    [JsonPropertyName("eventType")]
    public ActivityEventType EventType { get; set; }

    [JsonPropertyName("application")]
    public string? Application { get; set; }

    [JsonPropertyName("windowTitle")]
    public string? WindowTitle { get; set; }

    [JsonPropertyName("key")]
    public string? Key { get; set; }

    [JsonPropertyName("shortcut")]
    public string? Shortcut { get; set; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; set; }
}

/// <summary>The allow-lists from log.md sections 3 and 4. Nothing outside these lists is recorded.</summary>
public static class ActivityKeyAllowList
{
    /// <summary>Special-key display labels. Printable characters are never on this list.</summary>
    public static readonly IReadOnlySet<string> SpecialKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "Left-Ctrl", "Right-Ctrl", "Left-Alt", "Right-Alt", "Left-Shift", "Right-Shift",
        "Tab", "CapsLock", "Esc", "Backspace", "Enter", "Delete",
        "PrtSc", "ScrollLock", "NumLock", "Insert", "Home", "End", "PageUp", "PageDown",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "Left Arrow", "Right Arrow", "Up Arrow", "Down Arrow", "Windows key"
    };

    /// <summary>Explicit shortcut identifiers. Arbitrary key combinations are not recorded.</summary>
    public static readonly IReadOnlySet<string> Shortcuts = new HashSet<string>(StringComparer.Ordinal)
    {
        "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+A",
        "Ctrl+S", "Ctrl+P", "Ctrl+F", "Ctrl+Shift+S", "Ctrl+Shift+V",
        "Alt+Tab", "Win+D", "Win+E", "Win+L", "Win+V"
    };

    public static bool IsAllowedSpecialKey(string? key) => key is not null && SpecialKeys.Contains(key);

    public static bool IsAllowedShortcut(string? shortcut) => shortcut is not null && Shortcuts.Contains(shortcut);

    /// <summary>Final check before a line is written to disk.</summary>
    public static bool IsValid(ActivityLogEntry entry)
    {
        return entry.EventType switch
        {
            ActivityEventType.ActiveWindowChanged =>
                !string.IsNullOrWhiteSpace(entry.Application) &&
                entry.WindowTitle is not null && entry.WindowTitle.Length <= 300,
            ActivityEventType.SpecialKey => IsAllowedSpecialKey(entry.Key),
            ActivityEventType.Shortcut => IsAllowedShortcut(entry.Shortcut),
            ActivityEventType.ScreenshotSaved => !string.IsNullOrWhiteSpace(entry.FileName),
            _ => true
        };
    }
}

/// <summary>Shared JSON options so the writer and the reader always agree on the format.</summary>
public static class ActivityLogJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };
}
