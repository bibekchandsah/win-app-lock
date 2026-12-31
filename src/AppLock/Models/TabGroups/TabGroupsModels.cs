using System;
using System.Collections.Generic;

namespace AppLock.Models.TabGroups;

public enum TabPlacement
{
    Above,
    Integrated
}

public enum TabOrientation
{
    Horizontal,
    Vertical
}

/// <summary>
/// Captures the original Win32 state of a reparented top-level window so it can be restored exactly.
/// </summary>
public sealed class ReparentedWindowSnapshot
{
    public long Handle { get; set; }
    public long OriginalParentHandle { get; set; }
    public long OriginalStyle { get; set; }
    public long OriginalExStyle { get; set; }
    public int OriginalLeft { get; set; }
    public int OriginalTop { get; set; }
    public int OriginalRight { get; set; }
    public int OriginalBottom { get; set; }
    public int OriginalShowCmd { get; set; }
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string WindowTitle { get; set; } = string.Empty;
    public string? CustomTitle { get; set; }
    public string ClassName { get; set; } = string.Empty;
    public TabPlacement Placement { get; set; }
    /// <summary>
    /// True for Office windows docked as owned top-level windows above the host
    /// instead of being reparented with SetParent (Office does not lay out as a WS_CHILD).
    /// </summary>
    public bool IsOverlay { get; set; }
    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Lightweight descriptor for an active top-level window selectable in the Milestone 1 spike UI.
/// </summary>
public sealed class CandidateWindowInfo
{
    public IntPtr Handle { get; init; }
    public int ProcessId { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;
    public string IntegrityLabel { get; init; } = "Unknown";
    public bool IsUwpFrame { get; init; }
    public bool IsElevated { get; init; }

    public string DisplayText
    {
        get
        {
            string shortTitle = string.IsNullOrWhiteSpace(Title) ? "(Untitled)" : Title;
            if (shortTitle.Length > 48) shortTitle = shortTitle[..45] + "...";
            string tags = IsUwpFrame ? " [UWP]" : (IsElevated ? " [Elevated]" : string.Empty);
            return $"{ProcessName} — {shortTitle}{tags}";
        }
    }
}

/// <summary>
/// Result of attempting to reparent a window into a host container.
/// </summary>
public sealed class ReparentOperationResult
{
    public bool Succeeded { get; init; }
    public string Message { get; init; } = string.Empty;
    public int LastWin32Error { get; init; }
    public ReparentedWindowSnapshot? Snapshot { get; init; }
}

/// <summary>
/// Crash-safe manifest written to disk while any window is reparented by AppLock.
/// </summary>
public sealed class ActiveReparentManifest
{
    public int AppLockProcessId { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<ReparentedWindowSnapshot> Windows { get; set; } = new();
}
