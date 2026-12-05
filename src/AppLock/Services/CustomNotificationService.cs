using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Views;
using Microsoft.UI.Dispatching;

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
            if (ServiceContainer.Settings.MuteNotifications) return true;
            if (IsDoNotDisturbOn()) return true;

            if (SHQueryUserNotificationState(out var state) != 0) return false;
            return state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE or QUNS_QUIET_TIME;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// True while Windows' Do Not Disturb (or a Focus Assist profile) is on. The WNF value is
    /// 0 for off/unrestricted, 1 for priority only and 2 for alarms only, so anything non-zero
    /// means notifications should stay quiet.
    /// </summary>
    private static bool IsDoNotDisturbOn()
    {
        try
        {
            var stateName = new WNF_STATE_NAME { Data0 = 0xA3BF1C75, Data1 = 0x0D83063E };
            var buffer = new byte[4];
            uint size = (uint)buffer.Length;

            var status = NtQueryWnfStateData(ref stateName, nint.Zero, nint.Zero, out _, buffer, ref size);
            if (status < 0 || size < 4) return false;

            return BitConverter.ToUInt32(buffer, 0) != 0;
        }
        catch
        {
            return false;
        }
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
