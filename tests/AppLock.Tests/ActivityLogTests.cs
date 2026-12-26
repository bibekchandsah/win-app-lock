using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services.Activity;

namespace AppLock.Tests;

/// <summary>
/// Unit tests for the log.md feature (section 14): JSONL format, allow-lists, validation,
/// retention, path safety and screenshot naming. No WinUI types are involved.
/// </summary>
public class ActivityLogTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "applock-activity-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void Settings_Defaults_MatchTheSpec()
    {
        var settings = new ActivityLogSettings();
        Assert.False(settings.ActivityLoggingEnabled);
        Assert.False(settings.ActiveWindowLoggingEnabled);
        Assert.False(settings.SpecialKeyLoggingEnabled);
        Assert.False(settings.TypedTextLoggingEnabled);
        Assert.False(settings.AutomaticScreenshotsEnabled);
        Assert.False(settings.AutoStartLoggingEnabled);
        Assert.Equal(180, settings.ScreenshotIntervalSeconds); // 3 minutes
        Assert.Equal(10, settings.RetentionDays);
        Assert.True(settings.AutomaticCleanupEnabled);
        Assert.Equal(string.Empty, settings.CustomStoragePath);
    }

    [Fact]
    public void Settings_Clamp_RejectsInvalidIntervalsAndRetention()
    {
        var settings = new ActivityLogSettings { ScreenshotIntervalSeconds = 0, RetentionDays = -5 };
        settings.Clamp();
        Assert.Equal(5, settings.ScreenshotIntervalSeconds);
        Assert.Equal(0, settings.RetentionDays);

        settings.ScreenshotIntervalSeconds = 999999;
        settings.RetentionDays = 99999;
        settings.Clamp();
        Assert.Equal(86400, settings.ScreenshotIntervalSeconds);
        Assert.Equal(3650, settings.RetentionDays);
    }

    // ------------------------------------------------------------------ allow-lists and validation

    [Theory]
    [InlineData("Enter")]
    [InlineData("Backspace")]
    [InlineData("Left-Ctrl")]
    [InlineData("F12")]
    [InlineData("Left Arrow")]
    public void Validation_AcceptsAllowListedSpecialKeys(string key)
    {
        Assert.True(ActivityKeyAllowList.IsAllowedSpecialKey(key));
        Assert.True(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.SpecialKey,
            Key = key
        }));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("Z")]
    [InlineData("5")]
    [InlineData("password")]
    public void Validation_RejectsPrintableCharactersAsSpecialKeys(string key)
    {
        Assert.False(ActivityKeyAllowList.IsAllowedSpecialKey(key));
        Assert.False(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.SpecialKey,
            Key = key
        }));
    }

    [Theory]
    [InlineData("Ctrl+C", true)]
    [InlineData("Ctrl+Shift+S", true)]
    [InlineData("Ctrl+Shift+R", true)]
    [InlineData("Ctrl+Q", true)]
    [InlineData("Win+L", true)]
    [InlineData("Win+Shift+S", true)]
    [InlineData("Alt+F4", true)]
    [InlineData("Shift+A", false)]
    [InlineData("R", false)]
    [InlineData("a", false)]
    [InlineData("Ctrl+", false)]
    [InlineData("Ctrl+Ctrl+C", false)]
    [InlineData("Foo+C", false)]
    public void Validation_AcceptsAnyModifierShortcut(string shortcut, bool allowed)
    {
        Assert.Equal(allowed, ActivityKeyAllowList.IsAllowedShortcut(shortcut));
    }

    [Fact]
    public void Validation_AcceptsTypedTextOnlyWithWindowInfo()
    {
        Assert.True(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Untitled - Notepad",
            Text = "note[Backspace]s"
        }));
        Assert.False(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Untitled - Notepad"
        }));
        Assert.False(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.TypedText,
            WindowTitle = "Untitled - Notepad",
            Text = "secret"
        }));
    }

    [Fact]
    public async Task Store_ExportReadable_GroupsTypedTextByWindow()
    {
        var store = NewStore();
        var first = new DateTimeOffset(new DateTime(2026, 1, 21, 6, 16, 16, DateTimeKind.Local));
        var entries = new List<ActivityLogEntry>
        {
            new() { TimestampUtc = first, EventType = ActivityEventType.TypedText, Application = "notepad", WindowTitle = "Search", Text = "note" },
            new() { TimestampUtc = first.AddMinutes(1), EventType = ActivityEventType.TypedText, Application = "notepad", WindowTitle = "Search", Text = "second[Backspace]d" }
        };

        string chosen = Path.Combine(_root, "chosen", "typed.txt");
        string? saved = await store.ExportReadableToAsync(chosen, entries);

        Assert.Equal(chosen, saved);
        string text = await File.ReadAllTextAsync(chosen);
        Assert.Contains("[2026-01-21 06:16:16] - Active Window: Search", text);
        Assert.Contains("----------------", text);
        Assert.Contains("06:16:16: note", text);
        Assert.Contains("06:17:16: second[Backspace]d", text);
        Assert.Equal(1, text.Split("Active Window: Search").Length - 1);
        Assert.Null(await store.ExportReadableToAsync("", entries));

        // Special keys and shortcuts go into the same readable export shape.
        var mixed = new List<ActivityLogEntry>
        {
            new() { TimestampUtc = first.AddSeconds(1), EventType = ActivityEventType.SpecialKey, Key = "Enter" },
            new() { TimestampUtc = first.AddSeconds(2), EventType = ActivityEventType.Shortcut, Shortcut = "Ctrl+C" }
        };
        string mixedPath = Path.Combine(_root, "chosen", "mixed.txt");
        Assert.NotNull(await store.ExportReadableToAsync(mixedPath, mixed));
        string mixedText = await File.ReadAllTextAsync(mixedPath);
        Assert.Contains("06:16:17: [Enter]", mixedText);
        Assert.Contains("06:16:18: [Ctrl+C]", mixedText);
    }

    [Fact]
    public void Store_Append_WritesOneReadableFileForAllCategories()
    {
        var store = NewStore();
        var first = new DateTimeOffset(new DateTime(2026, 1, 21, 6, 16, 16, DateTimeKind.Local));

        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first,
            EventType = ActivityEventType.ActiveWindowChanged,
            Application = "notepad",
            WindowTitle = "Search"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(2),
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "note"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(3),
            EventType = ActivityEventType.SpecialKey,
            Key = "Enter"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(4),
            EventType = ActivityEventType.Shortcut,
            Shortcut = "Ctrl+C"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(7),
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "second[Backspace]d"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddMinutes(1),
            EventType = ActivityEventType.TypedText,
            Application = "chrome",
            WindowTitle = "WhatsApp",
            Text = "hi"
        });

        string path = Path.Combine(_root, "activity", "2026_01_21.txt");
        Assert.Equal(path, store.ReadableLogFilePath(first));
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(Path.Combine(_root, "activity", "2026-01-21.jsonl")));

        string text = File.ReadAllText(path);
        Assert.Contains("[2026-01-21 06:16:16] - Active Window: Search", text);
        Assert.Contains("2026-01-21 06:16:18: note", text);
        Assert.Contains("2026-01-21 06:16:19: [Enter]", text);
        Assert.Contains("2026-01-21 06:16:20: [Ctrl+C]", text);
        Assert.Contains("2026-01-21 06:16:23: second[Backspace]d", text);
        Assert.Contains("[2026-01-21 06:17:16] - Active Window: WhatsApp", text);
        Assert.Contains("2026-01-21 06:17:16: hi", text);
        Assert.Equal(1, text.Split("Active Window: Search").Length - 1);
        Assert.Equal(2, text.Split("----------------").Length - 1);

        // Newest first: the newest window block is at the top and so is the newest row.
        Assert.StartsWith("[2026-01-21 06:17:16] - Active Window: WhatsApp", text);
        Assert.True(text.IndexOf("06:16:23: second[Backspace]d", StringComparison.Ordinal) <
                    text.IndexOf("06:16:18: note", StringComparison.Ordinal));
    }

    [Fact]
    public void Store_Append_ReadableLog_KeepsNewestActivityAtTop()
    {
        var store = NewStore();
        var first = new DateTimeOffset(new DateTime(2026, 1, 21, 6, 16, 16, DateTimeKind.Local));

        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first,
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "early"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(5),
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "late"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(6),
            EventType = ActivityEventType.SpecialKey,
            Key = "Enter"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddMinutes(1),
            EventType = ActivityEventType.TypedText,
            Application = "chrome",
            WindowTitle = "WhatsApp",
            Text = "newest"
        });

        string path = store.ReadableLogFilePath(first);
        string[] lines = File.ReadAllLines(path);

        Assert.Equal("[2026-01-21 06:17:16] - Active Window: WhatsApp", lines[0]);
        Assert.Equal("----------------", lines[1]);
        Assert.Equal("2026-01-21 06:17:16: newest", lines[2]);

        int search = Array.IndexOf(lines, "[2026-01-21 06:16:16] - Active Window: Search");
        Assert.True(search > 0);
        Assert.Equal("----------------", lines[search + 1]);
        Assert.Equal("2026-01-21 06:16:22: [Enter]", lines[search + 2]);
        Assert.Equal("2026-01-21 06:16:21: late", lines[search + 3]);
        Assert.Equal("2026-01-21 06:16:16: early", lines[search + 4]);

        // After an app restart the next block goes on top of the old text.
        var restarted = NewStore();
        restarted.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddMinutes(2),
            EventType = ActivityEventType.TypedText,
            Application = "chrome",
            WindowTitle = "WhatsApp",
            Text = "after restart"
        });

        lines = File.ReadAllLines(path);
        Assert.Equal("[2026-01-21 06:18:16] - Active Window: WhatsApp", lines[0]);
        Assert.Equal("2026-01-21 06:18:16: after restart", lines[2]);
        Assert.Contains("2026-01-21 06:17:16: newest", lines);
    }

    [Fact]
    public void Store_Append_SpecialKeyAndShortcut_UseTheirOwnWindowBlock()
    {
        var store = NewStore();
        var first = new DateTimeOffset(new DateTime(2026, 1, 21, 6, 16, 16, DateTimeKind.Local));

        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first,
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "note"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(2),
            EventType = ActivityEventType.SpecialKey,
            Key = "Enter",
            Application = "chrome",
            WindowTitle = "WhatsApp"
        });
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddSeconds(3),
            EventType = ActivityEventType.Shortcut,
            Shortcut = "Ctrl+C",
            Application = "chrome",
            WindowTitle = "WhatsApp"
        });

        string[] lines = File.ReadAllLines(store.ReadableLogFilePath(first));

        // The key rows sit under the WhatsApp header, not under the older Search block.
        Assert.Equal("[2026-01-21 06:16:18] - Active Window: WhatsApp", lines[0]);
        Assert.Equal("----------------", lines[1]);
        Assert.Equal("2026-01-21 06:16:19: [Ctrl+C]", lines[2]);
        Assert.Equal("2026-01-21 06:16:18: [Enter]", lines[3]);

        int search = Array.IndexOf(lines, "[2026-01-21 06:16:16] - Active Window: Search");
        Assert.True(search > 0);
        Assert.Equal("2026-01-21 06:16:16: note", lines[search + 2]);
    }

    [Fact]
    public async Task Store_ClearActivity_DeletesReadableLogFile()
    {
        var store = NewStore();
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.Now,
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Untitled - Notepad",
            Text = "hello"
        });

        string path = store.ReadableLogFilePath(DateTimeOffset.Now);
        Assert.True(File.Exists(path));

        await store.ClearActivityAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Validation_RejectsUnknownEventPayloads()
    {
        Assert.False(ActivityKeyAllowList.IsValid(new ActivityLogEntry { EventType = ActivityEventType.ActiveWindowChanged }));
        Assert.False(ActivityKeyAllowList.IsValid(new ActivityLogEntry { EventType = ActivityEventType.ScreenshotSaved }));
        Assert.True(ActivityKeyAllowList.IsValid(new ActivityLogEntry
        {
            EventType = ActivityEventType.ActiveWindowChanged,
            Application = "notepad",
            WindowTitle = "Untitled - Notepad"
        }));
    }

    // ------------------------------------------------------------------ key mapping

    [Theory]
    [InlineData(0x0D, 0, false, "Enter")]
    [InlineData(0x08, 0, false, "Backspace")]
    [InlineData(0x1B, 0, false, "Esc")]
    [InlineData(0x09, 0, false, "Tab")]
    [InlineData(0x25, 0, false, "Left Arrow")]
    [InlineData(0x70, 0, false, "F1")]
    [InlineData(0x7B, 0, false, "F12")]
    [InlineData(0xA2, 0, false, "Left-Ctrl")]
    [InlineData(0xA3, 0, false, "Right-Ctrl")]
    [InlineData(0x5B, 0, false, "Windows key")]
    public void KeyMapper_MapsSpecialKeys(uint vk, uint scan, bool extended, string expected)
    {
        Assert.Equal(expected, ActivityKeyMapper.MapSpecialKey(vk, scan, extended));
        Assert.True(ActivityKeyAllowList.SpecialKeys.Contains(expected));
    }

    [Theory]
    [InlineData(0x41u, false)] // 'A'
    [InlineData(0x61u, false)] // numpad 1
    [InlineData(0x51u, false)] // Q
    public void KeyMapper_DropsPrintableKeys(uint vk, bool extended)
    {
        Assert.Null(ActivityKeyMapper.MapSpecialKey(vk, 0, extended));
    }

    [Fact]
    public void KeyMapper_MapsAnyModifierShortcut()
    {
        Assert.Equal("Ctrl+C", ActivityKeyMapper.MapShortcut(0x43, false, ctrl: true, alt: false, shift: false, win: false));
        Assert.Equal("Ctrl+Shift+R", ActivityKeyMapper.MapShortcut(0x52, false, ctrl: true, alt: false, shift: true, win: false));
        Assert.Equal("Win+L", ActivityKeyMapper.MapShortcut(0x4C, false, ctrl: false, alt: false, shift: false, win: true));
        Assert.Equal("Alt+F4", ActivityKeyMapper.MapShortcut(0x73, false, ctrl: false, alt: true, shift: false, win: false));

        // Keys without Ctrl, Alt or Win are typed text, not shortcuts.
        Assert.Null(ActivityKeyMapper.MapShortcut(0x53, false, ctrl: false, alt: false, shift: false, win: false));
        Assert.Null(ActivityKeyMapper.MapShortcut(0x53, false, ctrl: false, alt: false, shift: true, win: false));

        // A modifier key on its own is saved as a special key, not as a shortcut.
        Assert.Null(ActivityKeyMapper.MapShortcut(0x11, false, ctrl: true, alt: false, shift: false, win: false));
        Assert.Null(ActivityKeyMapper.MapShortcut(0xA0, false, ctrl: false, alt: false, shift: true, win: false));
    }

    // ------------------------------------------------------------------ JSONL format

    [Fact]
    public void Entry_RoundTrips_WithSnakeCaseEventType()
    {
        var entry = new ActivityLogEntry
        {
            TimestampUtc = new DateTimeOffset(2026, 1, 21, 0, 31, 9, TimeSpan.Zero),
            EventType = ActivityEventType.ActiveWindowChanged,
            Application = "WhatsApp",
            WindowTitle = "WhatsApp"
        };

        string json = JsonSerializer.Serialize(entry, ActivityLogJson.Options);

        Assert.Contains("\"eventType\":\"active_window_changed\"", json);
        Assert.Contains("\"timestampUtc\"", json);
        Assert.Contains("\"schemaVersion\":1", json);

        var back = JsonSerializer.Deserialize<ActivityLogEntry>(json, ActivityLogJson.Options);
        Assert.NotNull(back);
        Assert.Equal(ActivityEventType.ActiveWindowChanged, back!.EventType);
        Assert.Equal("WhatsApp", back.Application);
        Assert.Equal(entry.TimestampUtc, back.TimestampUtc);
    }

    // ------------------------------------------------------------------ store

    private ActivityLogStore NewStore() => new(_root);

    [Fact]
    public async Task Store_AppendAndLoad_SkipsIncompleteFinalLine()
    {
        var store = NewStore();
        var now = DateTimeOffset.UtcNow;

        await store.AppendAsync(new ActivityLogEntry { TimestampUtc = now, EventType = ActivityEventType.SpecialKey, Key = "Enter" });

        string file = Directory.GetFiles(store.ActivityDirectory, "*.jsonl").Single();
        await File.AppendAllTextAsync(file, "{\"timestampUtc\":\"2026-01-21T00:31:16.000Z\",\"eventType\":\"special_ke");

        await store.LoadRecentAsync();
        var recent = store.GetRecent();

        Assert.Single(recent);
        Assert.Equal("Enter", recent[0].Key);
    }

    [Fact]
    public async Task Store_RejectsUnsafeEntriesBeforeWriting()
    {
        var store = NewStore();
        await store.AppendAsync(new ActivityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            EventType = ActivityEventType.SpecialKey,
            Key = "a" // printable: must never be stored
        });

        Assert.False(Directory.Exists(store.ActivityDirectory) &&
                     Directory.GetFiles(store.ActivityDirectory, "*.jsonl").Length > 0);
        Assert.Empty(store.GetRecent());
    }

    [Fact]
    public async Task Store_DeleteEntry_RemovesOnlyThatEntry()
    {
        var store = NewStore();
        var first = new ActivityLogEntry { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.SpecialKey, Key = "Enter" };
        var second = new ActivityLogEntry { TimestampUtc = first.TimestampUtc.AddSeconds(1), EventType = ActivityEventType.SpecialKey, Key = "Tab" };

        await store.AppendAsync(first);
        await store.AppendAsync(second);

        bool removed = await store.DeleteEntryAsync(first);

        Assert.True(removed);
        await store.LoadRecentAsync();
        var recent = store.GetRecent();
        Assert.Single(recent);
        Assert.Equal("Tab", recent[0].Key);
    }

    [Fact]
    public async Task Store_Retention_DeletesOnlyExpiredFilesInsideRoot()
    {
        var store = NewStore();
        Directory.CreateDirectory(store.ActivityDirectory);
        Directory.CreateDirectory(Path.Combine(store.ScreenshotsDirectory, "2020-01-01"));
        Directory.CreateDirectory(Path.Combine(store.ScreenshotsDirectory, "2099-01-01"));

        string expiredLog = Path.Combine(store.ActivityDirectory, "2020-01-01.jsonl");
        string freshLog = Path.Combine(store.ActivityDirectory, DateTime.Today.ToString("yyyy-MM-dd") + ".jsonl");
        string expiredReadable = Path.Combine(store.ActivityDirectory, "2020-01-01.txt");
        string freshReadable = Path.Combine(store.ActivityDirectory, DateTime.Today.ToString("yyyy-MM-dd") + ".txt");
        // The readable file in use is kept even when it started long ago.
        string activeOldReadable = Path.Combine(store.ActivityDirectory, "2020_01_01.txt");
        // A rolled readable file is removed when its newest day is outside the retention period.
        string expiredRolledReadable = Path.Combine(store.ActivityDirectory, "2020_01_01-2020_01_05.txt");
        string expiredShot = Path.Combine(store.ScreenshotsDirectory, "2020-01-01", "2020-01-01_10-00-00-000.png");
        string freshShot = Path.Combine(store.ScreenshotsDirectory, "2099-01-01", "2099-01-01_10-00-00-000.png");

        File.WriteAllText(expiredLog, "");
        File.WriteAllText(freshLog, "");
        File.WriteAllText(expiredReadable, "");
        File.WriteAllText(freshReadable, "");
        File.WriteAllText(activeOldReadable, "");
        File.WriteAllText(expiredRolledReadable, "");
        File.WriteAllText(expiredShot, "x");
        File.WriteAllText(freshShot, "x");
        File.SetLastWriteTime(expiredShot, DateTime.Now.AddDays(-60));

        // A file outside the log folder must never be touched.
        string outside = Path.Combine(Path.GetDirectoryName(_root)!, Path.GetFileName(_root) + "-outside.png");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "keep");
        File.SetLastWriteTime(outside, DateTime.Now.AddDays(-60));

        try
        {
            int removed = await store.RunRetentionCleanupAsync(10);

            Assert.Equal(4, removed);
            Assert.False(File.Exists(expiredLog));
            Assert.True(File.Exists(freshLog));
            Assert.False(File.Exists(expiredReadable));
            Assert.True(File.Exists(freshReadable));
            Assert.True(File.Exists(activeOldReadable));
            Assert.False(File.Exists(expiredRolledReadable));
            Assert.False(File.Exists(expiredShot));
            Assert.True(File.Exists(freshShot));
            Assert.True(File.Exists(outside));
        }
        finally
        {
            try { File.Delete(outside); } catch { }
        }
    }

    [Fact]
    public async Task Store_DeleteScreenshot_RejectsPathTraversal()
    {
        var store = NewStore();
        Directory.CreateDirectory(_root);
        string outside = Path.Combine(_root, "outside.png");
        await File.WriteAllTextAsync(outside, "keep");

        // Names with separators and names that resolve outside the screenshots folder are refused.
        Assert.False(await store.DeleteScreenshotAsync("..\\outside.png"));
        Assert.False(await store.DeleteScreenshotAsync("../outside.png"));
        Assert.False(await store.DeleteScreenshotAsync("..\\..\\outside.png"));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task Store_SaveScreenshot_AddsUniqueSuffixOnCollision()
    {
        var store = NewStore();
        var when = new DateTimeOffset(2026, 1, 21, 6, 16, 9, 125, TimeSpan.Zero);

        using var bitmap = new Bitmap(4, 4);
        string first = store.SaveScreenshotImage(bitmap, when);
        string second = store.SaveScreenshotImage(bitmap, when);

        string week = ActivityLogStore.ScreenshotFolderName(when.Date);
        Assert.Equal("2026-01-21_06-16-09-125.png", first);
        Assert.Equal("2026-01-21_06-16-09-125-1.png", second);
        Assert.True(File.Exists(Path.Combine(store.ScreenshotsDirectory, week, first)));
        Assert.True(File.Exists(Path.Combine(store.ScreenshotsDirectory, week, second)));

        Assert.Equal(2, store.GetScreenshots().Count);
        Assert.True(await store.DeleteScreenshotAsync(first));
        Assert.Single(store.GetScreenshots());
    }

    [Fact]
    public void Store_SaveScreenshot_UsesOneFolderPerWeek()
    {
        var store = NewStore();
        using var bitmap = new Bitmap(4, 4);

        // Dec 10 2026 is a Thursday. Monday is Dec 7 and Sunday is Dec 13.
        var thursday = new DateTimeOffset(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Local));
        Assert.Equal("2026_12_07-2026_12_13", ActivityLogStore.ScreenshotFolderName(thursday.Date));

        string mondayShot = store.SaveScreenshotImage(bitmap, thursday.AddDays(-3));
        string sundayShot = store.SaveScreenshotImage(bitmap, thursday.AddDays(3));
        string nextMondayShot = store.SaveScreenshotImage(bitmap, thursday.AddDays(4));

        string week = Path.Combine(store.ScreenshotsDirectory, "2026_12_07-2026_12_13");
        string nextWeek = Path.Combine(store.ScreenshotsDirectory, "2026_12_14-2026_12_20");
        Assert.True(File.Exists(Path.Combine(week, mondayShot)));
        Assert.True(File.Exists(Path.Combine(week, sundayShot)));
        Assert.True(File.Exists(Path.Combine(nextWeek, nextMondayShot)));
        Assert.Equal(3, store.GetScreenshots().Count);

        Assert.True(store.DeleteScreenshotAsync(sundayShot).Result);
        Assert.False(File.Exists(Path.Combine(week, sundayShot)));
    }

    [Fact]
    public void Store_Append_ReadableLog_RollsToNewFileAtTenMegabytes()
    {
        var store = NewStore();
        var first = new DateTimeOffset(new DateTime(2026, 1, 21, 6, 16, 16, DateTimeKind.Local));

        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first,
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "first day"
        });

        string active = Path.Combine(_root, "activity", "2026_01_21.txt");
        Assert.Equal(active, store.ReadableLogFilePath(first));

        // Fill the file up to the 10 MB limit without rolling it yet.
        string filler = new string('x', 1024 * 1024);
        File.AppendAllText(active, filler);

        // The next day keeps using the same file while it is under the limit.
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = first.AddDays(2),
            EventType = ActivityEventType.TypedText,
            Application = "notepad",
            WindowTitle = "Search",
            Text = "still same file"
        });
        Assert.True(File.Exists(active));
        Assert.Contains("still same file", File.ReadAllText(active));

        // Push it past the limit. The next row rolls the file.
        for (int i = 0; i < 9; i++) File.AppendAllText(active, filler);
        Assert.True(new FileInfo(active).Length > 10L * 1024 * 1024);

        var later = first.AddDays(8); // 2026-01-29
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = later,
            EventType = ActivityEventType.TypedText,
            Application = "chrome",
            WindowTitle = "WhatsApp",
            Text = "new file"
        });

        string rolled = Path.Combine(_root, "activity", "2026_01_21-2026_01_29.txt");
        string next = Path.Combine(_root, "activity", "2026_01_29.txt");
        Assert.False(File.Exists(active));
        Assert.True(File.Exists(rolled));
        Assert.True(File.Exists(next));
        Assert.Contains("first day", File.ReadAllText(rolled));
        Assert.StartsWith("[2026-01-29 06:16:16] - Active Window: WhatsApp", File.ReadAllText(next));
        Assert.DoesNotContain("first day", File.ReadAllText(next));
        Assert.Equal(next, store.ReadableLogFilePath(later));

        // Rows keep going to the new file.
        store.AppendSync(new ActivityLogEntry
        {
            TimestampUtc = later.AddMinutes(1),
            EventType = ActivityEventType.TypedText,
            Application = "chrome",
            WindowTitle = "WhatsApp",
            Text = "second row"
        });
        string text = File.ReadAllText(next);
        Assert.True(text.IndexOf("second row", StringComparison.Ordinal) < text.IndexOf("new file", StringComparison.Ordinal));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "activity"), "2026_01_29.txt"));
    }

    [Fact]
    public void Store_GetScreenshotsSince_SkipsOldScreenshots()
    {
        var store = NewStore();
        using var bitmap = new Bitmap(4, 4);
        DateTimeOffset oldWhen = DateTimeOffset.Now.AddHours(-30);
        string oldShot = store.SaveScreenshotImage(bitmap, oldWhen);
        string newShot = store.SaveScreenshotImage(bitmap, DateTimeOffset.Now.AddHours(-1));

        // SaveScreenshotImage writes the file now, so give the old image its old time back.
        File.SetLastWriteTime(Path.Combine(store.ScreenshotsDirectory, ActivityLogStore.ScreenshotFolderName(oldWhen.Date), oldShot), oldWhen.LocalDateTime);

        var recent = store.GetScreenshotsSince(DateTime.Now.AddHours(-24));
        Assert.Single(recent);
        Assert.Equal(newShot, recent[0].FileName);
    }

    [Fact]
    public async Task Store_Export_WritesReadableJsonl()
    {
        var store = NewStore();
        var entry = new ActivityLogEntry { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.Shortcut, Shortcut = "Ctrl+Shift+S" };

        string? path = await store.ExportAsync(new List<ActivityLogEntry> { entry });

        Assert.NotNull(path);
        string text = await File.ReadAllTextAsync(path!);
        Assert.Contains("\"shortcut\":\"Ctrl+Shift+S\"", text);
        Assert.Contains("\"eventType\":\"shortcut\"", text);
    }

    [Fact]
    public async Task Store_ExportTo_ChosenPath_WritesJsonl()
    {
        var store = NewStore();
        string chosen = Path.Combine(_root, "chosen", "my-activity.jsonl");
        var entries = new List<ActivityLogEntry>
        {
            new() { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.SpecialKey, Key = "Enter" },
            new() { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.ScreenshotSaved, FileName = "2026-01-21_06-32-00-125.png" }
        };

        string? saved = await store.ExportToAsync(chosen, entries);

        Assert.Equal(chosen, saved);
        string[] lines = await File.ReadAllLinesAsync(chosen);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"key\":\"Enter\"", lines[0]);
        Assert.Contains("\"fileName\":\"2026-01-21_06-32-00-125.png\"", lines[1]);
        Assert.Null(await store.ExportToAsync("", entries));
    }

    [Fact]
    public void Store_CustomRoot_IsUsedForNewFilesAndRejectsUnsafeFolders()
    {
        string? windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        Assert.False(ActivityLogStore.TryNormalizeRoot(null, out _));
        Assert.False(ActivityLogStore.TryNormalizeRoot("", out _));
        Assert.False(ActivityLogStore.TryNormalizeRoot("logs", out _)); // relative
        Assert.False(ActivityLogStore.TryNormalizeRoot(Path.GetPathRoot(_root)!, out _)); // drive root
        if (!string.IsNullOrEmpty(windows))
        {
            Assert.False(ActivityLogStore.TryNormalizeRoot(windows, out _));
        }

        string custom = Path.Combine(_root, "custom-logs");
        Assert.True(ActivityLogStore.TryNormalizeRoot(custom, out string normalized));
        Assert.Equal(Path.GetFullPath(custom), normalized);

        var store = new ActivityLogStore(normalized);
        Assert.Equal(normalized, store.RootDirectory);
        Assert.Equal(Path.Combine(normalized, "activity"), store.ActivityDirectory);
        Assert.StartsWith(normalized, store.ScreenshotsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Store_CustomRoot_AppendWritesUnderThatFolder()
    {
        string custom = Path.Combine(_root, "custom-logs");
        Assert.True(ActivityLogStore.TryNormalizeRoot(custom, out string normalized));
        var store = new ActivityLogStore(normalized);

        await store.AppendAsync(new ActivityLogEntry { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.SpecialKey, Key = "Esc" });

        Assert.Single(Directory.GetFiles(Path.Combine(normalized, "activity"), "*.jsonl"));
        Assert.Equal("Esc", store.GetRecent()[0].Key);
    }

    [Fact]
    public async Task Store_ClearActivity_KeepsScreenshots()
    {
        var store = NewStore();
        await store.AppendAsync(new ActivityLogEntry { TimestampUtc = DateTimeOffset.UtcNow, EventType = ActivityEventType.SpecialKey, Key = "Enter" });

        using var bitmap = new Bitmap(4, 4);
        store.SaveScreenshotImage(bitmap, DateTimeOffset.Now);

        await store.ClearActivityAsync();

        Assert.Empty(store.GetRecent());
        Assert.Empty(Directory.GetFiles(store.ActivityDirectory, "*.jsonl"));
        Assert.Single(store.GetScreenshots());
    }
}
