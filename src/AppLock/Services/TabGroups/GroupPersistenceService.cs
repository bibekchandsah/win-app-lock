using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AppLock.Models.TabGroups;
using AppLock.Views.TabGroups;

namespace AppLock.Services.TabGroups;

/// <summary>
/// Saves active Tab Group compositions (executable paths, Explorer folder paths,
/// active browser URLs, custom tab titles, orientation, and tab order) and
/// relaunches & automatically regroups them into a Tab Group window.
/// </summary>
public sealed class GroupPersistenceService
{
    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "arc"
    };

    private static readonly HashSet<string> ChromiumProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "opera", "vivaldi", "arc"
    };

    public static bool IsBrowserProcess(string procName) =>
        BrowserProcessNames.Contains(procName);

    public static bool IsExplorerProcess(string procName) =>
        procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);

    public static SavedGroup? SaveGroup(GroupHostWindow host, string name)
    {
        var members = new List<SavedGroupMember>();
        for (int i = 0; i < host.Tabs.Count; i++)
        {
            var tab = host.Tabs[i];
            string path = TryGetProcessPath(tab.ProcessId);
            if (string.IsNullOrWhiteSpace(path)) continue;

            string procName = Path.GetFileNameWithoutExtension(path);
            string target = string.Empty;
            var targetUrls = new List<string>();
            string args = string.Empty;

            if (IsExplorerWindow(procName, tab.ClassName))
            {
                var folders = TryGetExplorerFolderPaths(new IntPtr(tab.Handle));
                if (folders.Count > 0)
                {
                    targetUrls.AddRange(folders);
                    target = folders[0];
                    args = BuildExplorerArguments(folders[0]);
                }
            }
            else if (BrowserProcessNames.Contains(procName))
            {
                string? url = TryGetBrowserActiveUrl(new IntPtr(tab.Handle));
                if (!string.IsNullOrWhiteSpace(url))
                {
                    target = url;
                    targetUrls.Add(url);
                    args = BuildBrowserArguments(procName, targetUrls);
                }
            }

            members.Add(new SavedGroupMember
            {
                ProcessPath = path,
                Arguments = args,
                TargetPath = target,
                TargetUrls = targetUrls,
                CustomTitle = tab.CustomTitle ?? string.Empty,
                TabOrder = i
            });
        }

        if (members.Count == 0) return null;

        var saved = new SavedGroup
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? $"Group {DateTime.Now:HH:mm}" : name.Trim(),
            Members = members,
            Orientation = host.Orientation
        };

        var settings = ServiceContainer.Settings.TabGroups;
        settings.SavedGroups.Add(saved);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        return saved;
    }

    public static async Task<List<string>> RelaunchSavedGroupAsync(SavedGroup group)
    {
        var logs = new List<string>();
        var ordered = group.Members.OrderBy(m => m.TabOrder).ToList();
        if (ordered.Count == 0)
        {
            logs.Add("Saved group has no members.");
            return logs;
        }

        var reparenting = new WindowReparentingService();
        var claimed = new HashSet<IntPtr>();
        var launchedItems = new List<(IntPtr Handle, string? CustomTitle)>();

        foreach (var member in ordered)
        {
            if (string.IsNullOrWhiteSpace(member.ProcessPath) || !File.Exists(member.ProcessPath))
            {
                logs.Add($"Skipped missing executable: {member.ProcessPath}");
                continue;
            }

            string procName = Path.GetFileNameWithoutExtension(member.ProcessPath);
            if (IsExplorerProcess(procName))
            {
                var folders = GetEffectiveUrls(member);
                if (folders.Count > 1)
                {
                    foreach (var folder in folders)
                    {
                        var existingF = SnapshotCandidateHandles(reparenting);
                        existingF.UnionWith(claimed);
                        try
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = member.ProcessPath,
                                Arguments = BuildExplorerArguments(folder),
                                UseShellExecute = true
                            });
                            logs.Add($"Launched explorer ({folder}).");
                        }
                        catch (Exception ex)
                        {
                            logs.Add($"Failed to launch explorer ({folder}): {ex.Message}");
                            continue;
                        }
                        IntPtr fHwnd = await WaitForNewWindowAsync(reparenting, procName, existingF, timeoutMs: 8000);
                        if (fHwnd != IntPtr.Zero)
                        {
                            claimed.Add(fHwnd);
                            launchedItems.Add((fHwnd, null));
                        }
                    }
                    continue;
                }
            }

            string args = BuildLaunchArguments(member, procName);
            var existing = SnapshotCandidateHandles(reparenting);
            existing.UnionWith(claimed);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = member.ProcessPath,
                    Arguments = args,
                    UseShellExecute = true
                });

                string detail = member.TargetUrls.Count > 1
                    ? $" ({member.TargetUrls.Count} tabs)"
                    : (string.IsNullOrWhiteSpace(member.TargetPath) ? string.Empty : $" ({member.TargetPath})");
                logs.Add($"Launched {Path.GetFileName(member.ProcessPath)}{detail}.");
            }
            catch (Exception ex)
            {
                logs.Add($"Failed to launch {Path.GetFileName(member.ProcessPath)}: {ex.Message}");
                continue;
            }

            IntPtr found = await WaitForNewWindowAsync(reparenting, procName, existing, timeoutMs: 8000);
            if (found != IntPtr.Zero)
            {
                claimed.Add(found);
                launchedItems.Add((found, string.IsNullOrWhiteSpace(member.CustomTitle) ? null : member.CustomTitle));
            }
            else
            {
                logs.Add($"Could not detect new window for {procName} to attach.");
            }
        }

        if (launchedItems.Count > 0)
        {
            var (host, groupLogs) = TabGroupManager.Shared.CreateGroupFromHandles(launchedItems, group.Orientation);
            logs.AddRange(groupLogs);
            if (host != null)
                logs.Add($"Grouped {host.TabCount} window(s) into '{group.Name}'.");
        }
        else
        {
            logs.Add("No new windows could be detected to group.");
        }

        return logs;
    }

    public static List<string> GetEffectiveUrls(SavedGroupMember member)
    {
        var urls = new List<string>();
        if (member.TargetUrls != null && member.TargetUrls.Count > 0)
        {
            foreach (var u in member.TargetUrls)
            {
                var trimmed = u?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                    urls.Add(trimmed);
            }
        }
        else if (!string.IsNullOrWhiteSpace(member.TargetPath))
        {
            urls.Add(member.TargetPath.Trim());
        }
        return urls;
    }

    public static string BuildExplorerArgumentsPublic(string path) => BuildExplorerArguments(path);

    public static string BuildBrowserArgumentsPublic(string procName, IReadOnlyList<string> urls) =>
        BuildBrowserArguments(procName, urls);

    private static string BuildExplorerArguments(string path)
    {
        string trimmed = path.Trim().Trim('"');
        if (trimmed.StartsWith("::{", StringComparison.Ordinal))
            return $"/n,shell:{trimmed}";
        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return $"/n,{trimmed}";
        return $"/n,\"{trimmed}\"";
    }

    private static string BuildBrowserArguments(string procName, IReadOnlyList<string> urls)
    {
        if (urls.Count == 0) return string.Empty;
        string quoted = string.Join(" ", urls.Select(u => $"\"{u}\""));
        if (ChromiumProcessNames.Contains(procName))
            return $"--new-window {quoted}";
        if (procName.Equals("firefox", StringComparison.OrdinalIgnoreCase))
            return $"-new-window {quoted}";
        return quoted;
    }

    private static string BuildLaunchArguments(SavedGroupMember member, string procName)
    {
        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(member.TargetPath))
            return BuildExplorerArguments(member.TargetPath);

        if (BrowserProcessNames.Contains(procName))
        {
            var urls = GetEffectiveUrls(member);
            if (urls.Count > 0)
                return BuildBrowserArguments(procName, urls);
        }

        return member.Arguments ?? string.Empty;
    }

    private static HashSet<IntPtr> SnapshotCandidateHandles(WindowReparentingService reparenting)
    {
        var set = new HashSet<IntPtr>();
        try
        {
            foreach (var c in reparenting.EnumerateCandidateWindows())
                set.Add(c.Handle);
        }
        catch { }
        return set;
    }

    private static Task<IntPtr> WaitForNewWindowAsync(
        WindowReparentingService reparenting,
        string expectedProcessName,
        HashSet<IntPtr> existing,
        int timeoutMs)
    {
        return Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(180);
                try
                {
                    foreach (var c in reparenting.EnumerateCandidateWindows())
                    {
                        if (existing.Contains(c.Handle)) continue;
                        if (TabGroupManager.Shared.IsWindowGrouped(c.Handle)) continue;
                        if (c.ProcessName.Equals(expectedProcessName, StringComparison.OrdinalIgnoreCase))
                            return c.Handle;
                    }
                }
                catch { }
            }
            return IntPtr.Zero;
        });
    }

    private static bool IsExplorerWindow(string procName, string className) =>
        procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase);

    private static string TryGetProcessPath(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainModule?.FileName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Queries Shell.Application COM for all open folder paths belonging to a File Explorer HWND
    /// (captures multiple native Windows 11 Explorer tabs that share the same window handle).
    /// </summary>
    private static List<string> TryGetExplorerFolderPaths(IntPtr hWnd)
    {
        var results = new List<string>();
        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return results;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return results;
            dynamic windows = shell.Windows();
            long target = hWnd.ToInt64();
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic? win = windows.Item(i);
                    if (win == null) continue;
                    long winHwnd = Convert.ToInt64(win.HWND);
                    if (winHwnd != target) continue;

                    string? found = null;
                    string? locUrl = null;
                    try { locUrl = win.LocationURL as string; } catch { }
                    if (!string.IsNullOrWhiteSpace(locUrl) && locUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            string local = new Uri(locUrl).LocalPath;
                            if (!string.IsNullOrWhiteSpace(local))
                                found = local;
                        }
                        catch { }
                    }

                    if (string.IsNullOrWhiteSpace(found))
                    {
                        try { found = win.Document?.Folder?.Self?.Path as string; } catch { }
                    }

                    if (!string.IsNullOrWhiteSpace(found) &&
                        !results.Contains(found, StringComparer.OrdinalIgnoreCase))
                    {
                        results.Add(found);
                    }
                }
                catch { }
            }
        }
        catch { }
        return results;
    }

    /// <summary>
    /// Reads the active URL from a browser window's address bar via native IUIAutomation COM.
    /// Zero external dependencies; works with Edge, Chrome, Brave, Firefox, Vivaldi, and Opera.
    /// </summary>
    private static string? TryGetBrowserActiveUrl(IntPtr hWnd)
    {
        try
        {
            var clsid = new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"); // CUIAutomation
            Type? uiaType = Type.GetTypeFromCLSID(clsid);
            if (uiaType == null) return null;
            var uia = Activator.CreateInstance(uiaType) as IUIAutomation;
            if (uia == null) return null;

            IUIAutomationElement? root = uia.ElementFromHandle(hWnd);
            if (root == null) return null;

            // UIA_ControlTypePropertyId = 30003, UIA_EditControlTypeId = 50004
            object editControlType = 50004;
            IUIAutomationCondition? editCond = uia.CreatePropertyCondition(30003, editControlType);
            if (editCond == null) return null;

            // TreeScope_Descendants = 4
            IUIAutomationElementArray? edits = root.FindAll(4, editCond);
            if (edits == null) return null;

            int len = edits.Length;
            for (int i = 0; i < len; i++)
            {
                try
                {
                    IUIAutomationElement? el = edits.GetElement(i);
                    if (el == null) continue;
                    // UIA_ValuePatternId = 10002
                    if (el.GetCurrentPattern(10002) is not IUIAutomationValuePattern valuePattern) continue;
                    string? raw = valuePattern.CurrentValue?.Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;

                    string? normalized = NormalizeBrowserUrl(raw);
                    if (normalized != null)
                        return normalized;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    public static string? NormalizeBrowserUrl(string raw)
    {
        if (raw.Contains(' ')) return null;
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }
        // Chromium hides "https://" in the address bar (e.g. "github.com/org/repo").
        if (raw.Contains('.') && Uri.TryCreate($"https://{raw}", UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.AbsoluteUri;
        return null;
    }

    #region Minimal IUIAutomation COM interop (exact slot layout from UIAutomationClient.h)

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        // IUnknown occupies slots 0..2
        void Slot03_CompareElements();
        void Slot04_CompareRuntimeIds();
        void Slot05_GetRootElement();
        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationElement ElementFromHandle(IntPtr hwnd); // slot 6
        void Slot07_ElementFromPoint();
        void Slot08_GetFocusedElement();
        void Slot09_GetRootElementBuildCache();
        void Slot10_ElementFromHandleBuildCache();
        void Slot11_ElementFromPointBuildCache();
        void Slot12_GetFocusedElementBuildCache();
        void Slot13_CreateTreeWalker();
        void Slot14_get_ControlViewWalker();
        void Slot15_get_ContentViewWalker();
        void Slot16_get_RawViewWalker();
        void Slot17_get_RawViewCondition();
        void Slot18_get_ControlViewCondition();
        void Slot19_get_ContentViewCondition();
        void Slot20_CreateCacheRequest();
        void Slot21_CreateTrueCondition();
        void Slot22_CreateFalseCondition();
        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value); // slot 23
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        // IUnknown occupies slots 0..2
        void Slot03_SetFocus();
        void Slot04_GetRuntimeId();
        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationElement FindFirst(int scope, IUIAutomationCondition condition); // slot 5
        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition); // slot 6
        void Slot07_FindFirstBuildCache();
        void Slot08_FindAllBuildCache();
        void Slot09_BuildUpdatedCache();
        void Slot10_GetCurrentPropertyValue();
        void Slot11_GetCurrentPropertyValueEx();
        void Slot12_GetCachedPropertyValue();
        void Slot13_GetCachedPropertyValueEx();
        void Slot14_GetCurrentPatternAs();
        void Slot15_GetCachedPatternAs();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetCurrentPattern(int patternId); // slot 16
    }

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        // IUnknown occupies slots 0..2
        int Length { get; } // slot 3
        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationElement GetElement(int index); // slot 4
    }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("A94CD8B1-0844-4CD6-9D2D-640537AB39E9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        // IUnknown occupies slots 0..2
        void SetValue([MarshalAs(UnmanagedType.BStr)] string val); // slot 3
        string CurrentValue { [return: MarshalAs(UnmanagedType.BStr)] get; } // slot 4
    }

    #endregion
}
