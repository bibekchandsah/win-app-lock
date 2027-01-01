using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AppLock.Models.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Minimal Win32 window-reparenting engine used by the Tab Groups Milestone 1 spike.
/// Records original parent, styles, and placement before calling SetParent so every window
/// can be restored cleanly on ungroup or panic restore.
/// </summary>
public sealed class WindowReparentingService
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int GWLP_HWNDPARENT = -8;

    public const long WS_CAPTION = 0x00C00000L;
    public const long WS_THICKFRAME = 0x00040000L;
    public const long WS_BORDER = 0x00800000L;
    public const long WS_DLGFRAME = 0x00400000L;
    public const long WS_CHILD = 0x40000000L;
    public const long WS_POPUP = 0x80000000L;
    public const long WS_VISIBLE = 0x10000000L;
    public const long WS_MINIMIZEBOX = 0x00020000L;
    public const long WS_MAXIMIZEBOX = 0x00010000L;
    public const long WS_SYSMENU = 0x00080000L;
    public const long WS_MAXIMIZE = 0x01000000L;
    public const long WS_MINIMIZE = 0x20000000L;
    public const long WS_EX_WINDOWEDGE = 0x00000100L;
    public const long WS_EX_CLIENTEDGE = 0x00000200L;

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);

    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;

    private const int SECURITY_MANDATORY_LOW_RID = 0x1000;
    private const int SECURITY_MANDATORY_MEDIUM_RID = 0x2000;
    private const int SECURITY_MANDATORY_HIGH_RID = 0x3000;
    private const int SECURITY_MANDATORY_SYSTEM_RID = 0x4000;

    public const string UwpFrameClassName = "ApplicationFrameWindow";

    public static bool IsUwpFrameClass(string? className) =>
        string.Equals(className, UwpFrameClassName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the real app process name for a window. UWP frames are owned by
    /// ApplicationFrameHost; the real app runs in the CoreWindow child process.
    /// </summary>
    public static string ResolveWindowProcessName(IntPtr hWnd, out int processId)
    {
        GetWindowThreadProcessId(hWnd, out uint ownerPid);
        processId = (int)ownerPid;
        string className = GetWindowClassName(hWnd);
        if (IsUwpFrameClass(className))
        {
            IntPtr core = FindUwpCoreWindow(hWnd);
            if (core != IntPtr.Zero)
            {
                GetWindowThreadProcessId(core, out uint appPid);
                string? appName = GetProcessNameById((int)appPid);
                if (!string.IsNullOrWhiteSpace(appName)) return appName!;
            }
        }
        return GetProcessNameById(processId) ?? string.Empty;
    }

    private static string? GetProcessNameById(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves an icon for a UWP ApplicationFrameWindow. UWP frames usually expose no
    /// window icon, so use the real app's shell icon (AUMID), then its exe icon.
    /// </summary>
    public static IntPtr ResolveUwpIcon(IntPtr frameHwnd, bool small, out bool owned)
    {
        owned = false;
        if (frameHwnd == IntPtr.Zero || !IsWindow(frameHwnd)) return IntPtr.Zero;
        if (!IsUwpFrameClass(GetWindowClassName(frameHwnd))) return IntPtr.Zero;

        IntPtr core = FindUwpCoreWindow(frameHwnd);
        uint appPid = 0;
        if (core != IntPtr.Zero) GetWindowThreadProcessId(core, out appPid);
        if (appPid == 0) GetWindowThreadProcessId(frameHwnd, out appPid);

        // The shell icon of the app entry is the real UWP tile icon.
        string aumid = GetApplicationUserModelIdForProcess((int)appPid);
        if (!string.IsNullOrEmpty(aumid))
        {
            IntPtr shellIcon = GetShellIconForAumid(aumid, !small, out owned);
            if (shellIcon != IntPtr.Zero) return shellIcon;
        }

        // Fall back to the icon resource in the real app executable.
        string? exePath = GetProcessImagePath((int)appPid);
        if (!string.IsNullOrEmpty(exePath))
        {
            IntPtr exeIcon = ExtractIconFromFile(exePath!, small, out owned);
            if (exeIcon != IntPtr.Zero) return exeIcon;
        }

        // Last fallback: an icon exposed by the CoreWindow child itself.
        if (core != IntPtr.Zero)
        {
            IntPtr icon = IntPtr.Zero;
            SendMessageTimeoutW(core, 0x007F /* WM_GETICON */, new IntPtr(0), IntPtr.Zero, 0x0002, 50, out icon);
            if (icon == IntPtr.Zero)
                SendMessageTimeoutW(core, 0x007F, new IntPtr(1), IntPtr.Zero, 0x0002, 50, out icon);
            if (icon != IntPtr.Zero) return icon;
        }

        return IntPtr.Zero;
    }

    private static string GetApplicationUserModelIdForProcess(int pid)
    {
        if (pid <= 0) return string.Empty;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return string.Empty;
        try
        {
            uint length = 256;
            var sb = new StringBuilder((int)length);
            if (GetApplicationUserModelId(hProc, ref length, sb) != 0 || sb.Length == 0) return string.Empty;
            return sb.ToString();
        }
        catch { return string.Empty; }
        finally { CloseHandle(hProc); }
    }

    private static string? GetProcessImagePath(int pid)
    {
        if (pid <= 0) return null;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(hProc, 0, sb, ref size)) return sb.ToString();
            return null;
        }
        catch { return null; }
        finally { CloseHandle(hProc); }
    }

    private static IntPtr GetShellIconForAumid(string aumid, bool large, out bool owned)
    {
        owned = false;
        string target = "shell:AppsFolder\\" + aumid;
        if (SHParseDisplayName(target, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            var info = new SHFILEINFO { szDisplayName = string.Empty, szTypeName = string.Empty };
            uint flags = 0x000000100 /* SHGFI_ICON */ | 0x000000008 /* SHGFI_PIDL */ |
                (large ? 0x000000000u /* SHGFI_LARGEICON */ : 0x000000001u /* SHGFI_SMALLICON */);
            IntPtr res = SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (res != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                owned = true;
                return info.hIcon;
            }
            return IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static IntPtr ExtractIconFromFile(string path, bool small, out bool owned)
    {
        owned = false;
        try
        {
            if (!System.IO.File.Exists(path)) return IntPtr.Zero;
            IntPtr[] smallArr = new IntPtr[1];
            IntPtr[] largeArr = new IntPtr[1];
            if (ExtractIconExW(path, 0, largeArr, smallArr, 1) == 0) return IntPtr.Zero;
            IntPtr chosen;
            IntPtr other;
            if (small)
            {
                chosen = smallArr[0] != IntPtr.Zero ? smallArr[0] : largeArr[0];
                other = smallArr[0] != IntPtr.Zero ? largeArr[0] : IntPtr.Zero;
            }
            else
            {
                chosen = largeArr[0] != IntPtr.Zero ? largeArr[0] : smallArr[0];
                other = largeArr[0] != IntPtr.Zero ? smallArr[0] : IntPtr.Zero;
            }
            if (other != IntPtr.Zero && other != chosen) DestroyIcon(other);
            if (chosen != IntPtr.Zero) owned = true;
            return chosen;
        }
        catch { return IntPtr.Zero; }
    }

    private static IntPtr FindUwpCoreWindow(IntPtr frameHwnd)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(frameHwnd, (child, _) =>
        {
            if (string.Equals(GetWindowClassName(child), "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            {
                found = child;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public List<CandidateWindowInfo> EnumerateCandidateWindows()
    {
        var results = new List<CandidateWindowInfo>();
        int currentPid = Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return true;

            int len = GetWindowTextLengthW(hWnd);
            if (len <= 0) return true;

            string title = GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string className = GetWindowClassName(hWnd);
            // Skip shell surfaces and Tab Groups' own host/menu/tooltip windows.
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return true;
            if (className.StartsWith("AppLock_TabGroups_", StringComparison.OrdinalIgnoreCase))
                return true;
            // Skip dropdowns, menus and other popup windows.
            if (IsTransientPopupWindow(hWnd, className, title))
                return true;
            // For our own process, skip floating helper overlays like Window Island;
            // let the main AppLock window be governed by TabGroupRulesEngine (block/allow list).
            if (pid == currentPid && string.Equals(title, "Window Island", StringComparison.OrdinalIgnoreCase))
                return true;

            string procName = ResolveWindowProcessName(hWnd, out int _appPid);
            if (string.IsNullOrWhiteSpace(procName)) procName = "Unknown";

            string integrity = GetProcessIntegrityLabel((int)pid, out int rid);
            bool isElevated = rid >= SECURITY_MANDATORY_HIGH_RID;
            bool isUwpFrame = IsUwpFrameClass(className);

            results.Add(new CandidateWindowInfo
            {
                Handle = hWnd,
                ProcessId = (int)pid,
                ProcessName = procName,
                Title = title,
                ClassName = className,
                IntegrityLabel = integrity,
                IsElevated = isElevated,
                IsUwpFrame = isUwpFrame
            });
            return true;
        }, IntPtr.Zero);

        results.Sort((a, b) => string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    /// <summary>
    /// Returns true for dropdowns, combo popups, flyouts and other owned popup
    /// windows. These must never appear in pickers or the hover tab strip.
    /// </summary>
    public static bool IsTransientPopupWindow(IntPtr hWnd, string? className = null, string? title = null)
    {
        className ??= GetWindowClassName(hWnd);
        title ??= GetWindowTitle(hWnd);
        if (className.Contains("popup", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("dropdown", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("combobox", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("flyout", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("tooltip", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("menu", StringComparison.OrdinalIgnoreCase))
            return true;
        if (title.Equals("PopupHost", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("DropDown", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("ComboBox", StringComparison.OrdinalIgnoreCase))
            return true;
        long style = GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64();
        long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
        bool isPopupFrame = (style & 0x80000000L) != 0;
        if (isPopupFrame && GetWindow(hWnd, 4 /* GW_OWNER */) != IntPtr.Zero)
            return true;
        if (isPopupFrame && (exStyle & 0x00000080L) != 0) // WS_EX_TOOLWINDOW
            return true;
        return false;
    }

    public static bool IsCurrentProcessElevated()
    {
        GetProcessIntegrityLabel(Environment.ProcessId, out int rid);
        return rid >= SECURITY_MANDATORY_HIGH_RID;
    }

    public static string GetProcessIntegrityLabel(int pid, out int rid)
    {
        rid = -1;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return "Restricted/Unknown";

        IntPtr hToken = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(hProc, TOKEN_QUERY, out hToken))
                return "Unknown";

            GetTokenInformation(hToken, TokenIntegrityLevel, IntPtr.Zero, 0, out uint needed);
            if (needed == 0) return "Unknown";

            buffer = Marshal.AllocHGlobal((int)needed);
            if (!GetTokenInformation(hToken, TokenIntegrityLevel, buffer, needed, out _))
                return "Unknown";

            IntPtr sidPtr = Marshal.ReadIntPtr(buffer);
            IntPtr countPtr = GetSidSubAuthorityCount(sidPtr);
            byte count = Marshal.ReadByte(countPtr);
            if (count == 0) return "Unknown";

            IntPtr ridPtr = GetSidSubAuthority(sidPtr, (uint)(count - 1));
            rid = Marshal.ReadInt32(ridPtr);

            if (rid >= SECURITY_MANDATORY_SYSTEM_RID) return "System";
            if (rid >= SECURITY_MANDATORY_HIGH_RID) return "High (Elevated)";
            if (rid >= SECURITY_MANDATORY_MEDIUM_RID) return "Medium";
            if (rid >= SECURITY_MANDATORY_LOW_RID) return "Low";
            return $"RID 0x{rid:X}";
        }
        catch
        {
            return "Unknown";
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
            CloseHandle(hProc);
        }
    }

    public ReparentedWindowSnapshot CaptureSnapshot(IntPtr hWnd, TabPlacement placement)
    {
        GetWindowThreadProcessId(hWnd, out uint pid);
        string procName = ResolveWindowProcessName(hWnd, out _);
        if (string.IsNullOrWhiteSpace(procName)) procName = "Unknown";

        var wp = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(hWnd, ref wp);

        return new ReparentedWindowSnapshot
        {
            Handle = hWnd.ToInt64(),
            OriginalParentHandle = GetParent(hWnd).ToInt64(),
            OriginalStyle = GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64(),
            OriginalExStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64(),
            OriginalLeft = wp.rcNormalPosition.Left,
            OriginalTop = wp.rcNormalPosition.Top,
            OriginalRight = wp.rcNormalPosition.Right,
            OriginalBottom = wp.rcNormalPosition.Bottom,
            OriginalShowCmd = (int)wp.showCmd,
            ProcessId = (int)pid,
            ProcessName = procName,
            WindowTitle = GetWindowTitle(hWnd),
            ClassName = GetWindowClassName(hWnd),
            Placement = placement,
            CapturedAtUtc = DateTime.UtcNow
        };
    }

    public ReparentOperationResult ReparentIntoHost(
        IntPtr childHwnd,
        IntPtr hostHwnd,
        TabPlacement placement,
        int contentLeft,
        int contentTop,
        int contentWidth,
        int contentHeight)
    {
        if (childHwnd == IntPtr.Zero || !IsWindow(childHwnd))
            return new ReparentOperationResult { Succeeded = false, Message = "Target window handle is invalid or already closed." };

        if (hostHwnd == IntPtr.Zero || !IsWindow(hostHwnd))
            return new ReparentOperationResult { Succeeded = false, Message = "Host window handle is invalid." };

        GetWindowThreadProcessId(childHwnd, out uint childPid);
        string childIntegrity = GetProcessIntegrityLabel((int)childPid, out int childRid);
        string hostIntegrity = GetProcessIntegrityLabel(Environment.ProcessId, out int hostRid);

        // UIPI integrity check — report clearly rather than silently failing or crashing.
        if (childRid >= 0 && hostRid >= 0 && childRid > hostRid)
        {
            return new ReparentOperationResult
            {
                Succeeded = false,
                LastWin32Error = 5, // ERROR_ACCESS_DENIED
                Message = $"Blocked by UIPI: target integrity is {childIntegrity}, AppLock is {hostIntegrity}."
            };
        }

        string className = GetWindowClassName(childHwnd);
        var snapshot = CaptureSnapshot(childHwnd, placement);

        // Restore minimized/maximized windows before reparenting so coordinates are sane.
        if (IsIconic(childHwnd) || IsZoomed(childHwnd))
            ShowWindow(childHwnd, SW_RESTORE);

        // Office (Word/Excel/PowerPoint) does not relayout its ribbon/worksheet when it is
        // reparented as a WS_CHILD. UWP frames (ApplicationFrameHost) also render and
        // activate best as top-level windows. Dock them as owned top-level windows instead,
        // sitting exactly over the host content area below the tab strip.
        if (IsOfficeWindowClass(className) || IsUwpFrameClass(className))
            return ReparentAsOverlay(childHwnd, hostHwnd, snapshot, className);

        if (placement == TabPlacement.Integrated)
        {
            long newStyle = snapshot.OriginalStyle;
            newStyle &= ~(WS_CAPTION | WS_POPUP | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_MAXIMIZE | WS_MINIMIZE);
            newStyle |= WS_CHILD;
            SetLastError(0);
            SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(newStyle));
        }
        else
        {
            // "Place tabs above" keeps the child's native title bar intact,
            // but removes outer resize frame/rounded border so it fills the host edge-to-edge.
            // Max/minimize flags must go, otherwise a formerly maximized window (Office apps
            // open maximized by default) stays larger than the host content area and is clipped.
            long newStyle = snapshot.OriginalStyle & ~(WS_POPUP | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_MAXIMIZE | WS_MINIMIZE);
            newStyle |= WS_CHILD;
            SetLastError(0);
            SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(newStyle));
        }

        long newExStyle = snapshot.OriginalExStyle & ~(WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE);
        SetWindowLongPtr(childHwnd, GWL_EXSTYLE, new IntPtr(newExStyle));

        // Disable Win11 DWM rounded corners & colored outer border on the hosted child.
        TrySetDwmSquareBorderless(childHwnd, squareBorderless: true);

        SetLastError(0);
        IntPtr prevParent = SetParent(childHwnd, hostHwnd);
        int setParentErr = Marshal.GetLastWin32Error();
        IntPtr actualParent = GetParent(childHwnd);

        if (actualParent != hostHwnd)
        {
            // Roll back style immediately if SetParent did not take effect.
            SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(snapshot.OriginalStyle));
            SetWindowLongPtr(childHwnd, GWL_EXSTYLE, new IntPtr(snapshot.OriginalExStyle));
            TrySetDwmSquareBorderless(childHwnd, squareBorderless: false);
            return new ReparentOperationResult
            {
                Succeeded = false,
                LastWin32Error = setParentErr,
                Message = $"SetParent failed for {snapshot.ProcessName} ({className}). GetLastError={setParentErr}, actualParent=0x{actualParent.ToInt64():X}, prevParent=0x{prevParent.ToInt64():X}."
            };
        }

        EnableWindow(childHwnd, true);
        bool moved = SetWindowPos(
            childHwnd,
            IntPtr.Zero,
            contentLeft,
            contentTop,
            Math.Max(100, contentWidth),
            Math.Max(80, contentHeight),
            SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        return new ReparentOperationResult
        {
            Succeeded = true,
            LastWin32Error = setParentErr,
            Snapshot = snapshot,
            Message = $"Reparented {snapshot.ProcessName} ({className}) in {placement} mode. SetWindowPos={moved}."
        };
    }

    public static bool IsOfficeWindowClass(string className) =>
        className is "XLMAIN" or "OpusApp" or "PPTFrameClass";

    public static bool IsNativeTabbedWindowClass(string className) =>
        className is "CabinetWClass" or "Notepad";

    private ReparentOperationResult ReparentAsOverlay(
        IntPtr childHwnd,
        IntPtr hostHwnd,
        ReparentedWindowSnapshot snapshot,
        string className)
    {
        snapshot.IsOverlay = true;

        // UWP frames draw a DWM title bar that ignores the sidebar cut-out region
        // and shows as a black strip over the tab sidebar. Remove the frame styles
        // so the UWP app fills the content area below the tab strip.
        if (IsUwpFrameClass(className))
        {
            long uwpStyle = snapshot.OriginalStyle;
            uwpStyle &= ~(WS_CAPTION | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME |
                WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_MAXIMIZE | WS_MINIMIZE);
            uwpStyle |= WS_POPUP;
            SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(uwpStyle));
            TrySetDwmSquareBorderless(childHwnd, true);
            SetWindowPos(childHwnd, IntPtr.Zero, 0, 0, 0, 0,
                0x0002 /* SWP_NOMOVE */ | 0x0001 /* SWP_NOSIZE */ | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        // Keep the window top-level and all of its frame styles intact; make the host its owner
        // so it stays above the host window and minimizes with it.
        SetLastError(0);
        SetWindowLongPtr(childHwnd, GWLP_HWNDPARENT, hostHwnd);
        EnableWindow(childHwnd, true);
        ShowWindow(childHwnd, SW_SHOW);

        return new ReparentOperationResult
        {
            Succeeded = true,
            LastWin32Error = 0,
            Snapshot = snapshot,
            Message = $"Docked {snapshot.ProcessName} ({className}) as an owned window above the host (overlay mode)."
        };
    }

    public bool RestoreWindow(ReparentedWindowSnapshot snapshot)
    {
        IntPtr hWnd = new(snapshot.Handle);
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return true; // Window was already closed externally; nothing left to strand.

        IntPtr targetParent = new(snapshot.OriginalParentHandle);
        if (snapshot.IsOverlay)
        {
            // Overlay tabs stayed top-level and were owned by the host. Release that ownership.
            SetWindowLongPtr(hWnd, GWLP_HWNDPARENT, targetParent);
        }
        else
        {
            SetParent(hWnd, targetParent);
        }

        SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr(snapshot.OriginalStyle));
        SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(snapshot.OriginalExStyle));
        SetWindowRgn(hWnd, IntPtr.Zero, true);
        TrySetDwmSquareBorderless(hWnd, squareBorderless: false);

        int width = Math.Max(200, snapshot.OriginalRight - snapshot.OriginalLeft);
        int height = Math.Max(150, snapshot.OriginalBottom - snapshot.OriginalTop);

        SetWindowPos(
            hWnd,
            IntPtr.Zero,
            snapshot.OriginalLeft,
            snapshot.OriginalTop,
            width,
            height,
            SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        if (snapshot.OriginalShowCmd == 3) // SW_SHOWMAXIMIZED
            ShowWindow(hWnd, 3);
        else
            ShowWindow(hWnd, SW_SHOW);

        // Force modern WinUI 3 / XAML / Chromium / Explorer windows to re-measure
        // their native title bar and client surface (same effect as adding a new tab).
        if (snapshot.OriginalShowCmd != 3 && !snapshot.IsOverlay)
        {
            SetWindowPos(hWnd, IntPtr.Zero, snapshot.OriginalLeft, snapshot.OriginalTop, width + 1, height,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            SetWindowPos(hWnd, IntPtr.Zero, snapshot.OriginalLeft, snapshot.OriginalTop, width, height,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        RedrawWindow(hWnd, IntPtr.Zero, IntPtr.Zero,
            0x0400 /* RDW_FRAME */ | 0x0001 /* RDW_INVALIDATE */ | 0x0004 /* RDW_ERASE */ |
            0x0080 /* RDW_ALLCHILDREN */ | 0x0100 /* RDW_UPDATENOW */);

        return GetParent(hWnd) == targetParent;
    }

    /// <summary>
    /// Describes a rounded area in host client coordinates that a hosted window
    /// must not paint in. The host draws the hovered unpinned sidebar there.
    /// </summary>
    public readonly struct RoundedWindowCutout
    {
        public RoundedWindowCutout(int left, int top, int right, int bottom, int radius, bool roundRight)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
            Radius = radius;
            RoundRight = roundRight;
        }

        public int Left { get; }
        public int Top { get; }
        public int Right { get; }
        public int Bottom { get; }
        public int Radius { get; }
        public bool RoundRight { get; }
    }

    public static void PositionChildInHost(
        IntPtr childHwnd,
        int left,
        int top,
        int width,
        int height,
        bool visible,
        int cropTop = 0,
        RoundedWindowCutout? cutout = null)
    {
        if (childHwnd == IntPtr.Zero || !IsWindow(childHwnd)) return;
        ShowWindow(childHwnd, visible ? SW_SHOW : 0);
        if (visible)
        {
            int crop = Math.Max(0, cropTop);
            int w = Math.Max(100, width);
            int h = Math.Max(80, height);
            int windowH = h + crop;
            if (crop > 0 || cutout.HasValue)
            {
                // Start with the full window area, minus the native tab row crop,
                // then remove the rounded sidebar overlay area so the host sidebar
                // is visible above the child and the child does not resize.
                IntPtr rgn = CreateRectRgn(0, crop, w, windowH);
                if (rgn != IntPtr.Zero && cutout is { } c)
                {
                    IntPtr cutRgn = CreateRoundedCutoutRegion(c, -left, -(top - crop), w, windowH);
                    if (cutRgn != IntPtr.Zero)
                    {
                        CombineRgn(rgn, rgn, cutRgn, RGN_DIFF);
                        DeleteObject(cutRgn);
                    }
                }
                if (rgn != IntPtr.Zero)
                {
                    if (SetWindowRgn(childHwnd, rgn, true) == 0)
                        DeleteObject(rgn);
                }
            }
            else
            {
                SetWindowRgn(childHwnd, IntPtr.Zero, true);
            }
            SetWindowPos(
                childHwnd,
                IntPtr.Zero,
                left,
                top - crop,
                w,
                windowH,
                SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }

    private const int RGN_OR = 2;
    private const int RGN_DIFF = 4;

    private static IntPtr CreateRoundedCutoutRegion(RoundedWindowCutout c, int offsetX, int offsetY, int windowW, int windowH)
    {
        int left = c.Left + offsetX;
        int top = c.Top + offsetY;
        int right = c.Right + offsetX;
        int bottom = c.Bottom + offsetY;
        // Clip the cutout to the window area so the region stays small.
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        right = Math.Min(windowW, right);
        bottom = Math.Min(windowH, bottom);
        if (right <= left || bottom <= top) return IntPtr.Zero;
        int radius = Math.Min(c.Radius, Math.Min(right - left, bottom - top) / 2);
        if (radius <= 0)
            return CreateRectRgn(left, top, right, bottom);
        IntPtr rgn = CreateRoundRectRgn(left, top, right, bottom, radius * 2, radius * 2);
        if (rgn == IntPtr.Zero) return IntPtr.Zero;
        // Square the corners on the host-frame side; keep the content side rounded.
        IntPtr strip = c.RoundRight
            ? CreateRectRgn(left, top, left + radius, bottom)
            : CreateRectRgn(right - radius, top, right, bottom);
        if (strip != IntPtr.Zero)
        {
            CombineRgn(rgn, rgn, strip, RGN_OR);
            DeleteObject(strip);
        }
        return rgn;
    }

    /// <summary>
    /// Re-applies the child window style for a placement change (Above vs Integrated)
    /// without restoring or recreating the hosted window.
    /// </summary>
    public static void ApplyPlacementStyle(IntPtr childHwnd, ReparentedWindowSnapshot snapshot, TabPlacement placement)
    {
        if (childHwnd == IntPtr.Zero || !IsWindow(childHwnd) || snapshot.IsOverlay) return;
        long newStyle = snapshot.OriginalStyle;
        if (placement == TabPlacement.Integrated)
        {
            newStyle &= ~(WS_CAPTION | WS_POPUP | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_MAXIMIZE | WS_MINIMIZE);
            newStyle |= WS_CHILD;
        }
        else
        {
            newStyle &= ~(WS_POPUP | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_MAXIMIZE | WS_MINIMIZE);
            newStyle |= WS_CHILD;
        }
        SetLastError(0);
        SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(newStyle));
        SetWindowPos(childHwnd, IntPtr.Zero, 0, 0, 0, 0,
            0x0002 | 0x0001 | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Positions a top-level overlay tab (Office) over the host content area in screen coordinates.
    /// </summary>
    public static void PositionOverlayInHost(
        IntPtr childHwnd,
        IntPtr hostHwnd,
        int left,
        int top,
        int width,
        int height,
        bool visible,
        RoundedWindowCutout? cutout = null)
    {
        if (childHwnd == IntPtr.Zero || !IsWindow(childHwnd)) return;
        if (!visible || IsIconic(hostHwnd))
        {
            ShowWindow(childHwnd, 0);
            return;
        }

        var origin = new POINT();
        ClientToScreen(hostHwnd, ref origin);
        int w = Math.Max(100, width);
        int h = Math.Max(80, height);
        if (cutout is { } c)
        {
            IntPtr rgn = CreateRectRgn(0, 0, w, h);
            if (rgn != IntPtr.Zero)
            {
                IntPtr cutRgn = CreateRoundedCutoutRegion(c, -left, -top, w, h);
                if (cutRgn != IntPtr.Zero)
                {
                    CombineRgn(rgn, rgn, cutRgn, RGN_DIFF);
                    DeleteObject(cutRgn);
                }
                if (SetWindowRgn(childHwnd, rgn, true) == 0)
                    DeleteObject(rgn);
            }
        }
        else
        {
            SetWindowRgn(childHwnd, IntPtr.Zero, true);
        }
        ShowWindow(childHwnd, 4 /* SW_SHOWNOACTIVATE */);
        SetWindowPos(
            childHwnd,
            IntPtr.Zero,
            origin.X + left,
            origin.Y + top,
            w,
            h,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static string GetWindowTitle(IntPtr hWnd)
    {
        int len = GetWindowTextLengthW(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        _ = GetWindowTextW(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        int len = GetClassNameW(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    public static bool IsWindowAlive(IntPtr hWnd) => hWnd != IntPtr.Zero && IsWindow(hWnd);

    /// <summary>
    /// Detects whether a window can safely use "Integrate into title bar" mode.
    /// Apps with custom/owner-drawn title bars (Chromium/Electron, Office, UWP) or
    /// frameless windows silently fall back to "Place tabs above" per tabgroups.md §5.1.
    /// </summary>
    public static bool CanSafelyIntegrate(IntPtr hWnd, out string reason)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
        {
            reason = "Window is no longer valid.";
            return false;
        }

        string className = GetWindowClassName(hWnd);
        if (className is "Chrome_WidgetWin_1" or "Chrome_WidgetWin_0")
        {
            reason = "Custom Chromium/Electron title bar detected — using Place tabs above.";
            return false;
        }
        if (className is "XLMAIN" or "OpusApp" or "PPTFrameClass" or "rctrl_renwnd32")
        {
            reason = "Office custom ribbon chrome detected — using Place tabs above.";
            return false;
        }
        if (IsUwpFrameClass(className))
        {
            reason = "UWP packaged frame detected — using Place tabs above.";
            return false;
        }

        long style = GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64();
        if ((style & WS_CAPTION) != WS_CAPTION)
        {
            reason = "Window has no standard caption bar — using Place tabs above.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public uint length;
        public uint flags;
        public uint showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    private static void TrySetDwmSquareBorderless(IntPtr hWnd, bool squareBorderless)
    {
        try
        {
            int corner = squareBorderless ? DWMWCP_DONOTROUND : DWMWCP_DEFAULT;
            DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int border = squareBorderless ? DWMWA_COLOR_NONE : DWMWA_COLOR_DEFAULT;
            DwmSetWindowAttribute(hWnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint applicationUserModelIdLength, StringBuilder applicationUserModelId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("kernel32.dll")]
    private static extern void SetLastError(uint dwErrCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        IntPtr TokenInformation,
        uint TokenInformationLength,
        out uint ReturnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);
}
