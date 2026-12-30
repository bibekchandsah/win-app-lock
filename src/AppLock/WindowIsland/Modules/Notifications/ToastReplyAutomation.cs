using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace AppLock.WindowIsland.Modules.Notifications;

/// <summary>
/// Attempts to submit an inline reply directly into a matching Windows toast banner
/// or Action Center / Notification Center notification using Windows UI Automation (COM).
/// Zero external packages or WPF references required.
/// </summary>
public static class ToastReplyAutomation
{
    private static readonly Guid CLSID_CUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private const int TreeScope_Children = 0x2;
    private const int TreeScope_Descendants = 0x4;

    private const int UIA_ControlTypePropertyId = 30003;
    private const int UIA_NamePropertyId = 30005;
    private const int UIA_ClassNamePropertyId = 30012;

    private const int UIA_ButtonControlTypeId = 50000;
    private const int UIA_EditControlTypeId = 50004;
    private const int UIA_ListItemControlTypeId = 50007;
    private const int UIA_DocumentControlTypeId = 50030;
    private const int UIA_WindowControlTypeId = 50032;

    private const int UIA_ValueIsReadOnlyPropertyId = 30046;
    private const int UIA_IsTextEditPatternAvailablePropertyId = 30149;

    private const int UIA_InvokePatternId = 10000;
    private const int UIA_ValuePatternId = 10002;
    private const int UIA_ExpandCollapsePatternId = 10005;
    private const int ExpandCollapseState_Collapsed = 0;

    private const byte VK_LWIN = 0x5B;
    private const byte VK_N = 0x4E;
    private const byte VK_ESCAPE = 0x1B;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2, out int areSame);
        [PreserveSig] int CompareRuntimeIds(nint runtimeId1, nint runtimeId2, out int areSame);
        [PreserveSig] int GetRootElement(out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandle(nint hwnd, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPoint(long pt, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        [PreserveSig] int GetRootElementBuildCache(nint cacheRequest, out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandleBuildCache(nint hwnd, nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPointBuildCache(long pt, nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElementBuildCache(nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int CreateTreeWalker(nint pCondition, out nint walker);
        [PreserveSig] int get_ControlViewWalker(out nint walker);
        [PreserveSig] int get_ContentViewWalker(out nint walker);
        [PreserveSig] int get_RawViewWalker(out nint walker);
        [PreserveSig] int get_RawViewCondition(out nint condition);
        [PreserveSig] int get_ControlViewCondition(out nint condition);
        [PreserveSig] int get_ContentViewCondition(out nint condition);
        [PreserveSig] int CreateCacheRequest(out nint cacheRequest);
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition newCondition);
        [PreserveSig] int CreateFalseCondition(out IUIAutomationCondition newCondition);
        [PreserveSig] int CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, out IUIAutomationCondition newCondition);
    }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition
    {
    }

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement element);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out nint runtimeId);
        [PreserveSig] int FindFirst(int scope, IUIAutomationCondition condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray found);
        [PreserveSig] int FindFirstBuildCache(int scope, IUIAutomationCondition condition, nint cacheRequest, out IUIAutomationElement found);
        [PreserveSig] int FindAllBuildCache(int scope, IUIAutomationCondition condition, nint cacheRequest, out IUIAutomationElementArray found);
        [PreserveSig] int BuildUpdatedCache(nint cacheRequest, out IUIAutomationElement updatedElement);
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object retVal);
        [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, [MarshalAs(UnmanagedType.Struct)] out object retVal);
        [PreserveSig] int GetCachedPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object retVal);
        [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, [MarshalAs(UnmanagedType.Struct)] out object retVal);
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCachedPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCachedParent(out IUIAutomationElement parent);
        [PreserveSig] int GetCachedChildren(out IUIAutomationElementArray children);
        [PreserveSig] int get_CurrentProcessId(out int retVal);
        [PreserveSig] int get_CurrentControlType(out int retVal);
        [PreserveSig] int get_CurrentLocalizedControlType([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentAcceleratorKey([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentAccessKey([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentHasKeyboardFocus(out int retVal);
        [PreserveSig] int get_CurrentIsKeyboardFocusable(out int retVal);
        [PreserveSig] int get_CurrentIsEnabled(out int retVal);
        [PreserveSig] int get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentClassName([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentProviderDescription([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentIsPassword(out int retVal);
        [PreserveSig] int get_CurrentNativeWindowHandle(out nint retVal);
    }

    [ComImport, Guid("A94CD8B1-0844-4CD6-9D2D-640537AB39E9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string val);
        [PreserveSig] int get_CurrentValue([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentIsReadOnly(out int retVal);
    }

    [ComImport, Guid("FB377FBE-8EA6-46D5-9C73-6499642D3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern
    {
        [PreserveSig] int Invoke();
    }

    [ComImport, Guid("619BE086-1F4E-4EE4-BAFA-210128738730"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationExpandCollapsePattern
    {
        [PreserveSig] int Expand();
        [PreserveSig] int Collapse();
        [PreserveSig] int get_CurrentExpandCollapseState(out int retVal);
    }

    /// <summary>
    /// Returns true only when the currently focused UI element in the foreground window
    /// is an enabled, non-read-only text input box (Edit, editable Document, or any control
    /// exposing a writable ValuePattern). Never logs reply text.
    /// </summary>
    public static bool IsFocusedElementEditableInput()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_CUIAutomation);
            if (type == null) return false;
            var uia = Activator.CreateInstance(type) as IUIAutomation;
            if (uia == null) return false;

            if (uia.GetFocusedElement(out var focused) != 0 || focused == null)
                return false;

            if (focused.get_CurrentIsEnabled(out int enabled) == 0 && enabled == 0)
                return false;

            if (focused.get_CurrentControlType(out int controlType) != 0)
                return false;

            // If ValuePattern is exposed, check whether it's writable (works for Edit, Document, and custom WebView2 inputs).
            var valIid = typeof(IUIAutomationValuePattern).GUID;
            bool hasValuePattern = focused.GetCurrentPatternAs(UIA_ValuePatternId, ref valIid, out object valObj) == 0 &&
                                   valObj is IUIAutomationValuePattern valPattern;
            if (hasValuePattern)
            {
                bool isReadOnly = ((IUIAutomationValuePattern)valObj).get_CurrentIsReadOnly(out int ro) == 0 && ro != 0;
                if (isReadOnly) return false;
                if (controlType == UIA_EditControlTypeId || controlType == UIA_DocumentControlTypeId)
                    return true;
            }

            // Fallback check on the ValueIsReadOnly property (covers contenteditable / rich inputs).
            if (focused.GetCurrentPropertyValue(UIA_ValueIsReadOnlyPropertyId, out object roVal) == 0 &&
                roVal is bool roBool && roBool)
            {
                return false;
            }

            if (controlType == UIA_EditControlTypeId)
                return true;

            if (controlType == UIA_DocumentControlTypeId)
            {
                if (focused.GetCurrentPropertyValue(UIA_IsTextEditPatternAvailablePropertyId, out object teVal) == 0 &&
                    teVal is bool hasTextEdit && hasTextEdit)
                {
                    return true;
                }

                // Some WebView2 / Chromium chat editors omit TextEditPattern; check accessible name hints.
                if (focused.get_CurrentName(out string? name) == 0 && !string.IsNullOrWhiteSpace(name))
                {
                    string lower = name.ToLowerInvariant();
                    if (lower.Contains("message") || lower.Contains("reply") || lower.Contains("type") ||
                        lower.Contains("write") || lower.Contains("chat") || lower.Contains("comment"))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void SendWinN()
    {
        keybd_event(VK_LWIN, 0, 0, 0);
        keybd_event(VK_N, 0, 0, 0);
        keybd_event(VK_N, 0, KEYEVENTF_KEYUP, 0);
        keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, 0);
    }

    private static void SendEscape()
    {
        keybd_event(VK_ESCAPE, 0, 0, 0);
        keybd_event(VK_ESCAPE, 0, KEYEVENTF_KEYUP, 0);
    }

    /// <summary>
    /// Attempts to inject <paramref name="replyText"/> and press Send in the matching Windows
    /// toast banner or Notification Center item. Returns true if the reply was submitted.
    /// Restores the user's previous foreground window once complete.
    /// </summary>
    public static Task<bool> TrySendInlineReplyAsync(
        string appName,
        string title,
        string replyText,
        bool allowOpenNotificationCenter = true)
    {
        if (string.IsNullOrWhiteSpace(replyText)) return Task.FromResult(false);

        return Task.Run(async () =>
        {
            object? uiaObj = null;
            bool openedCenter = false;
            bool sent = false;
            nint prevForeground = GetForegroundWindow();
            try
            {
                var uiaType = Type.GetTypeFromCLSID(CLSID_CUIAutomation);
                if (uiaType == null) return false;
                uiaObj = Activator.CreateInstance(uiaType);
                if (uiaObj is not IUIAutomation uia) return false;

                if (uia.GetRootElement(out var root) != 0 || root == null) return false;

                // 1. First try any already-visible toast banner or already-open Notification Center.
                if (TryReplyInVisibleNotifications(uia, root, appName, title, replyText))
                {
                    sent = true;
                    return true;
                }

                // Respect user preference to never pop open Notification Center.
                if (!allowOpenNotificationCenter)
                    return false;

                // 2. Open Notification Center briefly (Win+N) to reach a notification whose banner dismissed.
                openedCenter = true;
                SendWinN();

                for (int i = 0; i < 14; i++)
                {
                    await Task.Delay(50);
                    if (TryReplyInVisibleNotifications(uia, root, appName, title, replyText))
                    {
                        sent = true;
                        await Task.Delay(80);
                        SendEscape();
                        await Task.Delay(60);
                        return true;
                    }
                }

                // Nothing matched — close Notification Center and give it time to dismiss cleanly
                // before Option 2 activates the source app and pastes.
                SendEscape();
                await Task.Delay(180);
                return false;
            }
            catch
            {
                if (openedCenter)
                {
                    try { SendEscape(); } catch { }
                }
                return false;
            }
            finally
            {
                // Only restore previous foreground if we actually sent inline;
                // when falling back to Option 2, we are about to activate the source app next.
                if (openedCenter && sent && prevForeground != nint.Zero)
                {
                    try { SetForegroundWindow(prevForeground); } catch { }
                }

                if (uiaObj != null)
                {
                    try { Marshal.ReleaseComObject(uiaObj); } catch { }
                }
            }
        });
    }

    private static bool TryReplyInVisibleNotifications(
        IUIAutomation uia,
        IUIAutomationElement root,
        string appName,
        string title,
        string replyText)
    {
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_WindowControlTypeId, out var winCond) != 0 || winCond == null)
            return false;
        if (root.FindAll(TreeScope_Children, winCond, out var windows) != 0 || windows == null)
            return false;

        if (windows.get_Length(out int winCount) != 0 || winCount <= 0)
            return false;

        for (int i = 0; i < winCount; i++)
        {
            if (windows.GetElement(i, out var win) != 0 || win == null) continue;
            string winName = GetSafeName(win);
            string winClass = GetSafeClassName(win);

            bool isNotifWindow =
                winName.Contains("New notification", StringComparison.OrdinalIgnoreCase) ||
                winName.Contains("Notification Center", StringComparison.OrdinalIgnoreCase) ||
                winName.Contains("Action center", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(winClass, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(winClass, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                winClass.Contains("XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase);

            if (!isNotifWindow) continue;

            if (TryReplyInsideContainer(uia, win, appName, title, replyText))
                return true;
        }

        return false;
    }

    private static bool TryReplyInsideContainer(
        IUIAutomation uia,
        IUIAutomationElement container,
        string appName,
        string title,
        string replyText)
    {
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ListItemControlTypeId, out var itemCond) != 0 || itemCond == null)
            return false;

        // First look for ListItems matching the notification title (or app name as fallback).
        if (container.FindAll(TreeScope_Descendants, itemCond, out var items) == 0 && items != null &&
            items.get_Length(out int count) == 0 && count > 0)
        {
            if (TryMatchItemsAndReply(uia, items, count, appName, title, replyText))
                return true;

            // If not found (or collapsed inside a "+N notifications" group), expand matching group buttons and retry once.
            if (TryExpandGroupNotifications(uia, container, appName))
            {
                System.Threading.Thread.Sleep(200);
                if (container.FindAll(TreeScope_Descendants, itemCond, out var expandedItems) == 0 && expandedItems != null &&
                    expandedItems.get_Length(out int expandedCount) == 0 && expandedCount > 0)
                {
                    if (TryMatchItemsAndReply(uia, expandedItems, expandedCount, appName, title, replyText))
                        return true;
                }
            }
        }

        // Toast banners directly expose Edit + Send without always wrapping in a ListItem.
        string cName = GetSafeName(container);
        if (cName.Contains("New notification", StringComparison.OrdinalIgnoreCase))
        {
            return TryFillEditAndInvokeSend(uia, container, replyText);
        }

        return false;
    }

    private static bool TryMatchItemsAndReply(
        IUIAutomation uia,
        IUIAutomationElementArray items,
        int count,
        string appName,
        string title,
        string replyText)
    {
        IUIAutomationElement? appFallbackItem = null;
        for (int i = 0; i < count; i++)
        {
            if (items.GetElement(i, out var item) != 0 || item == null) continue;
            string itemName = GetSafeName(item);
            if (!string.IsNullOrWhiteSpace(title) && itemName.Contains(title, StringComparison.OrdinalIgnoreCase))
            {
                if (TryFillEditAndInvokeSend(uia, item, replyText))
                    return true;
            }
            else if (appFallbackItem == null && !string.IsNullOrWhiteSpace(appName) &&
                     itemName.Contains(appName, StringComparison.OrdinalIgnoreCase))
            {
                appFallbackItem = item;
            }
        }

        if (appFallbackItem != null && TryFillEditAndInvokeSend(uia, appFallbackItem, replyText))
            return true;

        return false;
    }

    private static bool TryExpandGroupNotifications(
        IUIAutomation uia,
        IUIAutomationElement container,
        string appName)
    {
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId, out var btnCond) != 0 || btnCond == null)
            return false;
        if (container.FindAll(TreeScope_Descendants, btnCond, out var buttons) != 0 || buttons == null)
            return false;
        if (buttons.get_Length(out int btnCount) != 0 || btnCount <= 0)
            return false;

        bool expandedAny = false;
        for (int i = 0; i < btnCount; i++)
        {
            if (buttons.GetElement(i, out var btn) != 0 || btn == null) continue;
            string name = GetSafeName(btn);
            // Windows 10/11 grouped toast expand button looks like "+1 notifications" or "+3 notification"
            bool isGroupExpand = name.Contains("+", StringComparison.Ordinal) &&
                                 name.Contains("notification", StringComparison.OrdinalIgnoreCase);
            if (!isGroupExpand) continue;

            if (btn.GetCurrentPattern(UIA_InvokePatternId, out var invObj) == 0 && invObj is IUIAutomationInvokePattern inv)
            {
                if (inv.Invoke() == 0)
                {
                    expandedAny = true;
                    // Stop after expanding the first group button matching this scan to avoid opening unrelated apps
                    if (!string.IsNullOrWhiteSpace(appName)) break;
                }
            }
        }
        return expandedAny;
    }

    private static bool TryExpandNotificationCard(IUIAutomation uia, IUIAutomationElement scopeEl)
    {
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId, out var btnCond) != 0 || btnCond == null)
            return false;
        if (scopeEl.FindAll(TreeScope_Descendants, btnCond, out var buttons) != 0 || buttons == null)
            return false;
        if (buttons.get_Length(out int btnCount) != 0 || btnCount <= 0)
            return false;

        for (int i = 0; i < btnCount; i++)
        {
            if (buttons.GetElement(i, out var btn) != 0 || btn == null) continue;
            string name = GetSafeName(btn);
            string autoId = GetSafeAutomationId(btn);

            if (btn.GetCurrentPattern(UIA_ExpandCollapsePatternId, out var ecObj) == 0 &&
                ecObj is IUIAutomationExpandCollapsePattern ec)
            {
                if (ec.get_CurrentExpandCollapseState(out int state) == 0 && state == ExpandCollapseState_Collapsed)
                {
                    if (ec.Expand() == 0) return true;
                }
            }

            bool isExpandChevron =
                name.Contains("Expand", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Show more", StringComparison.OrdinalIgnoreCase) ||
                autoId.Contains("Expand", StringComparison.OrdinalIgnoreCase);

            if (isExpandChevron &&
                btn.GetCurrentPattern(UIA_InvokePatternId, out var invObj) == 0 &&
                invObj is IUIAutomationInvokePattern inv)
            {
                if (inv.Invoke() == 0) return true;
            }
        }
        return false;
    }

    private static bool TryFillEditAndInvokeSend(
        IUIAutomation uia,
        IUIAutomationElement scopeEl,
        string replyText)
    {
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_EditControlTypeId, out var editCond) != 0 || editCond == null)
            return false;

        IUIAutomationElement? editEl = null;
        if (scopeEl.FindFirst(TreeScope_Descendants, editCond, out var foundEdit) == 0 && foundEdit != null)
        {
            editEl = foundEdit;
        }
        else if (TryExpandNotificationCard(uia, scopeEl))
        {
            // Notification was collapsed (down arrow "v" not clicked yet); wait for the Edit box to appear.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                System.Threading.Thread.Sleep(100);
                if (scopeEl.FindFirst(TreeScope_Descendants, editCond, out foundEdit) == 0 && foundEdit != null)
                {
                    editEl = foundEdit;
                    break;
                }
            }
        }

        if (editEl == null)
            return false;

        // Set reply text via ValuePattern
        if (editEl.GetCurrentPattern(UIA_ValuePatternId, out var valPatObj) != 0 || valPatObj is not IUIAutomationValuePattern valPat)
            return false;

        try { editEl.SetFocus(); } catch { }
        if (valPat.SetValue(replyText) != 0)
            return false;

        // Find the Send button inside the same notification item
        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId, out var btnCond) != 0 || btnCond == null)
            return false;
        if (scopeEl.FindAll(TreeScope_Descendants, btnCond, out var buttons) != 0 || buttons == null)
            return false;
        if (buttons.get_Length(out int btnCount) != 0 || btnCount <= 0)
            return false;

        for (int i = 0; i < btnCount; i++)
        {
            if (buttons.GetElement(i, out var btn) != 0 || btn == null) continue;
            string name = GetSafeName(btn);
            string autoId = GetSafeAutomationId(btn);
            bool isSend =
                name.Contains("Send", StringComparison.OrdinalIgnoreCase) ||
                autoId.Contains("Send", StringComparison.OrdinalIgnoreCase) ||
                autoId.Contains("Submit", StringComparison.OrdinalIgnoreCase);

            if (!isSend) continue;

            if (btn.GetCurrentPattern(UIA_InvokePatternId, out var invObj) == 0 && invObj is IUIAutomationInvokePattern inv)
            {
                return inv.Invoke() == 0;
            }
        }

        return false;
    }

    private static string GetSafeName(IUIAutomationElement el)
    {
        try { return el.get_CurrentName(out string n) == 0 && n != null ? n : string.Empty; }
        catch { return string.Empty; }
    }

    private static string GetSafeClassName(IUIAutomationElement el)
    {
        try { return el.get_CurrentClassName(out string c) == 0 && c != null ? c : string.Empty; }
        catch { return string.Empty; }
    }

    private static string GetSafeAutomationId(IUIAutomationElement el)
    {
        try { return el.get_CurrentAutomationId(out string id) == 0 && id != null ? id : string.Empty; }
        catch { return string.Empty; }
    }
}
