using System;
using System.Runtime.InteropServices;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Parses Tab Groups hotkey chords (e.g. "Win+`", "Ctrl+Shift+F1") and checks whether
/// the chord can be registered cleanly without colliding with Windows or another app.
/// </summary>
public sealed class TabGroupsHotkeyService
{
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int TestAtomId = 0x7A41;

    public static bool TryParseHotkey(string? chord, out uint modifiers, out uint vk, out string error)
    {
        modifiers = 0;
        vk = 0;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(chord))
        {
            error = "Hotkey is empty.";
            return false;
        }

        var parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in parts)
        {
            string token = raw.ToUpperInvariant();
            switch (token)
            {
                case "WIN":
                case "WINDOWS":
                case "META":
                    modifiers |= MOD_WIN;
                    break;
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                case "`":
                case "OEM3":
                case "TILDE":
                case "GRAVE":
                    vk = 0xC0; // VK_OEM_3
                    break;
                case "TAB":
                    vk = 0x09;
                    break;
                default:
                    if (token.Length == 1 && char.IsLetterOrDigit(token[0]))
                        vk = token[0];
                    else if (token.StartsWith('F') && int.TryParse(token[1..], out int fNum) && fNum is >= 1 and <= 24)
                        vk = (uint)(0x70 + fNum - 1);
                    else
                    {
                        error = $"Unrecognized key token '{raw}'.";
                        return false;
                    }
                    break;
            }
        }

        if (vk == 0)
        {
            error = "Specify a main key (e.g. `, F1, Tab, or a letter).";
            return false;
        }

        return true;
    }

    public static (bool Available, string Message) CheckHotkeyConflict(string? chord)
    {
        if (!TryParseHotkey(chord, out uint mods, out uint vk, out string parseError))
            return (false, parseError);

        // Attempt a momentary registration with IntPtr.Zero (thread queue) to detect OS/app conflicts.
        bool ok = RegisterHotKey(IntPtr.Zero, TestAtomId, mods | MOD_NOREPEAT, vk);
        if (ok)
        {
            UnregisterHotKey(IntPtr.Zero, TestAtomId);
            return (true, $"'{chord}' is available.");
        }

        int err = Marshal.GetLastWin32Error();
        return err == 1409 // ERROR_HOTKEY_ALREADY_REGISTERED
            ? (false, $"Conflict detected: '{chord}' is already registered by Windows or another app.")
            : (false, $"Could not register '{chord}' (Win32 error {err}).");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
