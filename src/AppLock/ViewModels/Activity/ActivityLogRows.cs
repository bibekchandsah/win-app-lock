using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppLock.ViewModels.Activity;

/// <summary>One timeline row on the Sync page's Activity log section.</summary>
public sealed class ActivityLogRow
{
    public string DateHeader { get; init; } = string.Empty;
    public bool ShowDateHeader { get; init; }
    public Visibility DateHeaderVisibility => ShowDateHeader ? Visibility.Visible : Visibility.Collapsed;
    public string TimeText { get; init; } = string.Empty;
    public string TypeText { get; init; } = string.Empty;
    public string DescriptionText { get; init; } = string.Empty;

    /// <summary>The backing entry, used by the row Delete and Open buttons.</summary>
    public AppLock.Services.Activity.ActivityLogEntry? Entry { get; init; }

    /// <summary>Only screenshot rows offer the Open action (log.md section 6.2).</summary>
    public Visibility ScreenshotActionVisibility =>
        Entry?.EventType == AppLock.Services.Activity.ActivityEventType.ScreenshotSaved
            ? Visibility.Visible
            : Visibility.Collapsed;
}

/// <summary>One card in the screenshot gallery.</summary>
public sealed class ActivityLogScreenshotItem
{
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string TimeText { get; init; } = string.Empty;
    public BitmapImage? Thumbnail { get; init; }
}
