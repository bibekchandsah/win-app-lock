using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Views;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace AppLock.Services;

/// <summary>
/// Shows AppLock's own desktop notification window (Others → Custom Notification). It is opt-in:
/// while the setting is off, callers fall back to the in-app toast.
/// </summary>
public static class CustomNotificationService
{
    private const int MaxVisible = 5;
    private static readonly List<CustomNotificationWindow> s_active = new();
    private static bool s_nativeRegistered;

    // Set once the app starts exiting. A banner created after the shutdown sweep would appear on
    // screen after Application.Exit() and keep the process alive, so late shows are dropped.
    private static volatile bool s_shuttingDown;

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

            LogService.LogAction("notifications",
                $"DND probe: WNF raw={wnfValue} (status={wnfStatus}), SHQuery state={shellState} (hr={shellHr}), " +
                $"CloudStore profile={cloudProfile ?? "<none>"}, shellQuiet={shellQuiet}, wnfQuiet={wnfQuiet}, " +
                $"cloudQuiet={cloudQuiet}");

            // Windows 11's DND toggle is not reflected in SHQueryUserNotificationState (it still
            // answers "accepts notifications"), so the WNF value is the authoritative DND signal
            // there. The shell state still covers fullscreen, presentation and classic quiet time.
            if (wnfQuiet) return true;
            if (shellQuiet) return true;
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
    /// Re-places every visible banner. The list is newest first, which is also the order of the
    /// group from top to bottom.
    /// </summary>
    private static void RepositionActive()
    {
        if (s_active.Count == 0) return;

        var sizes = new List<(int Width, int Height)>(s_active.Count);
        foreach (var window in s_active)
        {
            try { sizes.Add((window.PixelWidth, window.PixelHeight)); }
            catch { sizes.Add((0, 0)); } // window is already tearing down
        }

        // Stack keeps every banner fully readable; anything else is the default Windows-style pile,
        // where the older banners are tucked behind the newest one.
        var layout = string.Equals(Settings.Layout, "Stack", StringComparison.OrdinalIgnoreCase) ? "Stack" : "Pile";

        for (int i = 0; i < s_active.Count; i++)
        {
            try { s_active[i].ApplyPlacement(i, s_active.Count, layout, sizes); }
            catch { /* window is already tearing down */ }
        }

        // The pile overlaps its banners, so the newest has to end up in front of the older ones.
        if (layout == "Pile")
        {
            for (int i = s_active.Count - 1; i >= 0; i--)
                s_active[i].BringToFront();
        }
    }

    /// <summary>Re-arranges the banners that are currently on screen after a layout change.</summary>
    public static void Rearrange() => RepositionActive();

    /// <summary>
    /// Closes every banner that is still on screen. Called during shutdown: each banner is its own
    /// top-level WinUI window, and leaving one open kept the process alive after Application.Exit(),
    /// so AppLock was still listed in Task Manager with no window left to reach. The list is cleared
    /// first so the per-banner Closed handler cannot re-place the banners that are being destroyed.
    /// Must be called on the UI thread.
    /// </summary>
    public static void CloseAll()
    {
        if (s_active.Count == 0) return;

        var windows = s_active.ToArray();
        s_active.Clear();

        foreach (var window in windows)
        {
            try { window.Close(); } catch { /* already gone */ }
        }
    }

    /// <summary>
    /// Final step of the app's shutdown: closes the banners on screen and refuses every notification
    /// from then on. A warning already queued on the dispatcher — the speed meter's sampling thread
    /// posts them that way — could otherwise create a banner after CloseAll(), and that banner then
    /// outlives Application.Exit() and leaves AppLock listed in Task Manager with no window to
    /// reach. Idempotent; must be called on the UI thread.
    /// </summary>
    public static void BeginShutdown()
    {
        s_shuttingDown = true;
        CloseAll();
    }

    /// <summary>
    /// Windows' own toast, used when the Style setting is "Windows". The shell draws it, so the
    /// banner's theme, opacity, border, position, animation and grouping do not apply to it.
    /// </summary>
    private static void ShowNative(string title, string message)
    {
        try
        {
            if (!s_nativeRegistered)
            {
                AppNotificationManager.Default.Register();
                s_nativeRegistered = true;
            }

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(message)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            LogService.LogAction("notifications", $"custom notification: Windows toast failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Shows the notification unless it is disabled or Do Not Disturb suppresses it. Pass
    /// <paramref name="force"/> for explicit previews from the settings page.
    /// <paramref name="iconGlyph"/> (a Segoe Fluent glyph) or <paramref name="iconImagePath"/>
    /// override the icon chosen in the settings, and <paramref name="iconBadgeGlyph"/> puts a small
    /// badge on its corner. <paramref name="badges"/> adds labelled chips under the description and
    /// <paramref name="actions"/> adds buttons (Block / Allow / Details and so on); such a banner
    /// stays for the configured duration unless the pointer rests on it, and a button or the close
    /// button dismisses it at once. Up to five banners are kept; the oldest closes first.
    /// <paramref name="imagePath"/> switches the banner to its rich layout (a wide picture across
    /// the top) and <paramref name="appName"/> puts a name in the header with the title as a
    /// headline under it, so a single action button reads as a call to action.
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
        IReadOnlyList<CustomNotificationAction>? actions = null,
        string? imagePath = null,
        string? appName = null,
        CustomNotificationSettings? appearance = null,
        Action? onClick = null)
    {
        // The app is exiting: nothing new may appear on screen.
        if (s_shuttingDown) return;

        // A caller with its own position, theme or sound (Port Watch) passes a copy of the settings;
        // everything it does not change still comes from the page the user configured.
        var settings = appearance ?? Settings;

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
            // A show queued from another thread can land after BeginShutdown cleared the list.
            if (s_shuttingDown) return;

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

            if (string.Equals(settings.Style, "Windows", StringComparison.OrdinalIgnoreCase))
            {
                ShowNative(title, message);
                return;
            }

            try
            {
                var window = new CustomNotificationWindow(
                    title, message, severity, iconGlyph, iconImagePath, iconBadgeGlyph, badges, actions,
                    imagePath, appName, settings, onClick);

                window.Measured += (_, _) => RepositionActive();
                window.Closed += (_, _) =>
                {
                    try
                    {
                        if (s_active.Remove(window)) RepositionActive();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[CustomNotification] Closed handler error: {ex.Message}");
                    }
                };

                // Keep at most five banners; the oldest leaves first.
                while (s_active.Count >= MaxVisible)
                {
                    var oldest = s_active[^1];
                    s_active.RemoveAt(s_active.Count - 1);
                    try { oldest.Close(); } catch { /* already gone */ }
                }

                s_active.Insert(0, window);
                RepositionActive();              // place it before the first frame is shown
                window.ShowWithoutActivating();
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
