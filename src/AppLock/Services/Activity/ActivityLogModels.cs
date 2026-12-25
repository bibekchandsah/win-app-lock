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

    /// <summary>Key names that can end a shortcut, for example R in Ctrl+Shift+R or Tab in Alt+Tab.</summary>
    private static readonly IReadOnlySet<string> ShortcutKeyNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Space", "Tab", "Enter", "NumEnter", "Backspace", "Esc", "Delete", "NumDelete",
        "Insert", "Home", "End", "PageUp", "PageDown", "Left", "Up", "Right", "Down",
        "PrtSc", "NumLock", "ScrollLock", "CapsLock",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "F13", "F14", "F15", "F16", "F17", "F18", "F19", "F20", "F21", "F22", "F23", "F24",
        "Num0", "Num1", "Num2", "Num3", "Num4", "Num5", "Num6", "Num7", "Num8", "Num9",
        ";", "=", ",", "-", ".", "/", "`", "[", "\\", "]", "'", "*", "+"
    };

    public static bool IsAllowedSpecialKey(string? key) => key is not null && SpecialKeys.Contains(key);

    /// <summary>
    /// Accepts a shortcut that has at least one of Ctrl, Alt or Win and ends with a known key name,
    /// for example Ctrl+Shift+R, Alt+Tab or Win+Shift+S. Shift alone is typing, not a shortcut.
    /// </summary>
    public static bool IsAllowedShortcut(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut) || shortcut.Length > 64) return false;

        string[] parts = shortcut.Split('+');
        if (parts.Length < 2 || parts.Length > 5) return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "Ctrl": if (ctrl) return false; ctrl = true; break;
                case "Alt": if (alt) return false; alt = true; break;
                case "Shift": if (shift) return false; shift = true; break;
                case "Win": if (win) return false; win = true; break;
                default: return false;
            }
        }

        if (!ctrl && !alt && !win) return false;

        string key = parts[^1];
        if (key.Length == 1)
        {
            char ch = key[0];
            return ch is >= 'A' and <= 'Z' or >= '0' and <= '9';
        }

        return ShortcutKeyNames.Contains(key);
    }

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

    /// <summary>
    /// Returns a shortcut name for any key pressed with Ctrl, Alt or Win, for example
    /// Ctrl+Shift+R. Returns null for plain keys, Shift-only presses and modifier keys alone.
    /// </summary>
    public static string? MapShortcut(uint vk, bool extended, bool ctrl, bool alt, bool shift, bool win)
    {
        if (!ctrl && !alt && !win) return null;
        if (IsModifierKey(vk)) return null;

        string? key = ShortcutKeyName(vk, extended);
        if (key is null) return null;

        var parts = new List<string>(5);
        if (win) parts.Add("Win");
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        parts.Add(key);
        return string.Join("+", parts);
    }

    private static bool IsModifierKey(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C
        or (>= 0xA0 and <= 0xA5);

    /// <summary>Short readable key name that does not depend on the keyboard layout.</summary>
    private static string? ShortcutKeyName(uint vk, bool extended)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return "Num" + (vk - 0x60);
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);

        return vk switch
        {
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => extended ? "NumEnter" : "Enter",
            0x08 => "Backspace",
            0x1B => "Esc",
            0x2E => extended ? "NumDelete" : "Delete",
            0x2D => "Insert",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrtSc",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0x14 => "CapsLock",
            0x6A => "*",
            0x6B => "+",
            0x6D => "-",
            0x6E => ".",
            0x6F => "/",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => null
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
