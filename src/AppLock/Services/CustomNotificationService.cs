using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Views;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;

namespace AppLock.Services;

/// <summary>
/// Shows AppLock's own desktop notification window (Others → Custom Notification). It is opt-in:
/// while the setting is off, callers fall back to the in-app toast.
/// </summary>
public static class CustomNotificationService
{
    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;
    private const int QUNS_QUIET_TIME = 6;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    // Windows 11's Do Not Disturb (formerly Focus Assist) is not reported by
    // SHQueryUserNotificationState, which still answers QUNS_ACCEPTS_NOTIFICATIONS while the
    // user has it on. The shell keeps it in this WNF state instead.
    [StructLayout(LayoutKind.Sequential)]
    private struct WNF_STATE_NAME
    {
        public uint Data0;
        public uint Data1;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryWnfStateData(ref WNF_STATE_NAME stateName, nint typeId, nint scope,
        out uint changeStamp, byte[] buffer, ref uint bufferSize);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern bool PlaySound(string? sound, nint module, uint flags);

    public static CustomNotificationSettings Settings => ServiceContainer.Settings.CustomNotification;

    /// <summary>
    /// True when Windows is in Do Not Disturb (the Windows 11 toggle, a focus profile, quiet
    /// hours, presentation mode or a fullscreen app) or AppLock's own "Mute notifications" switch
    /// is on.
    /// </summary>
    public static bool IsDoNotDisturbActive()
    {
        try
        {
            if (ServiceContainer.Settings.MuteNotifications)
            {
                LogService.LogAction("notifications", "DND active: AppLock MuteNotifications is on");
                return true;
            }

            uint wnfValue = 0;
            int wnfStatus = -1;
            try
            {
                var stateName = new WNF_STATE_NAME { Data0 = 0xA3BF1C75, Data1 = 0x0D83063E };
                var buffer = new byte[4];
                uint size = (uint)buffer.Length;
                wnfStatus = NtQueryWnfStateData(ref stateName, nint.Zero, nint.Zero, out _, buffer, ref size);
                if (wnfStatus >= 0 && size >= 4)
                    wnfValue = BitConverter.ToUInt32(buffer, 0);
            }
            catch (Exception ex)
            {
                LogService.LogAction("notifications", $"DND probe: WNF read failed: {ex.Message}");
            }

            int shellState = -1;
            int shellHr = -1;
            try
            {
                shellHr = SHQueryUserNotificationState(out shellState);
            }
            catch (Exception ex)
            {
                LogService.LogAction("notifications", $"DND probe: SHQuery failed: {ex.Message}");
            }

            string? cloudProfile = null;
            try
            {
                cloudProfile = ReadCloudStoreQuietHoursProfile();
            }
            catch (Exception ex)
            {
                LogService.LogAction("notifications", $"DND probe: CloudStore read failed: {ex.Message}");
            }

            bool shellQuiet = shellHr == 0 && shellState is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE or QUNS_QUIET_TIME;
            bool wnfQuiet = wnfValue != 0;
            bool cloudQuiet = cloudProfile is not null &&
                !string.Equals(cloudProfile, "Unrestricted", StringComparison.OrdinalIgnoreCase);

            // A reading is only trusted when a second, independent signal agrees with it. The
            // WNF value's meaning is not yet corroborated on its own, so it never suppresses by
            // itself; it is logged here so the raw value can be checked against the real DND state.
            bool corroborated = (wnfQuiet && (shellQuiet || cloudQuiet)) || (shellQuiet && cloudQuiet);

            LogService.LogAction("notifications",
                $"DND probe: WNF raw={wnfValue} (status={wnfStatus}), SHQuery state={shellState} (hr={shellHr}), " +
                $"CloudStore profile={cloudProfile ?? "<none>"}, shellQuiet={shellQuiet}, wnfQuiet={wnfQuiet}, " +
                $"cloudQuiet={cloudQuiet}, corroborated={corroborated}");

            if (shellQuiet) return true;          // fullscreen / presentation / quiet time: shell API is authoritative
            if (corroborated) return true;       // WNF + a second signal both say quiet
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the quiet-hours profile Windows keeps in the CloudStore cache, e.g. "Unrestricted"
    /// (notifications allowed) or "PriorityOnly"/"AlarmsOnly" (Do Not Disturb on). Returns null
    /// when the value is absent or cannot be decoded.
    /// </summary>
    private static string? ReadCloudStoreQuietHoursProfile()
    {
        const string path = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\Cache\DefaultAccount\$$windows.data.notifications.quiethourssettings\Current";
        using var key = Registry.CurrentUser.OpenSubKey(path);
        if (key is null) return null;

        if (key.GetValue("Data") is not byte[] data || data.Length <= 0x1a) return null;

        var text = System.Text.Encoding.Unicode.GetString(data, 0x1a, data.Length - 0x1a);
        var match = System.Text.RegularExpressions.Regex.Match(text, @"Microsoft\.QuietHoursProfile\.(\w+)");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>True when a notification may be shown right now.</summary>
    public static bool CanShow(bool respectDoNotDisturb = true)
    {
        var settings = Settings;
        if (!settings.Enabled) return false;
        if (respectDoNotDisturb && settings.RespectDoNotDisturb && IsDoNotDisturbActive()) return false;
        return true;
    }

    /// <summary>
    /// Shows the notification unless it is disabled or Do Not Disturb suppresses it. Pass
    /// <paramref name="force"/> for explicit previews from the settings page.
    /// <paramref name="iconGlyph"/> (a Segoe Fluent glyph) or <paramref name="iconImagePath"/>
    /// override the icon chosen in the settings, and <paramref name="iconBadgeGlyph"/> puts a small
    /// badge on its corner. <paramref name="badges"/> adds labelled chips under the description and
    /// <paramref name="actions"/> adds buttons (Block / Allow / Details and so on); such a banner
    /// stays for the configured duration unless the pointer rests on it, and a button or the close
    /// button dismisses it at once.
    /// </summary>
    public static void Show(
        string title,
        string message,
        NotificationSeverity severity = NotificationSeverity.Informational,
        bool force = false,
        string? iconGlyph = null,
        string? iconImagePath = null,
        string? iconBadgeGlyph = null,
        IReadOnlyList<CustomNotificationBadge>? badges = null,
        IReadOnlyList<CustomNotificationAction>? actions = null)
    {
        var settings = Settings;

        if (!force)
        {
            if (!settings.Enabled) return;

            if (settings.RespectDoNotDisturb && IsDoNotDisturbActive())
            {
                LogService.LogAction("notifications", "custom notification skipped: Do Not Disturb is active");
                return;
            }
        }

        void ShowNow()
        {
            try
            {
                if (settings.SoundEnabled)
                {
                    const uint SND_ALIAS = 0x00010000;
                    const uint SND_ASYNC = 0x00000001;
                    const uint SND_NODEFAULT = 0x00000002;
                    PlaySound("SystemAsterisk", nint.Zero, SND_ALIAS | SND_ASYNC | SND_NODEFAULT);
                }
            }
            catch { /* best-effort */ }

            try
            {
                new CustomNotificationWindow(
                        title, message, severity, iconGlyph, iconImagePath, iconBadgeGlyph, badges, actions)
                    .ShowWithoutActivating();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CustomNotification] Show failed: {ex.Message}");
            }
        }

        var queue = DispatcherQueue.GetForCurrentThread() ?? App.MainWindowInstance?.DispatcherQueue;
        if (queue != null && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(ShowNow);
            return;
        }

        ShowNow();
    }
}
