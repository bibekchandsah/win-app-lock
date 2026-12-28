using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Services;
using AppLock.Services.Activity;
using AppLock.ViewModels.Activity;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppLock.Views;

/// <summary>
/// Activity log section of the Sync page (log.md). The page owns the controls and the timeline
/// rows; the service owns the session, the keyboard hook, window sampling and screenshots.
/// </summary>
public sealed partial class SyncSettingsPage
{
    private bool _refreshingActivity;
    private bool _activityDirty;
    private bool _screenshotsDirty;
    private DispatcherQueueTimer? _activityTimer;

    // The page lists only the newest 24 hours so the timeline and gallery open fast. Older
    // entries stay in the log files and in the screenshot folder.
    private static readonly TimeSpan ActivityListWindow = TimeSpan.FromHours(24);
    private const int MaxTimelineRows = 500;
    private const int MaxScreenshotTiles = 150;

    private ActivityLogService ActivitySvc => ServiceContainer.ActivityLog;

    private void InitActivityLogUi()
    {
        _refreshingActivity = true;
        try
        {
            var options = ServiceContainer.Settings.ActivityLog;
            options.Clamp();

            ActiveWindowToggle.IsOn = options.ActiveWindowLoggingEnabled;
            SpecialKeyToggle.IsOn = options.SpecialKeyLoggingEnabled;
            TypedTextToggle.IsOn = options.TypedTextLoggingEnabled;
            AutoScreenshotToggle.IsOn = options.AutomaticScreenshotsEnabled;
            AutoStartToggle.IsOn = options.AutoStartLoggingEnabled;

            SelectInterval(options.ScreenshotIntervalSeconds);
            SelectRetention(options.RetentionDays);

            ActivityFilterBox.SelectedIndex = 0;
        }
        finally
        {
            _refreshingActivity = false;
        }

        ActivitySvc.StateChanged -= OnActivityStateChanged;
        ActivitySvc.StateChanged += OnActivityStateChanged;
        ActivitySvc.EntryAdded -= OnActivityEntryAdded;
        ActivitySvc.EntryAdded += OnActivityEntryAdded;
        ActivitySvc.ScreenshotsChanged -= OnActivityScreenshotsChanged;
        ActivitySvc.ScreenshotsChanged += OnActivityScreenshotsChanged;

        if (_activityTimer is null)
        {
            _activityTimer = DispatcherQueue.CreateTimer();
            _activityTimer.Interval = TimeSpan.FromMilliseconds(500);
            _activityTimer.Tick += ActivityTimer_Tick;
        }
        _activityTimer.Start();

        _ = LoadActivityRecentAsync();
        RefreshActivityLogUi();
    }

    private async Task LoadActivityRecentAsync()
    {
        try { await ActivitySvc.Store.LoadRecentAsync(); } catch { }
        _activityDirty = true;
        _screenshotsDirty = true;
    }

    private void ShutdownActivityLogUi()
    {
        ActivitySvc.StateChanged -= OnActivityStateChanged;
        ActivitySvc.EntryAdded -= OnActivityEntryAdded;
        ActivitySvc.ScreenshotsChanged -= OnActivityScreenshotsChanged;
        _activityTimer?.Stop();
        _activityTimer = null;
    }

    private void OnActivityStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => { _activityDirty = true; });
    }

    private void OnActivityEntryAdded(object? sender, ActivityLogEntry e)
    {
        _activityDirty = true;
        // The gallery is rebuilt only when a screenshot arrives, not on every key press.
        if (e.EventType == ActivityEventType.ScreenshotSaved) _screenshotsDirty = true;
    }

    private void OnActivityScreenshotsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => { _screenshotsDirty = true; });
    }

    private void ActivityTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (_activityDirty || _screenshotsDirty)
        {
            bool timelineDirty = _activityDirty;
            bool screenshotsDirty = _screenshotsDirty;
            _activityDirty = false;
            _screenshotsDirty = false;

            UpdateActivitySessionText();
            if (timelineDirty) RefreshActivityTimeline();
            if (screenshotsDirty) RefreshActivityScreenshots();
        }
        else
        {
            UpdateActivitySessionText();
        }
    }

    // ------------------------------------------------------------------ session controls

    private void ActivityStart_Click(object sender, RoutedEventArgs e)
    {
        var (started, error) = ActivitySvc.Start();
        ActivityLogMessageText.Text = started
            ? "Logging started. Only the categories you turned on are recorded."
            : error ?? "Could not start logging.";
        RefreshActivityLogUi();
    }

    private void ActivityPause_Click(object sender, RoutedEventArgs e)
    {
        if (ActivitySvc.Status == ActivityLogStatus.Recording)
        {
            ActivitySvc.Pause();
            ActivityLogMessageText.Text = "Logging paused. Nothing is recorded until you resume.";
        }
        else if (ActivitySvc.Status == ActivityLogStatus.Paused)
        {
            ActivitySvc.Resume();
            ActivityLogMessageText.Text = "Logging resumed.";
        }

        RefreshActivityLogUi();
    }

    private void ActivityStop_Click(object sender, RoutedEventArgs e)
    {
        ActivitySvc.Stop();
        ActivityLogMessageText.Text = "Logging stopped. Automatic screenshots also stopped.";
        RefreshActivityLogUi();
    }

    private async void ActivityCapture_Click(object sender, RoutedEventArgs e)
    {
        ActivityCaptureButton.IsEnabled = false;
        ActivityLogMessageText.Text = "Taking a screenshot...";

        try
        {
            var result = await ActivitySvc.CaptureScreenshotAsync(manual: true);
            string message = result.Ok
                ? $"Screenshot saved: {result.FileName}"
                : result.Error ?? "Screenshot failed.";
            ActivityLogMessageText.Text = message;

            // Inherit the app's Custom Notification banner when it is on; otherwise use the shared toast.
            var custom = CustomNotificationService.Settings;
            if (custom.Enabled && !string.Equals(custom.Style, "Windows", StringComparison.OrdinalIgnoreCase))
            {
                CustomNotificationService.Show(
                    result.Ok ? "Screenshot saved" : "Screenshot failed",
                    result.Ok ? $"{result.FileName} saved to the screenshots folder." : message,
                    result.Ok ? NotificationSeverity.Success : NotificationSeverity.Error,
                    iconGlyph: "\uE722");
            }
            else
            {
                try { ClipboardToastWindow.ShowToast(message); } catch { }
            }
        }
        finally
        {
            ActivityCaptureButton.IsEnabled = true;
            RefreshActivityLogUi();
        }
    }

    // ------------------------------------------------------------------ settings

    private void ActiveWindow_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingActivity) return;
        ServiceContainer.Settings.ActivityLog.ActiveWindowLoggingEnabled = ActiveWindowToggle.IsOn;
        SaveActivitySettings();
    }

    private void SpecialKey_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingActivity) return;
        ServiceContainer.Settings.ActivityLog.SpecialKeyLoggingEnabled = SpecialKeyToggle.IsOn;
        SaveActivitySettings();
    }

    private void TypedText_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingActivity) return;
        ServiceContainer.Settings.ActivityLog.TypedTextLoggingEnabled = TypedTextToggle.IsOn;
        SaveActivitySettings();

        if (TypedTextToggle.IsOn)
        {
            ActivityLogMessageText.Text = $"Typed-text logging is on. All logs are saved in one readable text file: {ActivitySvc.Store.ReadableLogFilePath(DateTimeOffset.Now)}";
        }
    }

    private void AutoScreenshot_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingActivity) return;
        ServiceContainer.Settings.ActivityLog.AutomaticScreenshotsEnabled = AutoScreenshotToggle.IsOn;
        SaveActivitySettings();
    }

    private void AutoStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (_refreshingActivity) return;
        ServiceContainer.Settings.ActivityLog.AutoStartLoggingEnabled = AutoStartToggle.IsOn;
        SaveActivitySettings();

        var options = ServiceContainer.Settings.ActivityLog;
        if (!AutoStartToggle.IsOn) return;

        if (!options.ActiveWindowLoggingEnabled && !options.SpecialKeyLoggingEnabled &&
            !options.TypedTextLoggingEnabled && !options.AutomaticScreenshotsEnabled)
        {
            ActivityLogMessageText.Text = "Auto-start is on. Turn on at least one category below so logging can start.";
            return;
        }

        // Start the session now too; the next app start will start it on its own.
        ServiceContainer.TryAutoStartActivityLog();
        RefreshActivityLogUi();
    }

    private void SaveActivitySettings()
    {
        var options = ServiceContainer.Settings.ActivityLog;
        options.Clamp();
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        ActivitySvc.ApplySettingsChanged();
        UpdateActivityIntervalHint();
        UpdateActivitySessionText();
    }

    private static readonly int[] IntervalPresets = { 5, 10, 30, 60, 300, 600 };

    private void SelectInterval(int seconds)
    {
        int index = Array.IndexOf(IntervalPresets, seconds);
        if (index >= 0)
        {
            ScreenshotIntervalBox.SelectedIndex = index;
            ScreenshotCustomIntervalBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            ScreenshotIntervalBox.SelectedIndex = IntervalPresets.Length; // Custom
            ScreenshotCustomIntervalBox.Visibility = Visibility.Visible;
            ScreenshotCustomIntervalBox.Value = seconds;
        }

        UpdateActivityIntervalHint();
    }

    private static string FormatInterval(int seconds)
    {
        if (seconds < 60) return $"{seconds} seconds";
        if (seconds % 60 == 0 && seconds < 3600) return $"{seconds / 60} minute{(seconds == 60 ? "" : "s")}";
        if (seconds % 3600 == 0) return $"{seconds / 3600} hour{(seconds == 3600 ? "" : "s")}";
        return $"{seconds / 60} min {seconds % 60} s";
    }

    private void UpdateActivityIntervalHint()
    {
        int seconds = ServiceContainer.Settings.ActivityLog.ScreenshotIntervalSeconds;
        ScreenshotIntervalHintText.Text = ServiceContainer.Settings.ActivityLog.AutomaticScreenshotsEnabled
            ? $"A screenshot is saved every {FormatInterval(seconds)} while logging is on."
            : $"Interval is set to {FormatInterval(seconds)}. Turn on automatic screenshots to use it.";
    }

    private void ScreenshotInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingActivity || ScreenshotIntervalBox.SelectedItem is not ComboBoxItem item) return;

        if (item.Tag is string tag && tag == "custom")
        {
            ScreenshotCustomIntervalBox.Visibility = Visibility.Visible;
            double value = double.IsNaN(ScreenshotCustomIntervalBox.Value)
                ? ServiceContainer.Settings.ActivityLog.ScreenshotIntervalSeconds
                : ScreenshotCustomIntervalBox.Value;
            ScreenshotCustomIntervalBox.Value = Math.Clamp(value, 5, 86400);
            return;
        }

        ScreenshotCustomIntervalBox.Visibility = Visibility.Collapsed;

        if (item.Tag is string preset && int.TryParse(preset, out int seconds))
        {
            ServiceContainer.Settings.ActivityLog.ScreenshotIntervalSeconds = Math.Clamp(seconds, 5, 86400);
            SaveActivitySettings();
        }
    }

    private void ScreenshotCustomInterval_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshingActivity) return;
        if (double.IsNaN(args.NewValue)) return;

        int seconds = (int)Math.Clamp(Math.Round(args.NewValue), 5, 86400);
        if (seconds != ServiceContainer.Settings.ActivityLog.ScreenshotIntervalSeconds)
        {
            ServiceContainer.Settings.ActivityLog.ScreenshotIntervalSeconds = seconds;
            SaveActivitySettings();
        }
    }

    private void SelectRetention(int days)
    {
        switch (days)
        {
            case 10:
                RetentionBox.SelectedIndex = 0;
                RetentionCustomBox.Visibility = Visibility.Collapsed;
                break;
            case 20:
                RetentionBox.SelectedIndex = 1;
                RetentionCustomBox.Visibility = Visibility.Collapsed;
                break;
            case 30:
                RetentionBox.SelectedIndex = 2;
                RetentionCustomBox.Visibility = Visibility.Collapsed;
                break;
            case 0:
                RetentionBox.SelectedIndex = 4;
                RetentionCustomBox.Visibility = Visibility.Collapsed;
                break;
            default:
                RetentionBox.SelectedIndex = 3;
                RetentionCustomBox.Visibility = Visibility.Visible;
                RetentionCustomBox.Value = days;
                break;
        }
    }

    private void Retention_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingActivity || RetentionBox.SelectedItem is not ComboBoxItem item) return;
        if (item.Tag is not string tag) return;

        if (tag == "custom")
        {
            RetentionCustomBox.Visibility = Visibility.Visible;
            if (double.IsNaN(RetentionCustomBox.Value))
                RetentionCustomBox.Value = ServiceContainer.Settings.ActivityLog.RetentionDays > 0
                    ? ServiceContainer.Settings.ActivityLog.RetentionDays
                    : 10;
            return;
        }

        RetentionCustomBox.Visibility = Visibility.Collapsed;

        if (int.TryParse(tag, out int days))
        {
            ServiceContainer.Settings.ActivityLog.RetentionDays = Math.Clamp(days, 0, 3650);
            ServiceContainer.Settings.ActivityLog.AutomaticCleanupEnabled = days > 0;
            SaveActivitySettings();
        }
    }

    private void RetentionCustom_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshingActivity) return;
        if (double.IsNaN(args.NewValue)) return;

        int days = (int)Math.Clamp(Math.Round(args.NewValue), 1, 3650);
        if (days != ServiceContainer.Settings.ActivityLog.RetentionDays)
        {
            ServiceContainer.Settings.ActivityLog.RetentionDays = days;
            ServiceContainer.Settings.ActivityLog.AutomaticCleanupEnabled = true;
            SaveActivitySettings();
        }
    }

    // ------------------------------------------------------------------ refresh

    private void RefreshActivityLogUi()
    {
        if (ActivityLogStatusText is null) return;

        _activityDirty = false;
        _screenshotsDirty = false;
        UpdateActivitySessionText();
        RefreshActivityTimeline();
        RefreshActivityScreenshots();
    }

    private void UpdateActivitySessionText()
    {
        var status = ActivitySvc.Status;
        var started = ActivitySvc.StartedAtLocal;

        ActivityLogStatusText.Text = status switch
        {
            ActivityLogStatus.Recording => "Recording",
            ActivityLogStatus.Paused => "Paused",
            _ => "Stopped"
        };

        ActivityLogStartedText.Text = started is null
            ? "Not started"
            : started.Value.ToLocalTime().ToString("HH:mm:ss");

        if (started is null)
        {
            ActivityLogDurationText.Text = "00:00:00";
        }
        else
        {
            var elapsed = DateTimeOffset.Now - started.Value;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            ActivityLogDurationText.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }

        ActivityLogCategoriesText.Text = ActivitySvc.ActiveCategoriesText;

        ActivityCaptureBadge.Visibility = status == ActivityLogStatus.Stopped ? Visibility.Collapsed : Visibility.Visible;
        ActivityCaptureBadgeText.Text = status == ActivityLogStatus.Recording ? "Recording" : "Paused";

        ActivityStartButton.IsEnabled = status == ActivityLogStatus.Stopped;
        ActivityPauseButton.IsEnabled = status != ActivityLogStatus.Stopped;
        ActivityPauseButton.Content = status == ActivityLogStatus.Paused ? "Resume" : "Pause";
        ActivityStopButton.IsEnabled = status != ActivityLogStatus.Stopped;

        UpdateActivityFolderUi();
    }

    // ------------------------------------------------------------------ storage folder

    private void UpdateActivityFolderUi()
    {
        if (ActivityStoragePathText is null) return;

        bool custom = !string.IsNullOrWhiteSpace(ServiceContainer.Settings.ActivityLog.CustomStoragePath);
        ActivityStoragePathText.Text = (custom ? "Saved in your folder: " : "Saved in the default folder: ")
                                       + ActivitySvc.Store.RootDirectory;

        bool stopped = ActivitySvc.Status == ActivityLogStatus.Stopped;
        ActivityChangeFolderButton.IsEnabled = stopped;
        ActivityUseDefaultFolderButton.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        ActivityUseDefaultFolderButton.IsEnabled = stopped;

        if (ActivityReadablePathText is not null)
        {
            ActivityReadablePathText.Text = "Readable log file (active windows, special keys, shortcuts and typed text). New rows go at the top: "
                                            + ActivitySvc.Store.ReadableLogFilePath(DateTimeOffset.Now);
        }
    }

    private void ActivityChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ActivitySvc.Status != ActivityLogStatus.Stopped)
        {
            ActivityLogMessageText.Text = "Stop logging before you change the log folder.";
            return;
        }

        string? picked = NativeFileDialog.PickFolder("Choose a folder for activity logs and screenshots");
        if (string.IsNullOrEmpty(picked)) return;

        ApplyActivityFolder(picked);
    }

    private void ActivityUseDefaultFolder_Click(object sender, RoutedEventArgs e)
    {
        ApplyActivityFolder(null);
    }

    private void ApplyActivityFolder(string? path)
    {
        if (ActivitySvc.Status != ActivityLogStatus.Stopped)
        {
            ActivityLogMessageText.Text = "Stop logging before you change the log folder.";
            return;
        }

        // The page holds the old service's events, so detach first and attach again to the new one.
        ShutdownActivityLogUi();

        if (!ServiceContainer.SetActivityLogFolder(path, out string error))
        {
            ActivityLogMessageText.Text = error;
            InitActivityLogUi();
            return;
        }

        InitActivityLogUi();
        ActivityLogMessageText.Text = "Log folder changed. Existing logs and screenshots stay in the old folder.";
    }

    private bool EntryMatchesFilter(ActivityLogEntry entry)
    {
        string filter = (ActivityFilterBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        bool typeOk = filter switch
        {
            "window" => entry.EventType == ActivityEventType.ActiveWindowChanged,
            "key" => entry.EventType == ActivityEventType.SpecialKey,
            "shortcut" => entry.EventType == ActivityEventType.Shortcut,
            "typed" => entry.EventType == ActivityEventType.TypedText,
            "screenshot" => entry.EventType == ActivityEventType.ScreenshotSaved,
            _ => true
        };
        if (!typeOk) return false;

        string search = ActivitySearchBox.Text?.Trim() ?? string.Empty;
        if (search.Length > 0)
        {
            string haystack = DescribeKind(entry) + " " + DescribeEntry(entry) + " " + (entry.Application ?? string.Empty);
            if (haystack.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }

        return true;
    }

    private static string DescribeKind(ActivityLogEntry entry) => entry.EventType switch
    {
        ActivityEventType.ActiveWindowChanged => "Active window",
        ActivityEventType.SpecialKey => "Special key",
        ActivityEventType.Shortcut => "Shortcut",
        ActivityEventType.TypedText => "Typed text",
        ActivityEventType.ScreenshotSaved => "Screenshot",
        ActivityEventType.SessionStarted => "Session started",
        ActivityEventType.SessionPaused => "Session paused",
        ActivityEventType.SessionResumed => "Session resumed",
        ActivityEventType.SessionStopped => "Session stopped",
        ActivityEventType.RetentionCleanup => "Cleanup",
        _ => entry.EventType.ToString()
    };

    private static string DescribeEntry(ActivityLogEntry entry)
    {
        switch (entry.EventType)
        {
            case ActivityEventType.ActiveWindowChanged:
                string title = entry.WindowTitle ?? string.Empty;
                if (!string.IsNullOrEmpty(entry.Application) &&
                    !title.Equals(entry.Application, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{title} ({entry.Application})";
                }
                return title.Length > 0 ? title : entry.Application ?? string.Empty;
            case ActivityEventType.SpecialKey: return entry.Key ?? string.Empty;
            case ActivityEventType.Shortcut: return entry.Shortcut ?? string.Empty;
            case ActivityEventType.TypedText:
                string typedWindow = entry.WindowTitle ?? entry.Application ?? string.Empty;
                return typedWindow.Length > 0
                    ? $"{typedWindow}: {entry.Text}"
                    : entry.Text ?? string.Empty;
            case ActivityEventType.ScreenshotSaved: return entry.FileName ?? string.Empty;
            default: return string.Empty;
        }
    }

    private void RefreshActivityTimeline()
    {
        if (ActivityTimelineList is null) return;

        DateTimeOffset cutoff = DateTimeOffset.UtcNow - ActivityListWindow;
        IReadOnlyList<ActivityLogEntry> recent = ActivitySvc.GetRecentEntries();
        var rows = new List<ActivityLogRow>();
        DateTime lastDate = DateTime.MinValue;

        var inWindow = recent
            .Where(x => x.TimestampUtc >= cutoff)
            .OrderByDescending(x => x.TimestampUtc)
            .Where(EntryMatchesFilter)
            .ToList();

        foreach (var entry in inWindow.Take(MaxTimelineRows))
        {
            var local = entry.TimestampUtc.ToLocalTime();
            string header = local.ToString("d MMMM yyyy", CultureInfo.CurrentCulture);

            rows.Add(new ActivityLogRow
            {
                DateHeader = header,
                ShowDateHeader = local.Date != lastDate,
                TimeText = local.ToString("HH:mm:ss"),
                TypeText = DescribeKind(entry),
                DescriptionText = DescribeEntry(entry),
                Entry = entry
            });

            lastDate = local.Date;
        }

        ActivityTimelineList.ItemsSource = rows;
        ActivityTimelineEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (ActivityTimelineHintText is not null)
        {
            string path = ActivitySvc.Store.ReadableLogFilePath(DateTimeOffset.Now);
            ActivityTimelineHintText.Text = inWindow.Count > MaxTimelineRows
                ? $"Showing the newest {MaxTimelineRows} entries from the last 24 hours. All entries are in the log file: {path}"
                : $"Showing the last 24 hours only, so the list stays fast. Older entries are in the log file: {path}";
        }
    }

    private void RefreshActivityScreenshots()
    {
        if (ActivityScreenshotsList is null) return;

        DateTime cutoff = DateTime.Now - ActivityListWindow;
        var shots = ActivitySvc.Store.GetScreenshotsSince(cutoff);
        var items = new List<ActivityLogScreenshotItem>();

        foreach (var shot in shots.Take(MaxScreenshotTiles))
        {
            BitmapImage? thumb = null;
            try
            {
                thumb = new BitmapImage(new Uri(shot.FullPath)) { DecodePixelWidth = 160 };
            }
            catch
            {
                // A missing or unreadable image still appears with its name.
            }

            items.Add(new ActivityLogScreenshotItem
            {
                FileName = shot.FileName,
                FullPath = shot.FullPath,
                TimeText = shot.CapturedLocal.ToString("yyyy-MM-dd HH:mm:ss"),
                Thumbnail = thumb
            });
        }

        ActivityScreenshotsList.ItemsSource = items;
        if (ActivityDeleteSelectedScreenshotsButton is not null) ActivityDeleteSelectedScreenshotsButton.IsEnabled = false;
        ActivityScreenshotsEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (ActivityScreenshotsHintText is not null)
        {
            string folder = ActivitySvc.Store.ScreenshotsDirectory;
            ActivityScreenshotsHintText.Text = shots.Count > MaxScreenshotTiles
                ? $"Showing the newest {MaxScreenshotTiles} screenshots from the last 24 hours. {shots.Count - MaxScreenshotTiles} more are in the screenshots folder: {folder}"
                : $"Showing screenshots from the last 24 hours only. Older screenshots are in the screenshots folder: {folder}";
        }
    }

    private void ActivityFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        RefreshActivityTimeline();
    }

    private void ActivitySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshActivityTimeline();
    }

    // ------------------------------------------------------------------ row and gallery actions

    private async void ActivityEntryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ActivityLogRow row || row.Entry is null)
            return;

        await ActivitySvc.Store.DeleteEntryAsync(row.Entry);
        RefreshActivityTimeline();
    }

    private async void ActivityScreenshotPreview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ActivityLogScreenshotItem item)
            return;

        await ShowScreenshotPreviewAsync(item.FullPath, item.FileName);
    }

    private async Task ShowScreenshotPreviewAsync(string fullPath, string fileName)
    {
        BitmapImage? image = null;
        try
        {
            image = new BitmapImage(new Uri(fullPath));
        }
        catch
        {
            ActivityLogMessageText.Text = "This screenshot could not be opened.";
            return;
        }

        var dialog = new ContentDialog
        {
            Title = fileName,
            Content = new Image
            {
                Source = image,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                MaxWidth = 800,
                MaxHeight = 500
            },
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        await dialog.ShowAsync();
    }

    /// <summary>Opens the image of a screenshot entry directly from the timeline (log.md section 6.2).</summary>
    private async void ActivityEntryPreview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ActivityLogRow row ||
            row.Entry?.FileName is not { Length: > 0 } name)
            return;

        var shot = ActivitySvc.Store.GetScreenshots()
            .FirstOrDefault(s => s.FileName.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (shot is null)
        {
            ActivityLogMessageText.Text = "That screenshot is no longer in the log folder.";
            return;
        }

        await ShowScreenshotPreviewAsync(shot.FullPath, shot.FileName);
    }

    private async void ActivityScreenshotDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ActivityLogScreenshotItem item)
            return;

        await ActivitySvc.Store.DeleteScreenshotAsync(item.FileName);
        ActivityLogMessageText.Text = $"Screenshot deleted: {item.FileName}";
        RefreshActivityLogUi();
    }

    private async Task<bool> ConfirmActivityAsync(string title, string message, string primaryText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void ActivityClearLogs_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmActivityAsync(
                "Clear local logs?",
                "This deletes the activity timeline files and the readable log files on this PC. Screenshots stay. Any file you already exported is not touched.",
                "Clear logs"))
            return;

        await ActivitySvc.Store.ClearActivityAsync();
        ActivityLogMessageText.Text = "Local activity logs cleared.";
        RefreshActivityLogUi();
    }

    private async void ActivityClearScreenshots_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmActivityAsync(
                "Clear screenshots?",
                "This deletes every screenshot saved in the log folder on this PC. Activity entries stay. Any file you already exported is not touched.",
                "Clear screenshots"))
            return;

        await ActivitySvc.Store.ClearScreenshotsAsync();
        ActivityLogMessageText.Text = "Local screenshots cleared.";
        RefreshActivityLogUi();
    }

    private async void ActivityExport_Click(object sender, RoutedEventArgs e)
    {
        var entries = ActivitySvc.GetRecentEntries()
            .OrderByDescending(x => x.TimestampUtc)
            .Where(EntryMatchesFilter)
            .ToList();

        if (entries.Count == 0)
        {
            ActivityLogMessageText.Text = "Nothing to export with the current filters.";
            return;
        }

        string suggested = $"activity-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
        string? path = NativeFileDialog.Save(
            "Export activity logs",
            "Readable text (grouped by app window)|*.txt|JSON Lines file|*.jsonl|All files|*.*",
            "txt",
            suggested);

        if (string.IsNullOrEmpty(path))
        {
            ActivityLogMessageText.Text = "Export cancelled.";
            return;
        }

        // .txt or .md gives the readable format (Active Window blocks); .jsonl keeps raw entries.
        bool jsonl = path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        string? saved = jsonl
            ? await ActivitySvc.Store.ExportToAsync(path, entries)
            : await ActivitySvc.Store.ExportReadableToAsync(path, entries);
        ActivityLogMessageText.Text = saved is null
            ? "Export failed. Check that you can write to that folder."
            : $"Exported {entries.Count} entries to {saved}";
    }

    // ------------------------------------------------------------------ multi-select delete

    private void ActivityScreenshots_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActivityDeleteSelectedScreenshotsButton is null) return;
        ActivityDeleteSelectedScreenshotsButton.IsEnabled = ActivityScreenshotsList.SelectedItems.Count > 0;
    }

    private async void ActivityDeleteSelectedScreenshots_Click(object sender, RoutedEventArgs e)
    {
        var selected = ActivityScreenshotsList.SelectedItems.OfType<ActivityLogScreenshotItem>().ToList();
        if (selected.Count == 0) return;

        string noun = selected.Count == 1 ? "screenshot" : "screenshots";
        if (!await ConfirmActivityAsync(
                $"Delete {selected.Count} selected {noun}?",
                "This deletes the selected files from the log folder on this PC. Activity entries stay. Any file you already exported is not touched.",
                "Delete"))
            return;

        int removed = 0;
        foreach (var item in selected)
        {
            if (await ActivitySvc.Store.DeleteScreenshotAsync(item.FileName)) removed++;
        }

        ActivityLogMessageText.Text = $"Deleted {removed} {noun}.";
        RefreshActivityLogUi();
    }

    private void ActivityOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = ActivitySvc.Store.RootDirectory;
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ActivityLogMessageText.Text = "Could not open the log folder: " + ex.Message;
        }
    }

    private void ActivityOpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = ActivitySvc.Store.ScreenshotsDirectory;
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ActivityLogMessageText.Text = "Could not open the screenshots folder: " + ex.Message;
        }
    }

    private void ActivityOpenReadableLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var store = ActivitySvc.Store;
            string today = store.ReadableLogFilePath(DateTimeOffset.Now);

            if (File.Exists(today))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(today)
                {
                    UseShellExecute = true
                });
                return;
            }

            Directory.CreateDirectory(store.ActivityDirectory);
            ActivityLogMessageText.Text = $"No log file for today yet. Start logging and type something: {today}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{store.ActivityDirectory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ActivityLogMessageText.Text = "Could not open the log file: " + ex.Message;
        }
    }

    private async void ActivityCleanupNow_Click(object sender, RoutedEventArgs e)
    {
        int removed = await ActivitySvc.RunCleanupAsync();
        ActivityLogMessageText.Text = removed == 0
            ? "Nothing is older than the retention period."
            : $"Removed {removed} old file{(removed == 1 ? "" : "s")} outside the retention period.";
        RefreshActivityLogUi();
    }
}
