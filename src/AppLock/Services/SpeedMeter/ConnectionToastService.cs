using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AppLock.Models;
using AppLock.Views;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace AppLock.Services.SpeedMeter;

/// <summary>
/// Shows connection lost / restored alerts either as AppLock's own themed toast window
/// (default) or as a native Windows notification.
/// </summary>
public sealed class ConnectionToastService
{
    private const int MaxToasts = 3;

    // Same glyphs the speed meter's own toasts use: network offline for a lost
    // connection and Wi-Fi for a restored one.
    private const string LostGlyph = "\uF384";
    private const string RestoredGlyph = "\uE701";
    private const string WarningGlyph = "\uE7BA";

    // Chips under the message, like the metric chips the resource warnings carry.
    private static readonly CustomNotificationBadge OfflineBadge = new("Offline", LostGlyph);
    private static readonly CustomNotificationBadge OnlineBadge = new("Online", RestoredGlyph);

    private readonly DispatcherQueue _dispatcher;
    private bool _shutdown;
    private readonly List<ConnectionToastWindow> _open = new();
    private readonly List<ResourceWarningToastWindow> _openWarnings = new();

    private static bool _nativeRegistered;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);

    public ConnectionToastService(DispatcherQueue dispatcherQueue)
    {
        _dispatcher = dispatcherQueue;
    }

    /// <summary>
    /// True while AppLock's own custom notification (Others → Custom Notification) draws the
    /// notifications: the speed meter's alerts then go through that banner, so its position, theme,
    /// opacity, margin, animation, layout and sound apply. With it off — or set to draw a native
    /// Windows toast — the speed meter keeps its own themed toasts.
    /// </summary>
    private static void OpenSpeedMeterPage()
        => (App.MainWindowInstance as AppLock.MainWindow)?.NavigateToSpeedMeterSettings();

    private static bool UsesCustomNotification
    {
        get
        {
            var custom = CustomNotificationService.Settings;
            return custom.Enabled &&
                   !string.Equals(custom.Style, "Windows", StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Show(bool lost, string subtitle)
    {
        if (_shutdown) return;

        var alerts = ServiceContainer.Settings.SpeedMeter.Alerts;

        if (!lost && !alerts.NotifyRestored) return;
        if (lost && !alerts.NotifyLost) return;

        // Full-screen apps stay undisturbed when the user asked for that.
        if (alerts.SuppressInFullscreen && FullscreenDetector.IsFullscreenAppActive()) return;

        var title = lost ? "Connection lost" : "Back online";

        if (string.Equals(alerts.Style, "Windows", StringComparison.OrdinalIgnoreCase))
        {
            ShowNative(title, subtitle);
            PlaySound(lost);
            return;
        }

        if (UsesCustomNotification)
        {
            // The banner plays its own configured sound, so the beep below is skipped here.
            CustomNotificationService.Show(
                title,
                subtitle,
                lost ? NotificationSeverity.Warning : NotificationSeverity.Success,
                iconBadgeGlyph: lost ? LostGlyph : RestoredGlyph,
                badges: new[] { lost ? OfflineBadge : OnlineBadge },
                appearance: SpeedMeterAlertAppearance.ForCustomBanner(alerts),
                onClick: OpenSpeedMeterPage);
            return;
        }

        // Keep the stack small: close the oldest toast when a fourth would appear.
        _open.RemoveAll(w => w is null);
        while (_open.Count >= MaxToasts)
        {
            try { _open[0].Close(); } catch { /* already gone */ }
            _open.RemoveAt(0);
        }

        var toast = new ConnectionToastWindow(alerts, lost, title, subtitle, _open.Count);
        toast.Closed += (_, _) => _open.Remove(toast);
        _open.Add(toast);

        toast.ShowWithoutActivating();
        PlaySound(lost);
    }

    private static void ShowNative(string title, string subtitle)
    {
        try
        {
            if (!_nativeRegistered)
            {
                AppNotificationManager.Default.Register();
                _nativeRegistered = true;
            }

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(subtitle)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Native toast failed: {ex.Message}");
        }
    }

    /// <summary>System beep respecting the sound toggle (0x30 = warning, 0x40 = information).</summary>
    private static void PlaySound(bool lost)
    {
        var alerts = ServiceContainer.Settings.SpeedMeter.Alerts;
        if (!alerts.SoundEnabled) return;

        try
        {
            MessageBeep(lost ? 0x00000030u : 0x00000040u);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Sound failed: {ex.Message}");
        }
    }

    /// <summary>A cap warning; it is its own event, so the lost/restored toggles do not gate it.</summary>
    public void ShowWarning(string title, string subtitle, IReadOnlyList<CustomNotificationBadge>? badges = null)
    {
        if (_shutdown) return;

        var alerts = ServiceContainer.Settings.SpeedMeter.Alerts;

        if (alerts.SuppressInFullscreen && FullscreenDetector.IsFullscreenAppActive()) return;

        if (string.Equals(alerts.Style, "Windows", StringComparison.OrdinalIgnoreCase))
        {
            ShowNative(title, subtitle);
            PlaySound(lost: true);
            return;
        }

        if (UsesCustomNotification)
        {
            CustomNotificationService.Show(
                title,
                subtitle,
                NotificationSeverity.Warning,
                iconBadgeGlyph: WarningGlyph,
                badges: badges,
                appearance: SpeedMeterAlertAppearance.ForCustomBanner(alerts),
                onClick: OpenSpeedMeterPage);
            return;
        }

        _open.RemoveAll(w => w is null);
        while (_open.Count >= MaxToasts)
        {
            try { _open[0].Close(); } catch { /* already gone */ }
            _open.RemoveAt(0);
        }

        var toast = new ConnectionToastWindow(alerts, false, title, subtitle, _open.Count);
        toast.Closed += (_, _) => _open.Remove(toast);
        _open.Add(toast);

        toast.ShowWithoutActivating();
        PlaySound(lost: true);
    }

    /// <summary>
    /// Resource warning toast (CPU / RAM / Disk / GPU / Wi-Fi). Shows the richer
    /// <see cref="ResourceWarningToastWindow"/> that includes metric badges and an
    /// "Add to exception list" button.
    /// </summary>
    public void ShowResourceWarning(
        string title,
        string subtitle,
        string? appName,
        string? appPath,
        IReadOnlySet<string>? metrics)
    {
        if (_shutdown) return;

        var alerts = ServiceContainer.Settings.SpeedMeter.Alerts;

        if (alerts.SuppressInFullscreen && FullscreenDetector.IsFullscreenAppActive()) return;

        if (string.Equals(alerts.Style, "Windows", StringComparison.OrdinalIgnoreCase))
        {
            ShowNative(title, subtitle);
            PlaySound(lost: true);
            return;
        }

        if (UsesCustomNotification)
        {
            CustomNotificationService.Show(
                title,
                subtitle,
                NotificationSeverity.Warning,
                iconBadgeGlyph: WarningGlyph,
                badges: BuildMetricBadges(metrics),
                actions: string.IsNullOrWhiteSpace(appName)
                    ? null
                    : new[] { new CustomNotificationAction("Ignore app", () => IgnoreWarningsFor(appName), "\uE711") },
                appearance: SpeedMeterAlertAppearance.ForCustomBanner(alerts),
                onClick: OpenSpeedMeterPage);
            return;
        }

        _openWarnings.RemoveAll(w => w is null);
        while (_openWarnings.Count >= MaxToasts)
        {
            try { _openWarnings[0].Close(); } catch { /* already gone */ }
            _openWarnings.RemoveAt(0);
        }

        var toast = new ResourceWarningToastWindow(title, subtitle, appName, appPath, metrics);
        toast.Closed += (_, _) => _openWarnings.Remove(toast);
        _openWarnings.Add(toast);

        toast.ShowWithoutActivating();
        PlaySound(lost: true);
    }

    /// <summary>
    /// Metric chips for the exceeded resources, as the resource warning toast shows them: the same
    /// glyph the toast puts on its app icon, then the metric name.
    /// </summary>
    private static List<CustomNotificationBadge>? BuildMetricBadges(IReadOnlySet<string>? metrics)
    {
        if (metrics is null || metrics.Count == 0) return null;

        var badges = new List<CustomNotificationBadge>();
        if (metrics.Contains("cpu")) badges.Add(new CustomNotificationBadge("CPU", "\uE950"));
        if (metrics.Contains("ram")) badges.Add(new CustomNotificationBadge("RAM", "\uEEA0"));
        if (metrics.Contains("disk")) badges.Add(new CustomNotificationBadge("Disk", "\uEDA2"));
        if (metrics.Contains("gpu")) badges.Add(new CustomNotificationBadge("GPU", "\uE964"));
        if (metrics.Contains("wifi")) badges.Add(new CustomNotificationBadge("Wi-Fi", "\uE701"));
        if (metrics.Contains("down")) badges.Add(new CustomNotificationBadge("Download", "\uE896"));
        if (metrics.Contains("up")) badges.Add(new CustomNotificationBadge("Upload", "\uE898"));

        return badges.Count > 0 ? badges : null;
    }

    /// <summary>Adds the app to the resource-warning exception list, like the toast's button.</summary>
    private static void IgnoreWarningsFor(string appName)
    {
        try
        {
            var settings = ServiceContainer.Settings.SpeedMeter;
            if (!settings.WarnExcludedApps.Contains(appName, StringComparer.OrdinalIgnoreCase))
            {
                settings.WarnExcludedApps.Add(appName);
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
                ServiceContainer.NotifySpeedMeterWarnExcludedAppsChanged();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] ignore-app error: {ex.Message}");
        }
    }

    /// <summary>Used by the page's preview buttons.</summary>
    public void ShowPreview(bool lost)
    {
        var subtitle = lost
            ? "Preview · the internet connection dropped"
            : "Preview · offline for 2 min 14 s";

        Show(lost, subtitle);
    }

    /// <summary>
    /// Stops new alerts and closes the open ones. Called once while the app exits, so a warning
    /// that was queued on the dispatcher cannot create a toast after the shutdown sweep; such a
    /// toast is its own top-level window and keeps the process alive after Application.Exit().
    /// </summary>
    public void Shutdown()
    {
        _shutdown = true;
        CloseAll();
    }

    public void CloseAll()
    {
        foreach (var toast in _open.ToList())
        {
            try { toast.Close(); } catch { /* already closed */ }
        }
        _open.Clear();

        foreach (var toast in _openWarnings.ToList())
        {
            try { toast.Close(); } catch { /* already closed */ }
        }
        _openWarnings.Clear();
    }
}
