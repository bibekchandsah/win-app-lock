using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppLock.Models;

namespace AppLock.Services;

public class SettingsStore
{
    private static readonly string AppDataPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AppLock");
    
    private static readonly string SettingsFilePath = Path.Combine(AppDataPath, "settings.json");
    private static readonly string SettingsBackupPath = Path.Combine(AppDataPath, "settings.json.bak");
    private static readonly string LogsPath = Path.Combine(AppDataPath, "logs");
    private static readonly object _ioLock = new();

    /// <summary>The AppLock data directory (e.g. %APPDATA%\AppLock).</summary>
    public string SettingsDirectory => AppDataPath;

    public SettingsStore()
    {
        EnsureDirectoriesExist();
    }

    private void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(AppDataPath);
        Directory.CreateDirectory(LogsPath);
    }

    public AppSettings Load()
    {
        lock (_ioLock)
        {
            var primary = TryLoadFromFile(SettingsFilePath);
            if (primary != null)
            {
                return primary;
            }

            // If primary settings.json was missing or corrupted mid-write, recover from backup.
            var backup = TryLoadFromFile(SettingsBackupPath);
            if (backup != null)
            {
                try { Save(backup); } catch { }
                return backup;
            }

            return new AppSettings { IsFirstRun = true };
        }
    }

    private AppSettings? TryLoadFromFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;

            var settings = JsonSerializer.Deserialize<AppSettings>(json);
            if (settings == null) return null;

            bool hadSelfDisciplineInJson = json.Contains("\"SelfDiscipline\"");
            bool hadBatteryLevelsInJson = json.Contains("\"BatteryLowPercents\"")
                || json.Contains("\"BatteryHighPercents\"");
            bool hadWebFilterInJson = json.Contains("\"WebFilter\"");
            MigrateSettings(settings, !hadSelfDisciplineInJson, hadBatteryLevelsInJson, hadWebFilterInJson);
            return settings;
        }
        catch (Exception ex)
        {
            LogError($"Failed to load settings from {Path.GetFileName(path)}", ex);
            return null;
        }
    }

    private void MigrateSettings(AppSettings settings, bool forceSave = false, bool hadBatteryLevels = true, bool hadWebFilter = true)
    {
        bool modified = forceSave;

        if (settings.SpeedMeter != null)
        {
            // Older settings carried one on-battery and one charging percentage; those become the
            // first entry of the new multi-level lists so no alert is lost.
            if (!hadBatteryLevels)
            {
                settings.SpeedMeter.BatteryLowPercents = new List<int> { settings.SpeedMeter.BatteryLowPercent };
                settings.SpeedMeter.BatteryHighPercents = new List<int> { settings.SpeedMeter.BatteryHighPercent };
                modified = true;
            }

            if (settings.SpeedMeter.NormalizeBatteryThresholds())
            {
                modified = true;
            }
        }

        if (settings.LockRules == null)
        {
            settings.LockRules = new List<LockRule>();
        }

        // Settings written before Web Filter existed have no WebFilter block at all; a null block
        // (hand-edited file) is repaired the same way, and the collection guards keep it usable.
        if (settings.WebFilter == null)
        {
            settings.WebFilter = new WebFilterSettings();
            modified = true;
        }
        else if (settings.WebFilter.Normalize())
        {
            modified = true;
        }

        // A settings file written before this feature has no WebFilter block; save the defaults once
        // so the file carries its own Web Filter settings from then on.
        if (!hadWebFilter)
        {
            modified = true;
        }

        if (settings.Clipboard == null)
        {
            settings.Clipboard = new ClipboardSettings();
            modified = true;
        }
        settings.Clipboard.Clamp();

        if (settings.ActivityLog == null)
        {
            settings.ActivityLog = new ActivityLogSettings();
            modified = true;
        }
        settings.ActivityLog.Clamp();

        if (settings.RingLight == null)
        {
            settings.RingLight = new RingLightSettings();
            modified = true;
        }

        if (settings.VolumeMixer == null)
        {
            settings.VolumeMixer = new VolumeMixerSettings();
            modified = true;
        }
        settings.VolumeMixer.Clamp();

        // Migration: Change Win+V to Alt+V (Win+V conflicts with clipboard)
        if (settings.VolumeMixer.Hotkey == "Win+V")
        {
            settings.VolumeMixer.Hotkey = "Alt+V";
            modified = true;
            System.Diagnostics.Debug.WriteLine("[SettingsStore] Migrated Volume Mixer hotkey: Win+V → Alt+V");
        }

        if (settings.NotificationCustom == null)
        {
            settings.NotificationCustom = new NotificationCustomSettings();
            modified = true;
        }

        if (settings.NotificationCustom.ToggleHotkey == null || settings.NotificationCustom.ToggleHotkey.VirtualKey == 0)
        {
            settings.NotificationCustom.ToggleHotkey = new HotkeyBinding { Modifiers = 0x0001, VirtualKey = 0x4E }; // Alt+N
            modified = true;
        }

        var today = DateOnly.FromDateTime(DateTime.Now);

        foreach (var rule in settings.LockRules)
        {
            if (rule.SelfDiscipline == null)
            {
                rule.SelfDiscipline = new SelfDisciplineSettings();
                modified = true;
            }

            if (rule.SelfDiscipline.TimeBlocks == null)
            {
                rule.SelfDiscipline.TimeBlocks = new List<TimeBlock>();
                modified = true;
            }

            if (rule.SelfDiscipline.QuotaDate == default)
            {
                rule.SelfDiscipline.QuotaDate = today;
                modified = true;
            }

            if (rule.SelfDiscipline.DailyLimitMinutes <= 0)
            {
                rule.SelfDiscipline.DailyLimitMinutes = 60;
                modified = true;
            }

            if (rule.SelfDiscipline.IdleRelockMinutes <= 0)
            {
                rule.SelfDiscipline.IdleRelockMinutes = 15;
                modified = true;
            }

            foreach (var block in rule.SelfDiscipline.TimeBlocks)
            {
                if (block.Days == null || block.Days.Length != 7)
                {
                    block.Days = new bool[] { true, true, true, true, true, true, true };
                    modified = true;
                }
            }
        }

        if (modified)
        {
            try
            {
                Save(settings);
            }
            catch (Exception ex)
            {
                LogError("Failed to save migrated settings", ex);
            }
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            lock (_ioLock)
            {
                EnsureDirectoriesExist();
                string tempPath = SettingsFilePath + ".tmp";

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        File.WriteAllText(tempPath, json);
                        if (File.Exists(SettingsFilePath))
                        {
                            File.Replace(tempPath, SettingsFilePath, SettingsBackupPath, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(tempPath, SettingsFilePath, overwrite: true);
                        }
                        return;
                    }
                    catch (IOException) when (attempt < 3)
                    {
                        Thread.Sleep(25);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogError("Failed to save settings", ex);
            throw;
        }
    }

    public byte[] ProtectData(byte[] data)
    {
        try
        {
            return System.Security.Cryptography.ProtectedData.Protect(
                data, 
                null, 
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }
        catch (Exception ex)
        {
            LogError("Failed to protect data", ex);
            throw;
        }
    }

    public byte[] UnprotectData(byte[] protectedData)
    {
        try
        {
            return System.Security.Cryptography.ProtectedData.Unprotect(
                protectedData, 
                null, 
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }
        catch (Exception ex)
        {
            LogError("Failed to unprotect data", ex);
            throw;
        }
    }

    private void LogError(string message, Exception ex)
    {
        try
        {
            var logFile = Path.Combine(LogsPath, $"error_{DateTime.Now:yyyy-MM-dd}.log");
            var logEntry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}: {ex.Message}\n{ex.StackTrace}\n\n";
            File.AppendAllText(logFile, logEntry);
        }
        catch
        {
            // Ignore logging errors
        }
    }
}
