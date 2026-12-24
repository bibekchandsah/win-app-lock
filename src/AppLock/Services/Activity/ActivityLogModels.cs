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
    TypedText,
    ScreenshotSaved,
    SessionStarted,
    SessionPaused,
    SessionResumed,
    SessionStopped,
    RetentionCleanup
}

/// <summary>
/// One activity entry. Typed text is stored only in the Text field and only when the user turns
/// on typed-text logging. Passwords, sign-in content and clipboard contents are never stored.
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

    /// <summary>Typed line for a TypedText entry. Null for every other event type.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }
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
            ActivityEventType.TypedText =>
                !string.IsNullOrWhiteSpace(entry.Application) &&
                !string.IsNullOrEmpty(entry.Text) &&
                entry.Text!.Length <= 2000 &&
                entry.WindowTitle is not null && entry.WindowTitle.Length <= 300,
            ActivityEventType.ScreenshotSaved => !string.IsNullOrWhiteSpace(entry.FileName),
            _ => true
        };
    }
}

/// <summary>
/// Pure mapping helpers from a virtual key to an allow-listed label or shortcut. Kept free of
/// Win32 calls so they can be unit tested.
/// </summary>
public static class ActivityKeyMapper
{
    /// <summary>Returns a special-key label for allowed keys; returns null for printable keys.</summary>
    public static string? MapSpecialKey(uint vk, uint scanCode, bool extended)
    {
        switch (vk)
        {
            case 0x10: return scanCode == 0x36 ? "Right-Shift" : "Left-Shift";
            case 0xA0: return "Left-Shift";
            case 0xA1: return "Right-Shift";
            case 0x11: return extended ? "Right-Ctrl" : "Left-Ctrl";
            case 0xA2: return "Left-Ctrl";
            case 0xA3: return "Right-Ctrl";
            case 0x12: return extended ? "Right-Alt" : "Left-Alt";
            case 0xA4: return "Left-Alt";
            case 0xA5: return "Right-Alt";
            case 0x09: return "Tab";
            case 0x14: return "CapsLock";
            case 0x1B: return "Esc";
            case 0x08: return "Backspace";
            case 0x0D: return "Enter";
            case 0x2E: return "Delete";
            case 0x2C: return "PrtSc";
            case 0x91: return "ScrollLock";
            case 0x90: return "NumLock";
            case 0x2D: return "Insert";
            case 0x24: return "Home";
            case 0x23: return "End";
            case 0x21: return "PageUp";
            case 0x22: return "PageDown";
            case 0x25: return "Left Arrow";
            case 0x27: return "Right Arrow";
            case 0x26: return "Up Arrow";
            case 0x28: return "Down Arrow";
            case 0x5B:
            case 0x5C: return "Windows key";
            case >= 0x70 and <= 0x7B: return $"F{vk - 0x6F}";
            default: return null;
        }
    }

    /// <summary>Returns a shortcut identifier only for the explicit allow-list (log.md section 3).</summary>
    public static string? MapAllowedShortcut(uint vk, bool ctrl, bool alt, bool shift, bool win)
    {
        if (win && !ctrl && !alt && !shift)
        {
            return vk switch
            {
                0x44 => "Win+D",
                0x45 => "Win+E",
                0x4C => "Win+L",
                0x56 => "Win+V",
                _ => null
            };
        }

        if (alt && !ctrl && !win && !shift && vk == 0x09) return "Alt+Tab";

        if (ctrl && !alt && !win)
        {
            if (shift)
            {
                return vk switch
                {
                    0x53 => "Ctrl+Shift+S",
                    0x56 => "Ctrl+Shift+V",
                    _ => null
                };
            }

            return vk switch
            {
                0x43 => "Ctrl+C",
                0x56 => "Ctrl+V",
                0x58 => "Ctrl+X",
                0x5A => "Ctrl+Z",
                0x59 => "Ctrl+Y",
                0x41 => "Ctrl+A",
                0x53 => "Ctrl+S",
                0x50 => "Ctrl+P",
                0x46 => "Ctrl+F",
                _ => null
            };
        }

        return null;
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
