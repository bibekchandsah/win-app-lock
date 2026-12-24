using System;
using System.Runtime.InteropServices;
using AppLock.Models;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace AppLock.WindowIsland.Host;

/// <summary>
/// Positions the Window Island window on the active monitor, honouring per-monitor DPI,
/// multi-monitor target rules (Primary, Cursor, Specific), top taskbar docking, and custom Y offsets.
/// </summary>
public static class WindowIslandPositioner
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    /// <summary>The display that holds the mouse cursor, or null when the cursor position cannot be read.</summary>
    public static DisplayArea? GetDisplayAreaUnderCursor()
    {
        if (!GetCursorPos(out var pt)) return null;
        return DisplayArea.GetFromPoint(new PointInt32(pt.x, pt.y), DisplayAreaFallback.Primary);
    }

    /// <summary>Finds a connected display by its DisplayArea id, or null when it is not connected.</summary>
    public static DisplayArea? FindDisplayAreaById(string? displayId)
    {
        if (string.IsNullOrEmpty(displayId)) return null;
        try
        {
            // Indexed access on purpose: enumerating DisplayArea.FindAll() throws InvalidCastException.
            var areas = DisplayArea.FindAll();
            for (int i = 0; i < areas.Count; i++)
            {
                var a = areas[i];
                if (string.Equals(a.DisplayId.Value.ToString(), displayId, StringComparison.OrdinalIgnoreCase))
                    return a;
            }
        }
        catch { }
        return null;
    }

    /// <param name="forcedDisplayId">
    /// Display id for a mirror window in "All" mode. Empty for the main island window.
    /// </param>
    public static DisplayArea GetTargetDisplayArea(AppWindow? appWindow, WindowIslandSettings settings, string? forcedDisplayId = null)
    {
        if (!string.IsNullOrEmpty(forcedDisplayId))
        {
            var forced = FindDisplayAreaById(forcedDisplayId);
            if (forced is not null) return forced;
        }

        if (string.Equals(settings.TargetMonitorMode, "Cursor", StringComparison.OrdinalIgnoreCase))
        {
            var cursorArea = GetDisplayAreaUnderCursor();
            if (cursorArea is not null) return cursorArea;
        }
        else if (string.Equals(settings.TargetMonitorMode, "All", StringComparison.OrdinalIgnoreCase))
        {
            // The main window sits on the primary display; mirror windows cover the other displays.
            try { return DisplayArea.Primary; } catch { }
        }
        else if (string.Equals(settings.TargetMonitorMode, "Specific", StringComparison.OrdinalIgnoreCase))
        {
            var specific = FindDisplayAreaById(settings.TargetMonitorDeviceName);
            if (specific is not null) return specific;
        }

        if (appWindow != null)
        {
            return DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        }
        return DisplayArea.Primary;
    }

    public static RectInt32 Compute(AppWindow? appWindow, WindowIslandSettings settings, float windowWidthDip, float windowHeightDip, double dpiScale, string? forcedDisplayId = null)
    {
        int widthPx = (int)Math.Round(windowWidthDip * dpiScale);
        int heightPx = (int)Math.Round(windowHeightDip * dpiScale);

        DisplayArea area = GetTargetDisplayArea(appWindow, settings, forcedDisplayId);

        var outer = area.OuterBounds;
        var work = area.WorkArea;

        int x = settings.Position switch
        {
            "TopLeft"  => outer.X,
            "TopRight" => outer.X + outer.Width - widthPx,
            _          => outer.X + ((outer.Width - widthPx) / 2) // TopCenter
        };

        int customXOffsetPx = (int)Math.Round(settings.XOffsetDip * dpiScale);
        x += customXOffsetPx;

        // If taskbar is docked at the top of this monitor, WorkArea.Y will be below OuterBounds.Y
        int topEdgePx = settings.UnderTopTaskbar
            ? Math.Max(outer.Y, work.Y)
            : outer.Y;

        // Capsule floats slightly below edge; notch sits flush
        int shapeOffsetPx = string.Equals(settings.Shape, "Capsule", StringComparison.OrdinalIgnoreCase)
            ? (int)Math.Round(6.0 * dpiScale)
            : 0;

        int customYOffsetPx = (int)Math.Round(settings.YOffsetDip * dpiScale);

        int y = topEdgePx + shapeOffsetPx + customYOffsetPx;

        return new RectInt32(x, y, widthPx, heightPx);
    }
}
